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
    private volatile int queries, feedback, pulses, moves, failedPosts;
    private volatile string stage = "created";
    private volatile DragDropEffects lastEffect;
    private IntPtr lastCapture;
    private Point lastPoint;

    private SelectionDrop() { }

    internal bool Ready => gesture.Ready;
    internal string Diagnostics => $"stage={stage}, state={gesture.Status}, queries={queries}, feedback={feedback}, " +
        $"effect={lastEffect}, pulses={pulses}, moves={moves}, failedPosts={failedPosts}, capture={lastCapture}, point={lastPoint}";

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
            stage = "data";
            var data = content.CreateDataObject();
            if (data == null) return;
            try { copied = Drag(content, data, preview); }
            finally { SelectionContent.DisposeDataObject(data); }
        }
        catch (Exception error)
        {
            // A busy desktop, failed decode or unavailable OLE target ends
            // only this gesture. Never fall back to pasting or clicking.
            stage += " failed " + error.GetType().Name;
        }
        finally
        {
            signal = null;
            gesture.Cancel();
            Interlocked.CompareExchange(ref active, null, this);
            try { finished(copied); }
            catch (Exception) { /* The owning connection may already be gone. */ }
        }
    }

    private bool Drag(SelectionContent content, DataObject data, bool preview)
    {
        stage = "window";
        using var source = new SelectionGhost();
        _ = source.Handle;
        using var context = new ApplicationContext();
        bool copied = false;
        // Start from a real dispatched message so OLE has an initialized
        // input queue and a current message position even on a fresh STA.
        source.BeginInvoke((Action)(() =>
        {
            try
            {
                if (gesture.Cancelled) return;
                if (preview) source.ShowPreview(content);
                copied = RunOle(source, data);
            }
            catch (Exception error) { stage += " failed " + error.GetType().Name; }
            finally { context.ExitThread(); }
        }));
        stage = "pump";
        Application.Run(context);
        return copied;
    }

    private bool RunOle(SelectionGhost source, DataObject data)
    {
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
            queries++;
            CheckInput();
            Point cursor = default;
            if (!NativeMethods.GetCursorPos(ref cursor)) Cancel();
            e.Action = gesture.Query(e.EscapePressed, e.KeyState, cursor,
                WindowFromPoint(cursor), Environment.TickCount64);
        };
        source.GiveFeedback += (_, e) =>
        {
            feedback++;
            lastEffect = e.Effect;
            e.UseDefaultCursors = true;
            gesture.Arm();
            Point cursor = default;
            if (!NativeMethods.GetCursorPos(ref cursor)) Cancel();
            if (gesture.Released)
                gesture.Feedback(e.Effect, cursor, WindowFromPoint(cursor), Environment.TickCount64);
            if (source.Visible) source.Follow(cursor);
        };

        // DoDragDrop pumps window messages on this STA. While stationary a
        // peer may release, disconnect or time out without any local input.
        // Wake just this drag's modal loop, never inject into the desktop.
        void ServiceState()
        {
            pulses++;
            if (gesture.Committed) return;
            CheckInput();
            gesture.Expire(Environment.TickCount64);
            Point cursor = default;
            if (!NativeMethods.GetCursorPos(ref cursor)) Cancel();
            if (source.Visible && (gesture.Cancelled || gesture.Released)) source.Hide();
            else if (source.Visible) source.Follow(cursor);
            // On a background STA, a stationary cursor or a cursor outside
            // our own window may never generate an initial mouse message.
            Wake(source.Handle, cursor);
        }
        using var pulse = new System.Windows.Forms.Timer { Interval = 20 };
        pulse.Tick += (_, _) => ServiceState();
        signal = () =>
        {
            try { source.BeginInvoke((Action)ServiceState); }
            catch (InvalidOperationException) { /* OLE already returned. */ }
        };
        // Some system drag loops filter WM_TIMER. A private move lets this
        // STA observe the initial pointer even before the next real motion.
        IntPtr sourceWindow = source.Handle;
        using var wake = new System.Threading.Timer(_ =>
        {
            Point cursor = default;
            if (NativeMethods.GetCursorPos(ref cursor) &&
                NativeMethods.GetWindowThreadProcessId(sourceWindow, out uint process) != 0 && process == Environment.ProcessId)
                Wake(sourceWindow, cursor);
        }, null, 30, 60);
        pulse.Start();
        stage = "OLE";
        DragDropEffects result = source.DoDragDrop(data, DragDropEffects.Copy);
        stage = "returned " + result;
        pulse.Stop();
        return gesture.Committed && (result & DragDropEffects.Copy) != 0;
    }

    private static bool Down(Keys key) => NativeMethods.GetAsyncKeyState((IntPtr)(int)key) < 0;

    private void Wake(IntPtr source, Point cursor)
    {
        IntPtr capture = GetCapture();
        lastCapture = capture;
        lastPoint = cursor;
        if (capture == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(capture, out _) != NativeMethods.GetCurrentThreadId())
            capture = source;

        if (gesture.Cancelled)
        {
            // A private Escape message is handled by the OLE modal loop. No
            // keystroke ever goes to the foreground window or through MWB.
            if (!NativeMethods.PostMessage(capture, 0x0100, (IntPtr)(int)Keys.Escape, (IntPtr)1)) failedPosts++;
            return;
        }
        ScreenToClient(capture, ref cursor);
        IntPtr packed = (IntPtr)((cursor.Y << 16) | (cursor.X & 0xFFFF));
        if (NativeMethods.PostMessage(capture, 0x0200, IntPtr.Zero, packed)) moves++; // WM_MOUSEMOVE
        else failedPosts++;
        if (gesture.Released && !NativeMethods.PostMessage(capture, 0x0202, IntPtr.Zero, packed)) failedPosts++; // WM_LBUTTONUP
    }

    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);

    // The reader, hook and OLE thread can race. Cancel may still win after
    // release, right up to the point where OLE takes ownership of the drop.
    internal sealed class Gesture(long started)
    {
        private enum State { Starting, Hover, Released, Checking, Confirmed, Cancelled, Committed }
        private readonly object gate = new();
        private volatile State state;
        private long deadline = started + 30_000;
        private Point position;
        private IntPtr target;

        internal bool Ready => state == State.Hover;
        internal bool Released => state is State.Released or State.Checking or State.Confirmed;
        internal bool Cancelled => state == State.Cancelled;
        internal bool Committed => state == State.Committed;
        internal string Status => state.ToString();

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

        private bool Matches(Point cursor, IntPtr window, long now) =>
            now < deadline && target == window &&
            Math.Abs((long)position.X - cursor.X) <= 3 && Math.Abs((long)position.Y - cursor.Y) <= 3;

        internal void Feedback(DragDropEffects effect, Point cursor, IntPtr window, long now)
        {
            lock (gate)
            {
                // Ignore feedback from a DragOver already in flight at up.
                if (state is not (State.Checking or State.Confirmed)) return;
                state = (effect & DragDropEffects.Copy) != 0 && Matches(cursor, window, now)
                    ? State.Confirmed : State.Cancelled;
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
                if (!Matches(cursor, window, now))
                {
                    state = State.Cancelled;
                    return DragAction.Cancel;
                }
                // Continue once so OLE renegotiates DragOver at the release
                // point. A previous target's Copy effect cannot authorize Drop.
                if (state != State.Confirmed)
                {
                    state = State.Checking;
                    return DragAction.Continue;
                }
                state = State.Committed;
                return DragAction.Drop;
            }
        }
    }
}
