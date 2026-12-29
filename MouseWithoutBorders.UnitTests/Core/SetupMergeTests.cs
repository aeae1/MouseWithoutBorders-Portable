// Licensed under the MIT license.
using System.Net;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class SetupMergeTests
{
    private static async Task<string> TwoGroups(SetupLoopbackTests.Network pcs)
    {
        await pcs.Join(1);
        var key = pcs[0].Book.Key;
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, false, key));
        await pcs.Join(3, 2);
        Assert.AreNotEqual(pcs[0].Book.Desk.Id, pcs[2].Book.Desk.Id);
        return key;
    }

    [TestMethod]
    public async Task MergeKeepsTargetSlotsAndFillsGapsInIncomingOrder()
    {
        using var pcs = new SetupLoopbackTests.Network(4);
        string key = await TwoGroups(pcs);
        await pcs.Apply(0, new(["", "net", "", "lenovo"], true));
        await pcs.Apply(2, new(["studio", "", "laptop", ""], false));
        var target = pcs[1].Book.Desk;
        var incoming = pcs[2].Book.Desk;
        await pcs.Apply(2, new(incoming.Slots(), false, JoinName: "net"));
        string[] result = ["studio", "net", "laptop", "lenovo"];
        pcs.Check(key, result, true, 0, 1, 2, 3);
        Assert.AreEqual("Paired with laptop.", pcs[1].Snapshot(0).Notice);
        Assert.AreEqual(target.Id, pcs[3].Book.Desk.Id);
        Assert.AreNotEqual(target.Secret, pcs[3].Book.Desk.Secret);
        Assert.AreNotEqual(incoming.Secret, pcs[3].Book.Desk.Secret);
        await pcs.Apply(3, new(result, false, "ChangedKey76"));
        pcs.Check("ChangedKey76", result, false, 0, 1, 2, 3);
    }

    [TestMethod]
    public async Task ConnectRequiresTheCurrentVisibilityWindowAndBothSavedKeys()
    {
        using var pcs = new SetupLoopbackTests.Network(4);
        await pcs.Join(1);
        await pcs.Join(3, 2);
        string key = pcs[0].Book.Key;
        // Supplying a target key only for this request cannot replace the
        // saved key of the incoming group.
        await pcs.Join(2, 0, key, success: false);
        SetupDiscovery.Lan[] lan = [new(IPAddress.Loopback, 8, 0)];
        using var visible = new SetupDiscovery("lenovo", true, pcs.Token, pcs[0].Book.Desk.Id.ToString("N"), lan, 0);
        var offer = (await SetupDiscovery.SearchAsync(lan, visible.Port, pcs.Token)).Single();
        // Use the isolated loopback offer instead of listening on the LAN's
        // default port. Exercise the same Pair path as the Connect button.
        const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(SetupController).GetField("visible", fields)!.SetValue(pcs[0], visible);
        async Task Connect(SetupOffer found)
        {
            typeof(SetupController).GetField("offers", fields)!.SetValue(pcs[2], new[] { found });
            Assert.IsTrue(pcs[2].Snapshot().Results.Single().OtherGroup);
            pcs[2].Pair(found.Token);
            await pcs.Idle();
            Assert.IsNull(pcs[0].Snapshot().Comparison);
            Assert.IsNull(pcs[2].Snapshot().Comparison);
        }
        await Connect(offer);
        Assert.IsTrue(pcs[2].Snapshot().Warning);
        pcs.Check(key, ["lenovo", "net", "", ""], false, 0, 1);
        pcs.Check(pcs[2].Book.Key, ["laptop", "studio", "", ""], false, 2, 3);
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, false, key));
        await Connect(offer with { Token = Guid.NewGuid() });
        Assert.IsTrue(pcs[2].Snapshot().Warning);
        await Connect(offer with { GroupId = Guid.NewGuid().ToString("N") });
        Assert.IsTrue(pcs[2].Snapshot().Warning);
        pcs.Check(key, ["lenovo", "net", "", ""], false, 0, 1);
        pcs.Check(key, ["laptop", "studio", "", ""], false, 2, 3);
        await Connect(offer);
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], false, 0, 1, 2, 3);
        Assert.AreEqual(0L, pcs[0].Snapshot().VisibleUntil);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    public async Task MissingVoteOnEitherSideCancelsTheEntireMerge(int partner)
    {
        using var pcs = new SetupLoopbackTests.Network(4);
        string key = await TwoGroups(pcs);
        var original = Enumerable.Range(0, 4).Select(i => pcs[i].Book.Desk).ToArray();
        pcs.Offline = partner;
        await pcs.Join(2, 0, success: false);
        pcs.Offline = -1;
        pcs.Check(key, ["lenovo", "net", "", ""], false, 0, 1);
        pcs.Check(key, ["laptop", "studio", "", ""], false, 2, 3);
        pcs.ReadOnly = partner;
        await pcs.Join(2, 0, success: false);
        pcs.ReadOnly = -1;
        pcs.Check(key, ["lenovo", "net", "", ""], false, 0, 1);
        pcs.Check(key, ["laptop", "studio", "", ""], false, 2, 3);
        for (int i = 0; i < 4; i++) Assert.AreEqual(original[i], pcs[i].Book.Desk);
        await pcs.Join(2, 0);
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], false, 0, 1, 2, 3);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task EachVoterRecoversTheSameMergeAfterAFailedFinalWrite(int voter)
    {
        using var pcs = new SetupLoopbackTests.Network(4);
        string key = await TwoGroups(pcs);
        pcs.RejectFinalWrite = voter;
        await pcs.Join(2, 0, success: voter != 2);
        Assert.IsTrue(pcs[0].Snapshot().Warning);
        Assert.AreEqual(pcs[0].Book.Device, pcs[voter].Book.Pending?.Author);
        Assert.AreEqual(4, pcs[0].Book.Desk.People.Length);
        Assert.AreEqual(2, pcs[voter].Book.Desk.People.Length);
        pcs.RejectFinalWrite = -1;
        await pcs[voter].RecoverAsync().WaitAsync(pcs.Token);
        await pcs.Idle();
        pcs.Check(key, ["lenovo", "net", "laptop", "studio"], false, 0, 1, 2, 3);
    }
}
