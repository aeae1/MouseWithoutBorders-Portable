// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

// One small per-pixel-alpha surface, owned by the main UI thread. Like
// the file-drag ghost it must never take focus, capture or receive a drop.
internal sealed class EdgeOverlay : System.Windows.Forms.Form
{
    private EdgeSurface surface;
    private long nextCheck;
    private Rectangle presented;
    private IntPtr above;
    internal long OrderRepairs { get; private set; }
    internal long OrderFailures { get; private set; }

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    private const uint PreviousWindow = 3; // GW_HWNDPREV
    private const int ExtendedStyle = -20, TopmostStyle = 8;

    // A layered window can accept every pixel update while behind a
    // maximized app. Change only our own Z order, without taking focus,
    // moving the pointer or changing the drop target under it.
    private void RaiseGlow(bool repair)
    {
        const uint noActivate = 0x10, noOwnerOrder = 0x200;
        if (!NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | noActivate | noOwnerOrder))
            OrderFailures++;
        else if (repair) OrderRepairs++;
        // Some shell windows always sit higher. Remember the result so
        // a stationary glow does not repeatedly fight the same window.
        above = GetWindow(Handle, PreviousWindow);
    }

    private void CheckWindow(long now)
    {
        if (!IsHandleCreated || (Visible && now < nextCheck)) return;
        nextCheck = now + 160;
        if (IsIconic(Handle))
        {
            Hide();
            WindowState = FormWindowState.Normal;
            RecreateHandle();
            return;
        }
        if (!Visible) return;
        if (!IsWindowVisible(Handle))
        {
            Hide(); // Resynchronize WinForms before the nonactivating Show.
            return;
        }
        var previous = GetWindow(Handle, PreviousWindow);
        if ((GetWindowLongW(Handle, ExtendedStyle) & TopmostStyle) == 0 ||
            (previous != IntPtr.Zero && previous != above))
            RaiseGlow(repair: true);
        else above = previous;
        if (NativeMethods.GetWindowRect(Handle, out var rect) &&
            presented != Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom))
            displayed = null;
    }

    // Only a settled approach or contact can be reused. The bounds object
    // is replaced on display changes, including rearrangements that leave
    // the overall virtual desktop the same size.
    private readonly record struct RestImage(string Side, int Along, int ApproachPx, EdgeLook Look,
        MyRectangle Layout, Rectangle? Desktop);
    private RestImage? displayed;
    private long? previousDraw;
    internal float Phase { get; private set; }

    internal EdgeOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            // NOACTIVATE | TRANSPARENT | TOOLWINDOW | LAYERED | TOPMOST
            p.ExStyle |= 0x08000000 | 0x20 | 0x80 | 0x80000 | 0x8;
            return p;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        displayed = null;
        base.OnHandleDestroyed(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        displayed = null;
        base.OnDpiChanged(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible)
        {
            displayed = null;
            previousDraw = null;
        }
        base.OnVisibleChanged(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) surface?.Dispose();
        base.Dispose(disposing);
    }

    private static Size SurfaceSize(string side, EdgeLook look) => side is "Left" or "Right"
        ? new Size(look.Depth + 2, look.Length + 4)
        : new Size(look.Length + 4, look.Depth + 2);

    internal static Rectangle RegionFor(Rectangle monitor, Point anchor, string side, EdgeLook look)
    {
        var size = SurfaceSize(side, look);
        var origin = side switch
        {
            "Left" => new Point(anchor.X, anchor.Y - size.Height / 2),
            "Right" => new Point(anchor.X - size.Width + 1, anchor.Y - size.Height / 2),
            "Top" => new Point(anchor.X - size.Width / 2, anchor.Y),
            _ => new Point(anchor.X - size.Width / 2, anchor.Y - size.Height + 1),
        };
        return Rectangle.Intersect(monitor, new Rectangle(origin, size));
    }

    // A true result means a new frame reached UpdateLayeredWindow.
    internal bool Render(EdgeCue cue, EdgeLook look, long now, Rectangle? desktop = null,
        bool resting = false, MyRectangle layout = null)
    {
        float opacity = cue.Alpha(look, now);
        if (opacity <= 0) { Hide(); return false; }

        // This runs only on the existing UI tick, even for a cached frame.
        CheckWindow(now);

        // Renewals are still validated by EdgeHover. Ignore their timestamps
        // only here, after pressure, arrival and fade have fully settled.
        RestImage? image = resting && opacity == 1 && cue.Kind == CueKind.Push && cue.Percent == 0 && cue.Energy == 0
            ? new RestImage(cue.Side, cue.Along, cue.ApproachPx, look, layout, desktop) : null;
        if (image.HasValue && displayed == image && Visible && IsHandleCreated)
        {
            previousDraw = null;
            return false;
        }
        displayed = null;
        var bounds = desktop ?? SystemInformation.VirtualScreen;
        if (bounds.IsEmpty) { Hide(); return false; }
        Point anchor = cue.Anchor(bounds);
        var monitor = Screen.FromPoint(anchor).Bounds;
        // If the virtual desktop has a gap, never light a different monitor.
        var box = RegionFor(monitor, anchor, cue.Side, look);
        if (!monitor.Contains(anchor) || box.Width <= 0 || box.Height <= 0) { Hide(); return false; }
        // Keep the full allocation even at corners. Draw relative to the
        // clipped origin and present just the visible part from (0, 0).
        var size = SurfaceSize(cue.Side, look);
        if (surface == null || surface.Size != size)
        {
            surface?.Dispose();
            surface = new EdgeSurface(size);
        }
        long age = Math.Max(0, now - cue.At);
        float energy = cue.Energy * .01f * Math.Clamp(1 - age / 105f, 0, 1);
        // Pause only the cosmetic shimmer. Pressure and fades above always
        // use real elapsed time. Resume from the exact brightness held at rest.
        if (previousDraw is long previous)
            Phase = (Phase + Math.Clamp(now - previous, 0L, 50L) * look.Speed / 100000f) % 1f;
        previousDraw = now;
        var g = surface.Graphics;
        g.Clear(Color.Transparent);
        var center = new PointF(anchor.X - box.Left, anchor.Y - box.Top);
        // A completed switch recedes from full pressure on the new side.
        float fill = cue.Kind == CueKind.Arrival ? opacity : cue.Percent * .01f;
        if (cue.ApproachPx > 0)
            EdgeEffectArt.DrawApproach(g, center, cue.Side, look, 1f - cue.ApproachPx / (look.Approach + 1f), Phase, opacity);
        else
            EdgeEffectArt.Draw(g, center, cue.Side, look, fill, energy, Phase, opacity);
        if (!Visible) Bounds = box;
        surface.Present(Handle, box);
        presented = box;
        if (!Visible)
        {
            Show();
            RaiseGlow(repair: false);
            nextCheck = now + 160;
        }
        displayed = image;
        return true;
    }
}

internal sealed class EdgeDisplay : IDisposable
{
    internal const int WakeMessage = 0x8000 + 0x452;
    private readonly Timer clock = new() { Interval = 15 };
    private readonly EdgeMailbox mailbox = new();
    private readonly EdgeMailbox.Entry[] batch = new EdgeMailbox.Entry[4];
    private EdgeOverlay overlay;
    private readonly EdgeHover hover = new();
    private EdgeCue? latest;
    private volatile IntPtr host;
    private bool painting, disposed;
    private long retry, frames, wakes, recovered, failures;
    private string lastFailure = "none";

    internal string Status => $"enabled={EdgeLook.Current.Enabled}, pending={mailbox.WakePending}, " +
        $"timer={clock.Enabled}, visible={overlay?.Visible == true}, wakes={wakes}, " +
        $"frames={frames}, recovered={recovered}, errors={failures}, last error={lastFailure}, " +
        $"z-order repairs={overlay?.OrderRepairs ?? 0}, z-order failures={overlay?.OrderFailures ?? 0}";

    internal EdgeDisplay(System.Windows.Forms.Form form)
    {
        host = form.Handle;
        form.HandleDestroyed += (_, _) => host = IntPtr.Zero;
        form.HandleCreated += (_, _) =>
        {
            if (disposed) return;
            host = form.Handle;
            // A message posted to the old HWND cannot wake its replacement.
            if (!clock.Enabled && mailbox.WakePending) Notify();
        };
        form.Disposed += (_, _) => Dispose();
        clock.Tick += (_, _) => PaintNext();
        EdgeFeedback.Sink = Offer;
        EdgeMotion.Observe = Observe;
        EdgeMotion.Refresh = Recheck;
    }

    // A single asynchronous wake-up per burst. No WinForms calls on the
    // hook or socket thread, and no periodic timer while the edge is idle.
    private void Offer(ID desktop, EdgeCue cue)
    {
        if (mailbox.Offer(desktop, cue)) Notify();
    }

    private void Observe(EdgeMotion sample)
    {
        if (mailbox.Observe(sample)) Notify();
    }

    private void Recheck(ID controller)
    {
        if (mailbox.Recheck(controller, EdgeLab.Now)) Notify();
    }

    private void Notify()
    {
        var target = host;
        if (target != IntPtr.Zero)
            _ = MouseWithoutBorders.Class.NativeMethods.PostMessage(target, WakeMessage, IntPtr.Zero, IntPtr.Zero);
    }

    // The existing main-window heartbeat is a backstop if a queued wake is
    // lost. No new timer, lock, rendering or polling of the cursor at idle.
    internal void RecoverWake()
    {
        if (disposed || clock.Enabled || !mailbox.WakePending || host == IntPtr.Zero) return;
        recovered++;
        Wake();
    }

    internal void Wake()
    {
        if (disposed || host == IntPtr.Zero || clock.Enabled || !mailbox.WakePending) return;
        wakes++;
        clock.Start();
        PaintNext();
    }

    private static void Forward(EdgeMailbox.Entry item, long now)
    {
        var links = Common.Sk?.Hub?.Active;
        if (links == null || now - item.Cue.At > 120) return;
        foreach (var link in links)
        {
            if (link.Peer != item.Desktop || !link.EdgeCapable) continue;
            var wire = item.Cue.Encode(now);
            // A crowded link drops cosmetic updates rather than queuing
            // them ahead of real input. Never retry a delayed animation.
            link.PostProbe(EdgeCue.Tag, wire.X, wire.Y);
            return;
        }
    }

    private void PaintNext()
    {
        if (painting || host == IntPtr.Zero) return;
        painting = true;
        try
        {
            int count = mailbox.Drain(batch, out var motion);
            long now = EdgeLab.Now; // Never date a freshly drained cue in the future.
            for (int i = 0; i < count; i++)
            {
                var item = batch[i];
                if (item.Desktop != Common.MachineID) { Forward(item, now); continue; }
                latest = item.Cue;
                if (item.Cue.Kind == CueKind.Exit)
                {
                    hover.Clear();
                    motion = null;
                }
            }
            var look = EdgeLook.Current;
            if (now >= retry && !Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop)
            {
                if (latest is { } signal && signal.Alpha(look, now) <= 0) latest = null;
                var rest = hover.Update(motion, look, now);
                if (motion is { Rechecking: true } && rest == null && latest?.Kind == CueKind.Push)
                    latest = null;
                if (EdgeHover.Frame(latest, rest, look, now) is { } cue)
                {
                    // Keep the timer and mailbox responsive even on a frozen
                    // frame. A push may start while the cursor stays clipped.
                    overlay ??= new EdgeOverlay();
                    if (overlay.Render(cue, look, now, resting: latest == null, layout: MachineStuff.DesktopBounds))
                        frames++;
                    return;
                }
            }
            latest = null;
            hover.Clear();
            if (overlay is { Visible: true }) overlay.Hide();
            // Keep one timer interval after forwarding too. Otherwise a
            // remote-only push could wake the window once per mouse report.
            if (count == 0 && !motion.HasValue && mailbox.SleepIfEmpty()) clock.Stop();
        }
        catch (Exception error)
        {
            // Losing the display or the graphics device must not break input.
            failures++;
            lastFailure = error is System.ComponentModel.Win32Exception win32
                ? $"Win32 {win32.NativeErrorCode}" : $"{error.GetType().Name} (0x{error.HResult:X8})";
            latest = null;
            hover.Clear();
            retry = EdgeLab.Now + 1500;
            overlay?.Dispose();
            overlay = null;
            if (mailbox.SleepIfEmpty()) clock.Stop();
        }
        finally { painting = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        host = IntPtr.Zero;
        if (EdgeFeedback.Sink == Offer) EdgeFeedback.Sink = null;
        if (EdgeMotion.Observe == Observe) EdgeMotion.Observe = null;
        if (EdgeMotion.Refresh == Recheck) EdgeMotion.Refresh = null;
        clock.Dispose();
        overlay?.Dispose();
        mailbox.Reset();
    }
}
