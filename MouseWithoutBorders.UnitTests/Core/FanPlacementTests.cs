// Licensed under the MIT license.
using System.Drawing;
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class FanPlacementTests
{
    [TestMethod]
    public void PreviewRemainsVisibleAtAllCornersAndDoesNotCoverTheDropPoint()
    {
        foreach (int dpi in new[] { 96, 120, 144, 168, 192, 240, 288 })
        foreach (var screen in new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(-1920, -800, 1920, 1080) })
        foreach (int x in new[] { screen.Left, screen.Left + 312, screen.Right - 5 })
        foreach (int y in new[] { screen.Top + 1, screen.Top + 456, screen.Bottom - 1 })
        {
            Size size = DragPreviewRendering.SizeAt(dpi);
            var point = new Point(x, y);
            var bounds = new Rectangle(TransferDragVisual.Place(screen, point, size, dpi), size);
            Assert.IsTrue(screen.Contains(bounds), $"{screen} {dpi} {bounds}");
            Assert.IsFalse(bounds.Contains(point));
        }
    }

    [TestMethod]
    public void ShorteningKeepsWholeTextElementsAndTheExtension()
    {
        const string name = "🌅e\u0301家" + " very long project report 07.pdf";
        for (int limit = 1; limit < 24; limit++)
        {
            string shortened = DragPreviewRendering.FitName(name, s => new StringInfo(s).LengthInTextElements <= limit);
            Assert.IsTrue(new StringInfo(shortened).LengthInTextElements <= limit);
            Assert.IsFalse(shortened.Contains("🌅e…", StringComparison.Ordinal));
            Assert.IsFalse(shortened.Contains("…\u0301", StringComparison.Ordinal));
            if (limit >= 12) StringAssert.EndsWith(shortened, "07.pdf");
        }
        Assert.AreEqual(name, DragPreviewRendering.FitName(name, _ => true));
    }

    [TestMethod]
    public void WaitingForShellArtworkStillProducesTheCopyAndCancelCaption()
    {
        using var frame = DragPreviewRendering.Draw(new Image[] { null! }, "files", 0, 144);
        Assert.AreEqual(new Size(312, 237), frame.Size);
        Assert.IsTrue(frame.GetPixel(156, 198).A >= 220);
    }
}
