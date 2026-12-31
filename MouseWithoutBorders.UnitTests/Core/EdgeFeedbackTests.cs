// Licensed under the MIT license.
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgeFeedbackTests
{
    private const ID Here = (ID)17, There = (ID)22;
    private static readonly MyRectangle Desktop = new() { Left = -1600, Top = -300, Right = 1200, Bottom = 900 };

    [TestMethod]
    public void LaunchAndResetUseSelectedStrongValues()
    {
        var expected = new EdgeProfile(EdgeMode.Heavy, 1250, 63, 58);
        Assert.AreEqual(expected, EdgeLab.Startup);
        Assert.AreEqual(expected, EdgeProfile.Default(EdgeMode.Heavy));
    }

    [TestMethod]
    public void MeterUsesConfirmedCreditAndWaitsForHandoffBeforeFlashing()
    {
        var saved = EdgeFeedback.Sink;
        var events = new List<(ID Desktop, EdgeCue Cue)>();
        try
        {
            EdgeFeedback.Sink = (id, cue) => events.Add((id, cue));
            var push = new EdgePush();
            long now = EdgeLab.Now;
            bool Move(int dt, int extra, int y = 300) => push.Allow(EdgeLab.Startup, 0, Here, There,
                Desktop, 1199 + extra, y, null, now + dt);
            Assert.IsFalse(Move(0, 12000));
            Assert.AreEqual(0, events.Single().Cue.Percent);
            Assert.IsFalse(Move(10, 4000));
            Assert.AreEqual(15, events.Last().Cue.Percent);
            Assert.AreEqual(100, events.Last().Cue.Energy);
            Assert.IsFalse(Move(12, 0, 100));
            Assert.AreNotEqual(events[1].Cue.Along, events.Last().Cue.Along);
            Assert.AreEqual(15, events.Last().Cue.Percent);
            Assert.IsFalse(Move(30, 4000));
            Assert.IsFalse(Move(50, 4000));
            Assert.IsTrue(Move(63, 4000));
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
        finally { EdgeFeedback.Sink = saved; EdgeLab.Clear(); }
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
            EdgeLook.Current = EdgeLook.Default;
            EdgeFeedback.Sink = (id, cue) => seen.Add((id, cue));
            using var socket = new TcpSk(true, null, SocketStatus.Connected, "Lab") { MachineId = (uint)There };
            var link = new LiteLink(null, socket, new PacketWindow(), 0);
            void Send(int x, int y, ID sender = There) => link.Control(new DATA
            {
                Type = PackageType.Hi, Src = sender, Des = Common.MachineID,
                Md = new MOUSEDATA { dwFlags = EdgeCue.Tag, X = x, Y = y },
            });
            var pressure = new EdgeCue(CueKind.Push, "Right", 0, 65, 82, 10, 58).Encode(10);
            Send(pressure.X, pressure.Y);
            Send(-1, 1, Here);
            Assert.IsFalse(link.EdgeCapable);
            Assert.AreEqual(0, seen.Count);
            Send(-1, 1);
            Assert.IsTrue(link.EdgeCapable);
            Send(pressure.X, pressure.Y);
            Assert.AreEqual(65, seen.Single().Cue.Percent);
            Assert.AreEqual(Common.MachineID, seen.Single().Desktop);
            EdgeLook.Current = look with { Enabled = false };
            Send(pressure.X, pressure.Y);
            Assert.AreEqual(1, seen.Count);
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
            var box = EdgeOverlay.RegionFor(desktop, p, side, EdgeLook.Default);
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
        var look = EdgeLook.Default;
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int WindowFlags(IntPtr handle, int index);

    [STATestMethod]
    public void LayeredSurfaceIgnoresClicksHidesOnCancelAndNeverActivates()
    {
        using var overlay = new EdgeOverlay();
        var desktop = SystemInformation.VirtualScreen;
        var cue = new EdgeCue(CueKind.Push, "Right", 32768, 74, 60, 0, 90);
        overlay.Render(cue, EdgeLook.Default, 1, desktop);
        Assert.IsTrue(overlay.Visible);
        const int flags = 0x08000000 | 0x20 | 0x80 | 0x80000 | 8;
        Assert.AreEqual(flags, WindowFlags(overlay.Handle, -20) & flags);
        Assert.AreNotSame(overlay, System.Windows.Forms.Form.ActiveForm);
        overlay.Render(cue with { Kind = CueKind.Cancel }, EdgeLook.Default, 8, desktop);
        Assert.IsFalse(overlay.Visible);
    }
}
