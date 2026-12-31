// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class EdgeDisplayTests
{
    // Never show the main window. Its normal Load handler starts real services.
    // Use its actual WndProc, including the private wake message, on an STA.
    private sealed class Host : FrmScreen
    {
        internal void ReplaceHandle() => RecreateHandle();
        internal bool DropWake;
        internal bool Dropped;
        protected override void WndProc(ref Message message)
        {
            if (DropWake && message.Msg == EdgeDisplay.WakeMessage)
            {
                Dropped = true;
                DropWake = false;
                return;
            }
            base.WndProc(ref message);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    private static void PumpUntil(Func<bool> condition, string message)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (condition()) return;
            System.Threading.Thread.Sleep(5);
        }
        while (clock.ElapsedMilliseconds < 3000);
        Assert.Fail(message);
    }

    [STATestMethod]
    public void LegacyPeerReachesTheNativeOverlayAndReappearsAfterCancelAndDisable() => Dispatch(false);

    [STATestMethod]
    public void ReplacingTheHostWithAWakeInFlightDoesNotStrandFutureCues() => Dispatch(true);

    [STATestMethod]
    public void HeartbeatDrainsACueWhenThePostedMessageIsLost() => Dispatch(false, true);

    private static void Dispatch(bool recreate, bool dropWake = false)
    {
        var saved = Setting.Values;
        var sink = EdgeFeedback.Sink;
        var observe = EdgeMotion.Observe;
        var look = EdgeLook.Current;
        var profile = EdgeLab.Current;
        var logon = Common.RunOnLogonDesktop;
        var saver = Common.RunOnScrSaverDesktop;
        long counter = MouseWithoutBorders.Core.Helper.WndProcCounter;
        var dir = Directory.CreateTempSubdirectory("edge-dispatch-");
        try
        {
            string prefs = Path.Combine(dir.FullName, "prefs.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.MachineId = 17;
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            EdgeLab.ApplySettings(1, true, 0x00CDB9);
            using var host = new Host();
            var display = new EdgeDisplay(host); // Disposed with its owner.
            typeof(FrmScreen).GetField("edgeDisplay", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(host, display);

            using var socket = new TcpSk(true, null, SocketStatus.Connected, "Peer") { MachineId = 22 };
            var link = new LiteLink(null, socket, new PacketWindow(), 0);
            void Receive(int x, int y, int sync = 0) => link.Control(new DATA
            {
                Type = PackageType.Hi, Src = link.Peer, Des = Common.MachineID,
                Md = new MOUSEDATA { dwFlags = EdgeCue.Tag, X = x, Y = y, WheelDelta = sync },
            });
            Receive(-1, 1, 1); // 1.5.0 can send feedback without six-setting sync.
            Assert.IsTrue(link.EdgeCapable);
            Assert.IsFalse(link.EdgeSyncCapable);

            static EdgeOverlay? VisibleGlow() => Application.OpenForms.OfType<EdgeOverlay>()
                .FirstOrDefault(form => form.IsHandleCreated && form.Visible && IsWindowVisible(form.Handle));
            void ShowAtEdge(string side, bool replace = false)
            {
                var desktop = SystemInformation.VirtualScreen;
                var monitor = Screen.AllScreens.First(s => side == "Left"
                    ? s.Bounds.Left == desktop.Left : s.Bounds.Right == desktop.Right).Bounds;
                int along = (int)((monitor.Top + monitor.Height / 2L - desktop.Top) * 65535 / (desktop.Height - 1));
                var cue = new EdgeCue(CueKind.Push, side, along, 65, 50, 0, 1000);
                var expected = EdgeOverlay.RegionFor(monitor, cue.Anchor(desktop), side, EdgeLook.Current);
                Assert.IsTrue(expected.Width > 0 && expected.Height > 0);
                var wire = cue.Encode(0);
                Receive(wire.X, wire.Y);
                // The first wake was posted to the original HWND. Replace it before
                // pumping any messages. Accept immediate or posted recovery.
                if (replace) host.ReplaceHandle();
                if (host.DropWake)
                {
                    PumpUntil(() => host.Dropped, "Test did not intercept the wake.");
                    display.RecoverWake();
                    StringAssert.Contains(display.Status, "recovered=1");
                }
                PumpUntil(() =>
                {
                    var glow = VisibleGlow();
                    return glow != null && NativeMethods.GetWindowRect(glow.Handle, out var r)
                        && Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) == expected;
                }, $"Missing native glow on {side} at {expected} (replaced host: {replace}).");
            }

            host.DropWake = dropWake;
            ShowAtEdge("Left", recreate);
            ShowAtEdge("Right");
            var cancel = new EdgeCue(CueKind.Cancel, "Right", 32768, 0, 0, 0, 0).Encode(0);
            Receive(cancel.X, cancel.Y);
            PumpUntil(() => VisibleGlow() == null, "Cancelled glow stayed visible.");
            ShowAtEdge("Right");
            EdgeLab.ApplySettings(1, false, 0x00CDB9);
            PumpUntil(() => VisibleGlow() == null, "Disabling glow left the prior overlay visible.");
            EdgeLab.ApplySettings(1, true, 0x00CDB9);
            ShowAtEdge("Left");
        }
        finally
        {
            EdgeFeedback.Sink = sink;
            EdgeMotion.Observe = observe;
            EdgeLook.Current = look;
            EdgeLab.Current = profile;
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
            MouseWithoutBorders.Core.Helper.WndProcCounter = counter;
            Setting.Values = saved;
            dir.Delete(true);
        }
    }
}
