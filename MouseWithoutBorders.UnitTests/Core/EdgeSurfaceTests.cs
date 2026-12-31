// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeSurfaceTests
{
    private static readonly Size Frame = new(EdgeLook.Default.Depth + 2, EdgeLook.Default.Length + 4);

    private static readonly Rectangle Bounds = new(Point.Empty, Frame);

    private static void Paint(Graphics graphics, EdgeLook look, float pressure, float opacity)
    {
        graphics.Clear(Color.Transparent);
        EdgeEffectArt.Draw(graphics, new PointF(0, Frame.Height / 2), "Left", look,
            pressure, .7f, .5f, opacity);
    }

    [STATestMethod]
    public void ReusedSurfaceMatchesFreshDrawingAndClearsOldPixels()
    {
        using var overlay = new EdgeOverlay();
        using var surface = new EdgeSurface(Frame);
        using var expected = new Bitmap(Frame.Width, Frame.Height, PixelFormat.Format32bppPArgb);
        foreach (var style in Enum.GetValues<EdgeStyle>())
        foreach (float alpha in new[] { 1f, .35f, 0f })
        {
            var look = EdgeLook.Default with { Style = style };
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

    [STATestMethod]
    public void CompareWindowsEdgeRenderingPaths()
    {
        // Both paths draw identical frames to the same hidden layered HWND.
        // Report costs, without a noisy timing threshold on shared runners.
        using var overlay = new EdgeOverlay();
        var handle = overlay.Handle;
        using var surface = new EdgeSurface(Frame);
        using var image = new Bitmap(Frame.Width, Frame.Height, PixelFormat.Format32bppPArgb);
        var look = EdgeLook.Default;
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
                    Paint(graphics, look, pressure, 1f);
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
        for (int mode = 0; mode < 2; mode++)
        {
            Assert.AreEqual(count * batches, draw[mode].Count);
            var total = draw[mode].Order().ToArray();
            int n = total.Length;
            lines.Add($"{(mode == 0 ? "Copy" : "Reuse")}: median draw + present {total[n / 2]:F1} us, " +
                $"p95 {total[95 * n / 100]:F1} us, median present {present[mode].Order().ElementAt(n / 2):F1} us, " +
                $"median managed bytes/frame {bytes[mode].Order().ElementAt(n / 2)}");
        }
        Console.WriteLine(string.Join(Environment.NewLine, lines));
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string dir &&
            Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") != null)
            File.WriteAllLines(Path.Combine(dir, "mwb-settings-stage-edge-render.txt"), lines);
    }
}
