// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeSurfaceTests
{
    private static readonly Size Frame = new(EdgeLook.Default.Depth + 2, EdgeLook.Default.Length + 4);

    private static readonly Rectangle Bounds = new(Point.Empty, Frame);

    private static void Paint(Graphics graphics, EdgeLook look, float pressure, float opacity, Bitmap? stamp = null)
    {
        graphics.Clear(Color.Transparent);
        EdgeEffectArt.Draw(graphics, new PointF(0, Frame.Height / 2), "Left", look,
            pressure, .7f, .5f, opacity, stamp: stamp);
    }

    [STATestMethod]
    public void ReusedSurfaceMatchesFreshDrawingAndClearsOldPixels()
    {
        using var overlay = new EdgeOverlay();
        using var surface = new EdgeSurface(Frame);
        using var expected = new Bitmap(Frame.Width, Frame.Height, PixelFormat.Format32bppPArgb);
        foreach (var color in new[] { EdgeLook.Default.Color, Color.Black, Color.White, Color.Magenta })
        foreach (float alpha in new[] { 1f, .35f, 0f })
        {
            var look = EdgeLook.Default with { Color = color, Enabled = true };
            using (var graphics = Graphics.FromImage(expected)) Paint(graphics, look, .56f, alpha);
            Paint(surface.Graphics, look, .56f, alpha);
            surface.Present(overlay.Handle, Bounds);
            for (int y = 0; y < Frame.Height; y += 3)
            for (int x = 0; x < Frame.Width; x += 3)
                Assert.AreEqual(expected.GetPixel(x, y).ToArgb(), surface.Pixels.GetPixel(x, y).ToArgb());
        }
        surface.Present(overlay.Handle, new Rectangle(-5, 0, Frame.Width, Frame.Height / 2));
        surface.Present(overlay.Handle, Bounds);
        Assert.IsFalse(overlay.Visible);
        surface.Dispose();
        Assert.ThrowsException<ObjectDisposedException>(() => surface.Present(overlay.Handle, Bounds));
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    [STATestMethod]
    public void RepeatedFramesResizesAndOverlayDisposalReleaseNativeResources()
    {
        using var process = Process.GetCurrentProcess();
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var look = EdgeLook.Default with { Enabled = true };
        (uint Gdi, uint User) Counts() => (GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1));

        void Cycle(bool resize)
        {
            using var overlay = new EdgeOverlay();
            for (int i = 0; i < 20; i++)
            {
                // Alternating horizontal and vertical edges replaces the DIB
                // and its DC. Clipped corners keep the existing allocation.
                string side = resize && i % 2 == 1 ? "Top" : "Left";
                var cue = new EdgeCue(CueKind.Push, side, i % 3 == 0 ? 0 : 32768, i * 5, 50, 0, 50);
                overlay.Render(cue, look, i, screen);
                Assert.IsTrue(overlay.Visible);
            }
            overlay.Render(default, EdgeLook.Default, 0, screen);
            Assert.IsFalse(overlay.Visible);
        }

        // Warm the WinForms and GDI+ caches, then check deterministic
        // disposal without a GC or finalizer pass to hide a leak.
        Cycle(false);
        Cycle(true);
        var before = Counts();
        Assert.IsTrue(before.Gdi > 0 && before.User > 0, "Windows GUI resource counters are unavailable.");
        var counts = new List<string>();
        foreach (bool resize in new[] { false, true })
        {
            for (int i = 0; i < 24; i++) Cycle(resize);
            var after = Counts();
            string summary = $"480 frames across 24 overlay lifetimes (resize={resize}), " +
                $"GDI {before.Gdi} -> {after.Gdi}, USER {before.User} -> {after.User}.";
            Console.WriteLine(summary);
            counts.Add(summary);
            Assert.IsTrue(after.Gdi <= before.Gdi + 6 && after.User <= before.User + 4, summary);
        }
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string dir &&
            Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") != null)
            File.WriteAllLines(Path.Combine(dir, "mwb-settings-stage-edge-handles.txt"), counts);
    }

    [STATestMethod]
    public void CompareWindowsEdgeRenderingPaths()
    {
        // Compare original and optimized paths at identical pressures
        // on the same hidden layered HWND.
        // Report costs, without a noisy timing threshold on shared runners.
        using var overlay = new EdgeOverlay();
        var handle = overlay.Handle;
        using var surface = new EdgeSurface(Frame);
        using var image = new Bitmap(Frame.Width, Frame.Height, PixelFormat.Format32bppPArgb);
        using var reference = EdgeEffectArt.MakeFeather(160);
        var look = EdgeLook.Default with { Enabled = true };
        const int batches = 10, count = 18;
        var draw = new[] { new List<double>(), new List<double>() };
        var present = new[] { new List<double>(), new List<double>() };
        var bytes = new[] { new List<long>(), new List<long>() };
        for (int batch = -1; batch < batches; batch++)
        for (int turn = 0; turn < 2; turn++)
        {
            int mode = (batch + turn) & 1;
            for (int i = 0; i < count; i++)
            {
                float pressure = i / (count - 1f);
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                if (mode == 0)
                {
                    using var graphics = Graphics.FromImage(image);
                    Paint(graphics, look, pressure, 1f, reference);
                }
                else Paint(surface.Graphics, look, pressure, 1f);
                long middle = Stopwatch.GetTimestamp();
                if (mode == 0) LayeredDragWindow.Update(handle, Point.Empty, image);
                else surface.Present(handle, Bounds);
                long end = Stopwatch.GetTimestamp();
                long used = GC.GetAllocatedBytesForCurrentThread() - allocated;
                if (batch == -1) continue;
                bytes[mode].Add(used);
                draw[mode].Add(Stopwatch.GetElapsedTime(start, end).TotalMicroseconds);
                present[mode].Add(Stopwatch.GetElapsedTime(middle, end).TotalMicroseconds);
            }
        }
        var lines = new List<string> { $"Mist, hidden HWND, {Frame}, {count * batches} measured frames each" };
        // Compare the same final frame over black and white to catch
        // changes to either color or transparency from the source mask.
        int peak = 0;
        long sum = 0;
        foreach (var backdrop in new[] { Color.White, Color.Black })
        {
            using var first = Over(image, backdrop);
            using var second = Over(surface.Pixels, backdrop);
            for (int y = 0; y < Frame.Height; y++)
            for (int x = 0; x < Frame.Width; x++)
            {
                var a = first.GetPixel(x, y);
                var b = second.GetPixel(x, y);
                int delta = Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
                peak = Math.Max(peak, delta);
                sum += delta;
            }
        }
        double average = sum / (2.0 * Frame.Width * Frame.Height);
        lines.Add($"Full push on black and white, maximum channel difference per pixel: mean {average:F3}, peak {peak} / 255.");
        Assert.IsTrue(average < 2 && peak < 16, lines.Last());
        static Bitmap Over(Bitmap sample, Color background)
        {
            var frame = new Bitmap(sample.Width, sample.Height);
            using var g = Graphics.FromImage(frame);
            g.Clear(background);
            g.DrawImageUnscaled(sample, 0, 0);
            return frame;
        }
        for (int mode = 0; mode < 2; mode++)
        {
            Assert.AreEqual(count * batches, draw[mode].Count);
            var total = draw[mode].Order().ToArray();
            int n = total.Length;
            lines.Add($"{(mode == 0 ? "160 / copy" : "80 / reuse")}: median draw + present {total[n / 2]:F1} us, " +
                $"p95 {total[95 * n / 100]:F1} us, median present {present[mode].Order().ElementAt(n / 2):F1} us, " +
                $"median managed bytes/frame {bytes[mode].Order().ElementAt(n / 2)}");
        }
        Console.WriteLine(string.Join(Environment.NewLine, lines));
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string dir &&
            Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") != null)
            File.WriteAllLines(Path.Combine(dir, "mwb-settings-stage-edge-render.txt"), lines);
    }
}
