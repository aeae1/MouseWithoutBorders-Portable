// Licensed under the MIT license.
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class CursorEdgeTests
{
    [TestMethod]
    public void AllFourEdgesPreserveTheCrossingLine()
    {
        var monitor = new Rectangle(0, 0, 1920, 1080);
        foreach (int n in new[] { 4, 16 })
        {
            for (int y = 0; y < 1080; y++)
            {
                Assert.AreEqual(new Point(n, y), CursorEdge.Inset(monitor, new Point(0, y), n));
                Assert.AreEqual(new Point(1919 - n, y), CursorEdge.Inset(monitor, new Point(1919, y), n));
            }

            // The four corners above take the horizontal path in MachineStuff.
            for (int x = 1; x < 1919; x++)
            {
                Assert.AreEqual(new Point(x, n), CursorEdge.Inset(monitor, new Point(x, 0), n));
                Assert.AreEqual(new Point(x, 1079 - n), CursorEdge.Inset(monitor, new Point(x, 1079), n));
            }
        }
    }

    [TestMethod]
    public void NearestEdgeUsesMonitorCoordinatesAndClampsOvershoot()
    {
        var monitor = new Rectangle(-1920, -200, 1920, 1080);
        Assert.AreEqual(new Point(-1916, 127), CursorEdge.Inset(monitor, new Point(-1922, 127), 4));
        Assert.AreEqual(new Point(-17, -51), CursorEdge.Inset(monitor, new Point(1, -51), 16));
        Assert.AreEqual(new Point(-512, -196), CursorEdge.Inset(monitor, new Point(-512, -203), 4));
        Assert.AreEqual(new Point(-513, 863), CursorEdge.Inset(monitor, new Point(-513, 881), 16));
        Assert.AreEqual(new Point(-5, 879), CursorEdge.Inset(monitor, new Point(2, 881), 4));
    }

    [TestMethod]
    public void EdgeDetectionAllowsOnlyOnePixelOfRounding()
    {
        var monitor = new Rectangle(-1920, -200, 1920, 1080);
        for (int delta = -2; delta <= 2; delta++)
        {
            bool expected = Math.Abs(delta) <= 1;
            Assert.AreEqual(expected, CursorEdge.Near(monitor, new Point(-1920 + delta, 400)));
            Assert.AreEqual(expected, CursorEdge.Near(monitor, new Point(-1 + delta, 400)));
            Assert.AreEqual(expected, CursorEdge.Near(monitor, new Point(-525, -200 + delta)));
            Assert.AreEqual(expected, CursorEdge.Near(monitor, new Point(-525, 879 + delta)));
        }
        Assert.IsFalse(CursorEdge.Near(monitor, new Point(-960, 340)));
        Assert.IsFalse(CursorEdge.Near(monitor, new Point(-1920, int.MaxValue)));
        Assert.IsFalse(CursorEdge.Near(monitor, new Point(int.MinValue, -200)));
    }

    [TestMethod]
    public void TinyScreensAndBadBoundsDoNotSendTheMouseAcrossTheDesktop()
    {
        var point = new Point(37, 42);
        foreach (Rectangle bad in new[] { Rectangle.Empty, new Rectangle(10, 20, -1, 60), new Rectangle(int.MaxValue, 0, 2, 20) })
        {
            Assert.AreEqual(point, CursorEdge.Inset(bad, point, 16));
            Assert.IsFalse(CursorEdge.Near(bad, point));
        }
        Assert.AreEqual(point, CursorEdge.Inset(new Rectangle(37, 42, 1, 1), point, 16));
        var tiny = new Rectangle(37, 42, 5, 3);
        Assert.AreEqual(new Point(39, 42), CursorEdge.Inset(tiny, point, int.MaxValue));
        Assert.AreEqual(new Point(39, 43), CursorEdge.Inset(tiny, new Point(39, 44), 16));
        Assert.AreEqual(point, CursorEdge.Inset(tiny, point, -1));
    }
}
