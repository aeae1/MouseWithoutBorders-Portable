// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class SetupConcurrentTests
{
    [TestMethod]
    public async Task OppositeOrderDeparturesConvergeAndAllowAnotherEdit()
    {
        using var pcs = new SetupLoopbackTests.Network(4);
        await pcs.Join(1);
        await pcs.Join(2);
        await pcs.Join(3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pcs.BeforeDial = (from, to) => (from, to) is (1, 0) or (2, 3) or (1, 2) or (2, 1)
            ? release.Task : Task.CompletedTask;

        var leave = new SetupEdit(pcs[0].Snapshot().Slots, false, Leave: true);
        await Task.WhenAll(pcs.Apply(1, leave), pcs.Apply(2, leave));
        await pcs.Until(() => pcs[0].Book.Desk.ByName("laptop") == null && pcs[3].Book.Desk.ByName("net") == null);
        release.SetResult();
        await pcs.Until(() => pcs[0].Book.Desk.People.Length == 2 && pcs[3].Book.Desk.People.Length == 2);
        string[] retained = ["lenovo", "", "", "studio"];
        pcs.Check(pcs[0].Book.Key, retained, false, 0, 3);
        await pcs.Apply(0, new(retained, true));
        pcs.Check(pcs[0].Book.Key, retained, true, 0, 3);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DepartureDuringRekeyWaitsForThePreparedVote(bool commit)
    {
        using var pcs = new SetupLoopbackTests.Network(4);
        await pcs.Join(1);
        await pcs.Join(2);
        await pcs.Join(3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pcs.BeforeDial = (from, to) => (from, to) == (0, 3) ? release.Task : Task.CompletedTask;
        string[] retained = ["lenovo", "", "laptop", "studio"];
        var change = pcs.Apply(0, new(retained, false, "RotatedKey27"), success: commit);
        await pcs.Until(() => pcs[2].Book.Pending != null || change.IsCompleted);
        if (change.IsCompleted) await change;
        var prepared = pcs[2].Book;
        Assert.IsNotNull(prepared.Pending);

        // Deliver the authenticated leave notification after the vote,
        // while the coordinator is still waiting for studio.
        var departure = pcs[2].ReceiveDepartureAsync(prepared, pcs[1].Book.Me,
            prepared.Desk.Generation, removed: false, pcs.Token);
        Assert.IsFalse(departure.IsCompleted);
        if (!commit) pcs.ReadOnly = 0;
        release.SetResult();
        await change;
        Assert.AreEqual(!commit, await departure.WaitAsync(pcs.Token));
        pcs.ReadOnly = -1;

        // If the edit aborted only laptop saw the departure. The other PCs
        // must accept the next proposal from that same generation.
        string key = commit ? "RotatedKey27" : pcs[0].Book.Key;
        Assert.AreEqual(key, pcs[2].Book.Key);
        Assert.IsNull(pcs[2].Book.Pending);
        CollectionAssert.AreEqual(retained, pcs[2].Book.Desk.Slots());
        await pcs.Apply(2, new(retained, true));
        pcs.Check(key, retained, true, 0, 2, 3);
    }

    [TestMethod]
    public async Task RecoveringARekeyDoesNotRestoreAMemberWhoAlreadyLeft()
    {
        using var pcs = new SetupLoopbackTests.Network(3);
        await pcs.Join(1);
        await pcs.Join(2);
        pcs.RejectFinalWrite = 1;
        await pcs.Apply(0, new(pcs[0].Snapshot().Slots, false, "NewDeskKey72"));
        Assert.IsNotNull(pcs[1].Book.Pending);
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, false, Leave: true));
        await pcs.Until(() => pcs[0].Book.Desk.People.Length == 2);
        pcs.RejectFinalWrite = -1;
        await pcs.Idle();
        await pcs[1].RecoverAsync().WaitAsync(pcs.Token);
        await pcs.Idle();
        string[] retained = ["lenovo", "net", "", ""];
        pcs.Check("NewDeskKey72", retained, false, 0, 1);
        await pcs.Apply(1, new(retained, true));
        pcs.Check("NewDeskKey72", retained, true, 0, 1);
    }

    [TestMethod]
    public async Task DelayedDepartureCannotRemoveARejoinedPeer()
    {
        using var pcs = new SetupLoopbackTests.Network(3);
        await pcs.Join(1);
        await pcs.Join(2);
        var old = pcs[0].Book;
        var peer = pcs[1].Book.Me;
        await pcs.Apply(1, new(old.Desk.Slots(), false, Leave: true));
        await pcs.Until(() => pcs[0].Book.Desk.People.Length == 2 && pcs[2].Book.Desk.People.Length == 2);
        pcs[1].Reconnect();
        await pcs.Idle();
        Assert.IsFalse(await pcs[0].ReceiveDepartureAsync(old, peer, old.Desk.Generation, removed: false, pcs.Token));
        Assert.AreNotEqual(old.Desk.Secret, pcs[0].Book.Desk.Secret);
        pcs.Check(old.Key, old.Desk.Slots(), false, 0, 1, 2);
    }
}
