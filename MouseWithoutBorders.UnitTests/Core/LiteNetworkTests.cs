// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class LiteNetworkTests
{
    private static DATA Move(int x, int y = 0, int flags = WM.WM_MOUSEMOVE)
        => new() { Type = PackageType.Mouse, Des = (ID)5, Md = new MOUSEDATA { X = x, Y = y, dwFlags = flags } };

    [TestMethod]
    public void SimulatedStallKeepsLatestPositionOnEachSideOfClick()
    {
        var q = new InputQueue(4);
        var p = Move(0);
        for (int i = 0; i < 1000; ++i) { p.Md.X = i; Assert.IsTrue(q.Push(p.Snapshot())); }
        Assert.IsTrue(q.Push(Move(999, flags: WM.WM_LBUTTONDOWN)));
        p.Md.X = 3000;
        Assert.IsTrue(q.Push(p.Snapshot()));
        Assert.IsTrue(q.Push(Move(3000, flags: WM.WM_LBUTTONUP)));
        Assert.IsFalse(q.Push(Move(5000)));
        Assert.IsTrue(q.Take(0, out var first));
        Assert.AreEqual(999, first.Packet.Md.X);
        Assert.IsTrue(q.Take(0, out var click));
        Assert.AreEqual(WM.WM_LBUTTONDOWN, click.Packet.Md.dwFlags);
        Assert.IsTrue(q.Take(0, out var last));
        Assert.AreEqual(3000, last.Packet.Md.X);
        Assert.IsTrue(q.Take(0, out var up));
        Assert.AreEqual(WM.WM_LBUTTONUP, up.Packet.Md.dwFlags);
        Assert.AreEqual(999L, q.Combined);
    }

    [TestMethod]
    public void RelativeMotionPreservesSignedDistanceAndNeverMergesIntoAbsolute()
    {
        var a = Move(100030, -100014);
        var b = Move(-100015, 100004);
        Assert.IsTrue(InputQueue.Merge(a, b));
        Assert.AreEqual(100015, b.Md.X);
        Assert.AreEqual(-100010, b.Md.Y);
        Assert.IsFalse(InputQueue.Merge(b, Move(222)));
        Assert.IsFalse(InputQueue.Merge(b, Move(105000, 100000)));
    }

    [TestMethod]
    public void IndependentPeersRejectReplaysAndHandleWrap()
    {
        var a = new PacketWindow();
        var b = new PacketWindow();
        Assert.IsTrue(a.Accept(101, true));
        Assert.IsTrue(b.Accept(101, true));
        for (int i = 102; i < 6000; ++i) Assert.IsTrue(a.Accept(i, true));
        Assert.IsFalse(a.Accept(101, true));
        Assert.IsFalse(a.Accept(5997, true));
        Assert.IsTrue(b.Accept(int.MaxValue, true));
        Assert.IsTrue(b.Accept(int.MinValue, true));
        Assert.IsFalse(b.Accept(int.MaxValue, true));
    }

    [TestMethod]
    public void LostSessionClearsQueueAndReleasesOnlyHeldStateOnce()
    {
        var q = new InputQueue();
        q.Push(Move(20)); q.Stop();
        Assert.IsFalse(q.Take(0, out _)); Assert.IsFalse(q.Push(Move(9)));
        var held = new HeldInput();
        held.Track(Move(3, flags: WM.WM_LBUTTONDOWN));
        held.Track(Move(3, flags: WM.WM_RBUTTONDOWN));
        held.Track(Move(3, flags: WM.WM_RBUTTONUP));
        held.Track(new DATA { Type = PackageType.Keyboard, Kd = new KEYBDDATA { wVk = 65 } });
        int releases = 0;
        for (int n = 0; n < 2; ++n)
            held.Release(k => { Assert.AreEqual(65, k.wVk); Assert.IsTrue((k.dwFlags & (int)WM.LLKHF.UP) != 0); releases++; },
                m => { Assert.AreEqual(WM.WM_LBUTTONUP, m.dwFlags); releases++; });
        Assert.AreEqual(2, releases);
    }

    [TestMethod]
    public void FailedButtonReleaseDoesNotLeaveAKeyHeld()
    {
        var held = new HeldInput();
        held.Track(Move(1, flags: WM.WM_LBUTTONDOWN));
        held.Track(new DATA { Type = PackageType.Keyboard, Kd = new KEYBDDATA { wVk = 65 } });
        int sent = 0;
        Assert.ThrowsException<AggregateException>(() => held.Release(_ => sent++, _ => throw new IOException()));
        held.Release(_ => sent++, _ => sent++);
        Assert.AreEqual(1, sent);
    }

    [TestMethod]
    public void SharedPeerStateHandlesAKeyAndButtonSplitAcrossConnections()
    {
        var state = new PacketWindow();
        object inbound = new(), outbound = new();
        state.Held.Track(Move(1, flags: WM.WM_LBUTTONDOWN), outbound);
        state.Held.Track(new DATA { Type = PackageType.Keyboard, Kd = new KEYBDDATA { wVk = 65 } }, inbound);
        state.Held.Track(Move(2, flags: WM.WM_LBUTTONUP), outbound);
        Assert.IsFalse(state.Held.OwnedBy(inbound));
        Assert.IsTrue(state.Held.OwnedBy(outbound));
        int ups = 0;
        state.Held.Release(key => { Assert.AreEqual(65, key.wVk); ups++; }, _ => Assert.Fail("Duplicate button up"));
        Assert.AreEqual(1, ups);
        Assert.IsFalse(state.Held.OwnedBy(outbound));
    }

    [TestMethod]
    public void TransferPacingBacksOffAndRecoversWithoutChangingPayload()
    {
        Assert.AreEqual(0, TransferPacing.Gap(false, 500, 80, 41));
        Assert.IsTrue(TransferPacing.Gap(true, 5, 0, 1) < TransferPacing.Gap(true, 80, 8, 50));
        Assert.IsTrue(TransferPacing.Gap(true, 5, 0, 200) > TransferPacing.Gap(true, 80, 8, 50));
        var payload = RandomNumberGenerator.GetBytes(256 * 1024 + 77);
        using var target = new MemoryStream();
        TransferPacing.Write(target, payload, CancellationToken.None);
        CollectionAssert.AreEqual(payload, target.ToArray());
        Assert.ThrowsException<OperationCanceledException>(() => TransferPacing.Write(target, payload, new CancellationToken(true)));
    }

    [TestMethod]
    public void RapidCopiesUseOneSlotAndLeaveRoomForButtonUp()
    {
        var q = new InputQueue(2);
        var copy = new DATA { Type = PackageType.ClipboardText };
        for (int i = 0; i < 2000; ++i) Assert.IsTrue(q.Push(copy, BitConverter.GetBytes(i)));
        Assert.IsTrue(q.Push(Move(9, flags: WM.WM_LBUTTONUP)));
        Assert.IsTrue(q.Take(0, out var item));
        Assert.AreEqual(1999, BitConverter.ToInt32(item.Inline));
        Assert.IsTrue(q.Take(0, out var up));
        Assert.AreEqual(WM.WM_LBUTTONUP, up.Packet.Md.dwFlags);
    }

    [TestMethod]
    public void ClipboardFingerprintDistinguishesCaseAndEmbeddedNulls()
    {
        string body = new string('x', 200000);
        Assert.AreEqual(64, Clipboard.TextKey(body).Length);
        Assert.AreNotEqual(Clipboard.TextKey(body + "\0a"), Clipboard.TextKey(body + "\0A"));
        Assert.AreNotEqual(Clipboard.TextKey(body), Clipboard.TextKey(body + "\0"));
    }

    [TestMethod]
    public void ClipboardFramingKeepsBoundaryAndFinalByte()
    {
        var payload = RandomNumberGenerator.GetBytes(Clipboard.InlineLimit - 1);
        var frames = Clipboard.InlineFrames(payload, true, (ID)8).ToArray();
        Assert.AreEqual(65, frames.Length);
        Assert.AreEqual(PackageType.ClipboardDataEnd, frames.Last().Type);
        var data = frames.SkipLast(1).SelectMany(p => p.Bytes.Skip(16)).ToArray();
        CollectionAssert.AreEqual(payload, data.Take(payload.Length).ToArray());
        Assert.AreEqual((byte)0, data.Last());
    }

    [TestMethod]
    public void ClipboardHelperRejectsNonlocalSelections()
    {
        Assert.IsFalse(LocalSelection.Valid(new[] { @"\\example.invalid\share\file" }));
        Assert.IsFalse(LocalSelection.Valid(new[] { @"\\?\C:\secret.txt" }));
        Assert.IsFalse(LocalSelection.Valid(new[] { @"X:relative" }));
        Assert.IsFalse(LocalSelection.Valid(new[] { @"C:\local.txt:stream" }));
        Assert.IsTrue(LocalSelection.Valid(new[] { Path.Combine(Path.GetTempPath(), "example.txt") }));
    }

    [TestMethod]
    public void OnlyFreshAuthenticatedPositionsWithinScreenBounds()
    {
        byte[] a = RandomNumberGenerator.GetBytes(32), b = RandomNumberGenerator.GetBytes(32);
        using var writer = new MotionCodec(a, b);
        using var reader = new MotionCodec(a, b);
        using var wrong = new MotionCodec(b, a);
        byte[] frame = new byte[MotionCodec.Size];
        writer.Seal(frame, MotionCodec.Position, 42, 321, 23);
        byte[] old = frame.ToArray();
        writer.Seal(frame, MotionCodec.Position, 42, 345, 23);
        Assert.IsFalse(wrong.Open(frame, out _, out _, out _));
        frame[18] ^= 1;
        Assert.IsFalse(reader.Open(frame, out _, out _, out _));
        frame[18] ^= 1;
        Assert.IsTrue(reader.Open(frame, out _, out var epoch, out var point));
        Assert.AreEqual(42, epoch);
        Assert.AreEqual(345, point.X);
        Assert.IsFalse(reader.Open(old, out _, out _, out _));
        Assert.IsFalse(reader.Open(frame, out _, out _, out _));
        writer.Seal(frame, MotionCodec.Position, 42, -10, 80);
        Assert.IsFalse(reader.Open(frame, out _, out _, out _));
    }

    [TestMethod]
    public async Task LoopbackRequiresBidirectionalUdpAndFallsBackAfterLoss()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await listener.AcceptSocketAsync();
        byte[] a = RandomNumberGenerator.GetBytes(32), b = RandomNumberGenerator.GetBytes(32);
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var local = new LiteMotion(client.Client, a, b, (_, _) => { });
        using var remote = new LiteMotion(server, b, a, (epoch, point) => result.TrySetResult(point.X + epoch));
        Assert.IsFalse(local.Move(1, default));
        local.Configure(remote.Port); remote.Configure(local.Port);
        for (int i = 0; i < 100 && !(local.Ready && remote.Ready); i++)
        { local.Tick(); remote.Tick(); await Task.Delay(30); }
        Assert.IsTrue(local.Move(4, new MOUSEDATA { X = 396 }));
        Assert.AreEqual(400, await result.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        remote.Dispose();
        await Task.Delay(1150);
        Assert.IsFalse(local.Move(1, default));
    }
}
