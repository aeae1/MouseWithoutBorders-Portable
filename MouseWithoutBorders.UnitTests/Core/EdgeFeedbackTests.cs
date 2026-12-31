// Licensed under the MIT license.
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;
using Side = MouseWithoutBorders.Core.EdgeMotion.Sides;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeFeedbackTests
{
    private static readonly EdgeLook EnabledLook = EdgeLook.Default with { Enabled = true };
    private const ID Here = (ID)17, There = (ID)22;
    private static readonly MyRectangle Desktop = new() { Left = -1600, Top = -300, Right = 1200, Bottom = 900 };

    [TestMethod]
    public void FreshLaunchUsesNoResistanceAndKeepsJadeMistReadyButDisabled()
    {
        Assert.AreEqual(new EdgeProfile(EdgeMode.None, 0, 0, 0), EdgeLab.Startup);
        Assert.AreEqual(new EdgeLook(Color.FromArgb(0, 205, 185),
            245, 120, 100, 16, 201, false, true, true, false, 212), EdgeLook.Default);
    }

    [TestMethod]
    public void MeterUsesConfirmedCreditAndWaitsForHandoffBeforeFlashing()
    {
        var saved = EdgeFeedback.Sink;
        var look = EdgeLook.Current;
        var events = new List<(ID Desktop, EdgeCue Cue)>();
        try
        {
            EdgeLook.Current = EnabledLook;
            EdgeFeedback.Sink = (id, cue) => events.Add((id, cue));
            var push = new EdgePush();
            var light = EdgeProfile.Default(EdgeMode.Light);
            long now = EdgeLab.Now;
            bool Move(int dt, int extra, int y = 300) => push.Allow(light, 0, Here, There,
                Desktop, 1199 + extra, y, null, now + dt);
            Assert.IsFalse(Move(0, 12000));
            Assert.AreEqual(0, events.Single().Cue.Percent);
            Assert.IsFalse(Move(2, 4000));
            Assert.AreEqual(20, events.Last().Cue.Percent);
            Assert.AreEqual(100, events.Last().Cue.Energy);
            Assert.IsFalse(Move(3, 0, 100));
            Assert.AreNotEqual(events[1].Cue.Along, events.Last().Cue.Along);
            Assert.AreEqual(20, events.Last().Cue.Percent);
            Assert.IsFalse(Move(4, 4000));
            Assert.IsFalse(Move(9, 4000));
            Assert.IsTrue(Move(10, 4000));
            Assert.IsTrue(events.All(e => e.Desktop == Here && e.Cue.Kind == CueKind.Push && e.Cue.Percent < 100));
            EdgeFeedback.Cross(Here, There, new Point(80, 32768), push.ExitSide);
            Assert.AreEqual(Here, events[^2].Desktop);
            Assert.AreEqual(There, events[^1].Desktop);
            Assert.AreEqual(CueKind.Exit, events[^2].Cue.Kind);
            Assert.AreEqual(CueKind.Arrival, events[^1].Cue.Kind);
            Assert.AreEqual("Right", events[^2].Cue.Side);
            Assert.AreEqual("Left", events[^1].Cue.Side);
            Assert.AreEqual(100, events[^1].Cue.Percent);
            Assert.IsFalse(Move(70, 1));
            Assert.IsFalse(Move(74, -1));
            Assert.AreEqual(CueKind.Cancel, events[^1].Cue.Kind);
        }
        finally { EdgeFeedback.Sink = saved; EdgeLook.Current = look; EdgeLab.Clear(); }
    }

    [TestMethod]
    public void DisablingGlowSkipsLocalAndPeerCuesWithoutChangingTheThreshold()
    {
        var saved = EdgeFeedback.Sink;
        var look = EdgeLook.Current;
        try
        {
            EdgeLook.Current = EdgeLook.Default;
            int sent = 0;
            EdgeFeedback.Sink = (_, _) => sent++;
            var push = new EdgePush();
            var light = EdgeProfile.Default(EdgeMode.Light);
            bool Move(long time, int outward) => push.Allow(light, 0, Here, There, Desktop,
                1199 + outward, 300, null, time);
            Assert.IsFalse(Move(0, 1));
            Assert.IsFalse(Move(10, 699));
            Assert.IsTrue(Move(11, 1));
            EdgeFeedback.Cross(Here, There, new Point(80, 32768), push.ExitSide);
            Assert.AreEqual(0, sent);
        }
        finally { EdgeFeedback.Sink = saved; EdgeLook.Current = look; EdgeLab.Clear(); }
    }

    [TestMethod]
    public void PeerFeedbackRequiresNegotiationAndUsesTheExactExitAtCorners()
    {
        var saved = EdgeFeedback.Sink;
        var look = EdgeLook.Current;
        var seen = new List<(ID Desktop, EdgeCue Cue)>();
        var settings = Setting.Values;
        string dir = Directory.CreateTempSubdirectory("edge-fx-").FullName;
        try
        {
            string prefs = Path.Combine(dir, "prefs.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.MachineId = (int)Here;
            EdgeLook.Current = EnabledLook;
            EdgeFeedback.Sink = (id, cue) => seen.Add((id, cue));
            using var socket = new TcpSk(true, null, SocketStatus.Connected, "Lab") { MachineId = (uint)There };
            var link = new LiteLink(null, socket, new PacketWindow(), 0);
            void Send(int x, int y, ID sender = There, int sync = 0) => link.Control(new DATA
            {
                Type = PackageType.Hi, Src = sender, Des = Common.MachineID,
                Md = new MOUSEDATA { dwFlags = EdgeCue.Tag, X = x, Y = y, WheelDelta = sync },
            });
            var pressure = new EdgeCue(CueKind.Push, "Right", 0, 65, 82, 10, 58).Encode(10);
            Send(pressure.X, pressure.Y);
            Send(-1, 1, Here);
            Assert.IsFalse(link.EdgeCapable);
            Assert.AreEqual(0, seen.Count);
            Send(-1, 1);
            Assert.IsTrue(link.EdgeCapable);
            Assert.IsFalse(link.EdgeSyncCapable);
            Send(-1, 1, Here, 2);
            Assert.IsFalse(link.EdgeSyncCapable);
            Send(-1, 1, There, 1);
            Assert.IsTrue(link.EdgeCapable);
            Assert.IsFalse(link.EdgeSyncCapable);
            Send(pressure.X, pressure.Y);
            Assert.AreEqual(65, seen.Single().Cue.Percent);
            Assert.AreEqual(Common.MachineID, seen.Single().Desktop);
            Send(-1, 1, There, 2);
            Assert.IsTrue(link.EdgeCapable);
            Assert.IsTrue(link.EdgeSyncCapable);
            EdgeLook.Current = look with { Enabled = false };
            Send(pressure.X, pressure.Y);
            Assert.AreEqual(1, seen.Count);
            EdgeLook.Current = EnabledLook;
            EdgeFeedback.Cross(There, Here, new Point(68, 0), EdgeCue.ExitFromFlag(EdgeCue.ExitFlag("Right")));
            Assert.AreEqual("Right", seen[^2].Cue.Side);
            Assert.AreEqual("Left", seen[^1].Cue.Side);
            Assert.AreEqual(0, seen[^1].Cue.Along);
            Assert.IsNull(EdgeCue.ExitFromFlag(0));
        }
        finally
        {
            EdgeFeedback.Sink = saved;
            EdgeLook.Current = look;
            Setting.Values = settings;
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void EdgeReportsRoundTripWithBoundedPositionsAndTime()
    {
        foreach (string side in new[] { "Left", "Right", "Top", "Bottom" })
        foreach (int along in new[] { 0, 1, 32000, 65535 })
        foreach (var kind in Enum.GetValues<CueKind>())
        {
            var cue = new EdgeCue(kind, side, along, kind == CueKind.Push ? 57 : 100, 94, 0, kind == CueKind.Push ? 90 : 0);
            var (x, y) = cue.Encode(15);
            Assert.IsTrue(EdgeCue.TryDecode(x, y, 2000, out var remote));
            Assert.AreEqual(cue with { At = 2000, Hold = Math.Max(0, cue.Hold - 15) }, remote);
            Assert.AreEqual(side, EdgeCue.Opposite(EdgeCue.Opposite(side)));
            Rectangle desktop = Rectangle.FromLTRB(-1600, -300, 1200, 900);
            var p = remote.Anchor(desktop);
            Assert.IsTrue(desktop.Contains(p));
            int ratio = EdgeCue.Fraction(side is "Left" or "Right", Desktop, p.X, p.Y);
            Assert.IsTrue(Math.Abs(along - ratio) < 32);
            var box = EdgeOverlay.RegionFor(desktop, p, side, EnabledLook);
            Assert.IsTrue(desktop.Contains(box) && box.Contains(p));
        }
        Assert.IsFalse(EdgeCue.TryDecode(-1, 1, 0, out _));
        Assert.IsFalse(EdgeCue.TryDecode(101 << 20, 1, 0, out _));
        Assert.IsFalse(EdgeCue.TryDecode(0, 101, 0, out _));
        Assert.IsFalse(EdgeCue.TryDecode(0, 1001 << 8, 0, out _));
        Assert.IsFalse(EdgeCue.TryDecode(0, -1, 0, out _));
    }

    [TestMethod]
    public void CoalescesFastMovesAndKeepsTwoScreensIndependent()
    {
        var pending = new EdgeMailbox();
        var batch = new EdgeMailbox.Entry[4];
        var first = new EdgeCue(CueKind.Push, "Right", 0, 0, 10, 100, 58);
        Assert.IsFalse(pending.Offer(ID.ALL, first));
        Assert.IsTrue(pending.Offer(Here, first));
        for (int i = 1; i <= 10000; ++i)
            Assert.IsFalse(pending.Offer(Here, first with { Along = i }));
        Assert.IsFalse(pending.Offer(There, first with { Side = "Left" }));
        Assert.AreEqual(2, pending.Drain(batch));
        Assert.AreEqual(10000, batch[0].Cue.Along);
        Assert.AreEqual(There, batch[1].Desktop);
        Assert.IsFalse(pending.Offer(There, first));
        Assert.IsFalse(pending.SleepIfEmpty());
        Assert.AreEqual(1, pending.Drain(batch));
        Assert.IsTrue(pending.SleepIfEmpty());
        Assert.IsTrue(pending.Offer(Here, first));
    }

    [TestMethod]
    public void ExpiryAndIndividualSwitchesNeverCreatePhantomProgress()
    {
        var look = EnabledLook with { ShowExit = true, Fade = 280 };
        var cue = new EdgeCue(CueKind.Push, "Bottom", 100, 24, 90, 1000, 58);
        Assert.AreEqual(1f, cue.Alpha(look, 1058));
        Assert.IsTrue(cue.Alpha(look, 1080) is > 0 and < 1);
        Assert.AreEqual(0f, cue.Alpha(look, 1149));
        Assert.AreEqual(0f, cue.Alpha(look with { Enabled = false }, 1001));
        Assert.AreEqual(0f, (cue with { Kind = CueKind.Cancel }).Alpha(look, 1001));
        foreach (var kind in new[] { CueKind.Exit, CueKind.Arrival })
        {
            var flash = cue with { Kind = kind, Hold = 0 };
            Assert.AreEqual(.5f, flash.Alpha(look, 1140));
            Assert.AreEqual(0f, flash.Alpha(look, 1280));
            Assert.AreEqual(0f, flash.Alpha(look with { ShowExit = false, ShowArrival = false }, 1001));
        }
    }

    [TestMethod]
    public void GlowOnlyAppearsOnConnectedEdgesIncludingWrapAndGaps()
    {
        Assert.AreEqual(Side.None, EdgeMotion.Routes(-1, 15, true, true));
        Assert.AreEqual(Side.None, EdgeMotion.Routes(4, 15, true, true));
        for (int i = 0; i < 4; i++)
        {
            Assert.AreEqual(Side.None, EdgeMotion.Routes(i, 1 << i, true, true));
            Assert.AreEqual(Side.None, EdgeMotion.Routes(i, 1 << (i ^ 3), false, true));
            Assert.AreEqual(Side.Left | Side.Right | Side.Top | Side.Bottom, EdgeMotion.Routes(i, 15, false, true));
            Assert.AreEqual((i % 2 == 0 ? Side.Right : Side.Left) | (i < 2 ? Side.Bottom : Side.Top),
                EdgeMotion.Routes(i, 15, false, false));
            Assert.AreEqual(Side.Left | Side.Right, EdgeMotion.Routes(i, 15, true, true));
        }
        Assert.AreEqual(Side.Left, EdgeMotion.Routes(3, 1, true, false));
        Assert.AreEqual(Side.Right, EdgeMotion.Routes(0, 8, true, false));
        Assert.AreEqual(Side.Top, EdgeMotion.Routes(3, 2, false, false));
        Assert.AreEqual(Side.Left | Side.Right, EdgeMotion.Routes(1, 9, true, false));
        Assert.IsTrue(EdgeMotion.Blocked(new Point(-1600, -201), new Point(-1600, -300)));
        Assert.IsFalse(EdgeMotion.Blocked(new Point(-1600, -200), new Point(-1600, -300)));
    }

    [TestMethod]
    public void ApproachHasNoPressureAndNeverCountsAsAnAttempt()
    {
        var before = EdgeLab.Read(long.MaxValue);
        var look = EnabledLook;
        var all = Side.Left | Side.Right | Side.Top | Side.Bottom;
        foreach (bool peer in new[] { false, true })
        foreach (int distance in new[] { 1, 20, 119, 120, 121, 211, 212, 213, 500, 501 })
        foreach (var (side, x, y) in new[] {
            ("Left", -1600 + distance, 300), ("Right", 1199 - distance, 300),
            ("Top", 0, -300 + distance), ("Bottom", 0, 899 - distance) })
        {
            var sample = new EdgeMotion(new Point(x, y), peer, 100);
            Assert.IsNull(sample.Project(Desktop, all, 0));
            Assert.IsNull(sample.Project(Desktop, Side.None, 500));
            Assert.AreEqual(distance <= look.Approach, sample.Project(Desktop, all, look.Approach).HasValue);
            var projection = sample.Project(Desktop, all, 500);
            Assert.AreEqual(distance <= 500, projection.HasValue);
            if (projection is not { } cue) continue;
            Assert.AreEqual(side, cue.Side);
            Assert.AreEqual(distance, cue.ApproachPx);
            Assert.AreEqual(0, cue.Percent);
            Assert.AreEqual(0f, cue.Alpha(look with { Approach = 0 }, 101));
            Assert.AreEqual(0f, cue.Alpha(look, 600));
        }
        Assert.IsTrue(EdgeMotion.Near(Desktop, new Point(1199, 42), 0));
        Assert.IsFalse(EdgeMotion.Near(Desktop, new Point(1200, 42), 120));
        Assert.IsFalse(EdgeMotion.Near(Desktop, new Point(-1800, 899), 120));
        var corner = new EdgeMotion(new Point(-1590, -290), true, 100);
        Assert.AreEqual("Left", corner.Project(Desktop, all, 120)?.Side);
        Assert.AreEqual("Top", corner.Project(Desktop, Side.Top, 120)?.Side);
        CollectionAssert.AreEqual(before, EdgeLab.Read(long.MaxValue));
    }

    [TestMethod]
    public void MotionCoalescesWithoutReplacingContactOrArrival()
    {
        var box = new EdgeMailbox();
        var batch = new EdgeMailbox.Entry[4];
        var sample = new EdgeMotion(new Point(1174, 80), false, 120);
        Assert.IsTrue(box.Observe(sample));
        for (int i = 0; i < 5000; i++)
            Assert.IsFalse(box.Observe(sample with { At = i + 120 }));
        var contact = new EdgeCue(CueKind.Push, "Right", 14000, 22, 18, 5119, 58);
        Assert.IsFalse(box.Offer(Here, contact));
        Assert.IsFalse(box.SleepIfEmpty());
        Assert.AreEqual(1, box.Drain(batch, out var last));
        Assert.AreEqual(5119L, last.Value.At);
        Assert.AreEqual(contact, batch[0].Cue);
        var look = EnabledLook;
        var rest = contact with { Percent = 0, Energy = 0, ApproachPx = 23 };
        var arrival = contact with { Kind = CueKind.Arrival };
        Assert.AreEqual(contact, EdgeHover.Frame(contact, rest, look, 5120).Value);
        Assert.AreEqual(arrival, EdgeHover.Frame(arrival, rest, look, 5120).Value);
        Assert.AreEqual(rest, EdgeHover.Frame(contact with { Kind = CueKind.Cancel }, rest, look, 5120).Value);
        Assert.AreEqual(rest, EdgeHover.Frame(contact, rest, look, 5600).Value);
        Assert.IsTrue(box.SleepIfEmpty());
        Assert.IsTrue(box.Observe(default));
        Assert.AreEqual(0, box.Drain(batch, out var cleared));
        Assert.AreEqual(default(EdgeMotion), cleared.Value);
        Assert.IsTrue(box.SleepIfEmpty());
    }

    [TestMethod]
    public void ApproachingAndTouchingRemainVisibleAcrossThousandsOfIdleFrames()
    {
        var look = EnabledLook;
        var history = EdgeLab.Read(long.MaxValue);
        foreach (bool peer in new[] { false, true })
        foreach (int distance in new[] { 0, 1, 55, 119, 211, 212 })
        {
            Point? point = new Point(1199 - distance, 27);
            bool connected = true;
            int checks = 0;
            var state = new EdgeHover(() => { checks++; return point; },
                (sample, style, now) => connected ? sample.Project(Desktop, Side.Right, style.Approach) : null);
            var motion = new EdgeMotion(point.Value, peer, 100);
            var initial = state.Update(motion, look, 100).Value;
            Assert.AreEqual(distance, initial.ApproachPx);
            for (long now = 110; now <= 60100; now += 10)
            {
                var idle = state.Update(null, look, now).Value;
                Assert.AreEqual(0, idle.Percent);
                Assert.AreEqual(distance, idle.ApproachPx);
                Assert.AreEqual(1f, idle.Alpha(look, now));
            }
            Assert.IsTrue(checks is >= 700 and <= 800);
            connected = false;
            Assert.IsNull(state.Update(null, look, 60200));
            connected = true;
            Assert.IsNull(state.Update(null, look, 60300), "A reconnect cannot revive a stale hint.");
            Assert.IsNotNull(state.Update(motion with { At = 61000 }, look, 61000));
            point = new Point(-200, 200);
            Assert.IsNull(state.Update(null, look, 61100));
            Assert.IsNotNull(state.Update(motion with { At = 61200 }, look, 61200));
            Assert.IsNull(state.Update(default(EdgeMotion), look, 61201));
            Assert.IsNotNull(state.Update(motion with { At = 61300 }, look, 61300));
            Assert.IsNull(state.Update(null, look with { Enabled = false }, 61301));
            point = motion.Position;
            Assert.IsNotNull(state.Update(motion with { At = 61400 }, look, 61400));
            Assert.IsNull(state.Update(null, look, 66400), "Do not keep a stale glow after sleep.");
            Assert.IsNotNull(state.Update(motion with { At = 66500 }, look, 66500));
            point = null;
            Assert.IsNull(state.Update(null, look, 66600), "Release when the desktop becomes unavailable.");
        }
        CollectionAssert.AreEqual(history, EdgeLab.Read(long.MaxValue));
    }

    [TestMethod]
    public void AfterTheFiftyMillisecondResetPressureSettlesToAVisibleContact()
    {
        var look = EnabledLook;
        var rest = new EdgeCue(CueKind.Push, "Left", 1234, 0, 0, 100, 150);
        var push = rest with { Percent = 84, Energy = 85, Hold = 50 };
        int previous = 84;
        for (int time = 100; time <= 240; time++)
        {
            var frame = EdgeHover.Frame(push, rest, look, time).Value;
            Assert.AreEqual(1f, frame.Alpha(look, time));
            Assert.IsTrue(frame.Percent <= previous);
            if (time <= 150) Assert.AreEqual(84, frame.Percent);
            previous = frame.Percent;
        }
        Assert.AreEqual(0, previous);
        Assert.IsNull(EdgeHover.Frame(push, null, look, 250));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int WindowFlags(IntPtr handle, int index);

    [STATestMethod]
    public void LayeredSurfaceIgnoresClicksHidesOnCancelAndNeverActivates()
    {
        using var overlay = new EdgeOverlay();
        var desktop = SystemInformation.VirtualScreen;
        var cue = new EdgeCue(CueKind.Push, "Right", 32768, 74, 60, 0, 90);
        overlay.Render(cue with { ApproachPx = 60, Percent = 0 }, EnabledLook, 1, desktop);
        Assert.IsTrue(overlay.Visible);
        overlay.Render(cue, EnabledLook, 1, desktop);
        Assert.IsTrue(overlay.Visible);
        const int flags = 0x08000000 | 0x20 | 0x80 | 0x80000 | 8;
        Assert.AreEqual(flags, WindowFlags(overlay.Handle, -20) & flags);
        Assert.AreNotSame(overlay, System.Windows.Forms.Form.ActiveForm);
        overlay.Render(cue with { Kind = CueKind.Cancel }, EnabledLook, 8, desktop);
        Assert.IsFalse(overlay.Visible);
    }
}
