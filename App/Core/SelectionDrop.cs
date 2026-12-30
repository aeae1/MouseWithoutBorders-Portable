// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;

namespace MouseWithoutBorders;

// This PC may have received no local button-down at all. Only the handoff
// that owns this instance can authorize Drop, never a local mouse message.
internal sealed class SelectionDrop
{
    private static SelectionDrop active;
    private readonly Gesture gesture = new(Environment.TickCount64);
    private volatile Action signal;

    private SelectionDrop() { }

    internal bool Ready => gesture.Ready;

    internal static SelectionDrop TryStart(SelectionContent content, bool preview, Action<bool> finished)
    {
        if (content == null || finished == null) return null;
        var session = new SelectionDrop();
        if (Interlocked.CompareExchange(ref active, session, null) != null) return null;

        try
        {
            var sta = new Thread(() => session.Run(content, preview, finished))
            {
                IsBackground = true,
                Name = "MWB selection drag",
            };
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            return session;
        }
        catch (Exception)
        {
            Interlocked.CompareExchange(ref active, null, session);
            return null;
        }
    }

    // Called from the input path. Leave all COM and window work on the STA
    // except for taking a snapshot of what's actually under the pointer.
    internal bool Release(Point position)
    {
        if (!gesture.Release(position, WindowFromPoint(position), Environment.TickCount64)) return false;
        // Queue a wake immediately, before the user moves on to another
        // window. The timer is a backstop if the STA is already in OLE.
        signal?.Invoke();
        return true;
    }

    internal void Cancel() => gesture.Cancel();

    private void Run(SelectionContent content, bool preview, Action<bool> finished)
    {
        bool copied = false;
        try
        {
            Application.OleRequired();
            if (gesture.Cancelled) return;
            var data = content.CreateDataObject();
            if (data == null) return;
            try { copied = Drag(content, data, preview); }
            finally { SelectionContent.DisposeDataObject(data); }
        }
        catch (Exception)
        {
            // A busy desktop, failed decode or unavailable OLE target ends
            // only this gesture. Never fall back to pasting or clicking.
        }
        finally
        {
            signal = null;
            gesture.Cancel();
            // No Application.Run on this short-lived STA to tear down the
            // WinForms thread context and its hidden dispatch window for us.
            try { Application.ExitThread(); }
            catch (Exception) { /* The desktop may already be shutting down. */ }
            Interlocked.CompareExchange(ref active, null, this);
            try { finished(copied); }
            catch (Exception) { /* The owning connection may already be gone. */ }
        }
    }

    private bool Drag(SelectionContent content, DataObject data, bool preview)
    {
        using var source = new SelectionGhost();
        _ = source.Handle;
        if (preview) source.ShowPreview(content);
        if (gesture.Cancelled) return false;

        // Either direction can start with the left button held or clear. A
        // new press during this handoff belongs to a different gesture.
        bool leftDown = Down(Keys.LButton);
        void CheckInput()
        {
            bool left = Down(Keys.LButton);
            if ((!leftDown && left) || Down(Keys.Escape) || Down(Keys.RButton) || Down(Keys.MButton) ||
                Down(Keys.XButton1) || Down(Keys.XButton2)) Cancel();
            leftDown = left;
        }

        source.QueryContinueDrag += (_, e) =>
        {
            CheckInput();
            Point cursor = default;
            if (!NativeMethods.GetCursorPos(ref cursor)) Cancel();
            e.Action = gesture.Query(e.EscapePressed, e.KeyState, cursor,
                WindowFromPoint(cursor), Environment.TickCount64);
        };
        source.GiveFeedback += (_, e) =>
        {
            e.UseDefaultCursors = true;
            gesture.Arm();
            if (source.Visible) source.Follow(Cursor.Position);
        };

        // DoDragDrop pumps window messages on this STA. While stationary a
        // peer may release, disconnect or time out without any local input.
        // Wake just this drag's modal loop, never inject into the desktop.
        void ServiceState()
        {
            if (gesture.Committed) return;
            CheckInput();
            gesture.Expire(Environment.TickCount64);
            Point cursor = default;
            if (!NativeMethods.GetCursorPos(ref cursor)) Cancel();
            if (gesture.Cancelled || gesture.Released)
            {
                if (source.Visible) source.Hide();
                Wake(source.Handle, cursor, gesture.Cancelled);
            }
            else if (source.Visible) source.Follow(cursor);
        }
        using var pulse = new System.Windows.Forms.Timer { Interval = 20 };
        pulse.Tick += (_, _) => ServiceState();
        signal = () =>
        {
            try { source.BeginInvoke((Action)ServiceState); }
            catch (InvalidOperationException) { /* OLE already returned. */ }
        };
        pulse.Start();
        DragDropEffects result = source.DoDragDrop(data, DragDropEffects.Copy);
        pulse.Stop();
        return gesture.Committed && (result & DragDropEffects.Copy) != 0;
    }

    private static bool Down(Keys key) => NativeMethods.GetAsyncKeyState((IntPtr)(int)key) < 0;

    private static void Wake(IntPtr source, Point cursor, bool cancel)
    {
        IntPtr capture = GetCapture();
        if (capture == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(capture, out _) != NativeMethods.GetCurrentThreadId())
            capture = source;

        if (cancel)
        {
            // A private Escape message is handled by the OLE modal loop. No
            // keystroke ever goes to the foreground window or through MWB.
            NativeMethods.PostMessage(capture, 0x0100, (IntPtr)(int)Keys.Escape, (IntPtr)1);
            return;
        }
        ScreenToClient(capture, ref cursor);
        IntPtr packed = (IntPtr)((cursor.Y << 16) | (cursor.X & 0xFFFF));
        NativeMethods.PostMessage(capture, 0x0200, IntPtr.Zero, packed); // WM_MOUSEMOVE
        NativeMethods.PostMessage(capture, 0x0202, IntPtr.Zero, packed); // WM_LBUTTONUP
    }

    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);

    // The reader, hook and OLE thread can race. Cancel may still win after
    // release, right up to the point where OLE takes ownership of the drop.
    internal sealed class Gesture(long started)
    {
        private enum State { Starting, Hover, Released, Cancelled, Committed }
        private readonly object gate = new();
        private volatile State state;
        private long deadline = started + 30_000;
        private Point position;
        private IntPtr target;

        internal bool Ready => state == State.Hover;
        internal bool Released => state == State.Released;
        internal bool Cancelled => state == State.Cancelled;
        internal bool Committed => state == State.Committed;

        internal void Arm()
        {
            lock (gate)
                if (state == State.Starting) state = State.Hover;
        }

        internal void Cancel()
        {
            lock (gate)
                if (!Committed) state = State.Cancelled;
        }

        internal void Expire(long now)
        {
            lock (gate)
                if (now >= deadline && !Committed) state = State.Cancelled;
        }

        internal bool Release(Point point, IntPtr window, long now)
        {
            lock (gate)
            {
                if (state == State.Starting || (Ready && (window == IntPtr.Zero || now >= deadline))) state = State.Cancelled;
                if (!Ready) return false;
                position = point;
                target = window;
                deadline = Math.Min(deadline, now + 350);
                state = State.Released;
                return true;
            }
        }

        internal DragAction Query(bool escape, int keys, Point cursor, IntPtr window, long now)
        {
            lock (gate)
            {
                if (Committed) return DragAction.Cancel;
                if (escape || (keys & (0x02 | 0x10)) != 0 || now >= deadline) state = State.Cancelled;
                if (Cancelled) return DragAction.Cancel;
                if (state == State.Starting) state = State.Hover;
                if (!Released) return DragAction.Continue;
                if (target != window || Math.Abs((long)position.X - cursor.X) > 3 || Math.Abs((long)position.Y - cursor.Y) > 3)
                {
                    state = State.Cancelled;
                    return DragAction.Cancel;
                }
                state = State.Committed;
                return DragAction.Drop;
            }
        }
    }
}
