// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class BottomCursorVisualTests
{
    [STATestMethod]
    public void EstimateArrowFootprintAtBothParkingPoints()
    {
        var bounds = Screen.PrimaryScreen!.Bounds;
        var arrow = Cursors.Arrow;
        var hot = arrow.HotSpot;
        var top = new Point(bounds.Left + bounds.Width / 2, 4);
        var bottom = new Point(top.X, bounds.Bottom - 1);
        using var bitmap = new Bitmap(arrow.Size.Width, arrow.Size.Height, PixelFormat.Format24bppRgb);
        var changed = new HashSet<Point>();
        // Use the union so both black and white portions count even in high contrast.
        foreach (var background in new[] { Color.Black, Color.White })
        {
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(background);
                arrow.Draw(graphics, new Rectangle(Point.Empty, bitmap.Size));
            }
            for (int y = 0; y < bitmap.Height; ++y)
            for (int x = 0; x < bitmap.Width; ++x)
            {
                if (bitmap.GetPixel(x, y).ToArgb() != background.ToArgb())
                    changed.Add(new Point(x - hot.X, y - hot.Y));
            }
        }

        int Visible(Point anchor) => changed.Count(p => bounds.Contains(anchor.X + p.X, anchor.Y + p.Y));
        int before = Visible(top), after = Visible(bottom);
        string measurement = $"Primary {bounds}, arrow {bitmap.Size}, hotspot {hot}, opaque-background changed pixels {changed.Count}" +
            $"\n1.4.3 top {top} visible pixels {before}\nBottom {bottom} visible pixels {after}\n";
        Console.WriteLine(measurement);
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string temp)
            File.WriteAllText(Path.Combine(temp, "mwb-settings-stage-cursor-pixels.txt"), measurement);

        Assert.IsTrue(changed.Count > 0, measurement);
        // Some custom pointers have a low hotspot, so the upper edge may clip
        // artwork too. Only require a reduction when the whole arrow fits above.
        if (before == changed.Count && changed.Any(p => p.Y > 0))
            Assert.IsTrue(after < before, measurement);
        if (bounds.Width >= bitmap.Width * 2 && bounds.Height >= bitmap.Height)
            Assert.AreEqual(changed.Count(p => p.Y <= 0), after, measurement);
    }

    [STATestMethod]
    public void BottomRowCoverBlanksAndReleasesWithoutPointerMotion()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        var bounds = Screen.PrimaryScreen!.Bounds;
        var point = new Point(bounds.Left + bounds.Width / 2, bounds.Bottom - 1);
        var previous = Cursor.Position;
        try
        {
            using var dot = new FormDot();
            var blank = dot.Cursor.Handle;
            Cursor.Position = point;
            Application.DoEvents();
            dot.ShowAt(point);
            Application.DoEvents();
            Assert.AreEqual(point, Cursor.Position);
            Assert.IsTrue(dot.Bounds.Contains(point));
            Assert.AreEqual(blank, Cursor.Current?.Handle ?? IntPtr.Zero);
            dot.Hide();
            Application.DoEvents();
            Assert.AreEqual(point, Cursor.Position);
            Assert.AreNotEqual(blank, Cursor.Current?.Handle ?? IntPtr.Zero);
        }
        finally { Cursor.Position = previous; }
    }
}
