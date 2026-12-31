// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// The shell sends NotifyIcon.MouseMove only while over our icon, without a
// corresponding MouseLeave. Sample only after that event, on the UI timer.
internal sealed class TrayHover : IDisposable
{
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);

    private IntPtr surface;
    private Point last;
    private long entered, observed;
    private TrayPopup popup;
    private TrayDesk desk;
    private TransferActivitySnapshot activity;
    private bool dark;
    private int dpi;
    internal bool Armed => surface != IntPtr.Zero;

    internal void Move()
    {
        if (Control.MouseButtons != MouseButtons.None) { Dismiss(); return; }
        var point = Cursor.Position;
        var window = WindowFromPoint(point);
        // A delayed mouse message can outlive the overflow panel itself.
        if (surface != window)
        {
            GetWindowThreadProcessId(GetShellWindow(), out uint explorer);
            GetWindowThreadProcessId(window, out uint process);
            if (explorer == 0 || process != explorer) { Dismiss(); return; }
        }
        Observe(window, point, Environment.TickCount64);
    }

    internal void Observe(IntPtr window, Point point, long now)
    {
        if (surface != window || Math.Abs(last.X - point.X) > 48 || Math.Abs(last.Y - point.Y) > 48)
        {
            Dismiss();
            surface = window;
            entered = now;
        }
        last = point;
        observed = now;
    }

    internal bool Ready(IntPtr window, Point point, long now, bool blocked)
    {
        if (!Armed) return false;
        if (blocked || window != surface || (point != last && now - observed >= 100))
        {
            Dismiss();
            return false;
        }
        return point == last && now - entered >= 350;
    }

    internal bool Poll(bool blocked)
    {
        var point = Cursor.Position;
        return Ready(WindowFromPoint(point), point, Environment.TickCount64,
            blocked || Control.MouseButtons != MouseButtons.None || GetAsyncKeyState((int)Keys.Escape) < 0);
    }

    internal void Present(TrayDesk next, TransferActivitySnapshot transfer, bool night)
    {
        var area = Screen.FromPoint(last).WorkingArea;
        int scale = (int)GetDpiForWindow(surface);
        if (scale == 0) scale = 96;
        // Leave space for the entire four-PC card on small, scaled desktops.
        scale = Math.Min(scale, Math.Max(72, Math.Min(area.Width * 96 / 368, area.Height * 96 / 400)));
        if (popup != null && !popup.IsDisposed && popup.Visible && night == dark && dpi == scale &&
            desk.TwoRows == next.TwoRows && desk.Local == next.Local &&
            desk.Slots.SequenceEqual(next.Slots) && desk.Online.SequenceEqual(next.Online) &&
            (ReferenceEquals(activity, transfer) || (activity.More == transfer.More && activity.Lines.SequenceEqual(transfer.Lines))))
            return;

        if (popup == null || popup.IsDisposed) popup = new TrayPopup();
        var frame = TrayCard.Draw(next, transfer, night, scale);
        popup.Present(frame, Place(area, last, frame.Size, scale), scale);
        desk = next;
        activity = transfer;
        dark = night;
        dpi = scale;
    }

    internal static Point Place(Rectangle area, Point cursor, Size size, int dpi)
    {
        int gap = Math.Max(4, dpi / 12);
        int x = cursor.X - size.Width / 2;
        int y = cursor.Y - size.Height - 3 * gap;
        if (y < area.Top + gap) y = cursor.Y + 3 * gap;
        int Fit(int value, int start, int span, int length)
        {
            int inset = Math.Clamp((span - length) / 2, 0, gap);
            return Math.Clamp(value, start + inset, Math.Max(start + inset, start + span - length - inset));
        }
        x = Fit(x, area.Left, area.Width, size.Width);
        y = Fit(y, area.Top, area.Height, size.Height);
        // Side taskbar or an open overflow panel on a short screen.
        if (new Rectangle(x, y, size.Width, size.Height).Contains(cursor))
            x = Fit(cursor.X < area.Left + area.Width / 2 ? cursor.X + gap : cursor.X - size.Width - gap,
                area.Left, area.Width, size.Width);
        return new Point(x, y);
    }

    internal void Dismiss()
    {
        surface = IntPtr.Zero;
        popup?.Dispose();
        popup = null;
        desk = null;
        activity = null;
    }

    public void Dispose() => Dismiss();
}

// Never make the card an active window, a taskbar entry or a drop target.
internal sealed class TrayPopup : System.Windows.Forms.Form
{
    private Bitmap frame;

    internal TrayPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x8; // NOACTIVATE, TOOLWINDOW, TRANSPARENT, TOPMOST
            return p;
        }
    }

    internal void Present(Bitmap next, Point origin, int dpi)
    {
        bool reshape = frame?.Size != next.Size;
        var old = frame;
        frame = next;
        old?.Dispose();
        Bounds = new Rectangle(origin, next.Size);
        if (reshape)
        {
            using var path = new GraphicsPath();
            int d = Math.Max(2, 18 * dpi / 96);
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(next.Width - d, 0, d, d, 270, 90);
            path.AddArc(next.Width - d, next.Height - d, d, d, 0, 90);
            path.AddArc(0, next.Height - d, d, d, 90, 90);
            path.CloseFigure();
            Region = new Region(path);
        }
        if (!Visible) Show();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (frame != null) e.Graphics.DrawImageUnscaled(frame, Point.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { frame?.Dispose(); frame = null; }
        base.Dispose(disposing);
    }
}
