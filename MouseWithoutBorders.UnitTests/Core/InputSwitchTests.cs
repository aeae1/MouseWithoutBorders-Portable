// Licensed under the MIT license.
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class InputSwitchTests
{
    [TestMethod]
    public void OnlyOurOwnInjectionBypassesTheInputHooks()
    {
        Assert.IsTrue(InputHook.IsOwnInput(InputHook.InjectionTag));
        Assert.IsFalse(InputHook.IsOwnInput(IntPtr.Zero));
        Assert.IsFalse(InputHook.IsOwnInput(new IntPtr(-1)));
    }

    [TestMethod]
    public void ImmediateButtonOrWheelAfterASwitchUsesTheNewCursorPosition()
    {
        foreach (int action in new[] { WM.WM_LBUTTONDOWN, WM.WM_LBUTTONUP, WM.WM_MOUSEWHEEL, WM.WM_XBUTTONDOWN })
        {
            var click = new DATA { Type = PackageType.Mouse, Des = (ID)7,
                Md = new MOUSEDATA { X = 8, Y = 46550, dwFlags = action, WheelDelta = 1 } };
            var move = Event.InitialPosition(click);
            Assert.IsNotNull(move);
            Assert.AreEqual(click.Des, move.Des);
            Assert.AreEqual(8, move.Md.X);
            Assert.AreEqual(46550, move.Md.Y);
            Assert.AreEqual(0, move.Md.WheelDelta);
            Assert.AreEqual(WM.WM_MOUSEMOVE, move.Md.dwFlags);
            Assert.AreEqual(action, click.Md.dwFlags);
            Assert.AreEqual(1, click.Md.WheelDelta);
            Assert.IsNull(Event.InitialPosition(move));
        }
    }

    [TestMethod]
    public void HandledShortcutConsumesItsRepeatsAndReleaseButNotAnUnrelatedLetter()
    {
        var latch = new InputHook.ShortcutLatch();
        Assert.IsFalse(latch.Consume('A', false));
        latch.Capture('A');
        for (int repeat = 0; repeat < 40; ++repeat) Assert.IsTrue(latch.Consume('A', false));
        Assert.IsFalse(latch.Consume('Z', false));
        Assert.IsFalse(latch.Consume((int)VK.LCONTROL, true));
        Assert.IsTrue(latch.Consume('A', true));
        Assert.IsFalse(latch.Consume('A', false));
        Assert.IsFalse(latch.Consume('A', true));
    }

    [TestMethod]
    public void SwitchingOutOfBroadcastReleasesOnlyStillHeldKeysAndButtonsInOrder()
    {
        var queue = new InputQueue();
        var held = new HeldInput();
        foreach (int key in new[] { (int)VK.RCONTROL, (int)VK.LMENU, (int)'Z' })
            Assert.IsTrue(queue.Push(new DATA { Type = PackageType.Keyboard, Des = ID.ALL, Kd = new KEYBDDATA { wVk = key } }));
        Assert.IsTrue(queue.Push(new DATA { Type = PackageType.Keyboard, Des = ID.ALL,
            Kd = new KEYBDDATA { wVk = 'Z', dwFlags = (int)WM.LLKHF.UP } }));
        Assert.IsTrue(queue.Push(new DATA { Type = PackageType.Mouse, Des = ID.ALL, Md = new MOUSEDATA { dwFlags = WM.WM_XBUTTONDOWN, WheelDelta = 2 } }));
        Assert.IsTrue(queue.QueueReleases());
        Assert.IsTrue(queue.Push(new DATA { Type = PackageType.Keyboard, Des = (ID)7, Kd = new KEYBDDATA { wVk = 'Q' } }));
        for (int i = 0; i < 5; ++i)
        {
            Assert.IsTrue(queue.Take(0, out var item));
            Assert.IsFalse(item.Reset || item.Release);
            held.Track(item.Packet);
        }
        Assert.IsTrue(queue.Take(0, out var marker));
        Assert.IsTrue(marker.Release);
        Assert.IsFalse(marker.Reset);
        var keys = new List<int>();
        int mouseUps = 0;
        held.Release(key =>
        {
            Assert.IsTrue((key.dwFlags & (int)WM.LLKHF.UP) != 0);
            keys.Add(key.wVk);
        }, button =>
        {
            Assert.AreEqual(WM.WM_XBUTTONUP, button.dwFlags);
            Assert.AreEqual(2, (int)button.WheelDelta);
            mouseUps++;
        });
        CollectionAssert.AreEquivalent(new[] { (int)VK.RCONTROL, (int)VK.LMENU }, keys);
        Assert.AreEqual(1, mouseUps);
        Assert.IsTrue(queue.Take(0, out var next));
        Assert.AreEqual((int)'Q', next.Packet.Kd.wVk);
    }

    [TestMethod]
    public void PriorityReturnSupersedesPendingNormalReleases()
    {
        var queue = new InputQueue(1);
        Assert.IsTrue(queue.QueueReleases());
        Assert.IsFalse(queue.QueueReleases());
        queue.CancelInput(null);
        Assert.IsTrue(queue.Take(0, out var item));
        Assert.IsTrue(item.Reset);
        Assert.IsFalse(queue.Take(0, out _));
    }

    [TestMethod]
    public void LockBroadcastUsesSidedCodesAndUnwindsTheWholeChord()
    {
        var shortcut = new HotkeySettings(false, true, true, false, 'L');
        var chord = InputHook.LockChord(shortcut).ToArray();
        CollectionAssert.AreEqual(new[] { (int)VK.LCONTROL, (int)VK.LMENU, (int)'L', (int)'L', (int)VK.LMENU, (int)VK.LCONTROL },
            chord.Select(key => key.wVk).ToArray());
        Assert.IsTrue(chord.Take(3).All(key => key.dwFlags == 0));
        Assert.IsTrue(chord.Skip(3).All(key => key.dwFlags == (int)WM.LLKHF.UP));
        Assert.AreEqual(VK.LCONTROL, InputSimulation.ShortcutKey((int)VK.CONTROL));
        Assert.AreEqual(VK.LMENU, InputSimulation.ShortcutKey((int)VK.MENU));
        Assert.AreEqual(VK.LSHIFT, InputSimulation.ShortcutKey((int)VK.SHIFT));
        Assert.AreEqual(VK.RCONTROL, InputSimulation.ShortcutKey((int)VK.RCONTROL));
    }

    [TestMethod]
    public void DirectSwitchChecksTheDestinationAndHandsOffInOneDirection()
    {
        ID local = (ID)1, peer = (ID)2;
        bool Connected(ID id) => id == peer;
        Assert.IsTrue(Event.CanSelect(local, local, false, Connected));
        Assert.IsTrue(Event.CanSelect(peer, local, true, Connected));
        Assert.IsFalse(Event.CanSelect(peer, local, false, Connected));
        Assert.IsFalse(Event.CanSelect((ID)3, local, true, Connected));
        Assert.IsFalse(Event.CanSelect(ID.NONE, local, true, Connected));
        Assert.IsFalse(Event.CanSelect(ID.ALL, local, true, Connected));

        int requests = 0;
        var sent = new List<ID>();
        foreach (ID target in new[] { local, peer, ID.ALL, ID.NONE })
            Event.HandoffClipboard(target, local, () => requests++, sent.Add);
        Assert.AreEqual(1, requests);
        CollectionAssert.AreEqual(new[] { peer }, sent);
    }
}
