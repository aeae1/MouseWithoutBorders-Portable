// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

internal sealed partial class SetupController
{
    // All writes occur under gate. Persist before publishing any new runtime
    // snapshot. A disk failure leaves the original key and routes active.
    private void Save(SetupBook next)
    {
        var old = book;
        // A new group owns the initial preferences. Stage these with the
        // proposal, but install them only on commit, including crash recovery.
        var effective = edges;
        if (old.Desk.Id != next.Desk.Id && next.Grouped && old.Pending is { } plan)
            effective = plan.Edges?.Acceptable() == true ? plan.Edges : EdgeOptions.Default;
        persist(next, effective);
        PublishBook(next);
        if (edges != effective) PublishEdges(effective);
        if (old.Desk.Change != next.Desk.Change)
        {
            confirmed.Clear();
            retryAfter.Clear();
        }
        hasPaired |= next.Grouped;
        if (old.Desk.Change == next.Desk.Change && old.Key == next.Key) return;
        revision++;
        expiredKey = false;
        locks.Clear();
        lastSignals.Clear();
        if (old.Desk.Id != next.Desk.Id || old.Grouped != next.Grouped || next.Desk.People.Length == 4 ||
            !old.Others.All(x => next.Desk.ById(x.Device) != null)) Hide();
        offers = offers.Where(o => next.Desk.ByName(o.Name) == null).ToArray();
        if (showResults && offers.Length == 0) Done();
        changed(old, next);
    }

    internal Task<bool> ApplyAsync(SetupEdit edit, long expectedRevision)
    {
        SetupBook before;
        lock (gate)
        {
            if (expectedRevision != revision)
            {
                Note(Conflict, true);
                return Task.FromResult(false);
            }
            if (!edit.Leave && book.Others.Any(p => Held(p, false))) { Note(Blocked, true); return Task.FromResult(false); }
            if (!Begin()) return Task.FromResult(false);
            before = book;
        }
        Hide();
        return Task.Run(async () =>
        {
            try
            {
                if (edit.Leave)
                {
                    lock (gate)
                    {
                        if (book != before) throw new SetupError(Conflict);
                        Save(before.Detached(edit.ResetKey));
                        editing = leaving = false;
                        Done();
                        Note(edit.ResetKey ? "This PC has a new key. Pair again to reconnect." : "You left the group. Your saved key is unchanged.");
                    }
                    // Never require an answer to leave locally.
                    _ = Task.WhenAll(before.Others.Select(p => SignalAsync(before, p, "depart")));
                }
                else if (!string.IsNullOrWhiteSpace(edit.JoinName))
                {
                    var target = new DeskPeer(Guid.Empty, edit.JoinName.Trim(), 0);
                    await JoinKnownAsync(before, target, edit.NewKey ?? before.Key, false, stopping.Token);
                }
                else
                {
                    var next = before.Edit(edit);
                    lock (gate)
                    {
                        if (next.Key != before.Key && next.Others.Any(p => Held(p, true)))
                            throw new SetupError("Remove the departing PC first to keep the new key on the remaining PCs.");
                    }
                    await PublishAsync(before, next, null, stopping.Token);
                }
                Editing(false);
                Leaving(false);
                return true;
            }
            catch (Exception e) { Report(e); return false; }
            finally { End(); }
        });
    }

    private async Task AdmitAsync(TcpClient socket, PairChannel connection, SetupBook before,
        SetupHello local, SetupHello peer, bool manual, CancellationToken ct)
    {
        var plan = local.Add(before, peer, Local(socket), Remote(socket).ToString(), manual);
        await PublishAsync(before, before.Commit(plan), connection, ct);
    }

    private async Task ReceivePlanAsync(PairChannel channel, SetupBook before, SetupHello peer,
        bool manual, CancellationToken ct, string expectedKey = null)
    {
        var reply = await ReplyFrom(channel, ct);
        var plan = reply.Plan;
        if (reply.Status != "prepare" || plan?.Desk == null || plan.Desk.People == null ||
            plan.Desk.People.Length != peer.Count + before.Desk.People.Length || !plan.Desk.Valid(before.Device, before.Name) ||
            (before.Grouped && (!manual || !ValidMerge(before, plan, before.Device))) ||
            !SetupDesk.Names.Equals(plan.Desk.ById(peer.Device)?.Name, peer.Name) ||
            (peer.Group != Guid.Empty && plan.Desk.Id != peer.Group) ||
            (manual && plan.Key != expectedKey) || (!manual && peer.FreshKey(SetupHello.For(before, peer.Offer, dataPort)) && plan.Key == before.Key))
            throw new SetupError("The other PC couldn’t complete pairing. Check its setup and retry.");
        await StageAsync(channel, before, plan, peer.Device, true, ct, relay: before.Grouped);
    }

    private async Task StageAsync(PairChannel channel, SetupBook before, DeskProposal plan,
        Guid sender, bool joining, CancellationToken ct, bool relay = false)
    {
        if (plan?.Desk == null || !plan.Desk.Valid(before.Device, before.Name) || !SetupDesk.ValidKey(plan.Key)
            || plan.Author != sender || plan.Desk.ById(sender) == null || plan.Desk.Id == Guid.Empty
            || plan.Desk.Change == before.Desk.Change || (!joining && plan.Desk.Id != before.Desk.Id))
            throw new InvalidDataException();
        var pending = before with { Pending = plan };
        lock (gate)
        {
            if (book != before || (leaving && plan.Key != before.Key)) throw new SetupError(Conflict);
            Save(pending);
            staged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        PairChannel partner = null;
        bool voted = false;
        try
        {
            // For a merge the incoming PC also coordinates its existing
            // partner, over their original member channel. No ready vote
            // until both have persisted the same recoverable proposal.
            if (relay)
            {
                var member = before.Others.Single();
                try
                {
                    partner = await ContactAsync(member, before.Desk.Secret,
                        new Request("mergeVote", before.Device, member.Device, before.Desk.Generation, Plan: plan), ct);
                    if ((await ReplyFrom(partner, ct)).Status != "ready") throw new SetupError(Blocked);
                }
                catch (Exception ex) when (ex is not SetupError)
                {
                    throw new SetupError("Couldn’t prepare " + member.Name + ". Keep all four PCs online and try again.");
                }
            }
            // Once a write starts its delivery is uncertain on failure.
            // Keep the durable vote until the coordinator can be queried.
            ct.ThrowIfCancellationRequested();
            voted = true;
            await Send(channel, new("ready"), ct);
            var decision = await ReplyFrom(channel, ct);
            // Relay the decision even if our own final write fails. If the
            // decision is lost after voting, neither PC may guess abort.
            // Both can query the same author via RecoverAsync.
            bool saved = partner == null || await FinishAsync(partner, decision.Status == "commit");
            lock (gate)
            {
                if (book != pending) throw new SetupError(Conflict);
                if (decision.Status != "commit")
                {
                    Save(before with { Pending = null });
                    throw new SetupError("The group change was canceled. Your settings didn’t change.");
                }
                Save(before.Commit(plan));
                if (!saved) Note("Saved here. A PC still needs to confirm the change. Keep all four PCs online.", true);
                else if (joining) Paired(plan.Desk.ById(sender).Name);
                else Note(plan.Key != before.Key ? "The group key was updated." : "The computer layout was updated.");
            }
            await Send(channel, new(saved ? "saved" : "pending"), ct);
        }
        finally
        {
            try
            {
                if (partner != null)
                {
                    if (!voted) await FinishAsync(partner, false);
                    await partner.DisposeAsync();
                }
            }
            finally
            {
                lock (gate)
                {
                    staged.TrySetResult();
                    staged = null;
                    if (!voted && book == pending) Save(before);
                }
            }
        }
    }

    private static async Task<bool> FinishAsync(PairChannel channel, bool decided)
    {
        if (channel == null) return false;
        try
        {
            using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Send(channel, new(decided ? "commit" : "abort"), finish.Token);
            return !decided || (await ReplyFrom(channel, finish.Token)).Status == "saved";
        }
        catch (Exception) { return false; }
    }

    private async Task PublishAsync(SetupBook before, SetupBook next, PairChannel newcomer, CancellationToken ct,
        Guid mergePartner = default)
    {
        bool merging = mergePartner != Guid.Empty;
        var proposal = new DeskProposal(next.Desk, next.Key, before.Device, newcomer == null ? null : edges);
        var retained = before.Others.Where(p => next.Desk.ById(p.Device) != null).ToArray();
        var removed = before.Others.Where(p => next.Desk.ById(p.Device) == null).ToArray();
        var sessions = new PairChannel[retained.Length + (newcomer == null ? 0 : 1)];
        if (newcomer != null) sessions[^1] = newcomer;
        bool decided = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        async Task Prepare(int index)
        {
            if (index == retained.Length)
                await Send(newcomer, new("prepare", Plan: proposal), timeout.Token);
            else
            {
                var peer = retained[index];
                try
                {
                    sessions[index] = await ContactAsync(peer, before.Desk.Secret,
                        new Request(merging ? "mergeVote" : "prepare", before.Device, peer.Device, before.Desk.Generation,
                            Plan: proposal), timeout.Token);
                }
                catch (Exception)
                {
                    throw new SetupError("Couldn’t reach " + peer.Name + ". Reconnect it or remove it before applying.");
                }
            }
            if ((await ReplyFrom(sessions[index], timeout.Token)).Status != "ready") throw new SetupError(Blocked);
        }
        // A proposal goes only to retained PCs. Removed PCs receive a separate
        // notice authenticated with the old group credential, never the new key.
        try
        {
            await Task.WhenAll(Enumerable.Range(0, sessions.Length).Select(Prepare));
            lock (gate)
            {
                if (book != before || (next.Key != before.Key && retained.Any(p => Held(p, true))))
                    throw new SetupError(Conflict);
                Save(next);
                decided = true;
            }
        }
        finally
        {
            var results = await Task.WhenAll(sessions.Select(channel => FinishAsync(channel, decided)));
            for (int i = 0; i < retained.Length; i++)
                if (sessions[i] != null) await sessions[i].DisposeAsync();
            if (decided)
            {
                var notices = await Task.WhenAll(removed.Select(p => SignalAsync(before, p, "remove", keyChanged: before.Key != next.Key)));
                var added = merging ? next.Desk.ById(mergePartner) :
                    next.Others.FirstOrDefault(p => before.Desk.ById(p.Device) == null);
                if (results.Contains(false))
                    Note("Saved here. A PC still needs to confirm the change. Keep the PCs online.", true);
                else if (notices.Contains(false))
                    Note("Removed here. An offline PC may still show its old layout. Choose Leave group on that PC.", true);
                else if (added != null) Paired(added.Name);
                else if (removed.Length > 0) Note(string.Join(", ", removed.Select(p => p.Name)) +
                    (before.Key == next.Key ? " removed. The key is unchanged." : " removed. Only the remaining PCs got the new key."));
                else Note(before.Key == next.Key ? "Layout updated." : "Security key updated.");
            }
        }
    }
}
