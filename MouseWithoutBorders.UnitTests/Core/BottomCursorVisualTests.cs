// Licensed under the MIT license.
using System.Diagnostics;
using System.Runtime.InteropServices;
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
        int side = Visible(new Point(bounds.Right - 1, bounds.Height / 2));
        string measurement = $"Primary {bounds}, arrow {bitmap.Size}, hotspot {hot}, opaque-background changed pixels {changed.Count}" +
            $"\n1.4.3 top {top} visible pixels {before}\nBottom {bottom} visible pixels {after}\nRight edge visible pixels {side}\n";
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

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr WindowFromPoint(Point point);

    [STATestMethod]
    public void BottomRowCoverBlanksAndReleasesWithoutPointerMotion()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        // Cursor.Current is specific to the calling input queue. Check the
        // desktop cursor and window actually under the pointer as well.
        static NativeMethods.CURSORINFO DesktopCursor()
        {
            var info = new NativeMethods.CURSORINFO { cbSize = Marshal.SizeOf<NativeMethods.CURSORINFO>() };
            Assert.IsTrue(NativeMethods.GetCursorInfo(ref info));
            return info;
        }

        var bounds = Screen.PrimaryScreen!.Bounds;
        var previous = Cursor.Position;
        var results = new List<string>();
        var failures = new List<string>();
        try
        {
            using var dot = new FormDot();
            // The real helper creates this handle at startup and asks for
            // activation on a handoff (Program.Run, FormHelper.SetForeGround).
            var window = dot.Handle;
            var blank = dot.Cursor.Handle;
            var appearance = new Dictionary<IntPtr, bool>();
            bool Transparent(IntPtr handle)
            {
                if (handle == blank) return true;
                if (handle == IntPtr.Zero) return false;
                if (appearance.TryGetValue(handle, out bool clear)) return clear;
                using var cursor = new Cursor(handle);
                using var bitmap = new Bitmap(cursor.Size.Width, cursor.Size.Height, PixelFormat.Format24bppRgb);
                foreach (var background in new[] { Color.White, Color.Black })
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.Clear(background);
                        cursor.Draw(graphics, new Rectangle(Point.Empty, bitmap.Size));
                    }
                    for (int y = 0; y < bitmap.Height; ++y)
                    for (int x = 0; x < bitmap.Width; ++x)
                        if (bitmap.GetPixel(x, y).ToArgb() != background.ToArgb()) return appearance[handle] = false;
                }
                return appearance[handle] = true;
            }
            bool Covered(Point point)
            {
                // A virtual console with no physical mouse may report a
                // hidden system pointer (flags=0) and no global HCURSOR.
                // Always require the correct local cursor AND hit target.
                var info = DesktopCursor();
                return WindowFromPoint(point) == window && Cursor.Current?.Handle == blank &&
                    (info.flags == 0 || info.flags == 2 || (info.flags == 1 && Transparent(info.hCursor)));
            }
            foreach (var point in new[] { new Point(bounds.Width / 2, 4),
                new Point(bounds.Right - 1, bounds.Height / 2), new Point(bounds.Width / 2, bounds.Bottom - 1) })
            {
                bool bottom = point.Y == bounds.Bottom - 1;
                int repeats = bottom ? 16 : 4;
                for (int i = 0; i < repeats; ++i)
                {
                    Cursor.Position = new Point(bounds.Width / 3, bounds.Height / 2);
                    Application.DoEvents();
                    Cursor.Position = point;
                    if ((i & 1) == 0) Application.DoEvents();
                    var before = DesktopCursor();
                    var timer = Stopwatch.StartNew();
                    dot.ShowAt(point);
                    if (NativeMethods.GetForegroundWindow() != window)
                    {
                        dot.Activate();
                        NativeMethods.SetForegroundWindow(window);
                    }
                    Application.DoEvents();
                    bool own = WindowFromPoint(point) == window;
                    bool immediate = Covered(point);
                    bool ready = SpinWait.SpinUntil(() =>
                    {
                        Application.DoEvents();
                        return Covered(point);
                    }, 200);
                    long elapsed = timer.ElapsedMilliseconds;
                    System.Threading.Thread.Sleep(20);
                    Application.DoEvents();
                    bool held = Covered(point);
                    var after = DesktopCursor();
                    var line = $"{point} test={i} before={before.flags}/{before.hCursor} during={after.flags}/{after.hCursor} blank={blank} initiallyOwned={own} immediate={immediate} ready={ready} ms={elapsed} held={held} active={NativeMethods.GetForegroundWindow() == window} current={Cursor.Current?.Handle == blank}";
                    Assert.AreEqual(point, Cursor.Position);
                    Assert.IsTrue(dot.Bounds.Contains(point));
                    dot.Hide();
                    bool released = SpinWait.SpinUntil(() =>
                    {
                        Application.DoEvents();
                        var info = DesktopCursor();
                        return Cursor.Current?.Handle != blank && WindowFromPoint(point) != window &&
                            (info.flags != 1 || info.hCursor != blank) && (before.flags != 1 || info.flags == 1);
                    }, 200);
                    line += $" released={released}";
                    results.Add(line);
                    if ((bottom || point.Y == 4) && (!ready || !held || !released)) failures.Add(line);
                    Assert.AreEqual(point, Cursor.Position);
                }
            }
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            Cursor.Position = previous;
            if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string temp)
                File.WriteAllLines(Path.Combine(temp, "mwb-settings-stage-cursor-cover.txt"), results);
        }
    }
}
