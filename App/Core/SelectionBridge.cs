// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;
using Wire = MouseWithoutBorders.Core.SelectionChannel;

namespace MouseWithoutBorders.Core;

// Only a real left press on the controlling PC can open a selection. Both
// directions use that PC's token, bound to the exact authenticated stream.
// Never use the file drag's "save release for a late offer" behavior for OLE.
internal static class SelectionBridge
{
    private static readonly object gate = new();
    private static int sequence = Random.Shared.Next(1, int.MaxValue);
    private static volatile Session current;
    private static volatile bool swallowLeft, swallowRight;

    internal sealed class Session(LiteLink link, int token, bool controller, bool returning, long now)
    {
        internal readonly LiteLink Link = link;
        internal readonly int Token = token;
        internal readonly bool Controller = controller;
        internal readonly bool Returning = returning;
        internal bool Source => Controller != Returning;
        internal bool Positioned;
        private readonly int[] stamps = new int[5];
        private int issued;
        internal int ReadyStamp(long now)
        {
            int stamp = unchecked((int)now);
            stamps[issued++ % stamps.Length] = stamp;
            return stamp;
        }
        internal SelectionDrop Drop;
        internal bool Claimed { get; private set; }
        internal bool Ending { get; private set; }
        private long deadline = now + 1600;
        private int proof;
        private bool acknowledged;

        internal bool Matches(LiteLink sender, int id, long time) =>
            !Ending && ReferenceEquals(sender, Link) && id == Token && id > 0 && time < deadline;

        internal bool Claim(long time)
        {
            if (Ending || Claimed || time >= deadline) return false;
            Claimed = true;
            deadline = time + 30_000;
            return true;
        }

        internal bool Live(long time) => time < deadline;
        internal void Acknowledge(int stamp)
        {
            if (!Controller || !Source || !Claimed || Ending) return;
            acknowledged = true;
            proof = stamp;
        }

        internal bool Authorize(long time, int stamp, bool ready, out int echo)
        {
            echo = proof;
            if (Ending || !Claimed || !Live(time)) return false;
            Ending = true;
            deadline = time + 400;
            if (Controller && Source) return acknowledged;
            // A timestamp came from this receiver and is echoed unchanged.
            // No synchronized clocks are needed. Reject a stalled network.
            return !Source && ready && Positioned &&
                (Controller || (unchecked((uint)((int)time - stamp)) <= 500 &&
                    Array.IndexOf(stamps, stamp, 0, Math.Min(issued, stamps.Length)) >= 0));
        }
    }

    private static long Now => Environment.TickCount64;
    private static bool Eligible(Session s) => s.Link.Selections.Allowed > 0 && (!s.Source || Clipboard.CanShare) &&
        s.Live(Now) && (!s.Controller || MachineStuff.NewDesMachineID == (s.Returning ? Common.MachineID : s.Link.Peer));

    private static bool Post(Session s, int kind, int y = 0) => ClipboardProtocol.Post(s.Link, kind, s.Token, y);

    internal static void Cross(ID from, ID to)
    {
        Cancel();
        var local = Common.MachineID;
        if (!DragDrop.MouseDown || DragDrop.DragMachine != from || DragDrop.IsDragging || DragDrop.IsDropping ||
            !Direct(from, to, local) || Wire.Local == 0 || Common.Sk?.Hub.Active is not { } links) return;
        bool returning = to == local;
        foreach (var link in links)
        {
            if (link.Peer != (returning ? from : to) || link.Selections.Allowed == 0) continue;
            lock (gate)
            {
                if (!DragDrop.MouseDown || current != null || MachineStuff.NewDesMachineID != to) return;
                if (sequence == int.MaxValue) sequence = 0;
                var s = new Session(link, ++sequence, true, returning, Now);
                if (Post(s, Wire.Invite, returning ? 1 : 0)) Begin(s);
            }
            return;
        }
    }

    internal static bool Direct(ID from, ID to, ID local) =>
        from is not ID.ALL and not ID.NONE && to is not ID.ALL and not ID.NONE &&
        from != to && (from == local || to == local);

    private static void Begin(Session s)
    {
        current = s;
        _ = Watch(s);
    }

    private static async Task Watch(Session s)
    {
        try
        {
            while (true)
            {
                await Task.Delay(15).ConfigureAwait(false);
                lock (gate)
                {
                    if (current != s) return;
                    if (!Eligible(s)) { End(s); return; }
                    if (!s.Controller && !s.Source && !s.Ending && s.Drop?.Ready == true)
                    {
                        if (!Post(s, Wire.Ready, s.ReadyStamp(Now))) { End(s); return; }
                    }
                    else continue;
                }
                await Task.Delay(125).ConfigureAwait(false);
            }
        }
        catch (Exception) { lock (gate) End(s); }
    }

    private static void End(Session s, bool notify = true)
    {
        if (s == null || current != s) return;
        current = null;
        s.Drop?.Cancel();
        if (notify && !s.Ending) Post(s, Wire.Cancel);
    }

    internal static void Cancel()
    {
        lock (gate) End(current);
    }

    internal static void Disconnect(LiteLink link)
    {
        lock (gate)
            if (current?.Link == link) End(current, false);
    }

    internal static void Control(LiteLink link, MOUSEDATA m)
    {
        lock (gate)
        {
            var s = current;
            if (m.dwFlags == Wire.Invite)
            {
                if (m.Y is not (0 or 1) || link.Selections.Allowed == 0 || DragDrop.IsDropping || DragDrop.IsDragging) return;
                if (s != null && (s.Controller || s.Link != link || s.Token == m.X)) return;
                End(s);
                Begin(new Session(link, m.X, false, m.Y == 1, Now));
                return;
            }
            if (s == null || !s.Matches(link, m.X, Now)) return;
            switch (m.dwFlags)
            {
                case Wire.Cancel: End(s, false); break;
                case Wire.Ready: s.Acknowledge(m.Y); break;
                case Wire.Finish when !s.Controller && !s.Source:
                    Release(s, m.Y);
                    break;
            }
        }
    }

    // The file probe carries a second tag only on a return to this controller.
    internal static int ProbeToken(ID peer)
    {
        lock (gate)
            return current is { Controller: true, Returning: true } s && s.Link.Peer == peer ? s.Token : 0;
    }

    internal static int HelperToken(LiteLink remote = null, DATA probe = null)
    {
        lock (gate)
        {
            var s = current;
            if (s == null || !s.Source || s.Claimed || !Eligible(s)) return 0;
            if (s.Returning)
            {
                if (s.Link != remote || probe == null || probe.Src != remote.Peer || probe.Machine2 != (ID)s.Token ||
                    probe.Machine4 != (ID)DragDrop.ReturnDragMarker) return 0;
            }
            else if (remote != null || !DragDrop.MouseDown) return 0;
            return s.Link.Selections.Allowed == 2 ? -s.Token : s.Token;
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);

    internal static void Capture(int ticket, int signedToken, byte[] bytes)
    {
        if (signedToken is 0 or int.MinValue || bytes == null || bytes.Length > SelectionContent.MaxBytes) return;
        int token = Math.Abs(signedToken);
        var helper = Helper.HelperWindow;
        Point p = default;
        if (helper == IntPtr.Zero || DragDrop.SelectionTicket(helper) != signedToken ||
            DragDrop.RemoteTicket(helper) != ticket || !NativeMethods.GetCursorPos(ref p) || WindowFromPoint(p) != helper) return;
        // Completing the remote ticket releases its held input under the peer
        // gate. Never take that gate or call SendInput under the session lock.
        var probe = ticket == 0 ? null : RemoteDrag.Capture(ticket);
        if (ticket != 0 && (probe == null || probe.Machine2 != (ID)token)) return;

        Session s;
        lock (gate)
        {
            s = current;
            if (s == null || s.Token != token || !s.Source || s.Returning != (ticket != 0) || !Eligible(s) ||
                (s.Returning ? probe.Src != s.Link.Peer : !DragDrop.MouseDown) || !s.Claim(Now)) return;
        }

        if (s.Controller)
        {
            DragDrop.StopSelectionProbe();
            // Drop onto our own non-accepting helper only. The source never
            // sees a Move result, even with Shift held.
            // Never swallow the physical release until the tagged cleanup
            // actually succeeded. An early up or cancellation can race here.
            if (current != s || !NativeMethods.GetCursorPos(ref p) || WindowFromPoint(p) != helper ||
                DragDrop.SelectionTicket(helper) != signedToken || !DragDrop.MouseDown ||
                current != s || !InputSimulation.MouseUp())
            { lock (gate) End(s); return; }
            DragDrop.HideSelectionTarget(helper, signedToken);
            lock (gate)
            {
                if (current != s) return;
                swallowLeft = true;
                DragDrop.MouseDown = false;
            }
        }
        if (bytes.Length <= 16 || (bytes.AsSpan(0, 4).SequenceEqual("IMG1"u8) && s.Link.Selections.Allowed != 2))
        { lock (gate) End(s); return; }
        lock (gate)
            if (current == s && !s.Ending && Eligible(s)) s.Link.Selections.Queue(token, bytes);
    }

    internal static bool MaySend(LiteLink link, int token)
    {
        lock (gate) return current is { Source: true, Claimed: true } s && s.Matches(link, token, Now) && Eligible(s);
    }

    internal static bool Expects(LiteLink link, int token)
    {
        lock (gate) return current is { Source: false, Claimed: false } s && s.Matches(link, token, Now) && Eligible(s);
    }

    internal static void Receive(LiteLink link, int token, byte[] bytes)
    {
        Session s;
        lock (gate)
        {
            s = current;
            if (s == null || s.Source || !s.Matches(link, token, Now) || !Eligible(s) ||
                (bytes.AsSpan().StartsWith("IMG1"u8) && s.Link.Selections.Allowed != 2) ||
                (s.Controller && !DragDrop.MouseDown) || !s.Claim(Now)) return;
            if (s.Controller)
            {
                swallowLeft = true;
                DragDrop.MouseDown = false;
            }
        }
        if (s.Controller) DragDrop.CancelPendingReturn();
        _ = Prepare(s, bytes);
    }

    private static async Task Prepare(Session s, byte[] bytes)
    {
        try
        {
            var content = await Task.Run(() => SelectionContent.Decode(bytes)).ConfigureAwait(false);
            for (int i = 0; i < 100; ++i)
            {
                lock (gate)
                {
                    if (current != s) return;
                    if (!Eligible(s) || content == null || (content.IsPicture && s.Link.Selections.Allowed != 2) ||
                        DragDrop.IsDropping || DragDrop.IsDragging) break;
                    // Never start the local drag over the previous parking spot.
                    if (s.Positioned && MachineStuff.NewDesMachineID == Common.MachineID)
                    {
                        s.Drop = SelectionDrop.TryStart(content, SelectionTrial.Preview, _ =>
                        {
                            lock (gate) End(s);
                        });
                        if (s.Drop != null) return;
                        break;
                    }
                }
                await Task.Delay(10).ConfigureAwait(false);
            }
        }
        catch (Exception) { }
        lock (gate) End(s);
    }

    private static void Release(Session s, int stamp = 0)
    {
        if (!Eligible(s) || !s.Authorize(Now, stamp, s.Drop?.Ready == true, out int echo))
        {
            Post(s, Wire.Cancel);
            End(s, false);
            return;
        }
        if (s.Source)
        {
            Post(s, Wire.Finish, echo);
            End(s, false);
            return;
        }
        Point position = default;
        if (!NativeMethods.GetCursorPos(ref position) || !s.Drop.Release(position)) End(s);
        if (s.Controller) Post(s, Wire.Cancel); // retire the other PC's source state
    }

    // Only a real button-up on the controller may authorize a drop. Synthetic
    // cleanup releases, untagged input and local takeover are never permission.
    internal static bool PhysicalMouse(int message, bool injected)
    {
        if (current == null && !swallowLeft && !swallowRight) return false;
        if (message == WM.WM_MOUSEMOVE && current is not { Controller: false }) return false;
        lock (gate)
        {
            var s = current;
            if (message == WM.WM_RBUTTONUP && swallowRight) { swallowRight = false; return true; }
            if (message == WM.WM_LBUTTONDOWN) { swallowLeft = false; End(s); return false; }
            if (message == WM.WM_LBUTTONUP)
            {
                bool consumed = swallowLeft;
                swallowLeft = false;
                if (!injected && s is { Controller: true, Claimed: true }) Release(s);
                else End(s);
                return consumed;
            }
            if (s == null) return false;
            if (message == WM.WM_RBUTTONDOWN && s.Controller && s.Claimed)
            {
                End(s);
                swallowRight = true;
                return true;
            }
            if (!s.Controller || message is WM.WM_RBUTTONDOWN or WM.WM_MBUTTONDOWN or WM.WM_XBUTTONDOWN)
                End(s);
            return false;
        }
    }

    internal static int ReturnToken => current is { Returning: true, Controller: true } s ? s.Token : 0;
    internal static void ReturnPosition(int token, bool moved)
    {
        if (token == 0) return;
        lock (gate)
        {
            if (current is not { Returning: true, Controller: true } s || s.Token != token) return;
            if (moved) s.Positioned = true;
            else End(s);
        }
    }

    internal static void Motion(LiteLink link, bool moved)
    {
        if (current == null) return;
        lock (gate)
        {
            if (current is not { } s) return;
            if (!moved || s.Link != link || s.Controller) End(s);
            else if (!s.Source) s.Positioned = true;
        }
    }

    internal static void RemoteInput(LiteLink link, DATA packet)
    {
        if (current == null) return;
        if (InputQueue.Move(packet)) return;
        lock (gate)
        {
            var s = current;
            if (s == null) return;
            if (s.Link != link || packet.Type == PackageType.ByeBye ||
                (packet.Type == PackageType.HideMouse && !s.Returning) ||
                (packet.Type == PackageType.Keyboard && packet.Kd.wVk == (int)VK.ESCAPE) ||
                (packet.Type == PackageType.Mouse && HeldInput.Button(packet.Md) != 0)) End(s);
        }
    }
}
