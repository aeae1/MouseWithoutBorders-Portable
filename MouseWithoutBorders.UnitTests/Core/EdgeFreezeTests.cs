// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeFreezeTests
{
    private static readonly EdgeLook Glow = EdgeLook.Default with { Enabled = true };
    private static Rectangle Screen => System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
    private static MyRectangle Layout(Rectangle b) => new() { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Bottom };

    [STATestMethod]
    public void AMinuteAtRestKeepsCheckingTheEdgeWithoutRepaintingAndResumesAtTheSameBrightness()
    {
        using var overlay = new EdgeOverlay();
        var screen = Screen;
        var bounds = Layout(screen);
        foreach (bool peer in new[] { false, true })
        foreach (int distance in new[] { 0, 72 })
        {
            var point = new Point(screen.Left + distance, screen.Top + screen.Height / 2);
            bool connected = true;
            int checks = 0;
            var hover = new EdgeHover(() => { checks++; return point; }, (sample, style, _) =>
                connected ? sample.Project(bounds, EdgeMotion.Sides.Left, style.Approach) : null);
            bool Draw(long time, bool moved = false)
            {
                var rest = hover.Update(moved ? new EdgeMotion(point, peer, time) : null, Glow, time);
                if (rest is not { } cue) { overlay.Hide(); return false; }
                return overlay.Render(cue, Glow, time, screen, resting: true, layout: bounds);
            }

            Assert.IsTrue(Draw(100, moved: true));
            point.Y++;
            Assert.IsTrue(Draw(110, moved: true));
            float held = overlay.Phase;
            int repaints = 0;
            for (long time = 120; time <= 60110; time += 10)
                if (Draw(time)) repaints++;
            Assert.AreEqual(0, repaints);
            Assert.IsTrue(overlay.Visible);
            Assert.AreEqual(750, checks);
            Assert.AreEqual(held, overlay.Phase);
            point.Y++;
            Assert.IsTrue(Draw(60120, moved: true));
            Assert.AreEqual(held, overlay.Phase, "No jump in shimmer after a pause.");
            point.Y++;
            Assert.IsTrue(Draw(60130, moved: true));
            Assert.AreNotEqual(held, overlay.Phase);
            Assert.IsFalse(Draw(60140, moved: true), "A duplicate report has no visual effect.");

            connected = false;
            Assert.IsFalse(Draw(60230));
            Assert.IsFalse(overlay.Visible);
            connected = true;
            Assert.IsFalse(Draw(60330), "A stale hint cannot reappear automatically.");
            Assert.IsTrue(Draw(60340, moved: true));
            overlay.Hide();
        }
    }

    [STATestMethod]
    public void RecolorRepositionDisplayReconfigurationAndReentryInvalidateTheRestingImage()
    {
        using var overlay = new EdgeOverlay();
        var screen = Screen;
        var layout = Layout(screen);
        var look = Glow;
        var rest = new EdgeCue(CueKind.Push, "Left", 32768, 0, 0, 100, 150) { ApproachPx = 50 };
        bool Draw() => overlay.Render(rest, look, 100, screen, resting: true, layout: layout);
        Assert.IsTrue(Draw());
        Assert.IsFalse(Draw());
        look = look with { Color = Color.Purple };
        Assert.IsTrue(Draw());
        Assert.IsFalse(Draw());
        rest = rest with { ApproachPx = 49 };
        Assert.IsTrue(Draw());
        rest = rest with { Side = "Top" };
        Assert.IsTrue(Draw());
        layout = Layout(screen); // A changed monitor layout with identical outer bounds.
        Assert.IsTrue(Draw());
        Assert.IsFalse(Draw());
        screen = Rectangle.Inflate(screen, -1, -1);
        Assert.IsTrue(Draw());
        look = look with { Enabled = false };
        Assert.IsFalse(Draw());
        Assert.IsFalse(overlay.Visible);
        look = look with { Enabled = true };
        Assert.IsTrue(Draw());
        overlay.Hide();
        Assert.IsTrue(Draw());
    }

    [STATestMethod]
    public void AClippedPointerStillAnimatesPressureAndArrivalThenSettlesExactlyOnce()
    {
        using var overlay = new EdgeOverlay();
        var screen = Screen;
        var contact = new EdgeCue(CueKind.Push, "Left", 32768, 0, 0, 100, 150);
        bool Draw(long now, EdgeCue? transient = null)
        {
            if (transient is { } active && active.Alpha(Glow, now) <= 0) transient = null;
            var rest = contact with { At = now };
            var cue = EdgeHover.Frame(transient, rest, Glow, now).Value;
            return overlay.Render(cue, Glow, now, screen, resting: transient == null);
        }
        Assert.IsTrue(Draw(100));
        Assert.IsFalse(Draw(110));
        Assert.IsTrue(Draw(120, contact), "The first zero-pressure contact is a real transient.");
        var push = contact with { At = 130, Hold = 50, Percent = 82, Energy = 90 };
        for (int time = 130; time < 270; time += 10) Assert.IsTrue(Draw(time, push));
        Assert.IsTrue(Draw(270, push), "Redraw a pure contact after pressure fades.");
        Assert.IsFalse(Draw(280));
        var arrival = contact with { Kind = CueKind.Arrival, At = 300, Hold = 0, Percent = 100 };
        for (int time = 300; time < 300 + Glow.Fade; time += 10) Assert.IsTrue(Draw(time, arrival));
        Assert.IsTrue(Draw(300 + Glow.Fade, arrival));
        Assert.IsFalse(Draw(310 + Glow.Fade));
        Assert.IsTrue(Draw(600, push with { At = 600 }));
        Assert.IsTrue(Draw(610, push with { Kind = CueKind.Cancel, At = 610 }));
        Assert.IsFalse(Draw(620));
    }

    [STATestMethod]
    public void CompareMovingAndStationaryWindowsPresentations()
    {
        using var overlay = new EdgeOverlay();
        using var process = Process.GetCurrentProcess();
        var screen = Screen;
        var cue = new EdgeCue(CueKind.Push, "Left", 32768, 0, 0, 0, 150) { ApproachPx = 32 };
        var results = new List<string>();
        var clock = Stopwatch.StartNew();
        const int frames = 40;
        foreach (bool moving in new[] { true, false })
        {
            long start = clock.ElapsedMilliseconds;
            overlay.Render(cue with { At = start }, Glow, start, screen, resting: true);
            var cpu = process.TotalProcessorTime;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            int draws = 0;
            for (int i = 0; i < frames; i++)
            {
                System.Threading.Thread.Sleep(15);
                long now = clock.ElapsedMilliseconds;
                var sample = cue with { At = now, Along = cue.Along + (moving ? (i + 1) * 128 : 0) };
                if (overlay.Render(sample, Glow, now, screen, resting: true)) draws++;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var used = process.TotalProcessorTime - cpu;
            // Timing is diagnostic only on a shared Windows runner.
            results.Add($"{(moving ? "Moving" : "Resting")} glow, {draws}/{frames} frames presented, " +
                $"{clock.ElapsedMilliseconds - start} ms elapsed, {used.TotalMilliseconds:F2} ms process CPU, " +
                $"{bytes} managed bytes on the rendering thread.");
            Assert.IsTrue(overlay.Visible);
            Assert.AreEqual(moving ? frames : 0, draws);
        }
        Console.WriteLine(string.Join(Environment.NewLine, results));
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string dir &&
            Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") != null)
            File.WriteAllLines(Path.Combine(dir, "mwb-settings-stage-edge-idle.txt"), results);
    }
}
