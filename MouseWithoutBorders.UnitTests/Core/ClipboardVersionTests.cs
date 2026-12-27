// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ClipboardVersionTests
{
    [TestMethod]
    public void ReplacementConnectionDoesNotNeedAnySavedSettingsOrTimeOfDay()
    {
        var a = new PacketWindow().Copies;
        var b = new PacketWindow().Copies;
        for (int i = 0; i < 1000; i++)
        {
            Assert.IsTrue(b.Accept(a.Local(71)));
            Assert.IsTrue(a.Accept(b.Local(72)));
        }

        // A replaced its executable while B still had a standby connection.
        // The greeting exchanges a number only. No old offer is reconstructed.
        a = new PacketWindow().Copies;
        a.Synchronize(b.Counter);
        var first = a.Local(71);
        Assert.AreEqual(2001L, first.Counter);
        Assert.IsTrue(b.Accept(first));
        Assert.IsFalse(b.Accept(first));
        var next = b.Local(72);
        Assert.IsTrue(a.Accept(next));
        Assert.IsFalse(b.Accept(first));

        // On full disconnect no state from either side is required.
        a = new PacketWindow().Copies;
        b = new PacketWindow().Copies;
        var fresh = b.Local(72);
        Assert.AreEqual(1L, fresh.Counter);
        Assert.IsTrue(a.Accept(fresh));
    }

    [TestMethod]
    public void OverlappingCopiesAndAStaleGreetingCannotWindBackANewerSelection()
    {
        var a = new ClipboardClock();
        var b = new ClipboardClock();
        long high = 1L << 34;
        a.Synchronize(high);
        b.Synchronize(high);
        var one = a.Local(71);
        var two = b.Local(72);
        Assert.AreEqual(one.Counter, two.Counter);
        Assert.IsTrue(a.Accept(two));
        Assert.IsFalse(b.Accept(one));
        a.Synchronize(3);
        var third = a.Local(71);
        Assert.AreEqual(high + 2, third.Counter);
        Assert.IsTrue(b.Accept(third));
        Assert.IsFalse(a.Accept(two));
        Assert.IsFalse(b.Accept(one));
        Assert.IsFalse(b.Accept(default));
        Assert.IsFalse(a.Accept(new ClipboardVersion(long.MaxValue, 72)));
        Assert.IsTrue(a.Accept(b.Local(72)));
    }

    [TestMethod]
    public void RefuseTruncatedOrAmbiguousMultiFormatCopies()
    {
        string sep = MouseWithoutBorders.Core.Clipboard.TEXT_TYPE_SEP;
        foreach (string wire in new[] { "", "TXTmissing terminator", "TXTcontent" + sep + "RTFincomplete",
            "TXTfirst" + sep + "TXTsecond" + sep, "MW6000001000000000000000000abc",
            "TXTa\0b" + sep, "RTFabc" + sep, "TXT" + sep })
        {
            Assert.ThrowsException<InvalidDataException>(() => ClipboardTextPolicy.Decode(wire));
        }
        Assert.IsTrue(ClipboardTextPolicy.Fits(8_000_000, 800_000, 0));
        Assert.IsFalse(ClipboardTextPolicy.Fits(8_000_001, 1, 0));
        Assert.IsFalse(ClipboardTextPolicy.Fits(8_000_000, 799_999, 2));
    }
}
