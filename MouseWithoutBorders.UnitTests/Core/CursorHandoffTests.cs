// Licensed under the MIT license.
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class CursorHandoffTests
{
    [TestMethod]
    public void HandoffPreservesTheRelativeMotionOriginAndHideDisabledPosition()
    {
        var primary = new MyRectangle { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        Assert.AreEqual(new Point(960, 4), Common.CursorParkingPoint(primary, hide: true));
        Assert.AreEqual(new Point(960, 540), Common.CursorParkingPoint(primary, hide: false));

        var offset = new MyRectangle { Left = -1919, Top = -100, Right = 0, Bottom = 979 };
        Assert.AreEqual(new Point(-960, 4), Common.CursorParkingPoint(offset, hide: true));
        Assert.AreEqual(new Point(-960, 439), Common.CursorParkingPoint(offset, hide: false));
    }

    [STATestMethod]
    public void HelperCentersBeforeShowAndReusesOneAlmostInvisibleWindow()
    {
        using var dot = new FormDot();
        IntPtr window = dot.Handle;
        IntPtr cursor = dot.Cursor.Handle;
        Assert.IsTrue(dot.TopMost);
        Assert.IsFalse(dot.ShowInTaskbar);
        Assert.AreEqual(1, (int)(255 * dot.Opacity));
        foreach (Point center in new[] { new Point(960, 4), new Point(-960, 4), new Point(1920, 4) })
        {
            dot.SetPosition(center);
            Assert.AreEqual(new Rectangle(center.X - 2, center.Y - 2, 4, 4), dot.Bounds);
            Assert.AreEqual(window, dot.Handle);
            Assert.AreEqual(cursor, dot.Cursor.Handle);
            Assert.IsFalse(dot.Visible);
        }
    }

    [STATestMethod]
    public void NativeHandoffCursorPreservesEveryBackgroundPixel()
    {
        using var dot = new FormDot();
        var cursor = dot.Cursor;
        using var canvas = new Bitmap(cursor.Size.Width, cursor.Size.Height, PixelFormat.Format24bppRgb);
        foreach (Color background in new[] { Color.Black, Color.White, Color.FromArgb(46, 139, 87) })
        {
            using (var graphics = Graphics.FromImage(canvas))
            {
                graphics.Clear(background);
                cursor.Draw(graphics, new Rectangle(Point.Empty, canvas.Size));
            }

            for (int y = 0; y < canvas.Height; y++)
            {
                for (int x = 0; x < canvas.Width; x++)
                {
                    Assert.AreEqual(background.ToArgb(), canvas.GetPixel(x, y).ToArgb(), $"Changed pixel at {x}, {y}.");
                }
            }
        }
    }
}
