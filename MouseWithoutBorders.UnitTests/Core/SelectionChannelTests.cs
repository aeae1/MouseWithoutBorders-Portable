// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;
using Window = System.Windows.Forms.Form;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class SelectionChannelTests
{
    private const int Slice = ClipboardInline.Slice;

    private static DATA Frame(int flag, int x, int offset = 0, int token = 1) => new()
    {
        Type = PackageType.Hi, Id = token, Src = (ID)42, Des = (ID)43,
        Md = new MOUSEDATA { dwFlags = flag, X = x, Y = offset },
    };

    private static void Sharing(LiteLink link, bool enabled = true)
    {
        var ping = Frame(LiteLink.Ping, 0);
        ping.Src = link.Peer;
        ping.Des = Common.MachineID;
        ping.Md.WheelDelta = enabled ? ClipboardProtocol.Enabled : ClipboardProtocol.Disabled;
        link.Control(ping);
        Assert.IsTrue(link.ClipboardReady);
        Assert.AreEqual(enabled, link.AcceptsCopies);
    }

    private static void Negotiate(LiteLink link)
    {
        Sharing(link);
        var capability = Frame(SelectionChannel.Capability, 1);
        capability.Src = link.Peer;
        capability.Des = Common.MachineID;
        link.Control(capability);
        Assert.AreEqual(1, link.Selections.Allowed);
    }

    // Two encrypted stream endpoints, no sender threads. The caller drives each frame.
    private static void Loopback(Action<SocketStuff, TcpSk, TcpSk, TcpDragReader> run)
    {
        var settings = Setting.Values;
        var key = Encryption.MyKey;
        var magic = Encryption.MagicNumber;
        var sent = Package.PackageSent;
        bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
        string folder = Directory.CreateTempSubdirectory("selection-channel-").FullName;
        try
        {
            string prefs = Path.Combine(folder, "test.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
            Setting.Values.MachineId = 43;
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            Encryption.InitEncryption();
            Encryption.MyKey = Encryption.CreateRandomKey();
            Encryption.MagicNumber = Encryption.Get24BitHash(Encryption.MyKey);
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, SendTimeout = 5000 };
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            using var socket = listener.AcceptSocket();
            socket.ReceiveTimeout = 5000;
            using var source = new TcpSk(true, client.Client, SocketStatus.Connected, "DEST") { MachineId = 43 };
            using var dest = new TcpSk(false, socket, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
            var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            source.Link = new LiteLink(owner, source, new PacketWindow(), 0);
            dest.Link = new LiteLink(owner, dest, new PacketWindow(), 0);
            try { run(owner, source, dest, new TcpDragReader(dest)); }
            finally
            {
                SelectionBridge.Disconnect(source.Link);
                SelectionBridge.Disconnect(dest.Link);
            }
        }
        finally
        {
            Package.PackageSent = sent;
            Encryption.MyKey = key;
            Encryption.MagicNumber = magic;
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
            Setting.Values = settings;
            Directory.Delete(folder, true);
        }
    }

    [STATestMethod]
    public void CapabilityNeedsSharingAndBothPeersAndIsScopedToTheConnection() =>
        Loopback((owner, source, dest, reader) =>
        {
            var link = dest.Link;
            var channel = link.Selections;
            using var menu = SelectionTrial.CreateMenu(SelectionBridge.Cancel);
            var options = menu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
            var before = options.Single(item => item.Checked);
            void ExpectAdvertisement(int expected)
            {
                var packet = channel.Advertisement();
                Assert.IsNotNull(packet);
                Assert.AreEqual(PackageType.Hi, packet.Type);
                Assert.AreEqual(link.Peer, packet.Des);
                Assert.AreEqual(SelectionChannel.Capability, packet.Md.dwFlags);
                Assert.AreEqual(expected, packet.Md.X);
                Assert.IsNull(channel.Advertisement());
            }
            try
            {
                options[1].PerformClick();
                ExpectAdvertisement(1);
                Assert.AreEqual(0, channel.Allowed);
                Sharing(link);
                Assert.AreEqual(0, channel.Allowed, "A clipboard-only peer never opted in.");
                channel.Queue(1, [1, 2, 3]);
                channel.SendNext(dest);
                Assert.IsFalse(channel.Sending);
                Assert.AreEqual(0, source.BackingSocket.Available);
                Assert.IsNull(dest.OutboundSeed, "A legacy peer must see no selection body.");

                var wrongPeer = Frame(SelectionChannel.Capability, 2);
                wrongPeer.Src = (ID)99;
                link.Control(wrongPeer);
                var broadcast = Frame(SelectionChannel.Capability, 2);
                broadcast.Des = ID.ALL;
                link.Control(broadcast);
                Assert.AreEqual(0, channel.Allowed);

                link.Control(Frame(SelectionChannel.Capability, 2));
                Assert.AreEqual(1, channel.Allowed);
                options[2].PerformClick();
                Assert.IsNull(channel.Advertisement(), "Hiding a preview is a local choice.");
                options[3].PerformClick();
                ExpectAdvertisement(2);
                Assert.AreEqual(2, channel.Allowed);
                link.Control(Frame(SelectionChannel.Capability, 1));
                Assert.AreEqual(1, channel.Allowed);
                Sharing(link, false);
                Assert.AreEqual(0, channel.Allowed);
                Sharing(link);
                Assert.AreEqual(1, channel.Allowed);
                foreach (int flag in new[] { 0, -1, 3, int.MaxValue })
                {
                    link.Control(Frame(SelectionChannel.Capability, flag));
                    Assert.AreEqual(0, channel.Allowed);
                }

                link.Control(Frame(SelectionChannel.Capability, 2));
                using var secondary = new TcpSk(false, null, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
                secondary.Link = new LiteLink(owner, secondary, link.Received, 1);
                Sharing(secondary.Link);
                Assert.AreEqual(0, secondary.Link.Selections.Allowed, "Reconnections negotiate from scratch.");

                options[0].PerformClick();
                ExpectAdvertisement(0);
                Assert.AreEqual(0, channel.Allowed);
                options[1].PerformClick();
                ExpectAdvertisement(1);
                Setting.Values.TransferFile = false;
                ExpectAdvertisement(0);
                Setting.Values.TransferFile = true;
                Setting.Values.ShareClipboard = false;
                Assert.AreEqual(0, channel.Allowed);
                Setting.Values.ShareClipboard = true;
                Common.RunOnScrSaverDesktop = true;
                Assert.AreEqual(0, channel.Allowed);
                Common.RunOnScrSaverDesktop = false;
                ExpectAdvertisement(1);
            }
            finally { before.PerformClick(); }
        });

    [TestMethod, Timeout(30000)]
    public void EncryptedSelectionAndClipboardSlicesCanInterleaveCancelAndRestart() =>
        Loopback((owner, source, dest, reader) =>
        {
            Setting.Values.MachineId = 42;
            Negotiate(source.Link);
            Setting.Values.MachineId = 43;
            Negotiate(dest.Link);
            var previous = Clipboard.Published;
            const int token = 26043;
            byte[] block = new byte[Slice];
            new Random(43).NextBytes(block);
            void Send(int kind, int id, int total, int offset, byte[] bytes)
            {
                var header = Frame(kind, total, offset, id);
                header.Md.WheelDelta = ClipboardInline.Checksum(bytes);
                Assert.IsTrue(SocketStuff.TcpSendClipboardSlice(source, source.Link, header, bytes));
            }
            void Dispatch(int flag)
            {
                var header = reader.Read(out _);
                Assert.AreEqual(flag, header.Md.dwFlags);
                Receiver.ProcessPackage(header, dest, reader);
            }

            // A stale token must still consume its entire body. Use the same
            // ID for a concurrent inline clipboard message with a different
            // length, so sharing either assembler would corrupt the next slice.
            var move = Frame(WM.WM_MOUSEMOVE, 200, 300);
            move.Type = PackageType.Mouse;
            owner.TcpSend(source, move);
            Send(SelectionChannel.Content, token, 2 * Slice + 1, 0, block);
            Send(ClipboardInline.Tag, token, Slice + 2, 0, block);
            var first = reader.Read(out _);
            Assert.AreEqual(WM.WM_MOUSEMOVE, first.Md.dwFlags);
            Assert.IsTrue(SpinWait.SpinUntil(() => dest.BackingSocket.Available >= Package.PACKAGE_SIZE_EX, 5000));
            Assert.IsTrue(reader.TakeFollowing(first).IsEmpty);
            Dispatch(SelectionChannel.Content);
            Dispatch(ClipboardInline.Tag);
            Send(SelectionChannel.Content, token, 2 * Slice + 1, Slice, block);
            Send(ClipboardInline.Tag, token, Slice + 2, Slice, [11, 12]);
            Dispatch(SelectionChannel.Content);
            Dispatch(ClipboardInline.Tag);

            // An interrupted frame can be superseded at offset zero. A
            // delayed tail after cancellation must never become the next Hi.
            owner.TcpSend(source, Frame(SelectionChannel.Invite, token + 1));
            Dispatch(SelectionChannel.Invite);
            Assert.IsTrue(SelectionBridge.Expects(dest.Link, token + 1));
            Send(SelectionChannel.Content, token + 1, Slice + 1, 0, block);
            Dispatch(SelectionChannel.Content);
            owner.TcpSend(source, Frame(SelectionChannel.Cancel, token + 1));
            Dispatch(SelectionChannel.Cancel);
            Assert.IsFalse(SelectionBridge.Expects(dest.Link, token + 1));
            Send(SelectionChannel.Content, token + 1, Slice + 1, Slice, [8]);
            Send(SelectionChannel.Content, token + 2, 3, 0, [9, 10, 11]);
            var up = Frame(WM.WM_LBUTTONUP, 400, 500);
            up.Type = PackageType.Mouse;
            owner.TcpSend(source, up);
            Dispatch(SelectionChannel.Content);
            Dispatch(SelectionChannel.Content);
            var last = reader.Read(out _);
            Assert.AreEqual(PackageType.Mouse, last.Type);
            Assert.AreEqual(WM.WM_LBUTTONUP, last.Md.dwFlags);
            Assert.AreSame(previous, Clipboard.Published);
            Assert.IsFalse(Clipboard.IsExpected(dest.Link.Peer, token));
        });

    [TestMethod, Timeout(30000)]
    public void SenderRechecksTheExactGestureBeforeEachSliceAndDropsReplacedWork() =>
        Loopback((owner, source, dest, reader) =>
        {
            Setting.Values.MachineId = 42;
            Negotiate(source.Link);
            var channel = source.Link.Selections;
            channel.Queue(-1, [1]);
            channel.Queue(0, [1]);
            channel.Queue(1, []);
            channel.Queue(1, new byte[SelectionContent.MaxBytes + 1]);
            Assert.IsFalse(channel.Sending);
            channel.Queue(17, [1]);
            channel.SendNext(source);
            Assert.IsFalse(channel.Sending);
            Assert.IsNull(source.OutboundSeed, "Negotiation alone cannot authorize a selection.");

            // Supply only the result of a local capture. The real producer,
            // framing, encryption and token checks run without desktop input.
            var current = typeof(SelectionBridge).GetField("current", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.IsNull(current.GetValue(null));
            long now = Environment.TickCount64;
            var session = new SelectionBridge.Session(source.Link, 19, false, true, now);
            Assert.IsTrue(session.Claim(now));
            current.SetValue(null, session);
            try
            {
                byte[] bytes = new byte[SelectionContent.MaxBytes];
                new Random(8).NextBytes(bytes);
                channel.Queue(18, [1, 2]);
                channel.Queue(19, bytes);
                channel.SendNext(source);
                Assert.IsTrue(channel.Sending);
                var first = reader.Read(out _);
                Assert.AreEqual(SelectionChannel.Content, first.Md.dwFlags);
                Assert.AreEqual(19, first.Id);
                Assert.AreEqual(bytes.Length, first.Md.X);
                Assert.AreEqual(0, first.Md.Y);
                Assert.AreEqual(ClipboardInline.Checksum(bytes.AsSpan(0, Slice)), first.Md.WheelDelta);
                byte[] received = new byte[Slice];
                dest.DecryptedStream.ReadExactly(received);
                Assert.IsTrue(received.AsSpan().SequenceEqual(bytes.AsSpan(0, Slice)));
                SelectionBridge.Disconnect(source.Link);
                channel.SendNext(source);
                Assert.IsFalse(channel.Sending);
                var ping = Frame(LiteLink.Ping, 123);
                owner.TcpSend(source, ping);
                Assert.AreEqual(LiteLink.Ping, reader.Read(out _).Md.dwFlags);
            }
            finally { current.SetValue(null, null); }
        });

    [TestMethod, Timeout(30000)]
    public void InvalidRoutesSizesOffsetsAndChecksumsAreRejectedWithoutReadingTheNextFrame() =>
        Loopback((owner, source, dest, reader) =>
        {
            Setting.Values.MachineId = 42;
            Negotiate(source.Link);
            Setting.Values.MachineId = 43;
            var channel = dest.Link.Selections;
            void Reject(DATA frame) => Assert.ThrowsException<InvalidDataException>(() => channel.Control(dest, frame));
            const int flag = SelectionChannel.Content;
            Reject(Frame(flag, 1)); // no clipboard protocol negotiation
            Negotiate(dest.Link);
            Assert.IsFalse(channel.Control(dest, Frame(ClipboardInline.Tag, 1)));
            Assert.ThrowsException<InvalidDataException>(() => channel.Control(source, Frame(flag, 1)));
            var wrong = Frame(flag, 1);
            wrong.Src = (ID)100;
            Reject(wrong);
            wrong = Frame(flag, 1);
            wrong.Des = ID.ALL;
            Reject(wrong);
            foreach (int total in new[] { int.MinValue, -1, 0, SelectionContent.MaxBytes + 1, int.MaxValue })
                Reject(Frame(flag, total));

            // Establish the encrypted stream before testing header rejection
            // inside the common slice parser, which obtains the stream first.
            byte[] data = new byte[Slice];
            var valid = Frame(flag, Slice * 3);
            valid.Md.WheelDelta = ClipboardInline.Checksum(data);
            Assert.IsTrue(SocketStuff.TcpSendClipboardSlice(source, source.Link, valid, data));
            Receiver.ProcessPackage(reader.Read(out _), dest, reader);
            Reject(Frame(flag, 1, 0, 0));
            Reject(Frame(flag, 10, -1));
            Reject(Frame(flag, 10, 10));
            Reject(Frame(flag, 3 * Slice, Slice, 2));
            Reject(Frame(flag, 3 * Slice + 1, Slice));
            Reject(Frame(flag, 3 * Slice, 2 * Slice));

            var corrupt = Frame(flag, 3, 0, 2);
            corrupt.Md.WheelDelta = ~ClipboardInline.Checksum([1, 2, 3]);
            Assert.IsTrue(SocketStuff.TcpSendClipboardSlice(source, source.Link, corrupt, [1, 2, 3]));
            owner.TcpSend(source, Frame(LiteLink.Ping, 91));
            Reject(reader.Read(out _));
            Assert.AreEqual(LiteLink.Ping, reader.Read(out _).Md.dwFlags);
        });

    [TestMethod]
    public async Task EncryptedSelectionDropsUnicodeOnceOnlyAfterReceiverReadyEcho()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new System.Threading.Thread(() =>
        {
            try { Loopback(ReceiveNativeDrop); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(25));
    }

    private static void ReceiveNativeDrop(SocketStuff owner, TcpSk source, TcpSk dest, TcpDragReader reader)
    {
        Application.OleRequired();
        source.BackingSocket.ReceiveTimeout = 3000;
        Setting.Values.MachineId = 42;
        Negotiate(source.Link);
        Setting.Values.MachineId = 43;
        Negotiate(dest.Link);
        var queue = (InputQueue)typeof(LiteLink).GetField("queue", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dest.Link)!;
        var active = typeof(SelectionDrop).GetField("active", BindingFlags.NonPublic | BindingFlags.Static)!;
        var saved = Cursor.Position;
        var previous = MachineStuff.NewDesMachineID;
        var sample = "From the web · 日本語 🙂 " + new string('x', Slice);
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, false, sample);
        byte[] bytes = SelectionContent.TryCapture(data, false).Encode();
        using var target = new Window
        {
            AllowDrop = true, ShowInTaskbar = false, TopMost = true,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(340, 230),
        };
        var drops = new List<string?>();
        bool entered = false;
        target.DragEnter += (_, e) => { entered = true; e.Effect = DragDropEffects.Copy; };
        target.DragOver += (_, e) => e.Effect = DragDropEffects.Copy;
        target.DragDrop += (_, e) =>
        {
            drops.Add(e.Data?.GetData(DataFormats.UnicodeText) as string);
            e.Effect = DragDropEffects.Copy;
        };
        void Dispatch() => Receiver.ProcessPackage(reader.Read(out _), dest, reader);
        void Pump(Func<bool> complete, string reason)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 5000)
            {
                Application.DoEvents();
                if (complete()) return;
                System.Threading.Thread.Sleep(5);
            }
            Assert.Fail(reason + $" entered={entered}, drops={drops.Count}, {((SelectionDrop?)active.GetValue(null))?.Diagnostics}");
        }

        try
        {
            target.Show();
            target.Activate();
            Cursor.Position = target.PointToScreen(new Point(80, 90));
            Application.DoEvents();
            uint sequence = Clipboard.GetClipboardSequenceNumber();
            MachineStuff.NewDesMachineID = Common.MachineID;
            const int token = 941;
            owner.TcpSend(source, Frame(SelectionChannel.Invite, token));
            Dispatch();
            SelectionBridge.Motion(dest.Link, true); // cursor already positioned over the surrogate
            for (int offset = 0; offset < bytes.Length; offset += Slice)
            {
                var body = bytes.AsSpan(offset, Math.Min(Slice, bytes.Length - offset));
                var frame = Frame(SelectionChannel.Content, bytes.Length, offset, token);
                frame.Md.WheelDelta = ClipboardInline.Checksum(body);
                Assert.IsTrue(SocketStuff.TcpSendClipboardSlice(source, source.Link, frame, body));
                Dispatch();
            }

            // Drain the real receiver queue (including the negotiation Pong).
            // Return the issued stamp unchanged through the same TCP connection.
            DATA? ready = null;
            Pump(() =>
            {
                while (queue.Take(0, out var item))
                {
                    owner.TcpSend(dest, item.Packet);
                    var packet = SocketStuff.TcpReceiveData(source, out _);
                    if (packet.Md.dwFlags == SelectionChannel.Ready) ready = packet;
                }
                return entered && ready != null;
            }, "Receiver did not acknowledge the active native target.");
            Assert.AreEqual(token, ready!.Md.X);
            Assert.AreEqual(0, drops.Count);
            owner.TcpSend(source, Frame(SelectionChannel.Finish, token, ready.Md.Y));
            Dispatch();
            Pump(() => active.GetValue(null) == null, "Native drag did not finish.");
            Assert.AreEqual(1, drops.Count);
            Assert.AreEqual(sample, drops[0]);
            Assert.AreEqual(sequence, Clipboard.GetClipboardSequenceNumber());
        }
        finally
        {
            SelectionBridge.Disconnect(dest.Link);
            MachineStuff.NewDesMachineID = previous;
            Cursor.Position = saved;
        }
    }
}
