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
            using var service = ClipboardRpc.Serve(server, new ClipboardHelper());
            var helper = ClipboardRpc.Connect(client);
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
        protocol.SendingOffer(new MOUSEDATA { dwFlags = ClipboardProtocol.Offer, X = copy.Id, Y = sample.Token });
        var measurement = ClipboardClearTiming.Response(100, 100.125, 100.375, 0);
        Control(ClipboardProtocol.Empty, copy.Id, measurement.Dispatch, measurement.Attempt);
        Control(ClipboardProtocol.Empty, copy.Id); // A duplicate cannot replace the first timing.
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
        Assert.IsTrue(received.ClearQueuedMs >= 0 && received.ClearQueueMs >= 0 && received.ClearRoundTripMs >= 0);
        Assert.AreEqual(received.EmptyMs, received.ClearQueuedMs + received.ClearQueueMs + received.ClearRoundTripMs, .001);
        Assert.AreEqual(.125, received.ClearDispatchMs);
        Assert.AreEqual(.25, received.ClearAttemptMs);
        Assert.AreEqual(0, received.ClearRetries);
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
    public Task NewReceiverClearsBeforePayloadAndConfirmsOnlyCommittedWrites() => ClipboardTestDesktop.Run(() => WithHostedClipboard(false));

    [TestMethod]
    public Task PairedTesterExchangesRowsChecksActualClipboardAndRejectsLateOffers() =>
        ClipboardTestDesktop.Run(() => WithHostedClipboard(true));

    private static void WithHostedClipboard(bool paired)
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
            if (paired)
            {
                var hub = new LiteHub();
                const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(SocketStuff).GetField("Hub", Hidden)!.SetValue(owner, hub);
                typeof(LiteHub).GetField("active", Hidden)!.SetValue(hub, new[] { link });
                Common.Sk = owner;
                ClipboardTrial.Open = true;
                // DoEvents alone tears down the WinForms synchronization
                // context between calls. Keep a real message loop alive for
                // the entire async session, as the portable app does.
                using var loop = new ApplicationContext();
                System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
                window.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        Assert.IsInstanceOfType<WindowsFormsSynchronizationContext>(SynchronizationContext.Current);
                        ExerciseSession(window, link, queue, Control);
                    }
                    catch (Exception error)
                    {
                        failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                    }
                    finally
                    {
                        ClipboardRun.Detach(window);
                        Application.DoEvents();
                        loop.ExitThread();
                    }
                }));
                try { Application.Run(loop); }
                finally { Common.Sk = null; }
                failure?.Throw();
                return;
            }
            var sample = new ClipboardSample(403, 100_000, 0);
            string text = sample.Generate();
            var packed = SharedClipboard.CompressText("TXT" + text + SharedClipboard.TEXT_TYPE_SEP, true);
            SharedClipboard.ArmIncomingTest(link.Peer, sample, 0, SharedClipboard.GetClipboardSequenceNumber());
            Control(ClipboardProtocol.Offer, 2, sample.Token, 0);
            var clear = Expect(ClipboardProtocol.Empty, 2);
            Assert.IsTrue(clear.Y >= 0 && clear.WheelDelta > 0);
            Assert.IsFalse(WindowsClipboard.ContainsText());
            SharedClipboard.Incoming(link.Peer, 2, packed, false, "Inline", 1);
            Expect(ClipboardProtocol.Read, 2);
            Assert.AreEqual(sample.Characters, Expect(ClipboardProtocol.Ready, 2).Y);
            Assert.AreEqual(text, WindowsClipboard.GetText());
            Assert.IsFalse(SharedClipboard.IsExpected(link.Peer, 2));

            SharedClipboard.ArmIncomingTest(link.Peer, sample, 0, SharedClipboard.GetClipboardSequenceNumber());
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
            SharedClipboard.ArmIncomingTest(link.Peer, picture, 0, SharedClipboard.GetClipboardSequenceNumber());
            Control(ClipboardProtocol.Offer, 4, picture.Token, 1);
            Expect(ClipboardProtocol.Empty, 4);
            SharedClipboard.Incoming(link.Peer, 4, png.ToArray(), true, "Inline", 1);
            Expect(ClipboardProtocol.Read, 4);
            Assert.AreEqual(picture.Characters, Expect(ClipboardProtocol.Ready, 4).Y);
            using var actual = WindowsClipboard.GetImage() as System.Drawing.Bitmap;
            Assert.IsNotNull(actual);
            Assert.IsTrue(ClipboardPicture.Matches(actual, picture));

            // The first sample can either finish or remain in flight before
            // the short replacement is offered. Never accept a late replay.
            var final = new ClipboardSample(405, 128, 1);
            var body = SharedClipboard.CompressText("TXT" + final.Generate() + SharedClipboard.TEXT_TYPE_SEP, true);
            // Zero-delay burst. The helper never observed the first selection.
            SharedClipboard.ArmIncomingTest(link.Peer, final, sample.Token,
                SharedClipboard.GetClipboardSequenceNumber(), optional: true);
            Control(ClipboardProtocol.Offer, 30, final.Token, 0);
            Expect(ClipboardProtocol.Empty, 30);
            Control(ClipboardProtocol.Offer, 31, sample.Token, 0);
            Expect(ClipboardProtocol.Declined, 31);
            SharedClipboard.Incoming(link.Peer, 30, body, false, "Inline", 1);
            Expect(ClipboardProtocol.Read, 30);
            Expect(ClipboardProtocol.Ready, 30);
            Assert.AreEqual(final.Generate(), WindowsClipboard.GetText());

            foreach (bool completeFirst in new[] { false, true })
            {
                int id = completeFirst ? 20 : 10;
                SharedClipboard.ArmIncomingTest(link.Peer, final, sample.Token, SharedClipboard.GetClipboardSequenceNumber());
                Control(ClipboardProtocol.Offer, id, sample.Token, 0);
                Expect(ClipboardProtocol.Empty, id);
                if (completeFirst)
                {
                    SharedClipboard.Incoming(link.Peer, id, packed, false, "Persistent", 1);
                    Expect(ClipboardProtocol.Read, id);
                    Expect(ClipboardProtocol.Ready, id);
                }
                Control(ClipboardProtocol.Offer, id + 1, final.Token, 0);
                Expect(ClipboardProtocol.Empty, id + 1);
                SharedClipboard.Incoming(link.Peer, id, packed, false, "Persistent", 1);
                SharedClipboard.Incoming(link.Peer, id + 1, body, false, "Inline", 1);
                Expect(ClipboardProtocol.Read, id + 1);
                Expect(ClipboardProtocol.Ready, id + 1);
                Control(ClipboardProtocol.Offer, id + 2, sample.Token, 0);
                Expect(ClipboardProtocol.Declined, id + 2);
                Assert.AreEqual(final.Generate(), WindowsClipboard.GetText());
            }

            // Actual Windows clipboard, negotiated ordinary offers. A late
            // completion/clear must never erase the newer selection.
            Control(ClipboardProtocol.Ordering, 1, 0, 0);
            Assert.IsTrue(link.OrderedCopies);
            Control(ClipboardProtocol.TextOffer, 501, 1, 0);
            Control(ClipboardProtocol.LeaveEmpty, 501, 0, 0);
            Expect(ClipboardProtocol.Empty, 501);
            Assert.IsFalse(WindowsClipboard.ContainsText());
            Assert.IsFalse(SharedClipboard.IsExpected(link.Peer, 501));
            WindowsClipboard.SetText("new local value");
            Control(ClipboardProtocol.LeaveEmpty, 501, 0, 0);
            SharedClipboard.Incoming(link.Peer, 501, body, false, "Inline", 1);
            Control(ClipboardProtocol.TextOffer, 502, 1, 0);
            Expect(ClipboardProtocol.Declined, 502);
            Assert.AreEqual("new local value", WindowsClipboard.GetText());

            Control(ClipboardProtocol.TextOffer, 503, 2, 0);
            Expect(ClipboardProtocol.Empty, 503);
            string literal = "literal " + SharedClipboard.TEXT_TYPE_SEP + " separator";
            var complete = SharedClipboard.CompressText(ClipboardTextPolicy.Encode(literal, null!, null!), true);
            SharedClipboard.Incoming(link.Peer, 503, complete, false, "Persistent", 0);
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                return !SharedClipboard.IsExpected(link.Peer, 503);
            }, 5000));
            Control(ClipboardProtocol.LeaveEmpty, 501, 0, 0);
            Assert.AreEqual(literal, WindowsClipboard.GetText());

            // A failure can arrive before the UI has opened the clipboard.
            // Queue both messages on a worker before pumping any UI work.
            Task.Run(() =>
            {
                Control(ClipboardProtocol.TextOffer, 504, 3, 0);
                Control(ClipboardProtocol.Abort, 504, 0, 0);
            }).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Expect(ClipboardProtocol.Empty, 504);
            Assert.IsFalse(WindowsClipboard.ContainsText());
            Assert.IsFalse(SharedClipboard.IsExpected(link.Peer, 504));

            // An oversized explicit copy stays intact locally. Only its
            // preflight and matching terminal message may leave the sender.
            var testHub = new LiteHub();
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(SocketStuff).GetField("Hub", hidden)!.SetValue(owner, testHub);
            typeof(LiteHub).GetField("active", hidden)!.SetValue(testHub, new[] { link });
            Common.Sk = owner;
            try
            {
                var oversized = new string('x', ClipboardTextPolicy.PlainLimit + 1);
                SharedClipboard.CopyUserText(oversized);
                InputQueue.Entry frame = default;
                Assert.IsTrue(SpinWait.SpinUntil(() => queue.Take(0, out frame), 5000));
                Assert.AreEqual(ClipboardProtocol.TextOffer, frame.Packet.Md.dwFlags);
                Assert.AreEqual(4, frame.Packet.Md.Y);
                Expect(ClipboardProtocol.LeaveEmpty, frame.Packet.Md.X);
                Assert.IsNull(SharedClipboard.Published);
                Assert.AreEqual(oversized.Length, WindowsClipboard.GetText().Length);
            }
            finally { Common.Sk = null; }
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

    // Exercise the production sender, receiving STA, ordered control path and
    // result codec on a disposable desktop. The peer is scripted in memory.
    // No services, real connections, hooks, or desktop capture are involved.
    private static void ExerciseSession(FrmScreen window, LiteLink link, InputQueue queue, Action<int, int, int, int> control)
    {
        void WaitUntil(Func<bool> check, string action)
        {
            bool ok = SpinWait.SpinUntil(() => { Application.DoEvents(); return check(); }, 4000);
            Assert.IsTrue(ok, action + " / " + ClipboardRun.Status);
        }

        MOUSEDATA Expect(int kind)
        {
            InputQueue.Entry item = default;
            WaitUntil(() =>
            {
                while (queue.Take(0, out item))
                {
                    if (item.Inline != null) continue;
                    if (item.Packet.Md.dwFlags == ClipboardRun.Hello && kind != ClipboardRun.Hello) continue;
                    return true;
                }
                return false;
            }, $"Waiting for {kind:X8}");
            Assert.AreEqual(kind, item.Packet.Md.dwFlags, ClipboardRun.Status);
            return item.Packet.Md;
        }

        ClipboardRun.Attach(window);
        int local = Expect(ClipboardRun.Hello).X;
        const int Remote = 143, Run = 737;
        control(ClipboardRun.Hello, Remote, 0, 0);
        WaitUntil(() => ClipboardRun.Partner == "Peer", "Pairing");
        control(ClipboardRun.Request, 51, local ^ 1, Remote);
        Assert.AreEqual(51, Expect(ClipboardRun.Stop).X);
        Assert.IsFalse(ClipboardRun.Active);

        var step = new ClipboardBattery.Step(128);
        ClipboardRun.Start([step, step]);
        var request = Expect(ClipboardRun.Request);
        Assert.AreEqual(Remote, request.Y);
        Assert.AreEqual(local, request.WheelDelta);
        int id = request.X;
        control(ClipboardRun.Accept, id, local, 0);
        var config = Expect(ClipboardRun.Config);
        control(ClipboardRun.Go, id, 2, 0);
        int[] report = new int[ClipboardMeasurements.Count];
        for (int row = 0; row < 2; ++row)
        {
            var cue = Expect(ClipboardRun.Cue);
            Assert.AreEqual(row, cue.Y);
            control(ClipboardRun.Armed, id, row, 0);
            WaitUntil(() => ClipboardSample.TryParse(WindowsClipboard.GetText(), out var s) &&
                s.Token == cue.WheelDelta, "Generated local text");
            FormHelper.SendCapturedText(new ClipboardHelper(), SharedClipboard.GetClipboardSequenceNumber(),
                FormHelper.GetClipboardText(), new ClipboardCapture("Classic", ProbeHistory.Clock));
            var offer = Expect(ClipboardProtocol.Offer);
            Assert.AreEqual(cue.WheelDelta, offer.Y);
            ClipboardTrial.Sent(SharedClipboard.Published!, link, "Inline", 0, 1);
            control(ClipboardProtocol.Empty, offer.X, 0, 0);
            control(ClipboardProtocol.Read, offer.X, 1000, 2000);
            control(ClipboardProtocol.Ready, offer.X, 128, 1000);
            control(ClipboardRun.Verified, id, row, 750);
            for (int j = 0; j < report.Length; j += 2)
            {
                var packet = Expect(ClipboardRun.Row + j / 2);
                report[j] = packet.Y;
                report[j + 1] = packet.WheelDelta;
            }
            Assert.AreEqual(cue.WheelDelta, report[41]);
            control(ClipboardRun.Ack, id, row, 0);
        }
        WaitUntil(() => !ClipboardRun.Active, "Send completion");
        Assert.AreEqual(2, ClipboardRun.Progress);
        Assert.IsTrue(ClipboardTrial.Snapshot().All(t => t.Validation == "Verified" && t.VerifyMs == .75));

        // Clear refusal is a recorded failure, never a successful measurement.
        // Both sides commit that row before moving to the next sample.
        ClipboardRun.Start();
        int fullId = Expect(ClipboardRun.Request).X;
        control(ClipboardRun.Accept, fullId, local, 0);
        var fullConfig = Expect(ClipboardRun.Config);
        int total = ClipboardPlan.Create(null!).Transfers;
        control(ClipboardRun.Go, fullId, total, 0);
        var initial = Expect(ClipboardRun.Cue);
        control(ClipboardRun.Armed, fullId, 0, 0);
        WaitUntil(() => ClipboardSample.TryParse(WindowsClipboard.GetText(), out var first) &&
            first.Token == initial.WheelDelta, "Generated sample for a busy peer");
        FormHelper.SendCapturedText(new ClipboardHelper(), SharedClipboard.GetClipboardSequenceNumber(),
            FormHelper.GetClipboardText(), new ClipboardCapture("Classic", ProbeHistory.Clock));
        var rejected = Expect(ClipboardProtocol.Offer);
        control(ClipboardProtocol.Declined, rejected.X, ClipboardIssue.Busy, 0);
        var skip = Expect(ClipboardRun.Skip);
        Assert.AreEqual(0, skip.Y);
        Assert.AreEqual(ClipboardIssue.Busy, skip.WheelDelta);
        for (int j = 0; j < report.Length; j += 2) Expect(ClipboardRun.Row + j / 2);
        control(ClipboardRun.Ack, fullId, 0, 0);
        var nextCue = Expect(ClipboardRun.Cue);
        Assert.AreEqual(1, nextCue.Y);
        ClipboardRun.Cancel();
        Expect(ClipboardRun.Stop);
        WaitUntil(() => !ClipboardRun.Active, "Cancel at a checkpoint");
        Assert.IsTrue(ClipboardRun.CanResume);
        Assert.AreEqual(1, ClipboardRun.Progress);
        var failed = ClipboardTrial.Snapshot().Single();
        Assert.AreEqual(ClipboardIssue.Busy, failed.FailureCode);
        Assert.AreEqual("Failed", failed.Validation);
        Assert.IsTrue(failed.Milliseconds < 0);

        // Copying a report after cancel is legitimate. Explicit resume starts
        // with the new sequence and keeps the original seed and failed row.
        const string copiedReport = "Clipboard test report";
        WindowsClipboard.SetText(copiedReport);
        WaitUntil(() => WindowsClipboard.GetText() == copiedReport, "Read report before resuming");
        uint reportSequence = SharedClipboard.GetClipboardSequenceNumber();
        Assert.AreNotEqual(0U, reportSequence);
        ClipboardRun.Resume();
        int resumed = Expect(ClipboardRun.Request).X;
        control(ClipboardRun.Accept, resumed, local, 0);
        var continuation = Expect(ClipboardRun.Config);
        Assert.AreEqual(fullId, continuation.WheelDelta);
        Assert.AreEqual(fullConfig.Y | 1 << 30 | 1, continuation.Y);
        control(ClipboardRun.Go, resumed, total, 1);
        var resumedCue = Expect(ClipboardRun.Cue);
        Assert.AreEqual(nextCue.Y, resumedCue.Y);
        Assert.AreEqual(nextCue.WheelDelta, resumedCue.WheelDelta);
        Assert.AreEqual(failed, ClipboardTrial.Snapshot().Single());
        control(ClipboardRun.Stop, resumed, 2, ClipboardIssue.Connection << 8 | 1);
        WaitUntil(() => !ClipboardRun.Active, "Stop reason from peer");
        StringAssert.Contains(ClipboardRun.StopDetail, "Peer Step 2");
        Assert.AreEqual(copiedReport, ClipboardTestDesktop.ReadNonemptyText(reportSequence));

        control(ClipboardRun.Request, Run, local, Remote);
        Assert.AreEqual(Remote, Expect(ClipboardRun.Accept).Y);
        control(ClipboardRun.Config, Run, config.Y, config.WheelDelta);
        Assert.AreEqual(2, Expect(ClipboardRun.Go).Y);
        int sampleId = ClipboardPlan.SampleId(Run, 1);
        control(ClipboardRun.Cue, Run, 0, sampleId);
        Expect(ClipboardRun.Armed);
        control(ClipboardProtocol.Offer, 41, sampleId + 1, 0);
        Expect(ClipboardProtocol.Declined);
        Assert.IsTrue(WindowsClipboard.ContainsText());
        control(ClipboardProtocol.Offer, 42, sampleId, 0);
        Expect(ClipboardProtocol.Empty);
        Assert.IsFalse(WindowsClipboard.ContainsText());
        control(ClipboardProtocol.Offer, 43, sampleId, 0);
        Expect(ClipboardProtocol.Declined);
        Assert.IsTrue(SharedClipboard.IsExpected(link.Peer, 42));
        string sample = new ClipboardSample(sampleId, 128, 1).Generate();
        var data = SharedClipboard.CompressText("TXT" + sample + SharedClipboard.TEXT_TYPE_SEP, true);
        SharedClipboard.Incoming(link.Peer, 42, data, false, "Inline", 1);
        Expect(ClipboardProtocol.Read);
        Expect(ClipboardProtocol.Ready);
        var verified = Expect(ClipboardRun.Verified);
        Assert.IsTrue(verified.WheelDelta >= 0);
        report[19] = verified.WheelDelta;
        report[37] = verified.Y >> 16 & 15;
        report[38] = verified.Y >> 20 & 15;
        Assert.AreEqual(sample, WindowsClipboard.GetText());
        report[41] = sampleId;
        for (int j = 0; j < report.Length; j += 2)
            control(ClipboardRun.Row + j / 2, Run, report[j], report[j + 1]);
        Assert.AreEqual(0, Expect(ClipboardRun.Ack).Y);
        Assert.AreEqual("Verified", ClipboardTrial.Find(ClipboardPlan.RowId(Run, 0)).Validation);

        int second = ClipboardPlan.SampleId(Run, 2);
        control(ClipboardRun.Cue, Run, 1, second);
        Expect(ClipboardRun.Armed);
        control(ClipboardRun.Skip, Run, 1, ClipboardIssue.Busy);
        var failureData = ClipboardMeasurements.Pack(new ClipboardTrial(second, 128, 1, 0, "Inline", "", -1)
            .FailedResult(ClipboardIssue.Busy));
        for (int j = 0; j < failureData.Length; j += 2)
            control(ClipboardRun.Row + j / 2, Run, failureData[j], failureData[j + 1]);
        Assert.AreEqual(1, Expect(ClipboardRun.Ack).Y);
        WaitUntil(() => !ClipboardRun.Active, "Receiver confirmed failed row");
        Assert.AreEqual(ClipboardIssue.Busy, ClipboardTrial.Find(ClipboardPlan.RowId(Run, 1)).FailureCode);
        Assert.AreEqual(sample, WindowsClipboard.GetText());

        // Valid markers and length with a changed middle character. Both
        // PCs must record a failed readback including Ready before stopping.
        const int Damaged = Run + 1;
        control(ClipboardRun.Request, Damaged, local, Remote);
        Expect(ClipboardRun.Accept);
        control(ClipboardRun.Config, Damaged, config.Y, config.WheelDelta);
        Expect(ClipboardRun.Go);
        int damaged = ClipboardPlan.SampleId(Damaged, 1);
        control(ClipboardRun.Cue, Damaged, 0, damaged);
        Expect(ClipboardRun.Armed);
        control(ClipboardProtocol.Offer, 48, damaged, 0);
        Expect(ClipboardProtocol.Empty);
        string altered = new ClipboardSample(damaged, 128, 1).Generate();
        altered = altered[..67] + "!" + altered[68..];
        SharedClipboard.Incoming(link.Peer, 48, SharedClipboard.CompressText("TXT" + altered +
            SharedClipboard.TEXT_TYPE_SEP, true), false, "Inline", 1);
        Expect(ClipboardProtocol.Read);
        Expect(ClipboardProtocol.Ready);
        var mismatch = Expect(ClipboardRun.Verified);
        Assert.AreEqual(ClipboardIssue.Mismatch, mismatch.Y >> 24);
        Assert.AreEqual(0, mismatch.Y >> 20 & 15);
        report[19] = mismatch.WheelDelta;
        report[34] = 0;
        report[36] = ClipboardIssue.Mismatch;
        report[37] = mismatch.Y >> 16 & 15;
        report[38] = 0;
        report[41] = damaged;
        for (int j = 0; j < report.Length; j += 2)
            control(ClipboardRun.Row + j / 2, Damaged, report[j], report[j + 1]);
        Assert.AreEqual(0, Expect(ClipboardRun.Ack).Y);
        WaitUntil(() => !ClipboardRun.Active, "Mismatch after Ready stops without advancing");
        Assert.AreEqual(0, ClipboardRun.Progress);
        var bad = ClipboardTrial.Find(ClipboardPlan.RowId(Damaged, 0));
        Assert.AreEqual("Failed", bad.Validation);
        Assert.IsTrue(bad.Milliseconds >= 0);
        StringAssert.Contains(ClipboardRun.StopDetail, "Verification failed");

        // Exercise the exact menu recipe and real local clipboard against
        // a scripted peer. Setup uses the combined call, then row 2 uses
        // the original two calls. Confirm an early ACK survives capture.
        ClipboardRun.Start(ClipboardPlan.ClearChecks());
        int timingId = Expect(ClipboardRun.Request).X;
        control(ClipboardRun.Accept, timingId, local, 0);
        Assert.AreEqual(ClipboardPlan.ClearTiming << 24, Expect(ClipboardRun.Config).Y);
        control(ClipboardRun.Go, timingId, 82, 0);
        var protocol = (ClipboardProtocol)typeof(LiteLink).GetField("protocol",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(link)!;
        for (int row = 0; row < 2; row++)
        {
            var cue = Expect(ClipboardRun.Cue);
            control(ClipboardRun.Armed, timingId, row, 0);
            WaitUntil(() => ClipboardSample.TryParse(WindowsClipboard.GetText(), out var s) &&
                s.Token == cue.WheelDelta, "Clear timing text");
            double notifiedAt = ProbeHistory.Clock;
            uint selection = SharedClipboard.GetClipboardSequenceNumber();
            var helper = new ClipboardHelper();
            var (start, path) = FormHelper.StartCaptureAsync(helper, selection).GetAwaiter().GetResult();
            Assert.AreEqual("Queued", start.Mode);
            Assert.AreEqual(row == 0, start.Ticket > 0);
            if (row == 1) Assert.IsTrue(helper.PrepareText(selection).GetAwaiter().GetResult() > 0);
            var offer = Expect(ClipboardProtocol.Offer);
            Assert.AreEqual(cue.WheelDelta, offer.Y);
            protocol.SendingOffer(offer);
            var reply = ClipboardClearTiming.Response(100, 100, 100, 0);
            control(ClipboardProtocol.Empty, offer.X, reply.Dispatch, reply.Attempt);
            FormHelper.SendCapturedText(helper, selection, FormHelper.GetClipboardText(),
                new ClipboardCapture("Queued", notifiedAt, Preflight: path));
            ClipboardTrial.Sent(SharedClipboard.Published!, link, "Inline", 0, 1);
            control(ClipboardProtocol.Read, offer.X, 1000, 2000);
            control(ClipboardProtocol.Ready, offer.X, 128, 1000);
            control(ClipboardRun.Verified, timingId, row, 750);
            for (int j = 0; j < report.Length; j += 2) Expect(ClipboardRun.Row + j / 2);
            var saved = ClipboardTrial.Find(ClipboardPlan.RowId(timingId, row));
            Assert.AreEqual(row == 0 ? -1 : 128, saved.PriorCharacters);
            Assert.AreEqual(row == 1, saved.SplitCapture);
            Assert.AreEqual(row == 1, ClipboardReport.MeasuredClear(saved));
            Assert.IsTrue(saved.EmptyMs <= saved.CaptureMs && saved.NotifyToQueueMs >= 0);
            control(ClipboardRun.Ack, timingId, row, 0);
        }
        Expect(ClipboardRun.Cue);
        ClipboardRun.Cancel();
        Expect(ClipboardRun.Stop);
        WaitUntil(() => !ClipboardRun.Active, "Stopping the clear timing test");
        Assert.IsFalse(ClipboardRun.SplitCapture || ClipboardRun.CanResume);

        const int Closing = Run + 2;
        control(ClipboardRun.Request, Closing, local, Remote);
        Expect(ClipboardRun.Accept);
        control(ClipboardRun.Config, Closing, config.Y, config.WheelDelta);
        Expect(ClipboardRun.Go);
        second = ClipboardPlan.SampleId(Closing, 1);
        control(ClipboardRun.Cue, Closing, 0, second);
        Expect(ClipboardRun.Armed);
        ClipboardRun.Detach(window);
        WaitUntil(() => !ClipboardRun.Active, "Cancel on close");
        Expect(ClipboardRun.Stop);
        WindowsClipboard.SetText("Keep the new selection");
        control(ClipboardProtocol.Offer, 44, second, 0);
        Expect(ClipboardProtocol.Declined);
        Assert.AreEqual("Keep the new selection", WindowsClipboard.GetText());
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
    // WinForms may report an empty string while another process has the
    // clipboard open. Retry reads only. A replaced copy, different nonempty
    // text, or a persistently empty clipboard must still fail the test.
    internal static string ReadNonemptyText(uint sequence)
    {
        Assert.AreNotEqual(0U, sequence);
        for (int attempt = 0; ; attempt++)
        {
            Assert.AreEqual(sequence, SharedClipboard.GetClipboardSequenceNumber(), "Clipboard changed before read.");
            try
            {
                string text = WindowsClipboard.GetText(TextDataFormat.UnicodeText);
                Assert.AreEqual(sequence, SharedClipboard.GetClipboardSequenceNumber(), "Clipboard changed during read.");
                if (text.Length != 0 || attempt == 8) return text;
            }
            catch (System.Runtime.InteropServices.ExternalException) when (attempt < 8) { }
            System.Threading.Thread.Sleep(12);
        }
    }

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
