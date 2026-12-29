// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class SetupCapacityTests
{
    private static void CheckFull(SetupController applicant)
    {
        var view = applicant.Snapshot();
        Assert.IsTrue(view.Warning, view.Notice);
        StringAssert.Contains(view.Notice.ToLowerInvariant(), "four");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CorrectKeyCannotDisplaceASavedPCOrCreateAnInvisibleFifthConnection(bool offline)
    {
        using var pcs = new SetupLoopbackTests.Network(5);
        await pcs.Join(1);
        await pcs.Join(2);
        await pcs.Join(3);
        string key = pcs[0].Book.Key;
        await pcs.Apply(4, new(pcs[4].Snapshot().Slots, false, key));
        var before = Enumerable.Range(0, 5).Select(i => pcs[i].Book).ToArray();
        if (offline) pcs.Offline = 2;
        await pcs.Join(4, 1, success: false);
        CheckFull(pcs[4]);
        for (int i = 0; i < 5; i++) Assert.AreSame(before[i], pcs[i].Book);
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], false, 0, 1, 2, 3);
        pcs.Check(key, ["fifth", "", "", ""], false, 4);
        foreach (int member in new[] { 0, 1, 2, 3 })
        {
            Assert.IsFalse(pcs[member].AllowsPeer("FIFTH"));
            Assert.AreNotEqual(pcs[member].WireKey, pcs[4].WireKey);
        }

        pcs.Offline = -1;
        await pcs.Apply(1, new(["lenovo", "net", "", "studio"], false));
        await pcs.Join(4, 3);
        pcs.Check(key, ["lenovo", "net", "fifth", "studio"], false, 0, 1, 3, 4);
        Assert.IsTrue(pcs[0].AllowsPeer("FIFTH"));
        Assert.IsFalse(pcs[0].AllowsPeer("laptop"));
    }

    [TestMethod]
    public async Task SavedReconnectCannotTakeAnOccupiedSlotAndCanRetryAfterRemoval()
    {
        using var pcs = new SetupLoopbackTests.Network(5);
        await pcs.Join(1);
        await pcs.Join(2);
        await pcs.Join(3);
        var key = pcs[0].Book.Key;
        string[] free = ["lenovo", "net", "laptop", ""];
        await pcs.Apply(0, new(free, true));
        await pcs.Join(4);
        pcs[3].Reconnect();
        await pcs.Idle();
        CheckFull(pcs[3]);
        Assert.IsFalse(pcs[3].Snapshot().KeyExpired);
        pcs.Check(key, ["lenovo", "net", "laptop", "fifth"], true, 0, 1, 2, 4);
        pcs.Check(key, ["studio", "", "", ""], false, 3);
        await pcs.Apply(0, new(free, true));
        pcs[3].Reconnect();
        await pcs.Idle();
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], true, 0, 1, 2, 3);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task TwoApplicantsCannotClaimTheSameLastSlot(int secondHost)
    {
        using var pcs = new SetupLoopbackTests.Network(5);
        await pcs.Join(1);
        await pcs.Join(2);
        string key = pcs[0].Book.Key;
        // Hold the last prepare until another PC tries to join through the
        // coordinator or a member which has already voted for the first join.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pcs.BeforeDial = (from, to) => (from, to) == (0, 2) ? release.Task : Task.CompletedTask;
        var first = pcs.Join(3);
        try
        {
            await pcs.Until(() => pcs[1].Book.Pending != null || first.IsCompleted);
            if (first.IsCompleted) await first;
            Assert.IsNotNull(pcs[1].Book.Pending);
            Assert.IsFalse(pcs[1].AllowsPeer("studio"));
            var guest = pcs[4].Snapshot();
            var request = new SetupEdit(guest.Slots, false, key, pcs[secondHost].Book.Name);
            Assert.IsFalse(await pcs[4].ApplyAsync(request, guest.Revision).WaitAsync(pcs.Token));
            Assert.IsFalse(pcs[4].Book.Grouped);
        }
        finally
        {
            release.TrySetResult();
        }
        await first;
        await pcs.Join(4, secondHost, success: false);
        CheckFull(pcs[4]);
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], false, 0, 1, 2, 3);
        Assert.IsNull(pcs[4].Book.Pending);
        Assert.IsFalse(pcs[4].Book.Grouped);
    }

    [TestMethod]
    [DataRow(0, 3)]
    [DataRow(3, 0)]
    public async Task ThreeAndTwoCannotMergeOrDropAMemberToFit(int guest, int host)
    {
        using var pcs = new SetupLoopbackTests.Network(5);
        await pcs.Join(1);
        await pcs.Join(2);
        string key = pcs[0].Book.Key;
        await pcs.Apply(3, new(pcs[3].Snapshot().Slots, true, key));
        await pcs.Join(4, 3);
        var before = Enumerable.Range(0, 5).Select(i => pcs[i].Book).ToArray();
        await pcs.Join(guest, host, success: false);
        CheckFull(pcs[guest]);
        for (int i = 0; i < 5; i++) Assert.AreSame(before[i], pcs[i].Book);
        pcs.Check(key, ["lenovo", "net", "laptop", ""], false, 0, 1, 2);
        pcs.Check(key, ["studio", "fifth", "", ""], true, 3, 4);
        Assert.IsFalse(pcs[0].AllowsPeer("studio"));
        Assert.IsFalse(pcs[3].AllowsPeer("lenovo"));
    }
}
