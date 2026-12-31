// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

// One instance per host process. No discovery sockets are opened on startup.
// The form polls snapshots and never owns a network request or a peer's key.
internal sealed partial class SetupController : IDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Action<SetupBook, EdgeOptions> persist;
    private readonly Action<SetupBook, SetupBook> changed;
    private readonly Func<string[]> online;
    private readonly Func<DeskPeer, CancellationToken, Task<TcpClient>> dial;
    private readonly Func<IPAddress, bool> allowed;
    private readonly int dataPort;
    private volatile SetupBook book;
    private long revision = 1;
    private bool editing, leaving, busy, searching, showResults, warning;
    private string notice = "";
    private long? noticeUntil;
    private bool hasPaired;
    private SetupDiscovery visible;
    private SetupOffer[] offers = [];
    private string[] included = [];
    private SetupComparison comparison;
    private TaskCompletionSource<bool> approval;
    private CancellationTokenSource pairing, search;
    private readonly Dictionary<Guid, (bool Leaving, long Until)> locks = new();
    internal SetupBook Book => book;
    internal static SetupController Current { get; private set; }

    internal SetupController(SetupBook initial, int dataPort, Action<SetupBook> persist,
        Action<SetupBook, SetupBook> changed, Func<string[]> online,
        Func<DeskPeer, CancellationToken, Task<TcpClient>> dial, Func<IPAddress, bool> allowed,
        EdgeOptions initialEdges = null, Action<SetupBook, EdgeOptions> saveBoth = null,
        Action<EdgeOptions> saveEdges = null)
    {
        book = initial;
        hasPaired = initial.Desk.Id != Guid.Empty || initial.Previous != null;
        this.dataPort = dataPort;
        edges = initialEdges ?? EdgeOptions.Default;
        this.persist = saveBoth ?? ((state, _) => persist(state));
        this.saveEdges = saveEdges ?? (value => this.persist(book, value));
        this.changed = changed;
        this.online = online;
        this.dial = dial;
        this.allowed = allowed;
    }

    private void Note(string text, bool warn = false, bool temporary = false)
    {
        lock (gate)
        {
            notice = text;
            warning = warn;
            noticeUntil = temporary && !warn ? Environment.TickCount64 + 5000 : null;
        }
    }

    private void Paired(string name) => Note($"Paired with {name}.", temporary: true);

    internal void Dismiss() => Note("");
    private bool Held(DeskPeer p, bool exit) =>
        locks.TryGetValue(p.Device, out var entry) && entry.Leaving == exit && entry.Until > Environment.TickCount64;

    private bool CanReturn(SetupBook state) => state.Previous is { KeyChanged: false } && state.Retained && !expiredKey;

    private bool Returning(SetupOffer offer) => CanReturn(book) &&
        offer.GroupId == book.Previous.Group.ToString("N") &&
        book.Previous.Contacts.Any(p => SetupDesk.Names.Equals(p.Name, offer.Name));

    internal SetupView Snapshot() => Snapshot(Environment.TickCount64);

    internal SetupView Snapshot(long now)
    {
        var connected = online();
        lock (gate)
        {
            var b = book;
            // Expire only the current success. A later warning or action
            // replaces the deadline, with no delayed callback to erase it.
            if (noticeUntil is long until && now >= until) Dismiss();
            var previous = b.Previous?.Contacts.FirstOrDefault();
            var results = offers.Where(o => o.ExpiresAt > now && b.Desk.ByName(o.Name) == null)
                .Select(o => new SetupResult(o.Name, o.Token, o.ExpiresAt, b.Grouped && o.InGroup, Returning(o))).ToArray();
            return new SetupView(b.Name, b.Key, b.Desk.Slots(), b.Desk.TwoRows, connected,
                visible?.ExpiresAt ?? 0, searching, showResults, results,
                included.Where(n => b.Desk.ByName(n) != null).ToArray(), comparison,
                b.Others.FirstOrDefault(p => Held(p, false))?.Name ?? "",
                previous?.Name ?? "", previous != null && !CanReturn(b),
                busy, notice, warning, revision, b.Others.Where(p => Held(p, true)).Select(p => p.Name).ToArray(), hasPaired);
        }
    }

    private bool expiredKey;
    private bool Begin()
    {
        lock (gate)
        {
            if (busy || stopping.IsCancellationRequested) return false;
            busy = true;
            Dismiss();
            return true;
        }
    }

    private void End()
    {
        lock (gate) busy = false;
    }

    private sealed class SetupError(string message) : Exception(message);
    private sealed class ContactMoved : Exception { }
    private void Report(Exception error)
    {
        Note(error switch
        {
            SetupError known => known.Message,
            ContactMoved => "That PC left the original group. Search again or enter its name and key to join manually.",
            AuthenticationException => "Pairing was declined or the keys don’t match. Check both PCs and try again.",
            OperationCanceledException => "Setup canceled or timed out. Check the other PC before trying again.",
            InvalidDataException => "The computer name, layout or setup version doesn’t match. Check both PCs.",
            UnauthorizedAccessException => "Preferences are read-only. Check the folder permissions and try again.",
            SocketException => "Couldn’t reach the PC. Check the network, IP mappings and Windows Firewall.",
            _ => "Couldn’t finish setup. Check both PCs and the preferences folder, then try again.",
        }, true);
    }

    internal void Show()
    {
        lock (gate)
        {
            if (visible != null || busy || editing || leaving || book.Desk.People.Length == 4) return;
            Done();
            try
            {
                var b = book;
                visible = SetupDiscovery.Show(b.Name, b.Grouped, stopping.Token,
                    b.Desk.Id == Guid.Empty ? "" : b.Desk.Id.ToString("N"));
                Note("");
                var session = visible;
                _ = Task.Run(() => ListenForPairAsync(session));
            }
            catch (Exception) { Note("Couldn’t make this PC discoverable. Check your LAN connection or use Manual setup.", true); }
        }
    }

    internal void Hide()
    {
        SetupDiscovery old;
        lock (gate) { old = visible; visible = null; }
        old?.Dispose();
    }

    private async Task ListenForPairAsync(SetupDiscovery session)
    {
        try
        {
            using var client = await session.AcceptAsync(stopping.Token).ConfigureAwait(false);
            lock (gate)
            {
                if (visible != session || editing || leaving || !Begin()) return;
                visible = null;
                Done();
                pairing = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            }
            await RunPairAsync(client, true, session.Token, null).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            lock (gate)
            {
                if (visible == session && Environment.TickCount64 < session.ExpiresAt && e is not OperationCanceledException)
                    Note("This PC is no longer discoverable. Make it discoverable again to retry.", true);
            }
        }
        finally
        {
            lock (gate) if (visible == session) visible = null;
            session.Dispose();
        }
    }

    internal void Done()
    {
        lock (gate)
        {
            search?.Cancel(); search = null;
            searching = showResults = false;
            offers = [];
            included = [];
        }
    }

    internal void Find()
    {
        lock (gate)
        {
            if (busy || searching || leaving) return;
            Done();
            Note("");
            searching = showResults = true;
            included = book.Others.Select(p => p.Name).ToArray();
            var pending = search = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            _ = Task.Run(async () =>
            {
                using (pending)
                {
                    try
                    {
                        var results = await SetupDiscovery.FindAsync(pending.Token).ConfigureAwait(false);
                        lock (gate)
                        {
                            if (search != pending) return;
                            offers = results.Where(o => book.Desk.ByName(o.Name) == null)
                                .OrderBy(o => o.Name, SetupDesk.Names).ToArray();
                        }
                    }
                    catch (Exception)
                    {
                        lock (gate) if (search == pending) Note("Search unavailable. Check your LAN or use Manual setup.", true);
                    }
                    finally
                    {
                        lock (gate) if (search == pending) { searching = false; search = null; }
                    }
                }
            });
        }
    }

    internal void Pair(Guid token)
    {
        lock (gate)
        {
            var offer = offers.FirstOrDefault(o => o.Token == token && o.ExpiresAt > Environment.TickCount64);
            var before = book;
            if (offer == null || editing || leaving || before.Desk.ByName(offer.Name) != null || !Begin()) return;
            Hide();
            offers = offers.Where(o => o.Token != token).ToArray();
            pairing = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            var ct = pairing.Token;
            bool returning = Returning(offer);
            _ = Task.Run(async () =>
            {
                try
                {
                    if (offer.InGroup && before.Grouped)
                    {
                        // Never offer to replace either group's key by comparing numbers.
                        var target = new DeskPeer(Guid.Empty, offer.Name, 0, offer.Endpoint.Address.ToString());
                        await JoinKnownAsync(before, target, before.Key, false, ct, offer).ConfigureAwait(false);
                        FinishPair();
                        return;
                    }
                    if (returning)
                    {
                        await JoinKnownAsync(before, before.Previous.Contacts.First(p => SetupDesk.Names.Equals(p.Name, offer.Name)),
                            before.Key, true, ct).ConfigureAwait(false);
                        FinishPair();
                        return;
                    }
                    using var client = await SetupDiscovery.ConnectAsync(offer, ct).ConfigureAwait(false);
                    await RunPairAsync(client, false, offer.Token, offer.Name).ConfigureAwait(false);
                }
                catch (Exception e) { Report(e); FinishPair(); }
            });
        }
    }

    private void FinishPair()
    {
        lock (gate)
        {
            comparison = null;
            approval = null;
            pairing?.Dispose(); pairing = null;
            if (!offers.Any(o => o.ExpiresAt > Environment.TickCount64 && book.Desk.ByName(o.Name) == null)) Done();
            End();
        }
    }

    internal void Confirm(bool accept)
    {
        lock (gate)
        {
            if (comparison == null || approval == null) return;
            if (!accept || comparison.ExpiresAt <= Environment.TickCount64)
            {
                approval.TrySetResult(false);
                pairing?.Cancel();
                return;
            }
            comparison = comparison with { Confirmed = true };
            approval.TrySetResult(true);
        }
    }

    private async Task RunPairAsync(TcpClient client, bool host, Guid token, string expected)
    {
        try
        {
            await ExchangeAsync(client, host, token, expected, pairing.Token).ConfigureAwait(false);
        }
        catch (Exception e) { Report(e); }
        finally { FinishPair(); }
    }

    internal async Task ExchangeAsync(TcpClient client, bool host, Guid offer, string expected, CancellationToken ct)
    {
        var before = book;
        var local = SetupHello.For(before, offer, dataPort);
        SetupHello peer = null;
        bool supply = false;
        Task<bool> Check(string json, string digits, CancellationToken token)
        {
            peer = Decode<SetupHello>(json);
            if (peer.Count is >= 1 and <= 4 && local.Count + peer.Count > 4) throw new SetupError(Capacity);
            if (!local.Compatible(peer) || (expected != null && !SetupDesk.Names.Equals(expected, peer.Name)) ||
                before.Desk.ByName(peer.Name) != null || before.Desk.ById(peer.Device) != null)
                throw new SetupError("Check both PC names and ports. For two groups, use the same saved key and search again.");
            var owner = host ? SetupHello.Owner(local, peer) : SetupHello.Owner(peer, local);
            supply = owner == local;
            var detail = owner.FreshKey(supply ? peer : local)
                ? "Both PCs will use a fresh key. The previous group keeps its key."
                : "Both PCs will use the key from " + owner.Name + ".";
            lock (gate)
            {
                if (before != book || editing || leaving || comparison != null) throw new SetupError("Finish pending changes first.");
                comparison = new SetupComparison(peer.Name, digits, Environment.TickCount64 + 120000, false, detail);
                approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return approval.Task.WaitAsync(token);
            }
        }
        try
        {
            await using var connection = await PairChannel.OpenAsync(client.GetStream(), host, Encode(local), Check, ct).ConfigureAwait(false);
            lock (gate) { comparison = null; approval = null; }
            if (supply)
                await AdmitAsync(client, connection, before, local, peer, false, ct).ConfigureAwait(false);
            else
                await ReceivePlanAsync(connection, before, peer, false, ct).ConfigureAwait(false);
        }
        finally { lock (gate) { comparison = null; approval = null; } }
    }

    internal void Close()
    {
        Hide();
        Done();
        lock (gate) pairing?.Cancel();
        Editing(false);
        Leaving(false);
        Dismiss();
    }

    public void Dispose()
    {
        stopping.Cancel();
        listener?.Stop();
        Close();
    }

    private static string Encode<T>(T value) => JsonSerializer.Serialize(value);
    private static T Decode<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException();
}
