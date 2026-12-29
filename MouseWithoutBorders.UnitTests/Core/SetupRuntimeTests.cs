// Licensed under the MIT license.
using System.Text.Json;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class SetupRuntimeTests
{
    private static SetupController Host(SetupBook state) => new(state, 15100, _ => { }, (_, _) => { },
        () => [], (_, _) => throw new InvalidOperationException(), _ => false);

    [TestMethod]
    public void UpgradedPCsAgreeOnWireKeyEvenWithDifferentOrderAndCapitalization()
    {
        const string key = "MixedKey1234";
        using var a = Host(SetupBook.Load("net", key, ["NET", "", "lenovo", ""], false, ""));
        using var b = Host(SetupBook.Load("LENOVO", key, ["Lenovo", "net", "", ""], true, ""));
        Assert.AreEqual(a.WireKey, b.WireKey);
        Assert.AreEqual(a.Book.Desk.Id, b.Book.Desk.Id);
        Assert.IsTrue(a.AllowsPeer("LENOVO"));
        Assert.IsFalse(a.AllowsPeer("net"));
        Assert.IsFalse(a.AllowsPeer("NET"));
        Assert.IsFalse(a.AllowsPeer("bad name"));
        Assert.IsFalse(a.AllowsPeer("192.168.0.10"));
        Assert.IsFalse(a.AllowsPeer(""));
        Assert.IsTrue(a.AllowsPeer("studio"));
        using var other = Host(SetupBook.Load("studio", key, ["studio", "net", "", ""], false, ""));
        Assert.AreEqual(a.WireKey, other.WireKey);
        Assert.AreNotEqual(a.Book.Desk.Secret, other.Book.Desk.Secret);
        using var wrong = Host(SetupBook.Load("net", "DifferentKey", ["net", "lenovo", "", ""], false, ""));
        Assert.AreNotEqual(a.WireKey, wrong.WireKey);
        Assert.ThrowsException<InvalidDataException>(() => SetupBook.Load("net", key, ["NET", "net"], false, ""));
    }

    [TestMethod]
    public void PortableStoreKeepsOneDeviceAndRejectsCopiedOrMalformedGroup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "MouseWithoutBorders.prefs.json");
        try
        {
            var state = SetupBook.Load("office", "MyDesk78", ["office", "laptop", "", ""], true, "");
            var document = new MouseWithoutBordersSettings { AppMode = "Portable" };
            var props = document.Properties;
            props.MachineMatrixString = state.Desk.Slots().ToList();
            props.SecurityKey.Value = state.Key;
            props.MatrixOneRow = false;
            props.PortableSetup = JsonSerializer.Serialize(state);
            Assert.IsFalse(props.PortableSetup.Contains(state.Key));
            PortableSettingsStore.Write(file, JsonSerializer.Serialize(document, SettingsUtils.SerializerOptions));
            var store = new MouseWithoutBorders.Class.Settings(new SettingsUtils(file), false);
            store.SaveSetup(state);
            var next = state.Edit(new(["laptop", "office", "", ""], false, "OtherKey5"));
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.ThrowsException<IOException>(() => store.SaveSetup(next));
            Assert.AreEqual(state.Key, store.MyKey);
            CollectionAssert.AreEqual(state.Desk.Slots(), store.MachineLayout);
            Assert.IsFalse(store.MatrixOneRow);
            Assert.AreEqual(props.PortableSetup, store.PortableSetup);
            var saved = PortableSettingsStore.Read(file).Properties;
            SetupBook Read(string name) => SetupBook.Load(name, saved.SecurityKey.Value,
                saved.MachineMatrixString.ToArray(), !saved.MatrixOneRow, saved.PortableSetup);
            var recovered = Read("office");
            Assert.AreEqual(state.Device, recovered.Device);
            Assert.AreEqual(state.Desk.Secret, recovered.Desk.Secret);
            Assert.IsTrue(recovered.Desk.TwoRows);
            Assert.ThrowsException<InvalidDataException>(() => Read("laptop"));
            saved.PortableSetup = "{}";
            Assert.ThrowsException<InvalidDataException>(() => Read("office"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ResumingFilesRequiresTheOriginalDeviceEvenIfTheNameMatches()
    {
        var original = SetupBook.Load("office", "MyDesk78", ["office", "laptop", "", ""], false, "");
        var job = new TransferJob { Peer = "Laptop", PeerDevice = original.Desk.ByName("laptop").Device };
        Assert.IsTrue(job.MatchesDevice(original));
        Assert.IsTrue(job.MatchesDevice(original.Edit(new(["laptop", "office", "", ""], false, "AnotherKey7"))));
        var replacement = original.Desk.ByName("laptop") with { Device = Guid.NewGuid() };
        Assert.IsFalse(job.MatchesDevice(original with { Desk = original.Desk with { People = [original.Me, replacement] } }));
        Assert.IsFalse(job.MatchesDevice(original.Detached(false)));
        job.PeerDevice = Guid.Empty;
        Assert.IsFalse(job.MatchesDevice(original));
    }

    [TestMethod]
    public void GroupControlPortCannotCollideWithInputOrClipboard()
    {
        for (int port = 1; port <= 65534; port++)
        {
            int control = SetupController.ControlPort(port);
            Assert.IsTrue(control != port && control != port + 1);
        }
    }
}
