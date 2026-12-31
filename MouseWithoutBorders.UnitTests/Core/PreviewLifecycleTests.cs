// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Drag = MouseWithoutBorders.Core.DragDrop;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class PreviewLifecycleTests
{
    private ID first, second, oldClipboard, oldDrop, oldDrag, oldDestination, oldNext;
    private string? oldFile;
    private SocketStuff? oldSockets;
    private FrmScreen? oldScreen;
    private static TransferPreviewItem[] Items => [new() { Name = "sample.txt" }];

    [TestInitialize]
    public void Setup()
    {
        oldSockets = Common.Sk;
        oldScreen = Common.MainForm;
        oldClipboard = Clipboard.LastIDWithClipboardData;
        oldFile = Clipboard.LastDragDropFile;
        oldDrop = MachineStuff.dropMachineID;
        oldDestination = MachineStuff.desMachineID;
        oldNext = MachineStuff.newDesMachineID;
        oldDrag = Drag.DragMachine;
        Common.Sk = null;
        Common.MainForm = null;
        MachineStuff.desMachineID = MachineStuff.newDesMachineID = Common.MachineID;
        first = Common.MachineID == (ID)43 ? (ID)44 : (ID)43;
        second = Common.MachineID == (ID)45 ? (ID)46 : (ID)45;
        Drag.ResetDragForTests();
    }

    [TestCleanup]
    public void Restore()
    {
        Drag.ResetDragForTests();
        DragTiming.End("Reset");
        Drag.DragMachine = oldDrag;
        MachineStuff.newDesMachineID = oldNext;
        MachineStuff.desMachineID = oldDestination;
        MachineStuff.dropMachineID = oldDrop;
        Clipboard.LastIDWithClipboardData = oldClipboard;
        Clipboard.LastDragDropFile = oldFile;
        Common.MainForm = oldScreen;
        Common.Sk = oldSockets;
    }

    private static DATA Offer(ID source, int offer) => new()
    {
        Type = PackageType.ClipboardDragDropOperation, Src = source, Des = Common.MachineID,
        Machine2 = (ID)offer, Machine3 = (ID)QueuedFileTransfer.Marker,
    };

    private static Drag.PreviewTicket Begin(ID peer, int offer = 50, bool compact = true)
    {
        Assert.IsTrue(Drag.TryBeginDrop(Offer(peer, offer), Environment.TickCount64, out int id, out var released, compact, out var ticket));
        Assert.IsNull(released);
        Assert.AreEqual(offer, id);
        Assert.IsNotNull(ticket);
        Assert.AreEqual(compact, ticket.Compact);
        Assert.IsTrue(ticket.Current);
        Assert.AreSame(ticket.Timing, DragTiming.Active);
        return ticket;
    }

    [TestMethod]
    public void DetailsAreBoundToOneVisitEvenIfAnOfferReturnsToTheSameScreen()
    {
        var firstVisit = Begin(first);
        Assert.AreSame(firstVisit, Drag.CompactTicket(first, 50));
        Assert.IsNull(Drag.CompactTicket(second, 50));
        Assert.IsNull(Drag.CompactTicket(first, 51));
        using var stop = new CancellationTokenSource();
        Assert.IsFalse(firstVisit.Attach(stop), "A compact offer must never start a legacy request.");
        Assert.IsFalse(Drag.CompactDetails(first, 50, Items, 0, firstVisit));
        Assert.IsFalse(Drag.CompactDetails(first, 50, Items, QueuedFileTransfer.MaxFiles + 1, firstVisit));
        Assert.IsFalse(Drag.CompactDetails(first, 50, [], 1, firstVisit));
        Assert.IsFalse(Drag.CompactDetails(first, 51, Items, 1, firstVisit));
        Assert.IsFalse(Drag.CompactDetails(second, 50, Items, 1, firstVisit));
        Assert.IsFalse(Drag.CompactDetails(first, 50, Items, 1, new object()));
        var returnVisit = Begin(first);
        Assert.IsFalse(firstVisit.Current);
        Assert.IsFalse(Drag.CompactDetails(first, 50, Items, 1, firstVisit));
        Assert.IsTrue(Drag.CompactDetails(first, 50, Items, QueuedFileTransfer.MaxFiles, returnVisit));
        Assert.IsNull(Drag.CompactTicket(first, 50));
        Assert.IsFalse(Drag.CompactDetails(first, 50, Items, 1, returnVisit));
        Assert.IsTrue(Drag.TryReleaseDrop(default, 1, true, out ID peer, out int offer));
        Assert.AreEqual(first, peer);
        Assert.AreEqual(50, offer);
        Assert.IsFalse(returnVisit.Current);
        Assert.IsNull(DragTiming.Active);
    }

    [TestMethod]
    public void LegacyRequestCannotOutliveTheSameOfferOnAnotherPeerOrCancelANewDrop()
    {
        var old = Begin(first, compact: false);
        Assert.IsNull(Drag.CompactTicket(first, 50));
        Assert.IsFalse(Drag.CompactDetails(first, 50, Items, 1, old));
        using var stop = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        Assert.IsTrue(old.Attach(stop));
        Assert.IsFalse(old.Attach(other));
        var replacement = Begin(second, compact: false);
        Assert.IsTrue(stop.IsCancellationRequested);
        Assert.IsFalse(old.Details(Items, 1));
        Assert.IsTrue(replacement.Attach(other));
        old.Detach(stop);
        Assert.IsFalse(old.Attach(other));
        Assert.IsFalse(other.IsCancellationRequested);
        Assert.IsTrue(Drag.TryReleaseDrop(default, 1, true, out ID peer, out int offer));
        Assert.IsTrue(other.IsCancellationRequested);
        Assert.IsFalse(replacement.Details(Items, 1));
        Assert.AreEqual(second, peer);
        Assert.AreEqual(50, offer);
        Assert.IsFalse(Drag.TryReleaseDrop(default, 2, true, out _, out _));
    }

    [TestMethod]
    public void EndOfDragNeverClosesAnAlreadyDetachedWorkerOrStartsALateOne()
    {
        var old = Begin(first, compact: false);
        var stop = new CancellationTokenSource();
        Assert.IsTrue(old.Attach(stop));
        old.Detach(stop);
        stop.Dispose();
        Assert.IsTrue(Drag.TryReleaseDrop(default, 1, true, out _, out _));
        using var delayed = new CancellationTokenSource();
        Assert.IsFalse(old.Attach(delayed));
        Assert.IsFalse(old.Details(Items, 1));
        var next = Begin(second, compact: false);
        Assert.IsTrue(next.Attach(delayed));
        Drag.DragDropStep12(second);
        Assert.IsTrue(delayed.IsCancellationRequested);
        Assert.IsFalse(next.Current);
    }

    [TestMethod]
    public void DisconnectRetiresOnlyTheMatchingPreviewAndFreshOffersCanReconnect()
    {
        var hub = new LiteHub();
        var old = Begin(first, compact: false);
        using var stop = new CancellationTokenSource();
        Assert.IsTrue(old.Attach(stop));
        Drag.SourceDisconnected(hub, second);
        Assert.IsFalse(stop.IsCancellationRequested);
        Drag.SourceDisconnected(hub, first);
        Assert.IsTrue(stop.IsCancellationRequested);
        Assert.IsFalse(old.Current);
        Assert.IsFalse(Drag.TryBeginDrop(Offer(first, 50), 1, out _, out _));
        var current = Begin(first, 51);
        Assert.IsFalse(old.Details(Items, 1));
        Assert.IsTrue(Drag.CompactDetails(first, 51, Items, 1, current));
        Drag.SourceDisconnected(hub, first);
        Assert.IsFalse(current.Current);
        Assert.IsFalse(Drag.TryReleaseDrop(default, 2, true, out _, out _));
        Assert.IsNull(DragTiming.Active);
    }

    [TestMethod]
    public void ThreePcHandoffRetiresOldLegAndPreservesTheSameDrop()
    {
        Drag.SetDragForTests(Common.MachineID, 59, true);
        MachineStuff.dropMachineID = first;
        MachineStuff.newDesMachineID = second;
        var old = DragTiming.Begin(59, true, first, "Compact");
        Drag.ChangeDropMachine();
        Assert.IsFalse(old.Current);
        Assert.AreEqual(second, MachineStuff.dropMachineID);
        var next = DragTiming.For(second);
        Assert.IsNotNull(next);
        Assert.IsTrue(next.Sending);
        Assert.AreEqual(59, next.Offer);
        Drag.SourceDisconnected(new LiteHub(), first);
        Assert.IsTrue(next.Current);
        Drag.OfferAccepted(58);
        Assert.IsTrue(next.Current);
        Assert.IsTrue(Drag.IsDragging);
        Drag.OfferAccepted(59);
        Assert.IsFalse(next.Current);
        Assert.IsFalse(Drag.IsDragging);
    }

    [TestMethod]
    public void ReturningOrHandingOffCancelsOnlyThePendingPreview()
    {
        var old = Begin(first, compact: false);
        using var stop = new CancellationTokenSource();
        Assert.IsTrue(old.Attach(stop));
        MachineStuff.newDesMachineID = second;
        Drag.ChangeDropMachine();
        Assert.IsTrue(stop.IsCancellationRequested);
        Assert.IsFalse(Drag.IsDropping);
        Assert.IsFalse(Drag.WasDragCancelled(first, 50));
        Assert.IsFalse(old.Details(Items, 1));
        var reentry = Begin(first);
        Drag.DragDropStep11();
        Assert.IsFalse(reentry.Current);
        Assert.IsFalse(Drag.CompactDetails(first, 50, Items, 1, reentry));
    }

    [TestMethod]
    public void RepeatedCancelAndReleaseCannotResurrectPreviewOrStealNextDrop()
    {
        for (int i = 1; i <= 128; ++i)
        {
            var current = Begin(first, i);
            if ((i & 1) != 0)
            {
                Assert.IsTrue(Drag.HandleCancelMouse(WM.WM_RBUTTONDOWN, _ => { }, () => { }));
                Assert.IsTrue(Drag.HandleCancelMouse(WM.WM_RBUTTONUP));
                Assert.IsTrue(Drag.HandleCancelMouse(WM.WM_LBUTTONUP));
                Assert.IsTrue(Drag.WasDragCancelled(first, i));
                Assert.IsFalse(Drag.HandleCancelMouse(WM.WM_LBUTTONDOWN));
            }
            else
            {
                Assert.IsTrue(Drag.TryReleaseDrop(default, i, true, out var source, out int id));
                Assert.AreEqual(first, source);
                Assert.AreEqual(i, id);
            }
            Assert.IsFalse(current.Current);
            Assert.IsFalse(Drag.CompactDetails(first, i, Items, 1, current));
            Assert.IsFalse(Drag.TryReleaseDrop(default, i, true, out _, out _));
        }
    }
}
