// Licensed under the MIT license.
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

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
        Assert.IsFalse(a.AllowsPeer("studio"));
        using var other = Host(SetupBook.Load("studio", key, ["studio", "net", "", ""], false, ""));
        Assert.AreNotEqual(a.WireKey, other.WireKey);
        Assert.AreNotEqual(a.Book.Desk.Secret, other.Book.Desk.Secret);
        using var wrong = Host(SetupBook.Load("net", "DifferentKey", ["net", "lenovo", "", ""], false, ""));
        Assert.AreNotEqual(a.WireKey, wrong.WireKey);
        Assert.ThrowsException<InvalidDataException>(() => SetupBook.Load("net", key, ["NET", "net"], false, ""));
    }

    [TestMethod]
    public async Task LinksSurviveReorderingAndFailedWritesButStopOnKeyOrMembershipChange()
    {
        using var pcs = new SetupLoopbackTests.Network(3);
        await pcs.Join(1);
        await pcs.Join(2);
        using var socket = new TcpSk(true, null!, SocketStatus.Connected, "net") { MachineId = 42, Session = pcs[0].Session };
        var link = new LiteLink(null!, socket, new PacketWindow(), 0);
        string[] slots = ["net", "lenovo", "laptop", ""];
        await pcs.Apply(0, new(slots, true));
        Assert.IsTrue(link.Alive);
        pcs.ReadOnly = 0;
        await pcs.Apply(0, new(slots, true, "NewDeskKey72"), success: false);
        pcs.ReadOnly = -1;
        Assert.IsTrue(link.Alive);

        await pcs.Apply(0, new(slots, true, "NewDeskKey72"));
        Assert.IsFalse(link.Alive);
        Assert.IsFalse(link.Post(new DATA { Type = PackageType.Keyboard }));
        Assert.IsTrue(pcs[0].AllowsPeer("net"));

        using var removed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var retained = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var removedHandle = removed.SafeHandle;
        var retainedHandle = retained.SafeHandle;
        var prior = pcs[0].Session;
        Assert.IsFalse(pcs[0].AdmitTransfer(socket.Session, "net", removed));
        Assert.IsFalse(pcs[0].AdmitTransfer(prior, "studio", removed));
        Assert.IsTrue(pcs[0].AdmitTransfer(prior, "net", removed));
        Assert.IsTrue(pcs[0].AdmitTransfer(prior, "laptop", retained));
        await pcs.Apply(0, new(["", "lenovo", "laptop", ""], true));
        await pcs.Until(() => removedHandle.IsClosed);
        Assert.IsFalse(retainedHandle.IsClosed);
        Assert.IsTrue(prior.Revoked);
        Assert.IsFalse(pcs[0].AllowsPeer("net"));
        Assert.IsTrue(pcs[0].AllowsPeer("laptop"));

        // A voluntary departure can change membership without rotating the key.
        var beforeExit = pcs[0].Session;
        var key = pcs[0].Book.Key;
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, true, Leave: true));
        await pcs.Until(() => !pcs[0].Book.Grouped && retainedHandle.IsClosed);
        Assert.AreEqual(key, pcs[0].Book.Key);
        Assert.IsTrue(beforeExit.Revoked);
        Assert.IsFalse(pcs[0].AllowsPeer("laptop"));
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
