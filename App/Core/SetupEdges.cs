// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

// Use the existing authenticated member channel, never the mouse event
// queue. An edge edit does not change the layout revision or data session.
internal sealed partial class SetupController
{
    private volatile EdgeOptions edges;
    internal EdgeOptions Edges => edges;
    private readonly Action<EdgeOptions> saveEdges;
    private readonly Dictionary<Guid, EdgeOptions> confirmed = new();
    private readonly Dictionary<Guid, long> retryAfter = new();
    private readonly SemaphoreSlim exchanging = new(1, 1);
    private bool exchangeQueued, exchangeDirty;

    internal bool EdgeExchangePending
    {
        get { lock (gate) return exchangeQueued || exchanging.CurrentCount == 0; }
    }

    private void PublishEdges(EdgeOptions next)
    {
        var previous = edges;
        edges = next;
        if (Current != this) return;
        // A push started under different routing rules must not carry
        // across the edit. ApplySettings already resets a changed level.
        if (previous.Level == next.Level && (previous.Activation != next.Activation ||
            previous.Wrap != next.Wrap || previous.Corners != next.Corners)) EdgeLab.Clear();
        EdgeLab.ApplySettings(next.Level, next.Glow, next.Rgb);
    }

    internal void EditEdges(int? level = null, bool? glow = null, int? rgb = null, long? now = null,
        int? activation = null, bool? wrap = null, bool? corners = null)
    {
        lock (gate)
        {
            var next = edges.Edit(book.Device, now ?? DateTime.UtcNow.Ticks, level, glow, rgb, activation, wrap, corners);
            if (next == edges) return;
            saveEdges(next);
            PublishEdges(next);
            QueueEdges();
        }
    }

    // All edge state and confirmation bookkeeping is protected by gate.
    // Never wait for a network operation or the other PC's disk under it.
    private EdgeOptions ReceiveEdges(SetupBook opened, Guid from, Guid generation, EdgeOptions remote)
    {
        lock (gate)
        {
            if (stopping.IsCancellationRequested || book.Desk.Id != opened.Desk.Id ||
                generation != book.Desk.Generation || book.Desk.Secret != opened.Desk.Secret ||
                from == book.Device || book.Desk.ById(from) == null) return null;
            if (remote?.Acceptable() != true) return null;
            var merged = edges.Merge(remote);
            if (merged != edges)
            {
                saveEdges(merged);
                PublishEdges(merged);
                // Only a genuine advance can trigger propagation to other peers.
                QueueEdges();
            }
            ConfirmEdges(from, remote);
            return edges;
        }
    }

    private void ConfirmEdges(Guid from, EdgeOptions known)
    {
        // An old in-flight request can arrive after a newer reply.
        // Never lose the version we already saw the peer acknowledge.
        confirmed[from] = confirmed.TryGetValue(from, out var prior) ? prior.Merge(known) : known;
        retryAfter.Remove(from);
    }

    private async Task AnswerEdgesAsync(PairChannel channel, SetupBook opened, Request request, CancellationToken ct)
    {
        var merged = ReceiveEdges(opened, request.From, request.Change, request.Edges);
        if (merged == null) return;
        await Send(channel, new("edges2", Edges: merged), ct);
        if (merged == request.Edges) return;
        // The caller had an older value. Complete this exchange on the same
        // socket, without a second dial to discover whether the save worked.
        if ((await ReplyFrom(channel, ct)).Status != "edgesSaved") return;
        lock (gate)
        {
            if (book.Desk.Change == opened.Desk.Change && book.Desk.Secret == opened.Desk.Secret &&
                book.Desk.ById(request.From) != null) ConfirmEdges(request.From, merged);
        }
    }

    private void QueueEdges()
    {
        if (!book.Grouped || stopping.IsCancellationRequested) return;
        if (exchangeQueued) { exchangeDirty = true; return; }
        exchangeQueued = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(220, stopping.Token);
                lock (gate) exchangeDirty = false;
                await SyncEdgesAsync(force: false);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* A later maintenance pass retries unavailable peers. */ }
            finally
            {
                lock (gate)
                {
                    exchangeQueued = false;
                    if (exchangeDirty) QueueEdges();
                }
            }
        });
    }

    internal async Task SyncEdgesAsync(bool force = true)
    {
        if (!book.Grouped || stopping.IsCancellationRequested) return;
        if (!await exchanging.WaitAsync(force ? -1 : 0, stopping.Token)) return;
        try
        {
            // Only v2 links can acknowledge all six fields. A 1.5.0 peer
            // would silently drop three fields and never confirm them.
            var connected = Current == this
                ? Common.Sk?.Hub.Active.Where(link => link.Alive && link.EdgeSyncCapable)
                    .Select(link => link.ConnectedName).ToArray() ?? []
                : online();
            SetupBook state;
            EdgeOptions outgoing;
            var targets = new List<DeskPeer>(3);
            lock (gate)
            {
                state = book;
                outgoing = edges;
                foreach (var peer in state.Others)
                {
                    if (!connected.Contains(peer.Name, SetupDesk.Names))
                    {
                        confirmed.Remove(peer.Device);
                        retryAfter.Remove(peer.Device);
                    }
                    else if (force || (confirmed.GetValueOrDefault(peer.Device) != outgoing &&
                        retryAfter.GetValueOrDefault(peer.Device) <= Environment.TickCount64))
                        targets.Add(peer);
                }
            }
            if (targets.Count != 0)
                await Task.WhenAll(targets.Select(p => ExchangeEdgesAsync(state, p, outgoing)));
        }
        finally { exchanging.Release(); }
    }

    private async Task ExchangeEdgesAsync(SetupBook state, DeskPeer peer, EdgeOptions outgoing)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            var query = new Request("edges2", state.Device, peer.Device, state.Desk.Generation, Edges: outgoing);
            await using var channel = await ContactAsync(peer, state.Desk.Secret, query, deadline.Token);
            var reply = await ReplyFrom(channel, deadline.Token);
            if (reply.Status == "edges2" && reply.Edges?.Acceptable() == true)
            {
                var saved = ReceiveEdges(state, peer.Device, state.Desk.Generation, reply.Edges);
                if (saved != null && reply.Edges != outgoing)
                    await Send(channel, new("edgesSaved"), deadline.Token);
                return;
            }
        }
        catch (Exception) { /* Retry later on a live connection, without blocking input. */ }
        lock (gate)
        {
            if (state.Desk.Change == book.Desk.Change)
                retryAfter[peer.Device] = Environment.TickCount64 + 30000;
        }
    }
}
