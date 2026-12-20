// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class RemoteDragTests
{
    private readonly RemoteDrag drag = new(new object());
    private readonly HeldInput held = new();

    private static DATA Probe(uint destination = 12) => new()
    {
        Type = PackageType.ExplorerDragDrop, Des = (ID)22, Src = (ID)destination,
        Machine1 = (ID)1234, Machine4 = (ID)DragDrop.ReturnDragMarker
    };

    private static DATA Mouse(int message = WM.WM_LBUTTONDOWN) =>
        new() { Type = PackageType.Mouse, Md = new MOUSEDATA { dwFlags = message } };

    [TestCleanup]
    public void Cleanup() => drag.Interrupt();

    [TestMethod]
    public void HideMouseDefersOnlyTheLeftButtonUntilTheHelperCapturesTheSelection()
    {
        var events = new List<string>();
        held.Track(Mouse());
        held.Track(Mouse(WM.WM_RBUTTONDOWN));
        held.Track(new DATA { Type = PackageType.Keyboard, Kd = new KEYBDDATA { wVk = 65 } });
        var request = Probe();
        drag.Arm(request, 100);
        request.Src = (ID)99; // The reader may reuse its packet after arming.
        int ticket = drag.Begin(held, 101, hide => events.Add(hide ? "left up and hide" : "left up"));
        Assert.AreNotEqual(0, ticket);
        Assert.IsFalse(held.LeftDown);
        held.Release(key =>
        {
            Assert.AreEqual(65, key.wVk);
            Assert.IsTrue((key.dwFlags & (int)WM.LLKHF.UP) != 0);
            events.Add("key up");
        }, button =>
        {
            Assert.AreEqual(WM.WM_RBUTTONUP, button.dwFlags);
            events.Add("right up");
        });
        CollectionAssert.AreEqual(new[] { "right up", "key up" }, events);
        var captured = RemoteDrag.Capture(ticket);
        Assert.IsNotNull(captured);
        Assert.AreEqual((ID)12, captured.Src);
        Assert.AreEqual((ID)1234, captured.Machine1);
        Assert.AreEqual((ID)DragDrop.ReturnDragMarker, captured.Machine4);
        Assert.IsNull(RemoteDrag.Capture(ticket));
        drag.Complete(ticket, true); // The delayed timeout wakes after success.
        held.Release(_ => Assert.Fail(), _ => Assert.Fail());
        CollectionAssert.AreEqual(new[] { "right up", "key up", "left up and hide" }, events);
    }

    [TestMethod]
    public void OrdinarySwitchExpiredProbeOrReleasedButtonCannotStartACapture()
    {
        held.Track(Mouse());
        Assert.AreEqual(0, drag.Begin(held, 1, _ => Assert.Fail()));
        drag.Arm(Probe(), 100);
        Assert.AreEqual(0, drag.Begin(held, 1101, _ => Assert.Fail()));
        Assert.IsTrue(held.LeftDown);

        drag.Arm(Probe(), 1200);
        held.Track(Mouse(WM.WM_LBUTTONUP));
        Assert.AreEqual(0, drag.Begin(held, 1201, _ => Assert.Fail()));
        held.Track(Mouse());
        Assert.AreEqual(0, drag.Begin(held, 1202, _ => Assert.Fail()));
        drag.Arm(Probe(), 1300);
        drag.Interrupt();
        Assert.AreEqual(0, drag.Begin(held, 1301, _ => Assert.Fail()));
        Assert.IsTrue(held.LeftDown);
    }

    [TestMethod]
    public void DuplicateProbeAndHideCannotEraseOrRedirectAnActiveCapture()
    {
        int released = 0;
        held.Track(Mouse());
        drag.Arm(Probe(), 10);
        int ticket = drag.Begin(held, 11, _ => released++);
        Assert.AreNotEqual(0, ticket);
        drag.Arm(Probe(42), 12);
        Assert.AreEqual(0, drag.Begin(held, 13, _ => Assert.Fail()));
        Assert.AreEqual(0, released);
        var captured = RemoteDrag.Capture(ticket);
        Assert.IsNotNull(captured);
        Assert.AreEqual((ID)12, captured.Src);
        Assert.AreEqual(1, released);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TimeoutOrInterruptReleasesExactlyOnceAndPreservesAFreshPress(bool timeout)
    {
        var released = new List<bool>();
        held.Track(Mouse());
        drag.Arm(Probe(), 100);
        int old = drag.Begin(held, 101, released.Add);
        Assert.AreNotEqual(0, old);
        if (timeout) drag.Complete(old, true);
        else drag.Interrupt();
        CollectionAssert.AreEqual(new[] { timeout }, released);

        held.Track(Mouse());
        Assert.IsNull(RemoteDrag.Capture(old));
        Assert.IsTrue(held.LeftDown);
        drag.Arm(Probe(42), 800);
        int next = drag.Begin(held, 801, released.Add);
        Assert.AreNotEqual(0, next);
        Assert.AreNotEqual(old, next);
        drag.Complete(old, true);
        Assert.IsNull(RemoteDrag.Capture(old));
        Assert.AreEqual(1, released.Count);
        var captured = RemoteDrag.Capture(next);
        Assert.IsNotNull(captured);
        Assert.AreEqual((ID)42, captured.Src);
        CollectionAssert.AreEqual(new[] { timeout, true }, released);
    }

    [TestMethod]
    public void FreshLocalPressCannotBeReleasedByTheOldHelper()
    {
        held.Track(Mouse());
        drag.Arm(Probe(), 100);
        int old = drag.Begin(held, 101, _ => Assert.Fail("Previous helper released a new click."));
        Assert.AreNotEqual(0, old);
        RemoteDrag.NewPress();
        Assert.IsNull(RemoteDrag.Capture(old));
        Assert.IsFalse(drag.Capturing);
    }

    [TestMethod]
    public void OnlyDisconnectingTheOwningSocketEndsTheNativeDrag()
    {
        var owner = new object();
        int released = 0;
        held.Track(Mouse());
        drag.Arm(Probe(), 100, owner);
        int old = drag.Begin(held, 101, hide => { Assert.IsFalse(hide); released++; });
        drag.Disconnect(new object());
        Assert.IsTrue(drag.Capturing);
        drag.Disconnect(owner);
        Assert.AreEqual(1, released);
        Assert.IsNull(RemoteDrag.Capture(old));
    }

    [TestMethod]
    public void ASecondPeerKeepsItsOwnButtonAndCannotTakeOverTheHelper()
    {
        var second = new RemoteDrag(new object());
        var otherButtons = new HeldInput();
        try
        {
            held.Track(Mouse());
            drag.Arm(Probe(), 100);
            int ticket = drag.Begin(held, 101, _ => { });
            Assert.AreNotEqual(0, ticket);
            otherButtons.Track(Mouse());
            second.Arm(Probe(42), 105);
            Assert.AreEqual(0, second.Begin(otherButtons, 106, _ => Assert.Fail()));
            Assert.IsTrue(otherButtons.LeftDown);
            second.Interrupt();
            Assert.IsNotNull(RemoteDrag.Capture(ticket));
            second.Arm(Probe(42), 109);
            int next = second.Begin(otherButtons, 110, _ => { });
            Assert.AreNotEqual(0, next);
            Assert.IsNull(RemoteDrag.Capture(ticket));
            Assert.IsNotNull(RemoteDrag.Capture(next));
        }
        finally { second.Interrupt(); }
    }
}
