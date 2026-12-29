// Licensed under the MIT license.
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class SetupKeyAccessTests
{
    [TestMethod]
    public async Task TwoRemovedPCsCanReuseTheirKeyWithoutMergingLayouts()
    {
        using var pcs = new SetupLoopbackTests.Network(4);
        await pcs.Join(1);
        await pcs.Join(2);
        await pcs.Join(3);
        var key = pcs[0].Book.Key;
        string[] retained = ["lenovo", "net", "", ""];
        await pcs.Apply(0, new(retained, false));
        Assert.IsTrue(pcs[2].Book.Retained && pcs[3].Book.Retained);
        Assert.IsFalse(pcs[2].Snapshot().KeyExpired);

        await pcs.Join(3, 2, key.ToLowerInvariant(), success: false);
        Assert.IsFalse(pcs[2].Book.Grouped || pcs[3].Book.Grouped);
        // Use the saved key without retyping it, as in the manual setup panel.
        await pcs.Apply(3, new(pcs[3].Snapshot().Slots, false, JoinName: "laptop"));
        string[] second = ["laptop", "studio", "", ""];
        pcs.Check(key, retained, false, 0, 1);
        pcs.Check(key, second, false, 2, 3);
        Assert.AreNotEqual(pcs[0].Book.Desk.Id, pcs[2].Book.Desk.Id);
        Assert.AreNotEqual(pcs[0].Book.Desk.Secret, pcs[2].Book.Desk.Secret);
        Assert.AreEqual(pcs[0].WireKey, pcs[2].WireKey);
        Assert.IsTrue(pcs[0].AllowsPeer("studio") && pcs[3].AllowsPeer("lenovo"));

        // Matching data credentials do not propagate group edits.
        await pcs.Join(2, 0, success: false);
        await pcs.Apply(1, new(retained, true));
        pcs.Check(key, second, false, 2, 3);
        await pcs.Apply(2, new(second, true, "OnlyThisDesk52"));
        pcs.Check(key, retained, true, 0, 1);
        pcs.Check("OnlyThisDesk52", second, true, 2, 3);
        Assert.AreNotEqual(pcs[0].WireKey, pcs[2].WireKey);
    }

    [TestMethod]
    public async Task ReconnectStaysWithTheOriginalGroupButManualSetupAcceptsAnother()
    {
        using var pcs = new SetupLoopbackTests.Network(3);
        await pcs.Join(1);
        var key = pcs[0].Book.Key;
        await pcs.Apply(0, new(["lenovo", "", "", ""], false));
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, false, key));
        await pcs.Join(0, 2);
        pcs[1].Reconnect();
        await pcs.Idle();
        Assert.IsFalse(pcs[1].Book.Grouped);
        await pcs.Join(1, 2);
        pcs.Check(key, ["laptop", "lenovo", "net", ""], false, 0, 1, 2);
    }

    [TestMethod]
    public async Task ReconnectSkipsAFormerMemberWhoAlsoKeptTheSameKey()
    {
        using var pcs = new SetupLoopbackTests.Network(3);
        await pcs.Join(1);
        await pcs.Join(2);
        var key = pcs[0].Book.Key;
        await pcs.Apply(1, new(["", "net", "", ""], false));
        Assert.AreEqual("lenovo", pcs[2].Snapshot().ReconnectTo);
        pcs[2].Reconnect();
        await pcs.Idle();
        pcs.Check(key, ["", "net", "laptop", ""], false, 1, 2);
        pcs.Check(key, ["lenovo", "", "", ""], false, 0);
    }

    [TestMethod]
    public async Task RemovalWithRotationRetiresTheShortcutAndKeepsTheNewKeyPrivate()
    {
        using var pcs = new SetupLoopbackTests.Network(3);
        await pcs.Join(1);
        await pcs.Join(2);
        var oldKey = pcs[0].Book.Key;
        const string replacement = "NewOnlyNow54";
        await pcs.Apply(0, new(["lenovo", "", "laptop", ""], false, replacement));
        var removed = pcs[1].Book;
        Assert.IsTrue(pcs[1].Snapshot().KeyExpired);
        Assert.AreEqual(oldKey, removed.Key);
        Assert.AreNotEqual(pcs[0].WireKey, pcs[1].WireKey);
        string metadata = JsonSerializer.Serialize(removed);
        Assert.IsFalse(metadata.Contains(replacement, StringComparison.Ordinal));
        var restored = SetupBook.Load(removed.Name, oldKey, removed.Desk.Slots(), false, metadata);
        Assert.IsTrue(restored.Previous is { KeyChanged: true });

        await pcs.Join(1, 0, oldKey, success: false);
        await pcs.Join(1, 0, replacement);
        pcs.Check(replacement, ["lenovo", "net", "laptop", ""], false, 0, 1, 2);
    }
}
