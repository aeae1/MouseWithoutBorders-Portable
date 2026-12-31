// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

// Discovery supplies an address hint. The name, group and token are public,
// never evidence of identity. PairChannel verifies a separate connection.
internal sealed record SetupOffer(string Name, bool InGroup, Guid Token, IPEndPoint Endpoint, long ExpiresAt, string GroupId = "");

internal sealed class SetupDiscovery : IDisposable
{
    private const int DiscoveryPort = 15102;
    internal const int LifetimeMs = 120_000;
    private const int SearchMs = 1_200;
    private const int MaxResults = 32;
    private readonly Socket responder;
    private readonly TcpListener invitations;
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationToken stopped;
    private readonly Task responding;
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lan[] adapters;
    private readonly SetupOffer self;
    private int accepting, disposed;

    internal long ExpiresAt => self.ExpiresAt;
    internal Guid Token => self.Token;

    internal static SetupDiscovery Show(string name, bool inGroup, CancellationToken ct, string groupId = "")
    {
        ct.ThrowIfCancellationRequested();
        return new(name, inGroup, ct, groupId, LocalNetworks(), DiscoveryPort);
    }

    internal static Task<IReadOnlyList<SetupOffer>> FindAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return SearchAsync(LocalNetworks(), DiscoveryPort, ct);
    }

    // The ephemeral TCP port and the UDP responder exist only for this offer.
    internal SetupDiscovery(string name, bool inGroup, CancellationToken ct, string groupId, Lan[] networks, int port)
    {
        ct.ThrowIfCancellationRequested();
        if (!SetupDatagram.ValidName(name))
            throw new ArgumentException("Discovery needs a Windows PC name of up to 32 ASCII characters.", nameof(name));
        groupId ??= "";
        if (groupId.Length != 0 && (!Guid.TryParseExact(groupId, "N", out Guid group) || group == Guid.Empty))
            throw new ArgumentException("Invalid setup group.", nameof(groupId));

        adapters = networks;
        responder = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        invitations = new TcpListener(IPAddress.Any, 0);
        try
        {
            responder.ExclusiveAddressUse = true;
            responder.Ttl = 1;
            responder.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            responder.Bind(new IPEndPoint(IPAddress.Any, port));
            invitations.ExclusiveAddressUse = true;
            invitations.Start(4);
            self = new(name, inGroup, Guid.NewGuid(), (IPEndPoint)invitations.LocalEndpoint, Environment.TickCount64 + LifetimeMs, groupId);
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stopped = lifetime.Token;
            lifetime.CancelAfter(LifetimeMs);
            responding = RespondAsync();
        }
        catch
        {
            CloseSockets();
            throw;
        }
    }

    internal int Port => ((IPEndPoint)responder.LocalEndPoint).Port;

    private void CloseSockets()
    {
        responder.Dispose();
        invitations.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        // Cancellation can run an I/O continuation inline. Always close both
        // sockets here, even if that continuation was first to call Dispose.
        lifetime.Cancel();
        CloseSockets();
        lifetime.Dispose();
        closed.TrySetResult();
    }

    private async Task RespondAsync()
    {
        // Limit replies across all interfaces. A query and its reply have equal size.
        byte[] buffer = new byte[SetupDatagram.Size + 1];
        long window = Environment.TickCount64;
        int replies = 0, received = 0;
        try
        {
            while (!stopped.IsCancellationRequested)
            {
                SocketReceiveMessageFromResult packet;
                try
                {
                    packet = await responder.ReceiveMessageFromAsync(buffer.AsMemory(), SocketFlags.None,
                        new IPEndPoint(IPAddress.Any, 0), stopped).ConfigureAwait(false);
                }
                catch (SocketException ex) when (IgnoreDatagram(ex)) { packet = default; }

                long now = Environment.TickCount64;
                if (now >= ExpiresAt) break;
                if (now - window >= 1000) { window = now; replies = received = 0; }
                if (++received > 128 || replies >= 16)
                {
                    await Task.Delay(1000 - (int)(now - window), stopped).ConfigureAwait(false);
                    continue;
                }
                if (packet.ReceivedBytes != SetupDatagram.Size || !SetupDatagram.IsQuery(buffer.AsSpan(0, packet.ReceivedBytes))) continue;
                var from = (IPEndPoint)packet.RemoteEndPoint;
                if (from.Port < 1024 || (!IPAddress.IsLoopback(from.Address) && adapters.Any(a => a.Address.Equals(from.Address))) ||
                    !adapters.Any(a => a.Accepts(from.Address, packet.PacketInformation.Interface))) continue;

                SetupDatagram.Reply(buffer, self, now);
                replies++;
                try { await responder.SendToAsync(buffer.AsMemory(0, SetupDatagram.Size), SocketFlags.None, from, stopped).ConfigureAwait(false); }
                catch (SocketException) { } // A disconnected peer should not end the offer.
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
        finally { Dispose(); }
    }

    // Ignore stale requests and incomplete probes without starting a pairing.
    internal async Task<TcpClient> AcceptAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref accepting, 1) != 0) throw new InvalidOperationException("This offer is already in use.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopped, ct);
        byte[] expected = SetupDatagram.Invitation(Token);
        byte[] received = new byte[expected.Length];
        try
        {
            while (true)
            {
                linked.Token.ThrowIfCancellationRequested();
                TcpClient client = await invitations.AcceptTcpClientAsync(linked.Token).ConfigureAwait(false);
                try
                {
                    if (client.Client.RemoteEndPoint is IPEndPoint remote && client.Client.LocalEndPoint is IPEndPoint local &&
                        adapters.Any(a => a.Address.Equals(local.Address) && a.Accepts(remote.Address, a.Index)))
                    {
                        using var preface = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                        preface.CancelAfter(1500);
                        await client.GetStream().ReadExactlyAsync(received.AsMemory(), preface.Token).ConfigureAwait(false);
                        if (received.AsSpan().SequenceEqual(expected) && !linked.IsCancellationRequested && Environment.TickCount64 < ExpiresAt)
                        {
                            client.NoDelay = true;
                            await client.GetStream().WriteAsync(new byte[] { 1 }, preface.Token).ConfigureAwait(false);
                            linked.Token.ThrowIfCancellationRequested();
                            return client;
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException) { }
                client.Dispose();
                await Task.Delay(50, linked.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (linked.IsCancellationRequested && ex is SocketException or ObjectDisposedException or InvalidOperationException)
        {
            throw new OperationCanceledException("This PC is no longer discoverable.", ex, linked.Token);
        }
        finally
        {
            Dispose();
            // A new offer can immediately reuse the discovery port. Wait for
            // any concurrent disposal and outstanding UDP read to finish.
            await closed.Task.ConfigureAwait(false);
            await responding.ConfigureAwait(false);
        }
    }

    internal static async Task<TcpClient> ConnectAsync(SetupOffer offer, CancellationToken ct)
    {
        if (offer.Token == Guid.Empty || offer.Endpoint.Port < 1024 ||
            (!IPAddress.IsLoopback(offer.Endpoint.Address) && !LocalNetworks().Any(a => a.Accepts(offer.Endpoint.Address, a.Index))))
            throw new IOException("The local network changed. Search for the PC again.");
        long remaining = offer.ExpiresAt - Environment.TickCount64;
        if (remaining <= 0) throw new IOException("The other PC is no longer discoverable. Make it discoverable again and retry.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter((int)Math.Min(remaining, 5000));
        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await client.ConnectAsync(offer.Endpoint, deadline.Token).ConfigureAwait(false);
            await client.GetStream().WriteAsync(SetupDatagram.Invitation(offer.Token), deadline.Token).ConfigureAwait(false);
            byte[] ack = new byte[1];
            await client.GetStream().ReadExactlyAsync(ack.AsMemory(), deadline.Token).ConfigureAwait(false);
            if (ack[0] != 1) throw new IOException("This invitation is no longer available.");
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    internal static async Task<IReadOnlyList<SetupOffer>> SearchAsync(Lan[] networks, int port, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(SearchMs);
        var results = new Dictionary<Guid, SetupOffer>();
        Guid query = Guid.NewGuid();
        var scans = networks.Select(a => ScanAsync(a, port, query, results, deadline.Token));
        await Task.WhenAll(scans).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return results.Values.Where(x => x.ExpiresAt > Environment.TickCount64).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task ScanAsync(Lan lan, int port, Guid query, Dictionary<Guid, SetupOffer> results, CancellationToken ct)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.EnableBroadcast = true;
            socket.Ttl = 1;
            socket.Bind(new IPEndPoint(lan.Address, 0));
            var destination = new IPEndPoint(lan.Broadcast, port);
            byte[] request = SetupDatagram.Query(query);
            byte[] buffer = new byte[SetupDatagram.Size + 1];
            // Repeat the same query once to tolerate a lost packet.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await socket.SendToAsync(request.AsMemory(), SocketFlags.None, destination, ct).ConfigureAwait(false);
                using var round = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (attempt == 0) round.CancelAfter(350);
                try
                {
                    for (int received = 0; received < 256 && !round.IsCancellationRequested; received++)
                    {
                        SocketReceiveFromResult response;
                        try
                        {
                            response = await socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None,
                                new IPEndPoint(IPAddress.Any, 0), round.Token).ConfigureAwait(false);
                        }
                        catch (SocketException ex) when (IgnoreDatagram(ex)) { continue; }
                        var from = (IPEndPoint)response.RemoteEndPoint;
                        if (response.ReceivedBytes != SetupDatagram.Size || from.Port != port || !lan.Accepts(from.Address, lan.Index)) continue;
                        if (!SetupDatagram.TryRead(buffer.AsSpan(0, response.ReceivedBytes), query, from.Address, out SetupOffer offer)) continue;
                        lock (results)
                        {
                            if (results.Count >= MaxResults) return;
                            results.TryAdd(offer.Token, offer);
                        }
                    }
                }
                catch (OperationCanceledException) when (round.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) { } // Continue searching on other adapters.
    }

    private static bool IgnoreDatagram(SocketException ex) =>
        ex.SocketErrorCode is SocketError.MessageSize or SocketError.ConnectionReset or SocketError.ConnectionRefused;

    internal static Lan[] LocalNetworks()
    {
        var found = new List<Lan>();
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is not
                (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Wireless80211)) continue;
            try
            {
                var properties = nic.GetIPProperties();
                int index = properties.GetIPv4Properties()?.Index ?? 0;
                if (index == 0) continue;
                foreach (var ip in properties.UnicastAddresses)
                {
                    if (Lan.Eligible(ip.Address, ip.PrefixLength)) found.Add(new Lan(ip.Address, ip.PrefixLength, index));
                }
            }
            catch (NetworkInformationException) { }
        }
        if (found.Count == 0) throw new IOException("No local IPv4 network is available. Try Manual setup.");
        return found.Distinct().Take(32).ToArray();
    }

    internal readonly record struct Lan(IPAddress Address, int Prefix, int Index)
    {
        private static uint Number(IPAddress address) => BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());
        private uint Mask => uint.MaxValue << (32 - Prefix);

        internal static bool Eligible(IPAddress address, int prefix)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork || prefix > 30) return false;
            byte[] b = address.GetAddressBytes();
            return (b[0] == 10 && prefix >= 8) ||
                   (b[0] == 172 && b[1] is >= 16 and <= 31 && prefix >= 12) ||
                   (b[0] == 192 && b[1] == 168 && prefix >= 16) ||
                   (b[0] == 169 && b[1] == 254 && prefix >= 16);
        }

        internal IPAddress Broadcast
        {
            get
            {
                if (IPAddress.IsLoopback(Address)) return Address; // Isolated loopback tests only.
                Span<byte> result = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(result, Number(Address) | ~Mask);
                return new IPAddress(result);
            }
        }

        internal bool Accepts(IPAddress source, int index)
        {
            if (IPAddress.IsLoopback(Address)) return Address.Equals(source);
            if (index != Index || source.AddressFamily != AddressFamily.InterNetwork || Address.Equals(source)) return false;
            uint value = Number(source), network = Number(Address) & Mask;
            return (value & Mask) == network && value != network && value != (network | ~Mask);
        }
    }
}
