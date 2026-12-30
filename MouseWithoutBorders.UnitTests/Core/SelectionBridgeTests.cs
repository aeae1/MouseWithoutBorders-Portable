// Licensed under the MIT license.
using System.Drawing;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Session = MouseWithoutBorders.Core.SelectionBridge.Session;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class SelectionBridgeTests
{
    private static LiteLink Stream() => (LiteLink)RuntimeHelpers.GetUninitializedObject(typeof(LiteLink));

    [TestMethod]
    public void GhostRemainsVisibleAtAllFourEdgesAndDoesNotCoverThePointer()
    {
        foreach (var screen in new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(-1280, -550, 1280, 800) })
        foreach (int gap in new[] { 16, 24, 32 })
        foreach (var size in new[] { new Size(194, 30), new Size(150, 100) })
        foreach (int x in new[] { screen.Left, screen.Left + 237, screen.Right - 1 })
        foreach (int y in new[] { screen.Top, screen.Top + 213, screen.Bottom - 1 })
        {
            var point = new Point(x, y);
            var ghost = new Rectangle(SelectionGhost.Place(point, screen, size, gap), size);
            Assert.IsTrue(screen.Contains(ghost));
            Assert.IsFalse(ghost.Contains(point));
        }
    }

    [TestMethod]
    public void NoBroadcastThirdComputerOrStaleSocket()
    {
        ID local = (ID)44, remote = (ID)45;
        foreach (ID from in new[] { local, remote, (ID)46, ID.NONE, ID.ALL })
        foreach (ID to in new[] { local, remote, (ID)46, ID.NONE, ID.ALL })
        {
            bool direct = (from == local && (to == remote || to == (ID)46)) ||
                (to == local && (from == remote || from == (ID)46));
            Assert.AreEqual(direct, SelectionBridge.Direct(from, to, local));
        }
        var link = Stream();
        var s = new Session(link, 44, false, false, 10);
        Assert.IsTrue(s.Matches(link, 44, 1500));
        Assert.IsFalse(s.Matches(Stream(), 44, 11));
        Assert.IsFalse(s.Matches(link, 43, 12));
        Assert.IsFalse(s.Matches(link, 44, 1610));
        Assert.IsFalse(s.Claim(1610));
    }

    [TestMethod]
    public void AcknowledgmentCannotReviveAnEarlyReleaseOrAuthorizeAnotherPress()
    {
        var link = Stream();
        var s = new Session(link, 19, true, false, 0);
        s.Acknowledge(98);
        Assert.IsTrue(s.Claim(1));
        Assert.IsFalse(s.Claim(2));
        Assert.IsFalse(s.Authorize(3, 0, false, out _));
        s.Acknowledge(101);
        Assert.IsFalse(s.Authorize(4, 0, true, out _));
        Assert.IsFalse(s.Matches(link, 19, 5));
        var next = new Session(link, 20, true, false, 5);
        Assert.IsFalse(next.Matches(link, 19, 6));
        Assert.IsTrue(next.Claim(7));
        next.Acknowledge(102);
        Assert.IsTrue(next.Authorize(8, 0, false, out int echo));
        Assert.AreEqual(102, echo);
        Assert.IsFalse(next.Authorize(9, 0, false, out _));
    }

    [TestMethod]
    public void ReceiverRequiresFreshProofAndActualPositionBeforeDropEvenAcrossTickWrap()
    {
        var link = Stream();
        foreach (long start in new long[] { 20, int.MaxValue - 100L, uint.MaxValue - 100L })
        foreach (bool returning in new[] { true, false })
        foreach (bool positioned in new[] { true, false })
        foreach (bool ready in new[] { true, false })
        foreach (int delta in new[] { 150, 500, 501, 31000 })
        foreach (bool validStamp in new[] { true, false })
        {
            var s = new Session(link, 91, returning, returning, start) { Positioned = positioned };
            Assert.IsFalse(s.Source);
            Assert.IsTrue(s.Claim(start));
            int stamp = s.ReadyStamp(start);
            s.ReadyStamp(start + 100);
            if (!validStamp) stamp++;
            bool expected = positioned && ready && delta < 30000 && (returning || (validStamp && delta <= 500));
            Assert.AreEqual(expected, s.Authorize(start + delta, stamp, ready, out _));
            Assert.IsFalse(s.Authorize(start + delta + 1, stamp, true, out _));
        }
    }

    [TestMethod]
    public void FinishSeparatesMotionAndEmergencyResetDiscardsQueuedDrop()
    {
        var tcp = new object();
        var order = new MotionOrder();
        var move = new DATA { Type = PackageType.Mouse, Id = 80, Md = new MOUSEDATA { dwFlags = WM.WM_MOUSEMOVE, X = 20, Y = 5 } };
        var finish = new DATA { Type = PackageType.Hi, Id = 81, Md = new MOUSEDATA { dwFlags = SelectionChannel.Finish } };
        Assert.IsTrue(SelectionChannel.IsFinish(finish));
        Assert.IsFalse(order.Position(tcp, finish.Id, new MOUSEDATA { X = 5000 }, 1));
        Assert.IsFalse(order.Checkpoint(tcp, move, 2, out _));
        Assert.IsFalse(order.Checkpoint(tcp, finish, 3, out _));
        Assert.IsFalse(order.Position(tcp, move.Id, move.Md, 4));
        Assert.IsTrue(order.Position(tcp, finish.Id, move.Md, 5));
        var queue = new InputQueue();
        Assert.IsTrue(queue.Push(move));
        Assert.IsTrue(queue.Push(finish));
        queue.CancelInput(null);
        Assert.IsTrue(queue.Take(0, out var reset));
        Assert.IsTrue(reset.Reset);
        Assert.IsFalse(queue.Take(0, out _));
    }
}
