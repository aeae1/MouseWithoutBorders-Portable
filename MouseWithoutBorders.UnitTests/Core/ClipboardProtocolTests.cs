// Licensed under the MIT license.
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SharedClipboard = MouseWithoutBorders.Core.Clipboard;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardProtocolTests
{
    // Use a unique pipe and the production service. Never attach the helper
    // window, global listener or the normal installed app's pipe.
    private static void ThroughHelper(Func<IClipboardHelper, Task> check)
    {
        Task.Run(async () =>
        {
            string name = "MWB-test-packed-" + Guid.NewGuid().ToString("N");
            using var server = IpcChannel<object>.CreateServer(name);
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var connected = server.WaitForConnectionAsync();
            await client.ConnectAsync(5000);
            await connected.WaitAsync(TimeSpan.FromSeconds(5));
            IpcChannel<object>.VerifyServerOwner(client);
            LocalSelection.VerifyServer(client);
            LocalSelection.VerifyClient(server, true);
            using var service = StreamJsonRpc.JsonRpc.Attach(server, new ClipboardHelper());
            var helper = StreamJsonRpc.JsonRpc.Attach<IClipboardHelper>(client);
            try { await check(helper); }
            finally { (helper as IDisposable)?.Dispose(); }
        }).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    }

    [TestMethod]
    public Task GeneratedTextCrossesTheHelperPipeOnceAndFileSelectionsStayLocal() => ClipboardTestDesktop.Run(GeneratedTextCrossesTheHelperPipeOnceAndFileSelectionsStayLocalCore);

    private static void GeneratedTextCrossesTheHelperPipeOnceAndFileSelectionsStayLocalCore()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var previous = SharedClipboard.Published;
        var switched = SharedClipboard.HasSwitchedMachineSinceLastCopy;
        var drag = SharedClipboard.LastDragDropFile;
        long copied = SharedClipboard.clipboardCopiedTime;
        var icons = Common.ToggleIcons;
        int index = Common.toggleIconsIndex;
        using var scope = new TestScope();
        try
        {
            SharedClipboard.Published = null;
            Setting.Values.ShareClipboard = false;
            var local = new ClipboardSample(2001, 1024, 0);
            SharedClipboard.CopyTestText(local.Generate(), local);
            uint old = SharedClipboard.GetClipboardSequenceNumber();
            Assert.AreEqual(local.Generate(), WindowsClipboard.GetText());
            Assert.AreEqual("Local only", ClipboardTrial.Snapshot().Single().Status);
            string disabled = FormHelper.GetClipboardText();
            ThroughHelper(async helper =>
            {
                Assert.AreEqual(0, await helper.BeginText(old, disabled.Length, local.Token));
                Assert.IsNull(SharedClipboard.Published);
            });

            // Recheck policy after issuing a ticket, while the helper is compressing.
            Setting.Values.ShareClipboard = true;
            var interrupted = new ClipboardSample(2003, 2048, 2);
            SharedClipboard.CopyTestText(interrupted.Generate(), interrupted);
            uint stopped = SharedClipboard.GetClipboardSequenceNumber();
            string interruptedText = FormHelper.GetClipboardText();
            ThroughHelper(async helper =>
            {
                int ticket = await helper.BeginText(stopped, interruptedText.Length, interrupted.Token);
                Assert.IsTrue(ticket > 0);
                Setting.Values.ShareClipboard = false;
                double now = ProbeHistory.Clock;
                helper.PackedText(stopped, ticket, SharedClipboard.CompressText(interruptedText, true), now, 0, now);
                Assert.AreEqual(0, await helper.BeginText(stopped, interruptedText.Length, interrupted.Token));
                Assert.IsNull(SharedClipboard.Published);
            });

            Setting.Values.ShareClipboard = true;
            var sample = new ClipboardSample(2002, 100_000, 1);
            string text = sample.Generate();
            SharedClipboard.CopyTestText(text, sample);
            uint sequence = SharedClipboard.GetClipboardSequenceNumber();
            Assert.AreNotEqual(old, sequence);
            Assert.AreEqual(ClipboardMMHelper.SharedContent.Text, ClipboardMMHelper.ShareableContent());
            string wire = FormHelper.GetClipboardText();
            Assert.AreEqual("TXT" + text + SharedClipboard.TEXT_TYPE_SEP, wire);
            Assert.IsTrue(ClipboardTrial.TrySample(wire, out var captured, requireWindow: false));
            Assert.AreEqual(sample, captured);
            ThroughHelper(async helper =>
            {
                double capturedAt = ProbeHistory.Clock;
                Assert.AreEqual(0, await helper.BeginText(old, wire.Length, sample.Token));
                Assert.AreEqual(0, await helper.BeginText(sequence, wire.Length, local.Token));
                int ticket = await helper.BeginText(sequence, wire.Length, captured.Token);
                Assert.IsTrue(ticket > 0, "The default helper request should select fast compression.");
                Assert.AreEqual(0, await helper.BeginText(sequence, wire.Length, captured.Token));
                double start = ProbeHistory.Clock;
                byte[] packed = SharedClipboard.CompressText(wire, fast: ticket > 0);
                double sent = ProbeHistory.Clock;
                helper.PackedText(old, ticket, [1], capturedAt, 0, sent);
                helper.PackedText(sequence, ticket ^ 1, [2], capturedAt, 0, sent);
                helper.PackedText(sequence, ticket, packed, capturedAt, sent - start, sent);
                Assert.IsTrue(SpinWait.SpinUntil(() => SharedClipboard.Published?.Id == ticket &&
                    ClipboardTrial.Snapshot()[0].PackedBytes > 0, 5000));
                var accepted = SharedClipboard.Published!;
                Assert.AreEqual(captured.Token, accepted.Test);
                Assert.AreEqual(wire.Length, accepted.Characters);
                Assert.AreEqual(sequence, accepted.Sequence);
                CollectionAssert.AreEqual(packed, accepted.Bytes);
                Assert.AreEqual(wire, ClipboardTextDecoder.Decode(accepted.Bytes));

                // Replayed data must not replace a selection after the single-use ticket was consumed.
                SharedClipboard.HasSwitchedMachineSinceLastCopy = true;
                helper.PackedText(sequence, ticket, [1, 2, 3], capturedAt, 0, sent);
                Assert.AreEqual(0, await helper.BeginText(sequence, wire.Length, captured.Token));
                Assert.AreSame(accepted, SharedClipboard.Published);
                var trial = ClipboardTrial.Snapshot().Single(t => t.Token == sample.Token);
                Assert.AreEqual(packed.Length, trial.PackedBytes);
                Assert.IsTrue(trial.IpcMs >= 0 && trial.CompressMs >= 0);
            });

            // Explorer may expose both paths and text for one selection.
            var files = new DataObject();
            files.SetData(DataFormats.FileDrop, false, new[] { @"C:\MWB-test\local-only.txt" });
            files.SetData(DataFormats.UnicodeText, false, "secondary format");
            WindowsClipboard.SetDataObject(files, true);
            Assert.IsTrue(WindowsClipboard.ContainsFileDropList() && WindowsClipboard.ContainsText());
            Assert.AreEqual(ClipboardMMHelper.SharedContent.LocalOnly, ClipboardMMHelper.ShareableContent());
            uint fileSequence = SharedClipboard.GetClipboardSequenceNumber();
            ThroughHelper(async helper =>
            {
                helper.InvalidateCopy(fileSequence);
                Assert.AreEqual(0, await helper.BeginText(sequence, wire.Length, captured.Token));
                Assert.IsFalse(SharedClipboard.Published?.Available == true);
            });
        }
        finally
        {
            SharedClipboard.ClearOldOffer();
            SharedClipboard.Published = previous;
            SharedClipboard.HasSwitchedMachineSinceLastCopy = switched;
            SharedClipboard.LastDragDropFile = drag;
            SharedClipboard.clipboardCopiedTime = copied;
            Common.SetToggleIcon(icons);
            Common.toggleIconsIndex = index;
            WindowsClipboard.Clear();
        }
    }

    [TestMethod]
    public void ControlReceiptsMatchTheNegotiatedLinkSelectionAndCharacterCount()
    {
        using var scope = new TestScope();
        using var tcp = new TcpSk(true, null, SocketStatus.Connected, "Peer") { MachineId = 72 };
        var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
        var link = tcp.Link = new LiteLink(owner, tcp, new PacketWindow(), 0);
        var protocol = (ClipboardProtocol)typeof(LiteLink).GetField("protocol",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(link)!;
        void Control(int kind, int id, int y = 0, int z = 0, int peer = 72) =>
            link.Control(new DATA { Type = PackageType.Hi, Src = (ID)peer, Des = Common.MachineID,
                Md = new MOUSEDATA { dwFlags = kind, X = id, Y = y, WheelDelta = z } });

        Assert.IsFalse(link.Announce(10, 0, false));
        Control(LiteLink.Ping, 1, z: ClipboardProtocol.Disabled);
        Assert.IsFalse(link.Announce(10, 0, false));
        Control(LiteLink.Ping, 2, z: ClipboardProtocol.Enabled);
        var declined = new SharedClipboard.CopyData([9], false) { Id = 10 };
        Assert.IsTrue(link.Announce(declined.Id, 0, false));
        Control(ClipboardProtocol.Empty, 9);
        Control(ClipboardProtocol.Empty, declined.Id, peer: 73);
        Control(ClipboardProtocol.Declined, declined.Id);
        Assert.IsFalse(protocol.WaitForEmpty(declined));

        var sample = new ClipboardSample(3001, 1200, 0);
        var copy = new SharedClipboard.CopyData([1, 2, 3], false) { Id = 11, Test = sample.Token };
        ClipboardTrial.Start(sample, ProbeHistory.Clock, true);
        Assert.IsTrue(link.Announce(copy.Id, sample.Token, false));
        Control(ClipboardProtocol.Empty, copy.Id);
        Assert.IsTrue(protocol.WaitForEmpty(copy));
        Assert.IsFalse(protocol.WaitForEmpty(declined));
        ClipboardTrial.Prepared(copy, "Inline", ProbeHistory.Clock, 1, 2);
        Control(ClipboardProtocol.Read, copy.Id, 1250, 2500);
        Control(ClipboardProtocol.Read, declined.Id, 99, 99);
        Control(ClipboardProtocol.Ready, declined.Id, sample.Characters);
        Control(ClipboardProtocol.Ready, copy.Id, sample.Characters - 1);
        Assert.IsTrue(ClipboardTrial.Snapshot().Single().Pending);
        Control(ClipboardProtocol.Ready, copy.Id, sample.Characters, 3750);
        Control(ClipboardProtocol.Ready, copy.Id, sample.Characters, 4567);
        var received = ClipboardTrial.Snapshot().Single();
        Assert.AreEqual("Received by Peer", received.Status);
        Assert.IsTrue(received.EmptyMs >= 0);
        Assert.AreEqual(1.25, received.ReceiveMs);
        Assert.AreEqual(2.5, received.DecodeMs);
        Assert.AreEqual(3.75, received.WriteMs);
        protocol.Stop();
        Assert.IsFalse(protocol.WaitForEmpty(copy));
    }

    [TestMethod]
    public Task EmptyClipboardRejectsStaleOrDisabledRequests() => ClipboardTestDesktop.Run(EmptyClipboardRejectsStaleOrDisabledRequestsCore);

    private static void EmptyClipboardRejectsStaleOrDisabledRequestsCore()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        using var scope = new TestScope();
        try
        {
            Setting.Values.ShareClipboard = true;
            WindowsClipboard.SetText("old");
            var stamp = SharedClipboard.ReserveCopy();
            Assert.IsTrue(stamp.Claim());
            Assert.IsTrue(SharedClipboard.TryEmpty(stamp, out var empty));
            Assert.IsTrue(empty.Current);
            Assert.IsFalse(WindowsClipboard.ContainsText());
            Assert.IsTrue(SharedClipboard.IsOurWrite(empty.Sequence));
            new ClipboardHelper().InvalidateCopy(empty.Sequence);
            Assert.IsTrue(empty.Current);
            WindowsClipboard.SetText("new");
            Assert.IsFalse(empty.Current);
            Assert.IsFalse(SharedClipboard.TryEmpty(empty, out _));
            Assert.AreEqual("new", WindowsClipboard.GetText());
            var disabled = SharedClipboard.ReserveCopy();
            Assert.IsTrue(disabled.Claim());
            Setting.Values.ShareClipboard = false;
            Assert.IsFalse(SharedClipboard.TryEmpty(disabled, out _));
            Assert.AreEqual("new", WindowsClipboard.GetText());
        }
        finally { WindowsClipboard.Clear(); }
    }

    [TestMethod]
    public Task NewReceiverClearsBeforePayloadAndConfirmsOnlyCommittedWrites() => ClipboardTestDesktop.Run(NewReceiverClearsBeforePayloadAndConfirmsOnlyCommittedWritesCore);

    private static void NewReceiverClearsBeforePayloadAndConfirmsOnlyCommittedWritesCore()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            System.Diagnostics.Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var savedMatrix = MachineStuff.MachineMatrix;
        using var scope = new TestScope();
        using var tcp = new TcpSk(true, null, SocketStatus.Connected, "Peer") { MachineId = 72 };
        var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
        var link = tcp.Link = new LiteLink(owner, tcp, new PacketWindow(), 0);
        var queue = (InputQueue)typeof(LiteLink).GetField("queue",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(link)!;
        var main = Common.MainForm;
        var thread = Common.UIThreadID;
        var previous = SharedClipboard.Published;
        var drag = SharedClipboard.LastDragDropFile;
        long copied = SharedClipboard.clipboardCopiedTime;
        using var window = new FrmScreen();
        void Control(int kind, int id, int y, int z) =>
            link.Control(new DATA { Type = PackageType.Hi, Src = link.Peer, Des = Common.MachineID,
                Md = new MOUSEDATA { dwFlags = kind, X = id, Y = y, WheelDelta = z } });
        MOUSEDATA Expect(int kind, int id)
        {
            InputQueue.Entry reply = default;
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                return queue.Take(0, out reply);
            }, 5000), $"Missing clipboard reply {kind:X8} for {id}.");
            Assert.AreEqual(kind, reply.Packet.Md.dwFlags);
            Assert.AreEqual(id, reply.Packet.Md.X);
            return reply.Packet.Md;
        }
        try
        {
            // An unshown window provides only an STA dispatcher, without running
            // the app's Load handler, clipboard listener or network services.
            _ = window.Handle;
            Common.MainForm = null;
            MachineStuff.MachineMatrix = ["Here", "Peer", "", ""];
            Common.MainForm = window;
            Common.UIThreadID = Environment.CurrentManagedThreadId;
            Setting.Values.ShareClipboard = true;
            SharedClipboard.Published = null;
            ClipboardTrial.Open = false;
            Control(LiteLink.Ping, 1, 0, ClipboardProtocol.Enabled);
            Expect(LiteLink.Pong, 1);
            WindowsClipboard.SetText("old");
            var sample = new ClipboardSample(403, 100_000, 0);
            string text = sample.Generate();
            var packed = SharedClipboard.CompressText("TXT" + text + SharedClipboard.TEXT_TYPE_SEP, true);
            Control(ClipboardProtocol.Offer, 2, sample.Token, 0);
            Expect(ClipboardProtocol.Empty, 2);
            Assert.IsFalse(WindowsClipboard.ContainsText());
            SharedClipboard.Incoming(link.Peer, 2, packed, false, "Inline", 1);
            Expect(ClipboardProtocol.Read, 2);
            Assert.AreEqual(sample.Characters, Expect(ClipboardProtocol.Ready, 2).Y);
            Assert.AreEqual(text, WindowsClipboard.GetText());
            Assert.IsFalse(SharedClipboard.IsExpected(link.Peer, 2));

            Control(ClipboardProtocol.Offer, 3, sample.Token, 0);
            Expect(ClipboardProtocol.Empty, 3);
            WindowsClipboard.SetText("newer local text");
            SharedClipboard.Incoming(link.Peer, 3, packed, false, "Persistent", 1);
            Expect(ClipboardProtocol.Declined, 3);
            Assert.AreEqual("newer local text", WindowsClipboard.GetText());

            var picture = new ClipboardSample(404, 640 * 360, 3);
            using var image = ClipboardPicture.Generate(picture);
            using var png = new MemoryStream();
            image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            Control(ClipboardProtocol.Offer, 4, picture.Token, 1);
            Expect(ClipboardProtocol.Empty, 4);
            SharedClipboard.Incoming(link.Peer, 4, png.ToArray(), true, "Inline", 1);
            Expect(ClipboardProtocol.Read, 4);
            Assert.AreEqual(picture.Characters, Expect(ClipboardProtocol.Ready, 4).Y);
            using var actual = WindowsClipboard.GetImage() as System.Drawing.Bitmap;
            Assert.IsNotNull(actual);
            Assert.IsTrue(ClipboardPicture.Matches(actual, picture));
        }
        finally
        {
            Common.MainForm = null;
            MachineStuff.MachineMatrix = savedMatrix;
            Common.MainForm = main;
            Common.UIThreadID = thread;
            SharedClipboard.Published = previous;
            SharedClipboard.LastDragDropFile = drag;
            SharedClipboard.clipboardCopiedTime = copied;
            WindowsClipboard.Clear();
        }
    }

    private sealed class TestScope : IDisposable
    {
        private readonly MouseWithoutBorders.Class.Settings settings = Setting.Values;
        private readonly string folder = Directory.CreateTempSubdirectory("clipboard-protocol-").FullName;
        private readonly SocketStuff? sockets = Common.Sk;
        private readonly bool open = ClipboardTrial.Open;
        private readonly ClipboardTrial[] previous = ClipboardTrial.Snapshot();
        public TestScope()
        {
            string prefs = Path.Combine(folder, "test.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.MachineId = 71;
            Common.Sk = null; // Never route a test copy to another computer.
            ClipboardTrial.Clear();
            ClipboardTrial.Open = true;
        }
        public void Dispose()
        {
            Common.Sk = sockets;
            Setting.Values = settings;
            ClipboardTrial.Open = false;
            Directory.Delete(folder, true);
            if (!open) return;
            ClipboardTrial.Open = true;
            var list = (List<ClipboardTrial>)typeof(ClipboardTrial).GetField("trials",
                BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            lock (list) list.AddRange(previous);
        }
    }
}

// Throw UI errors to the test runner instead of displaying a modal
// WinForms error dialog on unattended Windows desktops.
internal static class ClipboardTestDesktop
{
    internal static Task Run(Action test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
                test();
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }
}
