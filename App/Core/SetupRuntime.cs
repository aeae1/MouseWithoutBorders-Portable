// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal sealed partial class SetupController
{
    // The host owns one controller across settings windows. The clipboard helper
    // and UI previews must never answer pairing or membership requests.
    internal static void Initialize()
    {
        var settings = Setting.Values;
        string name = Common.MachineName;
        string key = settings.MyKey;
        string message = "";
        SetupBook state;
        try
        {
            if (!SetupDesk.ValidKey(key)) throw new InvalidDataException();
            state = SetupBook.Load(name, key, settings.MachineLayout, !settings.MatrixOneRow, settings.PortableSetup);
            if (string.IsNullOrEmpty(settings.PortableSetup) || settings.MatrixOneRow == state.Desk.TwoRows
                || !settings.MachineLayout.SequenceEqual(state.Desk.Slots()))
                settings.SaveSetup(state);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            // A renamed PC or copied portable directory cannot assume the original
            // device's identity. Keep its saved group untouched until explicit setup.
            state = SetupBook.Solo(name, Encryption.CreateRandomKey(), Guid.NewGuid());
            message = "Couldn’t use the saved layout on this PC. Check the PC name and preferences folder, then pair again.";
        }
        var controller = new SetupController(state, settings.TcpPort, settings.SaveSetup, OnCommitted,
            () => Common.Sk?.Hub.Active.Where(link => link.Alive).Select(link => link.ConnectedName).ToArray() ?? [],
            DialAsync, OnAllowedNetwork, settings.ReadEdges(state.Device), settings.SaveSetup, settings.SaveEdges);
        Current = controller;
        controller.PublishEdges(controller.Edges);
        Activate(state);
        RefreshMachines(state);
        if (message.Length > 0) controller.Note(message, true);
        var server = new TcpListener(IPAddress.Any, ControlPort(settings.TcpPort)) { ExclusiveAddressUse = true };
        try { controller.Start(server); }
        catch (SocketException)
        {
            server.Stop();
            controller.Note($"Can’t listen on TCP port {ControlPort(settings.TcpPort)}. Close the conflicting program and restart MWB.", true);
        }
    }

    // Keep this separate from both existing MWB listeners. Discovery only uses
    // UDP on 15102, plus a short-lived invitation listener on a random TCP port.
    internal static int ControlPort(int port) => port is 15101 or 15102 ? 15104 : 15102;

    // A matching password authorizes a setup request. Input and clipboard
    // become available only after admission to the committed four-slot desk.
    internal string WireKey
    {
        get
        {
            var snapshot = book;
            return snapshot.Desk.Secret + "/" + snapshot.Key;
        }
    }

    private static DeskPeer Member(SetupBook snapshot, string name) =>
        snapshot.Desk.ByName(name) is { } peer && peer.Device != snapshot.Device ? peer : null;

    internal bool AllowsPeer(string name) => Member(book, name) != null;

    // A socket captures this token before deriving any keys. Invalidate it
    // before publishing a membership change, even when the UI is blocked or
    // the desktop is inactive. Input paths only need one volatile flag read.
    internal sealed class DataSession
    {
        internal volatile bool Revoked;
    }

    private volatile DataSession session = new();
    internal DataSession Session => session;

    // Clipboard and file sockets outlive the input connection. Keep only weak
    // references so completed transfers need no separate cleanup or polling.
    private readonly ConditionalWeakTable<Socket, DeskPeer> transfers = new();

    internal bool AdmitTransfer(DataSession opened, string name, Socket socket)
    {
        lock (gate)
        {
            if (opened != session || Member(book, name) is not { } peer) return false;
            transfers.AddOrUpdate(socket, peer);
            return true;
        }
    }

    private static bool SameAccess(SetupBook previous, SetupBook next) =>
        previous.Desk.Id == next.Desk.Id && previous.Desk.Secret == next.Desk.Secret &&
        previous.Key == next.Key && previous.Desk.People.Length == next.Desk.People.Length &&
        previous.Desk.People.All(p => next.Desk.ByName(p.Name)?.Device == p.Device);

    // Called under gate, after persistence succeeds. A pending proposal or a
    // tile rearrangement alone must never interrupt an established stream.
    private void PublishBook(SetupBook next)
    {
        if (SameAccess(book, next))
        {
            book = next;
            return;
        }

        session.Revoked = true;
        book = next;
        session = new DataSession();
        foreach (var (socket, peer) in transfers)
        {
            if (Member(next, peer.Name)?.Device == peer.Device) continue;
            transfers.Remove(socket);
            _ = Task.Run(socket.Dispose); // Never wait on socket shutdown under gate.
        }
    }

    internal void EndInvitations()
    {
        Hide();
        Done();
        lock (gate) pairing?.Cancel();
    }

    private static void Activate(SetupBook next)
    {
        Encryption.MyKey = next.Key;
        Encryption.GeneratedKey = false;
        Encryption.MagicNumber = Encryption.Get24BitHash(Current.WireKey);
        MachineStuff.MachineMatrix = null;
    }

    private static void RefreshMachines(SetupBook state)
    {
        var pool = MachineStuff.MachinePool;
        var saved = pool.ListAllMachines().Where(p => state.Desk.ByName(p.Name) != null).ToArray();
        pool.Initialize(saved);
        foreach (var member in state.Desk.People)
            if (!pool.TryFindMachineByName(member.Name, out _)) pool.LearnMachine(member.Name);
        _ = pool.TryUpdateMachineID(Common.MachineName, Common.MachineID, true);
        MachineStuff.UpdateMachinePoolStringSetting();
    }

    private static void OnCommitted(SetupBook previous, SetupBook next)
    {
        // Invoked under the transaction lock. Never wait for the UI or an input
        // thread here, including when several group commits arrive together.
        Activate(next);
        Setting.Values.Changed = true;
        if (SameAccess(previous, next)) return;
        try
        {
            Common.MainForm?.BeginInvoke((Action)(() =>
            {
                try
                {
                    MachineStuff.ReleasePreviousInput(ID.ALL);
                    if (Common.DesMachineID != Common.MachineID) MachineStuff.SwitchToMultipleMode(false, true);
                    RefreshMachines(Current.Book);
                    SocketStuff.InvalidKeyFound = SocketStuff.InvalidKeyFoundOnClientSocket = false;
                    if (WinAPI.IsMyDesktopActive() && Common.CurrentProcess.SessionId == NativeMethods.WTSGetActiveConsoleSessionId())
                        Common.ReopenSockets(true);
                }
                catch (Exception error) { Logger.Log(error); }
            }));
        }
        catch (InvalidOperationException) { /* Startup or shutdown. Next start reads the committed group. */ }
    }

    private static bool OnAllowedNetwork(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address) ||
            address.GetAddressBytes()[0] is 0 or >= 224) return false;
        // The old subnet preference can be disabled. Group management is
        // intentionally narrower, even if data sockets permit routed traffic.
        try { return SetupDiscovery.LocalNetworks().Any(lan => lan.Accepts(address, lan.Index)); }
        catch (Exception error) when (error is NetworkInformationException or SocketException or IOException or NotSupportedException)
        { return false; }
    }

    private static async Task<TcpClient> DialAsync(DeskPeer peer, CancellationToken ct)
    {
        int port = ControlPort(Setting.Values.TcpPort);
        var addresses = SocketStuff.ParseIpMappings(peer.Name, Setting.Values.Name2IpPolicyList, Setting.Values.Name2IP);
        if (Common.GetConnectedClientSocketIPAddressFor(peer.Name) is { } active)
            addresses.Add(active.IsIPv4MappedToIPv6 ? active.MapToIPv4() : active);
        if (IPAddress.TryParse(peer.Address, out var last)) addresses.Add(last);
        var attempted = new HashSet<IPAddress>();
        for (int round = 0; round < 2; round++)
        {
            if (round == 1)
                addresses.AddRange(await Dns.GetHostAddressesAsync(peer.Name, AddressFamily.InterNetwork, ct));
            foreach (var address in addresses)
            {
                ct.ThrowIfCancellationRequested();
                if (!attempted.Add(address) || !OnAllowedNetwork(address)) continue;
                var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(1350);
                try
                {
                    await client.ConnectAsync(address, port, timeout.Token);
                    return client;
                }
                catch (Exception error) when (error is SocketException or OperationCanceledException)
                {
                    client.Dispose();
                    ct.ThrowIfCancellationRequested();
                }
            }
        }
        throw new SocketException((int)SocketError.HostUnreachable);
    }
}
