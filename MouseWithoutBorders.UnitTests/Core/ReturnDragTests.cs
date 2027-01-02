// Licensed under the MIT license.
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Drag = MouseWithoutBorders.Core.DragDrop;
using Drop = MouseWithoutBorders.TransferDropDestination.Drop;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class ReturnDragTests
{
    private ID previousDestination, previousDrag, previousDrop, previousClipboard;
    private ID peer;
    private long now;
    private static readonly Drop Target = new(new Point(-18, 81), (IntPtr)11, (IntPtr)12, 13, "CabinetWClass", "Design");

    [TestInitialize]
    public void Initialize()
    {
        previousDestination = MachineStuff.NewDesMachineID;
        previousDrag = Drag.DragMachine;
        previousDrop = MachineStuff.dropMachineID;
        previousClipboard = Clipboard.LastIDWithClipboardData;
        Drag.ResetDragForTests();
        MachineStuff.NewDesMachineID = Common.MachineID;
        peer = Common.MachineID == (ID)42 ? (ID)43 : (ID)42;
        now = Environment.TickCount64;
    }

    [TestCleanup]
    public void Cleanup()
    {
        Drag.ResetDragForTests();
        MachineStuff.NewDesMachineID = previousDestination;
        Drag.DragMachine = previousDrag;
        MachineStuff.dropMachineID = previousDrop;
        Clipboard.LastIDWithClipboardData = previousClipboard;
    }

    private DATA Probe()
    {
        Assert.IsFalse(Drag.HandleCancelMouse(WM.WM_LBUTTONDOWN));
        Drag.DragMachine = peer;
        Drag.MouseDown = true;
        var request = new DATA { Type = PackageType.ExplorerDragDrop, Src = Common.MachineID, Des = peer };
        Drag.MarkReturnProbe(request, now);
        var decoded = new DATA(request.Bytes);
        Assert.AreNotEqual(ID.NONE, decoded.Machine1);
        Assert.AreEqual((ID)Drag.ReturnDragMarker, decoded.Machine4);
        var answer = new DATA
        {
            Type = PackageType.ClipboardDragDropOperation, Src = peer, Des = Common.MachineID,
            Machine1 = decoded.Machine1, Machine2 = (ID)75, Machine3 = (ID)QueuedFileTransfer.Marker, Machine4 = decoded.Machine4,
        };
        return new DATA(answer.Bytes);
    }

    [TestMethod]
    public void EarlyReleaseUsesOriginalTargetExactlyOnceWithoutStartingAPreview()
    {
        var reply = Probe();
        Drag.MouseDown = false;
        Assert.IsFalse(Drag.TryReleaseDrop(Target, now, false, out _, out _));
        Assert.IsFalse(Drag.TryReleaseDrop(default, now, false, out _, out _));
        Assert.IsTrue(Drag.TryBeginDrop(reply, now + 400, out int offer, out var target));
        Assert.AreEqual(75, offer);
        Assert.AreEqual(Target, target!.Value);
        Assert.IsFalse(Drag.IsDropping);
        Assert.IsFalse(Drag.TryBeginDrop(reply, now + 401, out _, out _));
        Assert.IsFalse(Drag.TryReleaseDrop(Target, now + 402, false, out _, out _));
    }

    [TestMethod]
    public void HookKeepsPhysicalReleasePointAfterButtonStateWasCleared()
    {
        var reply = Probe();
        Drag.MouseDown = false;
        Drag.DragDropStep09(WM.WM_LBUTTONUP, Point.Empty, fromPeer: true);
        Drag.DragDropStep09(WM.WM_LBUTTONUP, Target.Point);
        Assert.IsTrue(Drag.TryBeginDrop(reply, now + 99, out _, out var release));
        Assert.AreEqual(Target.Point, release!.Value.Point);
        Assert.IsFalse(Drag.IsDropping);
    }

    [TestMethod]
    public void NormalReplyWaitsForThePhysicalUpAndIgnoresOtherPeerInput()
    {
        var reply = Probe();
        Assert.IsFalse(Drag.TryReleaseDrop(default, now, true, out _, out _));
        Assert.IsTrue(Drag.TryBeginDrop(reply, now, out _, out var saved));
        Assert.IsNull(saved);
        Assert.IsTrue(Drag.IsIncomingOffer(75));
        Assert.IsFalse(Drag.TryReleaseDrop(default, now, true, out _, out _));
        Assert.IsTrue(Drag.TryReleaseDrop(Target, now, false, out var source, out int offer));
        Assert.AreEqual(peer, source);
        Assert.AreEqual(75, offer);
        Assert.IsFalse(Drag.IsDropping);
        Assert.IsFalse(Drag.TryBeginDrop(reply, now, out _, out _));
    }

    [TestMethod]
    public void NewPressWrongPeerAndAbandonedSwitchCannotClaimARelease()
    {
        var old = Probe();
        Assert.IsFalse(Drag.TryReleaseDrop(Target, now, false, out _, out _));
        var current = Probe();
        Assert.AreNotEqual(current.Machine1, old.Machine1);
        Assert.IsFalse(Drag.TryBeginDrop(old, now, out _, out _));
        var wrong = current.Snapshot();
        wrong.Src = (ID)65;
        Assert.IsFalse(Drag.TryBeginDrop(wrong, now, out _, out _));
        Drag.CancelPendingReturn(wrong.Src);
        Assert.IsTrue(Drag.TryBeginDrop(current, now, out _, out var saved));
        Assert.IsNull(saved);
        Assert.IsTrue(Drag.TryReleaseDrop(Target, now, false, out _, out _));
        var cancelled = Probe();
        Drag.CancelPendingReturn(peer);
        Assert.IsFalse(Drag.TryBeginDrop(cancelled, now, out _, out _));
        var expired = Probe();
        Assert.IsFalse(Drag.TryBeginDrop(expired, now + 10000, out _, out _));
        var away = Probe();
        MachineStuff.NewDesMachineID = peer;
        Assert.IsFalse(Drag.TryBeginDrop(away, now, out _, out _));
        Assert.IsFalse(Drag.IsDropping);
    }

    [TestMethod]
    public void OnlyTheLastRouteFromTheCurrentSourceCanRetireAPreview()
    {
        var previous = Common.Sk;
        var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
        var hub = new LiteHub();
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(SocketStuff).GetField("Hub", hidden)!.SetValue(owner, hub);
        // Exercise the real Detach path without starting sockets or senders.
        var links = (List<LiteLink>)typeof(LiteHub).GetField("links", hidden)!.GetValue(hub)!;
        using var first = new TcpSk(true, null, SocketStatus.Connected, string.Empty) { MachineId = (uint)peer };
        using var second = new TcpSk(false, null, SocketStatus.Connected, string.Empty) { MachineId = (uint)peer };
        var route = new LiteLink(owner, first, new PacketWindow(), 0);
        var standby = new LiteLink(owner, second, route.Received, 0);
        links.Add(route);
        links.Add(standby);
        try
        {
            Common.Sk = owner;
            var reply = Probe();
            Drag.SourceDisconnected(new LiteHub(), peer);
            Drag.SourceDisconnected(hub, (ID)99);
            Assert.IsTrue(Drag.TryBeginDrop(reply, now, out _, out _));
            Clipboard.LastIDWithClipboardData = (ID)99;
            route.Stop();
            Assert.IsTrue(hub.Connected(peer));
            Drag.SourceDisconnected(hub, peer); // A reconnect won before cleanup.
            Drag.SourceDisconnected(new LiteHub(), peer);
            Drag.SourceDisconnected(hub, (ID)99);
            Assert.IsTrue(Drag.IsDropping);

            standby.Stop();
            Assert.IsFalse(Drag.IsDropping);
            Assert.AreEqual((ID)99, Clipboard.LastIDWithClipboardData);
            Assert.IsFalse(Drag.TryReleaseDrop(Target, now, false, out _, out _));
            reply.Machine1 = reply.Machine4 = ID.NONE;
            Assert.IsFalse(Drag.TryBeginDrop(reply, now, out _, out _));
            reply.Machine2 = (ID)76;
            Drag.BeginPeerVisit(new DATA { Src = peer });
            Assert.IsTrue(Drag.TryBeginDrop(reply, now, out _, out _));
            Assert.IsTrue(Drag.TryReleaseDrop(Target, now, true, out var source, out int offer));
            Assert.AreEqual(peer, source);
            Assert.AreEqual(76, offer);
        }
        finally
        {
            Common.Sk = previous;
            hub.Close();
        }
    }

    [TestMethod]
    public void ShutdownDiscardsASavedReleaseWithoutCancellingAnOutgoingDrag()
    {
        var previous = Common.Sk;
        try
        {
            Common.Sk = null;
            var hub = new LiteHub();
            var reply = Probe();
            Assert.IsFalse(Drag.TryReleaseDrop(Target, now, false, out _, out _));
            Drag.SourceDisconnected(hub, peer);
            Assert.IsFalse(Drag.TryBeginDrop(reply, now, out _, out _));
            Drag.SetDragForTests(peer, 75, true);
            Drag.SourceDisconnected(hub, peer);
            Assert.IsTrue(Drag.IsDragging);
            Assert.IsFalse(Drag.WasDragCancelled(peer, 75));
        }
        finally { Common.Sk = previous; }
    }

    [TestMethod]
    public void RightClickAndShortcutCancelAnOfferStillInFlight()
    {
        var first = Probe();
        Assert.IsTrue(Drag.HandleCancelMouse(WM.WM_RBUTTONDOWN));
        Assert.IsTrue(Drag.HandleCancelMouse(WM.WM_RBUTTONUP));
        Assert.IsTrue(Drag.HandleCancelMouse(WM.WM_LBUTTONUP));
        Drag.DragDropStep08_2(first);
        Assert.IsFalse(Drag.IsDropping);
        var second = Probe();
        Assert.IsNull(Drag.CancelForReturn());
        Assert.IsFalse(Drag.TryBeginDrop(second, now, out _, out _));
        Assert.IsFalse(Drag.IsDropping);
    }

    [TestMethod]
    public void UntaggedPeersCanPreviewButCannotConsumeAnEarlyRelease()
    {
        var answer = Probe();
        answer.Machine1 = answer.Machine4 = ID.NONE;
        Assert.IsTrue(Drag.TryBeginDrop(answer, now, out _, out var saved));
        Assert.IsNull(saved);
        Assert.IsTrue(Drag.TryReleaseDrop(Target, now, false, out _, out _));
        Probe();
        Assert.IsFalse(Drag.TryReleaseDrop(Target, now, false, out _, out _));
        Assert.IsFalse(Drag.TryBeginDrop(answer, now, out _, out _));
        Assert.IsFalse(Drag.IsDropping);
        Drag.CancelPendingReturn();
        Drag.BeginPeerVisit(new DATA { Src = peer });
        Assert.IsTrue(Drag.TryBeginDrop(answer, now, out _, out _));
        Assert.IsTrue(Drag.TryReleaseDrop(Target, now, true, out _, out _));
        var third = new DATA { Type = PackageType.ExplorerDragDrop, Src = (ID)65, Des = peer };
        Drag.MarkReturnProbe(third, now);
        Assert.AreEqual(ID.NONE, third.Machine4);
    }
}
