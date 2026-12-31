// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Windows.Forms;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

// One small per-pixel-alpha surface, owned by the main UI thread. Like
// the file-drag ghost it must never take focus, capture or receive a drop.
internal sealed class EdgeOverlay : System.Windows.Forms.Form
{
    private EdgeSurface surface;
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

    internal void Render(EdgeCue cue, EdgeLook look, long now, Rectangle desktop)
    {
        float opacity = cue.Alpha(look, now);
        if (opacity <= 0 || desktop.IsEmpty) { Hide(); return; }
        Point anchor = cue.Anchor(desktop);
        var monitor = Screen.FromPoint(anchor).Bounds;
        // If the virtual desktop has a gap, never light a different monitor.
        var box = RegionFor(monitor, anchor, cue.Side, look);
        if (!monitor.Contains(anchor) || box.Width <= 0 || box.Height <= 0) { Hide(); return; }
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
        float phase = (now % 100000) * look.Speed / 100000f;
        var g = surface.Graphics;
        g.Clear(Color.Transparent);
        var center = new PointF(anchor.X - box.Left, anchor.Y - box.Top);
        // A completed switch recedes from full pressure on the new side.
        float fill = cue.Kind == CueKind.Arrival ? opacity : cue.Percent * .01f;
        if (cue.ApproachPx > 0)
            EdgeEffectArt.DrawApproach(g, center, cue.Side, look, 1f - cue.ApproachPx / (look.Approach + 1f), phase, opacity);
        else
            EdgeEffectArt.Draw(g, center, cue.Side, look, fill, energy, phase, opacity);
        if (!Visible) Bounds = box;
        surface.Present(Handle, box);
        if (!Visible) Show();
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
    private EdgeCue? latest, displayedRest;
    private EdgeLook displayedLook;
    private IntPtr host;
    private bool painting;
    private long retry;

    internal EdgeDisplay(System.Windows.Forms.Form form)
    {
        host = form.Handle;
        form.HandleCreated += (_, _) => host = form.Handle;
        form.Disposed += (_, _) => Dispose();
        clock.Tick += (_, _) => PaintNext();
        EdgeFeedback.Sink = Offer;
        EdgeMotion.Observe = Observe;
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

    private void Notify()
    {
        var target = host;
        if (target == IntPtr.Zero || !MouseWithoutBorders.Class.NativeMethods.PostMessage(target, WakeMessage, IntPtr.Zero, IntPtr.Zero))
            mailbox.Reset();
    }

    internal void Wake()
    {
        if (host == IntPtr.Zero || clock.Enabled) return;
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
            long now = EdgeLab.Now;
            int count = mailbox.Drain(batch, out var motion);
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
                if (EdgeHover.Frame(latest, rest, look, now) is { } cue)
                {
                    // Keep full-rate response to movement, but only redraw
                    // a stationary hint when renewed or its appearance changes.
                    if (latest == null && displayedRest == cue && look == displayedLook &&
                        overlay is { Visible: true }) return;
                    overlay ??= new EdgeOverlay();
                    overlay.Render(cue, look, now, SystemInformation.VirtualScreen);
                    displayedRest = latest == null ? rest : null;
                    displayedLook = look;
                    return;
                }
            }
            latest = displayedRest = null;
            hover.Clear();
            if (overlay is { Visible: true }) overlay.Hide();
            // Keep one timer interval after forwarding too. Otherwise a
            // remote-only push could wake the window once per mouse report.
            if (count == 0 && !motion.HasValue && mailbox.SleepIfEmpty()) clock.Stop();
        }
        catch (Exception)
        {
            // Losing the display or the graphics device must not break input.
            latest = displayedRest = null;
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
        host = IntPtr.Zero;
        if (EdgeFeedback.Sink == Offer) EdgeFeedback.Sink = null;
        if (EdgeMotion.Observe == Observe) EdgeMotion.Observe = null;
        clock.Dispose();
        overlay?.Dispose();
        mailbox.Reset();
    }
}
