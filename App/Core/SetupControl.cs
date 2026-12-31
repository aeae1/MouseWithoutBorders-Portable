// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

internal sealed partial class SetupController
{
    // The first byte only selects the authentication method. It never grants
    // group access. A password holder may ask to join, not send group edits.
    private const byte Manual = 1, Members = 2;
    private sealed record Request(string Op, Guid From, Guid To, Guid Change,
        SetupHello Hello = null, DeskProposal Plan = null, long Serial = 0, bool KeyChanged = false,
        DeskPeer[] Roster = null, Guid Invitation = default, EdgeOptions Edges = null);
    private sealed record Reply(string Status, SetupHello Hello = null, DeskProposal Plan = null, Guid[] Active = null, EdgeOptions Edges = null);
    private readonly SemaphoreSlim clients = new(6, 6);
    private TcpListener listener;
    private long serial;
    private readonly Dictionary<Guid, long> lastSignals = new();
    private TaskCompletionSource staged;
    private const string Blocked = "Finish or undo the other PC’s setup changes and try again.";
    private const string Capacity = "A layout holds four PCs. Remove a PC and click Apply first.";
    private const string MergeKey = "Both groups need the same saved key. To move only one PC, choose Leave group on it first.";
    private const string Conflict = "The group changed. Check the layout and try again.";

    internal void Start(TcpListener server)
    {
        listener = server;
        server.Start(12);
        _ = Task.Run(AcceptControlAsync);
        _ = Task.Run(MaintainAsync);
    }

    private async Task AcceptControlAsync()
    {
        // Bound connections and TLS handshakes even when an endpoint repeatedly reconnects.
        var ct = stopping.Token;
        long window = Environment.TickCount64;
        int count = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                long now = Environment.TickCount64;
                if (now - window >= 1000) { count = 0; window = now; }
                if (++count > 12) { await Task.Delay(1000 - (int)(now - window), ct); continue; }
                var socket = await listener.AcceptTcpClientAsync(ct);
                if (!allowed(Remote(socket)) || !clients.Wait(0)) { socket.Dispose(); continue; }
                _ = ServeAsync(socket, ct);
            }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { await Task.Delay(250); }
        }
    }

    private static IPAddress Remote(TcpClient socket) => ((IPEndPoint)socket.Client.RemoteEndPoint).Address;
    private static string Local(TcpClient socket) => ((IPEndPoint)socket.Client.LocalEndPoint).Address.ToString();
    private static Task Send(PairChannel channel, Reply reply, CancellationToken ct) =>
        channel.SendAsync(Encode(reply), ct);
    private static async Task<Reply> ReplyFrom(PairChannel channel, CancellationToken ct) =>
        Decode<Reply>(await channel.ReceiveAsync(ct));

    private async Task ServeAsync(TcpClient socket, CancellationToken shutdown)
    {
        using (socket)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(shutdown))
        try
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(24));
            var ct = deadline.Token;
            var stream = socket.GetStream();
            byte[] kind = new byte[1];
            await stream.ReadExactlyAsync(kind, ct);
            if (kind[0] is not (Manual or Members)) return;
            var original = book;
            string credential = kind[0] == Manual ? original.Key : original.Desk.Secret;
            await using var channel = await PairChannel.OpenKnownAsync(stream, true, credential, ct);
            var request = Decode<Request>(await channel.ReceiveAsync(ct));
            if (kind[0] == Manual)
            {
                bool merging = request.Op == "merge";
                if ((!merging && request.Op != "join") || request.Hello?.Device != request.From ||
                    !SetupDesk.Names.Equals(await channel.ReceiveAsync(ct), original.Name)) return;
                var local = SetupHello.For(original, Guid.Empty, dataPort);
                var peer = request.Hello;
                // An explicit name and key can start a new layout even when
                // either side kept a key after leaving. A saved Reconnect is
                // bound to the original device and group. A discovered merge
                // must match the group and the current visibility window.
                if ((request.To != Guid.Empty && request.To != original.Device) ||
                    (request.Change != Guid.Empty && request.Change != local.Group))
                {
                    await Send(channel, new("moved"), ct);
                    return;
                }
                if (peer.Count is >= 1 and <= 4 && local.Count + peer.Count > 4)
                {
                    await Send(channel, new("full"), ct);
                    return;
                }
                if (!local.Compatible(peer, merging) || (!merging && peer.Count != 1) ||
                    original.Desk.ByName(peer.Name) != null || original.Desk.ById(peer.Device) != null)
                {
                    await Send(channel, new("invalid"), ct);
                    return;
                }
                var combined = merging ? Merge(original, peer, request.Roster, socket) : null;
                if (merging && combined == null) { await Send(channel, new("invalid"), ct); return; }
                bool expired, ok;
                lock (gate)
                {
                    expired = request.Invitation != Guid.Empty &&
                        (visible?.Token != request.Invitation || visible.ExpiresAt <= Environment.TickCount64);
                    ok = !expired && original == book && !leaving && !editing && original.Pending == null &&
                        !original.Others.Any(x => Held(x, false)) && Begin();
                }
                if (!ok) { await Send(channel, new(expired ? "expired" : "busy"), ct); return; }
                try
                {
                    await Send(channel, new("hello", local), ct);
                    if (merging)
                    {
                        Hide();
                        await PublishAsync(original, combined, channel, ct, mergePartner: peer.Device);
                    }
                    else await AdmitAsync(socket, channel, original, local, peer, true, ct);
                }
                finally { End(); }
                return;
            }

            var sender = original.Desk.ById(request.From);
            if (request.To != original.Device || sender == null || request.From == request.To ||
                original.Desk.Secret != book.Desk.Secret) return;
            switch (request.Op)
            {
                case "edges1":
                    var merged = ReceiveEdges(original, sender.Device, request.Change, request.Edges);
                    if (merged != null) await Send(channel, new("edges1", Edges: merged), ct);
                    return;
                case "status":
                    var desk = book.Desk;
                    var committed = desk.Generation == request.Change && desk.Secret == original.Desk.Secret &&
                        desk.ById(sender.Device) != null;
                    await Send(channel, committed ? new("committed", Active: desk.People.Select(p => p.Device).ToArray())
                        : new("unknown"), ct);
                    return;
                case "edit":
                case "leaving":
                case "idle":
                    lock (gate)
                    {
                        if (book.Desk.Generation != request.Change || request.Serial <= lastSignals.GetValueOrDefault(sender.Device)) return;
                        lastSignals[sender.Device] = request.Serial;
                        if (request.Op == "idle") locks.Remove(sender.Device);
                        else locks[sender.Device] = (request.Op == "leaving", Environment.TickCount64 + 12500);
                    }
                    break;
                case "remove":
                case "depart":
                    if (!await ReceiveDepartureAsync(original, sender, request.Change, request.Op == "remove", ct, request.KeyChanged)) return;
                    break;
                case "mergeVote":
                    // A separate opcode prevents older builds voting on an
                    // unfamiliar change of group or silently dropping a PC.
                    bool vote;
                    lock (gate) vote = original == book && original.Desk.Generation == request.Change &&
                        !editing && !leaving && ValidMerge(original, request.Plan, sender.Device) && Begin();
                    if (!vote) { await Send(channel, new("busy"), ct); return; }
                    try
                    {
                        await StageAsync(channel, original, request.Plan, request.Plan.Author,
                            request.Plan.Author != sender.Device, ct);
                    }
                    finally { End(); }
                    return;
                case "prepare":
                    bool accept;
                    // A peer may have missed a departure while offline. A prepare still
                    // requires the same last shared revision and every retained PC's vote.
                    lock (gate) accept = original == book && original.Desk.Generation == request.Change && !editing &&
                        (!leaving || request.Plan?.Key == original.Key) && Begin();
                    if (!accept) { await Send(channel, new("busy"), ct); return; }
                    try { await StageAsync(channel, original, request.Plan, sender.Device, false, ct); }
                    finally { End(); }
                    return;
                default: return;
            }
            await Send(channel, new("ok"), ct);
        }
        catch (Exception) { /* Rejected/closed connections do not produce desktop notifications. */ }
        finally { clients.Release(); }
    }

    internal async Task<bool> ReceiveDepartureAsync(SetupBook original, DeskPeer sender, Guid generation, bool removed, CancellationToken ct,
        bool keyChanged = false)
    {
        // Never invalidate a vote after sending "ready". The coordinator may
        // have committed a change which already omits this departing member.
        // The departing PC leaves locally without waiting for this response.
        while (true)
        {
            Task decision;
            lock (gate)
            {
                var current = book;
                if (!current.Grouped || current.Desk.Id != original.Desk.Id || current.Desk.ById(sender.Device) == null ||
                    current.Desk.Secret != original.Desk.Secret) return false;
                if (staged == null)
                {
                    if (current.Desk.Generation != generation) return false;
                    if (removed)
                    {
                        Save(current.Detached(false, keyChanged));
                        Note(keyChanged ? "Removed from the layout. The group changed its key. Pair again or enter the new key." :
                            "Removed from the layout. You can reconnect with the saved key until it changes.");
                    }
                    else
                    {
                        // Preserve recovery if the decision was lost in transit
                        // and the pending plan also excludes the departing PC.
                        var pending = current.Pending?.Desk.ById(sender.Device) == null ? current.Pending : null;
                        Save(current with { Desk = current.Desk.Without(sender.Device), Pending = pending });
                        Note(sender.Name + " left the group. Your key is unchanged.");
                    }
                    return true;
                }
                decision = staged.Task;
            }
            await decision.WaitAsync(ct);
        }
    }

    private async Task<PairChannel> ContactAsync(DeskPeer peer, string secret, Request request, CancellationToken ct)
    {
        var socket = await dial(peer, ct);
        try
        {
            var stream = socket.GetStream();
            await stream.WriteAsync(new byte[] { Members }, ct);
            var channel = await PairChannel.OpenKnownAsync(stream, false, secret, ct);
            try { await channel.SendAsync(Encode(request), ct); return channel; }
            catch { await channel.DisposeAsync(); throw; }
        }
        catch { socket.Dispose(); throw; }
    }

    private async Task<bool> SignalAsync(SetupBook state, DeskPeer peer, string op, long number = 0, bool keyChanged = false)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            var request = new Request(op, state.Device, peer.Device, state.Desk.Generation, Serial: number, KeyChanged: keyChanged);
            await using var channel = await ContactAsync(peer, state.Desk.Secret, request, deadline.Token);
            return (await ReplyFrom(channel, deadline.Token)).Status == "ok";
        }
        catch (Exception) { return false; }
    }

    internal void Editing(bool active) => SetActivity(active, null);
    internal void Leaving(bool active) => SetActivity(null, active);
    private void SetActivity(bool? draft, bool? exit)
    {
        lock (gate)
        {
            if ((draft ?? editing) == editing && (exit ?? leaving) == leaving) return;
            editing = draft ?? editing;
            leaving = exit ?? leaving;
            Announce();
        }
    }

    private void Announce()
    {
        if (stopping.IsCancellationRequested) return;
        var current = book;
        string op = leaving ? "leaving" : editing ? "edit" : "idle";
        serial = Math.Max(serial + 1, DateTime.UtcNow.Ticks);
        long id = serial;
        foreach (var p in current.Others) _ = Task.Run(() => SignalAsync(current, p, op, id));
    }

    private async Task MaintainAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stopping.Token))
            {
                lock (gate) if (editing || leaving) Announce();
                await RecoverAsync();
                lock (gate) if (!exchangeQueued) QueueEdges();
            }
        }
        catch (OperationCanceledException) { }
    }

    // A prepared peer that lost the final acknowledgement can query the
    // coordinator with the pending group's credential, including after restart.
    internal async Task RecoverAsync()
    {
        var before = book;
        var proposal = before.Pending;
        if (proposal == null) return;
        lock (gate) if (staged != null || editing || leaving || busy || before != book || !Begin()) return;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            var author = proposal.Desk.ById(proposal.Author);
            var request = new Request("status", before.Device, proposal.Author, proposal.Desk.Change);
            await using var channel = await ContactAsync(author, proposal.Desk.Secret, request, deadline.Token);
            var response = await ReplyFrom(channel, deadline.Token);
            // Departures may have arrived while this PC could not write the
            // final decision. Only subtract members from the prepared roster.
            var active = response.Active;
            if (response.Status != "committed" || active is not { Length: >= 2 and <= 4 } ||
                !active.Contains(before.Device) || !active.Contains(proposal.Author) ||
                active.Distinct().Count() != active.Length || active.Any(id => proposal.Desk.ById(id) == null)) return;
            var desk = proposal.Desk;
            foreach (var p in proposal.Desk.People)
                if (!active.Contains(p.Device)) desk = desk.Without(p.Device);
            lock (gate)
            {
                if (book != before) return;
                Save(book.Commit(proposal with { Desk = desk }));
                Note("Recovered the confirmed group settings.");
            }
        }
        catch (Exception) { Note("Couldn’t confirm a pending group change. Reconnect to the other PC or apply a new setup.", true); }
        finally { End(); }
    }

    internal void Reconnect()
    {
        var state = book;
        if (!CanReturn(state) || editing || leaving || !Begin()) return;
        Hide();
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var peer in state.Previous.Contacts)
                {
                    try { await JoinKnownAsync(state, peer, state.Key, true, stopping.Token); return; }
                    catch (ContactMoved) { } // Another saved contact may still be in the original group.
                    catch (SocketException) { }
                    catch (OperationCanceledException) when (!stopping.IsCancellationRequested) { }
                }
                throw new SetupError("The original group isn’t available. Check the other PCs or pair again.");
            }
            catch (Exception e) { Report(e); }
            finally { End(); }
        });
    }

    private async Task JoinKnownAsync(SetupBook before, DeskPeer target, string key, bool returning, CancellationToken token,
        SetupOffer offer = null)
    {
        bool merging = before.Grouped;
        if (before.Desk.People.Length == 4) throw new SetupError(Capacity);
        if (merging && key != before.Key) throw new SetupError(MergeKey);
        if (merging && before.Pending != null) throw new SetupError(Blocked);
        if (!SetupDesk.ValidKey(key) || !SetupDesk.ValidName(target.Name) ||
            before.Desk.ByName(target.Name) != null) throw new SetupError("Check the PC name and key.");
        var group = returning ? before.Previous.Group : Guid.Empty;
        if (offer != null && (offer.Token == Guid.Empty || !Guid.TryParseExact(offer.GroupId, "N", out group) || group == Guid.Empty))
            throw new SetupError("The other group changed. Find PCs again.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        using var socket = await dial(target, ct);
        var stream = socket.GetStream();
        await stream.WriteAsync(new byte[] { Manual }, ct);
        var local = SetupHello.For(before, Guid.Empty, dataPort);
        try
        {
            await using var channel = await PairChannel.OpenKnownAsync(stream, false, key, ct);
            var request = new Request(merging ? "merge" : "join", before.Device, target.Device, group, local,
                Roster: merging ? before.Desk.People : null, Invitation: offer?.Token ?? Guid.Empty);
            await channel.SendAsync(Encode(request), ct);
            await channel.SendAsync(target.Name, ct);
            var response = await ReplyFrom(channel, ct);
            var peer = response.Hello;
            if (response.Status == "full") throw new SetupError(Capacity);
            if (response.Status == "busy") throw new SetupError(Blocked);
            if (response.Status == "expired") throw new SetupError("Make the other PC discoverable again, then click Find PCs.");
            if (returning && response.Status == "moved") throw new ContactMoved();
            if (response.Status != "hello" || !local.Compatible(peer, merging) || !SetupDesk.Names.Equals(peer.Name, target.Name)
                || (group != Guid.Empty && group != peer.Group) || (returning && target.Device != peer.Device))
                throw new SetupError(returning ? "Check the original group and available slots, or enter a PC name and key to join manually." :
                    "Check for duplicate PC names or a changed group. Find PCs again.");
            await ReceivePlanAsync(channel, before, peer, true, ct, key);
        }
        catch (AuthenticationException)
        {
            lock (gate) if (returning && before == book) expiredKey = true;
            if (merging) throw new SetupError(MergeKey);
            throw new SetupError(returning ? "The saved key no longer matches. Pair again or enter the new key." :
                "The keys don’t match. Check the key on " + target.Name + ".");
        }
    }
}
