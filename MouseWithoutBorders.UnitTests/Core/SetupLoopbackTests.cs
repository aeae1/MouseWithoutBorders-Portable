// Licensed under the MIT license.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

// Separate controllers and real sockets, with isolated address resolution
// and a serializing preferences sink in place of per-PC files.
[TestClass]
public sealed class SetupLoopbackTests
{
    internal sealed class Network : IDisposable
    {
        private static readonly string[] Names = ["lenovo", "net", "laptop", "studio", "fifth", "sixth"];
        private readonly Dictionary<string, IPEndPoint> addresses = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<int, SetupBook> saved = new();
        private readonly List<SetupController> nodes = new();
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(45));
        internal CancellationToken Token => timeout.Token;
        internal SetupController this[int index] => nodes[index];
        internal Func<int, int, Task>? BeforeDial;
        internal volatile int Offline = -1;
        internal volatile int ReadOnly = -1;
        internal volatile int RejectFinalWrite = -1;

        private readonly ConcurrentDictionary<int, EdgeOptions> savedEdges = new();
        internal EdgeOptions SavedEdges(int index) => savedEdges[index];
        internal volatile bool EdgePeersOnline;

        internal Network(int count, bool testEdges = false)
        {
            for (int n = 0; n < count; n++)
            {
                int index = n;
                string name = Names[n];
                var initial = SetupBook.Solo(name, "SetupKey9A" + n, Guid.NewGuid());
                saved[n] = initial;

                void Persist(SetupBook value)
                {
                    if (ReadOnly == index || (RejectFinalWrite == index && value.Pending == null))
                        throw new UnauthorizedAccessException();
                    // A separate serialization round trip at every local write
                    // catches invalid intermediate state, even if later replaced.
                    saved[index] = SetupBook.Load(name, value.Key, value.Desk.Slots(), value.Desk.TwoRows,
                        JsonSerializer.Serialize(value));
                }

                void SaveBoth(SetupBook value, EdgeOptions options)
                {
                    var copy = JsonSerializer.Deserialize<EdgeOptions>(JsonSerializer.Serialize(options))!;
                    Persist(value);
                    savedEdges[index] = copy;
                }

                string[] Online()
                {
                    int offline = Offline;
                    if (!EdgePeersOnline || offline == index) return [];
                    return Names.Take(count).Where((_, i) => i != index && i != offline).ToArray();
                }

                var host = new SetupController(initial, 15100, Persist, (_, _) => { }, Online,
                    (peer, ct) => Dial(index, peer, ct), IPAddress.IsLoopback,
                    saveBoth: testEdges ? SaveBoth : null!);
                var server = new TcpListener(IPAddress.Loopback, 0);
                host.Start(server);
                addresses.Add(name, (IPEndPoint)server.LocalEndpoint);
                nodes.Add(host);
            }
        }

        private async Task<TcpClient> Dial(int index, DeskPeer peer, CancellationToken ct)
        {
            if (BeforeDial is { } hook) await hook(index, Array.IndexOf(Names, peer.Name)).WaitAsync(ct);
            int offline = Offline;
            if ((offline >= 0 && peer.Name == Names[offline]) || !addresses.TryGetValue(peer.Name, out var target))
                throw new SocketException((int)SocketError.HostUnreachable);
            var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            try { await client.ConnectAsync(target, ct); return client; }
            catch { client.Dispose(); throw; }
        }

        internal async Task Until(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(10, Token);
        }

        internal Task Idle() => Until(() => nodes.All(n => !n.Snapshot().Busy));

        internal async Task Apply(int index, SetupEdit edit, bool success = true, long? revision = null)
        {
            var node = this[index];
            bool result = await node.ApplyAsync(edit, revision ?? node.Snapshot().Revision).WaitAsync(Token);
            Assert.AreEqual(success, result, node.Snapshot().Notice);
            await Idle();
        }

        internal async Task Join(int guest, int host = 0, string? key = null, bool success = true)
        {
            var view = this[guest].Snapshot();
            await Apply(guest, new(view.Slots, view.TwoRows, key ?? this[host].Book.Key, Names[host]), success);
        }

        internal async Task Compare(int host, int guest, bool approve)
        {
            SetupDiscovery.Lan[] local = [new(IPAddress.Loopback, 8, 0)];
            var active = this[host].Book;
            string group = active.Desk.Id == Guid.Empty ? "" : active.Desk.Id.ToString("N");
            using var visible = new SetupDiscovery(Names[host], active.Grouped, Token, group, local, 0);
            var accept = visible.AcceptAsync(Token);
            var offer = (await SetupDiscovery.SearchAsync(local, visible.Port, Token)).Single();
            Assert.AreEqual(active.Grouped, offer.InGroup);
            Assert.AreEqual(group, offer.GroupId);
            using var outgoing = await SetupDiscovery.ConnectAsync(offer, Token);
            using var incoming = await accept;
            var originalHost = this[host].Book;
            var originalGuest = this[guest].Book;
            var both = Task.WhenAll(
                this[host].ExchangeAsync(incoming, true, visible.Token, null!, Token),
                this[guest].ExchangeAsync(outgoing, false, offer.Token, offer.Name, Token));
            await Until(() => both.IsCompleted || (this[host].Snapshot().Comparison != null && this[guest].Snapshot().Comparison != null));
            if (both.IsCompleted) await both;
            var a = this[host].Snapshot().Comparison;
            var b = this[guest].Snapshot().Comparison;
            Assert.IsNotNull(a);
            Assert.IsNotNull(b);
            Assert.AreEqual(a.Digits, b.Digits);
            Assert.AreEqual(6, a.Digits.Length);
            Assert.AreEqual(Names[guest], a.Name);
            Assert.AreEqual(Names[host], b.Name);
            Assert.IsTrue(a.ExpiresAt - Environment.TickCount64 is > 0 and <= 120_000);
            this[host].Confirm(true);
            Assert.IsFalse(both.IsCompleted);
            Assert.AreSame(originalHost, this[host].Book);
            Assert.AreSame(originalGuest, this[guest].Book);
            this[guest].Confirm(approve);
            if (approve)
                await both.WaitAsync(Token);
            else
            {
                try { await both.WaitAsync(Token); Assert.Fail("Rejected comparison succeeded."); }
                catch (Exception ex) when (!Token.IsCancellationRequested && ex is IOException or AuthenticationException or OperationCanceledException) { }
                Assert.AreSame(originalHost, this[host].Book);
                Assert.AreSame(originalGuest, this[guest].Book);
            }
            Assert.IsNull(this[host].Snapshot().Comparison);
            Assert.IsNull(this[guest].Snapshot().Comparison);
        }

        internal void Check(string key, string[] order, bool twoRows, params int[] members)
        {
            var first = this[members[0]].Book;
            foreach (int index in members)
            {
                var active = this[index].Book;
                foreach (var current in new[] { active, saved[index] })
                {
                    Assert.IsNull(current.Pending);
                    Assert.AreEqual(key, current.Key);
                    Assert.AreEqual(first.Desk.Change, current.Desk.Change);
                    Assert.AreEqual(first.Desk.Id, current.Desk.Id);
                    Assert.AreEqual(first.Desk.Secret, current.Desk.Secret);
                    Assert.AreEqual(twoRows, current.Desk.TwoRows);
                    CollectionAssert.AreEqual(order, current.Desk.Slots());
                    Assert.IsTrue(current.Desk.Valid(active.Device, Names[index]));
                }
            }
        }

        public void Dispose()
        {
            foreach (var controller in nodes) controller.Dispose();
            timeout.Dispose();
        }
    }

    [TestMethod]
    public async Task PairingSuccessExpiresOnBothPCsWithoutClearingNewWarnings()
    {
        using var pcs = new Network(2);
        Assert.IsFalse(pcs[0].Snapshot().HasPaired);
        long start = Environment.TickCount64;
        await pcs.Join(1);
        Assert.AreEqual("Paired with net.", pcs[0].Snapshot(start).Notice);
        Assert.AreEqual("Paired with lenovo.", pcs[1].Snapshot(start).Notice);
        Assert.IsTrue(pcs[0].Snapshot().HasPaired && pcs[1].Snapshot().HasPaired);
        long later = Environment.TickCount64 + 5001;
        Assert.AreEqual("", pcs[1].Snapshot(later).Notice);
        Assert.AreEqual("", pcs[1].Snapshot().Notice);

        await pcs.Apply(0, new(pcs[0].Snapshot().Slots, true), success: false, revision: -1);
        var warning = pcs[0].Snapshot(later);
        Assert.IsTrue(warning.Warning);
        Assert.IsFalse(string.IsNullOrWhiteSpace(warning.Notice));
        pcs[0].Dismiss();
        Assert.AreEqual("", pcs[0].Snapshot().Notice);
    }

    [TestMethod]
    public async Task ComparisonCanBeRejectedAndRetriedWithTheFindersChosenKey()
    {
        using var pcs = new Network(2);
        await pcs.Apply(1, new(pcs[1].Snapshot().Slots, false, "Chosen92Mixed"));
        await pcs.Compare(0, 1, approve: false);
        await pcs.Compare(0, 1, approve: true);
        pcs.Check("Chosen92Mixed", pcs[0].Snapshot().Slots, false, 0, 1);
        Assert.AreEqual(2, pcs[0].Book.Desk.People.Length);
    }

    [TestMethod]
    public async Task VisiblePCSuppliesTheFirstKeyAndTheGroupKeepsItFromEitherSide()
    {
        using var pcs = new Network(4);
        string key = pcs[0].Book.Key;
        await pcs.Compare(0, 1, approve: true);
        pcs.Check(key, ["lenovo", "net", "", ""], false, 0, 1);
        var originalGroup = pcs[0].Book.Desk.Id;
        await pcs.Compare(1, 2, approve: true);  // A new PC finds the group.
        await pcs.Compare(3, 2, approve: true);  // The group finds a new PC.
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], false, 0, 1, 2, 3);
        Assert.AreEqual(originalGroup, pcs[3].Book.Desk.Id);
    }

    [TestMethod]
    public async Task TwoRemovedPCsGetAFreshKeyWhenPairingByDiscovery()
    {
        using var pcs = new Network(4);
        string oldKey = pcs[0].Book.Key;
        await pcs.Join(1);
        await pcs.Join(2);
        await pcs.Join(3);
        string[] retained = ["lenovo", "net", "", ""];
        await pcs.Apply(1, new(retained, false));
        pcs.Check(oldKey, retained, false, 0, 1);
        Assert.IsTrue(pcs[2].Book.Retained && pcs[3].Book.Retained);
        await pcs.Compare(2, 3, approve: true);
        Assert.AreNotEqual(pcs[0].Book.Desk.Id, pcs[2].Book.Desk.Id);
        Assert.AreNotEqual(oldKey, pcs[2].Book.Key);
        pcs.Check(oldKey, retained, false, 0, 1);
        pcs.Check(pcs[2].Book.Key, ["laptop", "studio", "", ""], false, 2, 3);
    }

    [TestMethod]
    public async Task FourPCsJoinThroughDifferentPeersAndRotateOnlyForTheRetainedMembers()
    {
        using var pcs = new Network(4);
        string key = pcs[0].Book.Key;
        await pcs.Join(1);
        await pcs.Join(2, 1);
        await pcs.Join(3, 2);
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], false, 0, 1, 2, 3);
        string[] layout = ["studio", "lenovo", "net", "laptop"];
        await pcs.Apply(3, new(layout, true));
        pcs.Check(key, layout, true, 0, 1, 2, 3);
        string[] remaining = ["studio", "lenovo", "", "laptop"];
        await pcs.Apply(2, new(remaining, true, "NewDeskKey72"));
        pcs.Check("NewDeskKey72", remaining, true, 0, 2, 3);
        pcs.Check(key, ["net", "", "", ""], false, 1);
        Assert.IsTrue(pcs[1].Book.Retained);
        pcs[1].Reconnect();
        await pcs.Idle();
        Assert.IsFalse(pcs[1].Book.Grouped);
        pcs.Check("NewDeskKey72", remaining, true, 0, 2, 3);
    }

    [TestMethod]
    public async Task OrdinaryLeaveAndRemovalKeepTheOriginalSlotAndAllowExplicitReturn()
    {
        using var pcs = new Network(3);
        string key = pcs[0].Book.Key;
        await pcs.Join(1);
        await pcs.Join(2);
        string[] order = ["laptop", "", "net", "lenovo"];
        await pcs.Apply(1, new(order, true));
        await pcs.Apply(1, new(order, true, Leave: true));
        await pcs.Until(() => pcs[0].Book.Others.Count() == 1 && pcs[2].Book.Others.Count() == 1);
        pcs.Check(key, ["laptop", "", "", "lenovo"], true, 0, 2);
        pcs.Check(key, ["net", "", "", ""], false, 1);
        pcs[1].Reconnect();
        await pcs.Idle();
        pcs.Check(key, order, true, 0, 1, 2);
        await pcs.Apply(0, new(["laptop", "", "", "lenovo"], true));
        pcs.Check(key, ["net", "", "", ""], false, 1);
        pcs[1].Reconnect();
        await pcs.Idle();
        pcs.Check(key, order, true, 0, 1, 2);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingExitNeverBlocksTheOriginalRemovalOrReceivesANewGroupKey(bool exitFirst)
    {
        using var pcs = new Network(3);
        await pcs.Join(1);
        await pcs.Join(2);
        string old = pcs[0].Book.Key;
        var original = pcs[0].Snapshot();
        pcs[0].Editing(true);
        await pcs.Until(() => pcs[1].Snapshot().LockedBy == "lenovo");
        pcs[1].Leaving(true);
        await pcs.Until(() => pcs[0].Snapshot().Leaving.Contains("net"));
        Assert.AreEqual("", pcs[0].Snapshot().LockedBy);
        await pcs.Apply(0, new(original.Slots, true, "NewDeskKey72"), success: false);
        if (exitFirst)
        {
            await pcs.Apply(1, new(original.Slots, false, Leave: true, ResetKey: true));
            await pcs.Until(() => !pcs[0].Book.Desk.Slots().Contains("net") && !pcs[2].Book.Desk.Slots().Contains("net"));
        }
        string[] remaining = ["lenovo", "", "laptop", ""];
        await pcs.Apply(0, new(remaining, true, "NewDeskKey72"));
        if (!exitFirst)
        {
            pcs.Check(old, ["net", "", "", ""], false, 1);
            await pcs.Apply(1, new(pcs[1].Snapshot().Slots, false, Leave: true, ResetKey: true));
        }
        pcs.Check("NewDeskKey72", remaining, true, 0, 2);
        var detached = pcs[1].Book;
        Assert.AreNotEqual(old, detached.Key);
        Assert.AreNotEqual(pcs[0].Book.Key, detached.Key);
        Assert.IsNull(detached.Previous);
        pcs.Check(detached.Key, ["net", "", "", ""], false, 1);
    }

    [TestMethod]
    public async Task FailedSavesOfflinePeersAndStaleRevisionsCannotPublishAnEdit()
    {
        using var pcs = new Network(3);
        string key = pcs[0].Book.Key;
        await pcs.Join(1, key: "Incorrect42", success: false);
        Assert.IsFalse(pcs[1].Book.Grouped);
        await pcs.Join(1);
        long oldRevision = pcs[0].Snapshot().Revision;
        await pcs.Join(2);
        string[] all = ["lenovo", "net", "laptop", ""];
        var edit = new SetupEdit(all, true, "NewDeskKey72");
        await pcs.Apply(0, edit, false, oldRevision);
        pcs.Check(key, all, false, 0, 1, 2);
        pcs.Offline = 2;
        await pcs.Apply(0, edit, success: false);
        pcs.Offline = -1;
        pcs.Check(key, all, false, 0, 1, 2);
        foreach (int readOnly in new[] { 0, 1 })
        {
            pcs.ReadOnly = readOnly;
            await pcs.Apply(0, edit, success: false);
            pcs.ReadOnly = -1;
            pcs.Check(key, all, false, 0, 1, 2);
        }
        await pcs.Apply(0, edit);
        pcs.Check("NewDeskKey72", all, true, 0, 1, 2);
    }

    [TestMethod]
    public async Task RemovalWorksOfflineAndReportsTheStaleCopyUntilItsOwnerLeaves()
    {
        using var pcs = new Network(3);
        string original = pcs[0].Book.Key;
        await pcs.Join(1);
        await pcs.Join(2);
        pcs.Offline = 2;
        string[] layout = ["lenovo", "net", "", ""];
        await pcs.Apply(0, new(layout, false, "AfterRemoval42"));
        Assert.IsTrue(pcs[0].Snapshot().Warning);
        pcs.Check("AfterRemoval42", layout, false, 0, 1);
        pcs.Check(original, ["lenovo", "net", "laptop", ""], false, 2);
        pcs.Offline = -1;
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, false, Leave: true));
        pcs.Check(original, ["laptop", "", "", ""], false, 2);
        pcs[2].Reconnect();
        await pcs.Idle();
        Assert.IsFalse(pcs[2].Book.Grouped);
        pcs.Check("AfterRemoval42", layout, false, 0, 1);
    }

    [TestMethod]
    public async Task PeerCanRecoverAfterTheCoordinatorHasAlreadyCommitted()
    {
        using var pcs = new Network(2);
        await pcs.Join(1);
        string key = pcs[0].Book.Key;
        string[] layout = ["net", "lenovo", "", ""];
        pcs.RejectFinalWrite = 1;
        await pcs.Apply(0, new(layout, true, "RetryKey73"));
        Assert.IsNotNull(pcs[1].Book.Pending);
        Assert.AreEqual(key, pcs[1].Book.Key);
        Assert.AreEqual("RetryKey73", pcs[0].Book.Key);
        pcs.RejectFinalWrite = -1;
        await pcs[1].RecoverAsync().WaitAsync(pcs.Token);
        await pcs.Idle();
        pcs.Check("RetryKey73", layout, true, 0, 1);
    }

    [TestMethod]
    public async Task SimultaneousEditsToIndependentGroupsNeverCross()
    {
        using var pcs = new Network(4);
        await Task.WhenAll(pcs.Join(1), pcs.Join(3, 2));
        Assert.AreNotEqual(pcs[0].Book.Desk.Id, pcs[2].Book.Desk.Id);
        string[] left = ["net", "", "", "lenovo"];
        string[] right = ["studio", "laptop", "", ""];
        await Task.WhenAll(pcs.Apply(0, new(left, true, "LeftSide43")), pcs.Apply(3, new(right, false, "RightSide54")));
        pcs.Check("LeftSide43", left, true, 0, 1);
        pcs.Check("RightSide54", right, false, 2, 3);
    }
}
