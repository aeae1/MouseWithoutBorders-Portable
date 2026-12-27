// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// One serialized writer per authenticated input link. Neither direction uses
// the input socket for clipboard bytes or waits for the Windows clipboard.
internal sealed class ClipboardChannel : IDisposable
{
    internal sealed record Connection(TcpClient Client, Stream Output, Stream Input) : IDisposable
    {
        public void Dispose() => Client.Dispose();
    }

    private readonly CancellationTokenSource stopped = new();
    private readonly object gate = new();
    private readonly Func<LiteLink, CancellationToken, Connection> connect;
    private Connection idle;
    private Timer expiry;
    private long generation;

    internal ClipboardChannel() : this(Open) { }
    internal ClipboardChannel(Func<LiteLink, CancellationToken, Connection> connect) => this.connect = connect;

    private Connection Take()
    {
        lock (gate)
        {
            expiry?.Dispose();
            expiry = null;
            var connection = idle;
            idle = null;
            return connection;
        }
    }

    private void Park(Connection connection)
    {
        lock (gate)
        {
            stopped.Token.ThrowIfCancellationRequested();
            long current = ++generation;
            idle = connection;
            expiry = new Timer(_ =>
            {
                // A queued callback must never close a later lease.
                lock (gate)
                    if (current == generation) Take()?.Dispose();
            }, null, 45_000, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        stopped.Cancel();
        Take()?.Dispose();
    }

    private static Connection Open(LiteLink link, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(15_000);
        string peer = link.ConnectedName;
        var client = Clipboard.ConnectToRemoteClipboardSocket(peer, deadline.Token);
        try
        {
            using var cancel = deadline.Token.Register(client.Dispose);
            bool push = true;
            var action = ClipboardPostAction.ClipboardStream;
            if (!Clipboard.ShakeHand(ref peer, client.Client, out var output, out var input, ref push, ref action)
                || !push || action != ClipboardPostAction.Other || !link.AcceptsCopies
                || !string.Equals(peer, link.ConnectedName, StringComparison.OrdinalIgnoreCase)
                || MachineStuff.MachinePool.ResolveID(peer) != link.Peer)
                throw new IOException("Clipboard stream handshake failed.");
            client.SendTimeout = client.ReceiveTimeout = 15_000;
            client.SendBufferSize = 256 * 1024;
            return new Connection(client, output, input);
        }
        catch { client.Dispose(); throw; }
    }

    internal void Send(LiteLink link, Clipboard.CopyData copy, bool reuse)
    {
        if (!link.AcceptsCopies || !copy.Available) throw new OperationCanceledException();
        if (copy.Id <= 0) throw new InvalidDataException("Invalid clipboard copy ID.");
        CheckLength(copy.Bytes.Length, copy.Image);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token, copy.Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        string route = reuse ? "Persistent" : "Background";
        double start = ProbeHistory.Clock;
        var connection = Take();
        try
        {
            if (!reuse) { connection?.Dispose(); connection = null; }
            if (connection != null)
            {
                // Retry a stale socket only before any payload bytes were
                // offered. A lost completion reply must not replay a copy.
                try
                {
                    using var cancel = token.Register(connection.Dispose);
                    Begin(connection.Output, connection.Input, copy.Id, true);
                }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
                {
                    connection.Dispose();
                    connection = null;
                }
            }
            bool reused = connection != null;
            if (connection == null)
            {
                token.ThrowIfCancellationRequested();
                if (!link.AcceptsCopies || !copy.Available) throw new OperationCanceledException();
                connection = connect(link, token);
                using var cancel = token.Register(connection.Dispose);
                Begin(connection.Output, connection.Input, copy.Id, reuse);
            }
            double connected = ProbeHistory.Clock;
            using (token.Register(connection.Dispose))
            {
                token.ThrowIfCancellationRequested();
                if (!link.AcceptsCopies) throw new OperationCanceledException();
                Clipboard.WriteCopy(connection.Output, copy, link.ConnectedName);
                Finish(connection.Input, copy.Id);
            }
            token.ThrowIfCancellationRequested();
            ClipboardTrial.Sent(copy, link, route, connected - start, ProbeHistory.Clock - connected, reused);
            if (reuse) { Park(connection); connection = null; }
        }
        finally { connection?.Dispose(); }
    }

    // ShakeHand exchanges independent actions. Require an explicit, versioned
    // response on this encrypted stream before sending a standard padded copy.
    private enum Op : byte { Once = 1, Reuse, Ready, Done }

    private static void Write(Stream output, int id, Op op)
    {
        if (id <= 0) throw new InvalidDataException("Invalid clipboard copy ID.");
        Span<byte> record = stackalloc byte[Package.PACKAGE_SIZE];
        record.Clear();
        "MWBCLIP1"u8.CopyTo(record);
        BinaryPrimitives.WriteInt32LittleEndian(record[8..], id);
        record[12] = (byte)op;
        output.Write(record);
        output.Flush();
    }

    private static (int Id, Op Operation) Read(Stream input)
    {
        Span<byte> record = stackalloc byte[Package.PACKAGE_SIZE];
        input.ReadExactly(record);
        int id = BinaryPrimitives.ReadInt32LittleEndian(record[8..]);
        if (!record[..8].SequenceEqual("MWBCLIP1"u8) || id <= 0 || record[13..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Invalid clipboard stream record.");
        return (id, (Op)record[12]);
    }

    internal static void Begin(Stream output, Stream input, int id, bool reuse)
    {
        Write(output, id, reuse ? Op.Reuse : Op.Once);
        if (Read(input) != (id, Op.Ready)) throw new InvalidDataException("Clipboard stream was not accepted.");
    }

    internal static void Finish(Stream input, int id)
    {
        if (Read(input) != (id, Op.Done)) throw new InvalidDataException("Clipboard transfer was not confirmed.");
    }

    private static void CheckLength(long length, bool image)
    {
        if (length <= 0 || length > (image ? 50L : 68L) * 1024 * 1024)
            throw new InvalidDataException("Invalid clipboard stream payload size.");
    }

    internal static void Serve(string peer, Socket socket, Stream output, Stream input)
    {
        ID peerId = MachineStuff.MachinePool.ResolveID(peer);
        var link = Common.Sk?.Hub.Active.FirstOrDefault(l => l.Peer == peerId && l.Alive && l.ClipboardReady);
        if (link == null || peerId is ID.NONE or ID.ALL) return;
        bool Expected(int id) => link.ClipboardReady && Clipboard.CanReceive && Clipboard.IsExpected(peerId, id);
        void Deliver(int id, byte[] bytes, bool image, string route, double ms) =>
            Clipboard.Incoming(peerId, id, bytes, image, route, ms);

        socket.SendTimeout = 15_000;
        socket.ReceiveTimeout = 60_000;
        using var deadline = new CancellationTokenSource();
        using var cancel = deadline.Token.Register(socket.Dispose);
        try
        {
            while (link.ClipboardReady && Clipboard.CanReceive)
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(3));
                if (!ReceiveOne(input, output, Expected, Deliver)) break;
            }
        }
        catch (EndOfStreamException) { } // Client closed an idle or superseded stream.
        catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut }) { }
    }

    internal static bool ReceiveOne(Stream input, Stream output, Func<int, bool> expected,
        Action<int, byte[], bool, string, double> deliver)
    {
        var (id, op) = Read(input);
        if (op is not (Op.Once or Op.Reuse)) throw new InvalidDataException("Expected a clipboard push.");
        if (!expected(id)) return false;
        double start = ProbeHistory.Clock;
        Write(output, id, Op.Ready);
        byte[] raw = new byte[TransferHeader.Size];
        input.ReadExactly(raw);
        var header = TransferHeader.Parse(raw);
        if (!header.IsClipboard) throw new InvalidDataException("A clipboard stream cannot carry files.");
        bool image = header.Name == "image";
        CheckLength(header.Length, image);
        if (!expected(id)) return false;
        byte[] bytes = new byte[(int)header.Length];
        for (int offset = 0; offset < bytes.Length; offset += 64 * 1024)
        {
            // Returning false always closes the stream. Never interpret an
            // abandoned payload tail as a header for the next clipboard item.
            if (!expected(id)) return false;
            input.ReadExactly(bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset)));
        }
        FileTransferEngine.ReadPadding(input, bytes.Length);
        if (!expected(id)) return false;
        deliver(id, bytes, image, op == Op.Reuse ? "Persistent" : "Background", ProbeHistory.Clock - start);
        Write(output, id, Op.Done);
        return op == Op.Reuse;
    }
}
