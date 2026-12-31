// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class EdgeModifierKeysTests
{
    [TestMethod]
    public void OnlyFirstPressAndLastReleaseChangeEachModifier()
    {
        foreach (var (first, second, mask) in new[]
        {
            (VK.LCONTROL, VK.RCONTROL, 1), (VK.RCONTROL, VK.LCONTROL, 1),
            (VK.LSHIFT, VK.RSHIFT, 2), (VK.RSHIFT, VK.LSHIFT, 2),
        })
        {
            var keys = new InputHook.EdgeModifierKeys();
            Assert.IsFalse(keys.Set(first, false));
            Assert.IsTrue(keys.Set(first, true));
            Assert.AreEqual(mask, keys.Mask);
            Assert.IsFalse(keys.Set(first, true));
            Assert.IsFalse(keys.Set(second, true));
            Assert.IsFalse(keys.Set(first, false));
            Assert.IsFalse(keys.Set(first, false));
            Assert.AreEqual(mask, keys.Mask);
            Assert.IsTrue(keys.Set(second, false));
            Assert.AreEqual(0, keys.Mask);
        }
    }

    [TestMethod]
    public void ControlOnlyResetPreservesBothShiftKeysAndFullResetClearsAllSides()
    {
        var keys = new InputHook.EdgeModifierKeys();
        foreach (var key in new[] { VK.LSHIFT, VK.LCONTROL, VK.RSHIFT, VK.RCONTROL }) keys.Set(key, true);
        Assert.AreEqual(3, keys.Mask);
        Assert.IsFalse(keys.Set(VK.LMENU, true));
        Assert.IsTrue(keys.Reset(controlOnly: true));
        Assert.IsFalse(keys.Set(VK.RCONTROL, false));
        Assert.IsFalse(keys.Reset(controlOnly: true));
        Assert.AreEqual(2, keys.Mask);
        Assert.IsFalse(keys.Set(VK.RSHIFT, false));
        Assert.AreEqual(2, keys.Mask);
        Assert.IsTrue(keys.Set(VK.LCONTROL, true));
        Assert.AreEqual(3, keys.Mask);
        Assert.IsTrue(keys.Reset());
        Assert.AreEqual(0, keys.Mask);
        Assert.IsFalse(keys.Reset());
        Assert.IsFalse(keys.Set(VK.LSHIFT, false));
        Assert.IsFalse(keys.Set(VK.LCONTROL, false));
    }

    [TestMethod]
    public void HookStateChangesDoNotAllocate()
    {
        var keys = new InputHook.EdgeModifierKeys();
        int Cycle()
        {
            keys.Set(VK.LCONTROL, true);
            keys.Set(VK.RSHIFT, true);
            int held = keys.Mask;
            keys.Set(VK.LCONTROL, false);
            keys.Set(VK.RSHIFT, false);
            return held;
        }
        Assert.AreEqual(3, Cycle());
        int total = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; i++) total += Cycle();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(4096 * 3, total);
        Assert.AreEqual(0L, allocated);
    }
}
