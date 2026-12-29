// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class CursorCircleTests
{
    [STATestMethod]
    public void TrayStartsInAAndOnlyChangesParkingWhenEnabledAndExposed()
    {
        var primary = MachineStuff.primaryScreenBounds;
        var desktop = MachineStuff.desktopBounds;
        var saved = Setting.Values;
        string folder = Directory.CreateTempSubdirectory("cursor-choice-").FullName;
        try
        {
            string prefs = Path.Combine(folder, "prefs.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            var screen = new MyRectangle { Right = 1920, Bottom = 1080 };
            MachineStuff.primaryScreenBounds = MachineStuff.desktopBounds = screen;
            Assert.IsFalse(Common.BottomParking);
            using var menu = FrmScreen.CursorTestMenu();
            var a = (ToolStripMenuItem)menu.DropDownItems["cursorTestStandard"]!;
            var g = (ToolStripMenuItem)menu.DropDownItems["cursorTestBottom"]!;
            Assert.IsTrue(a.Checked && !g.Checked && g.Enabled);
            for (int i = 0; i < 100; i++)
            {
                g.PerformClick();
                Assert.IsTrue(g.Checked && !a.Checked);
                Assert.AreEqual(new Point(960, 1079), Common.CursorParkingPoint(screen, true));
                Assert.AreEqual(new Point(960, 540), Common.CursorParkingPoint(screen, false));
                a.PerformClick();
                Assert.IsTrue(a.Checked && !g.Checked);
                Assert.AreEqual(new Point(960, 4), Common.CursorParkingPoint(screen, true));
            }
            g.PerformClick();
            MachineStuff.desktopBounds = new MyRectangle { Right = 1920, Bottom = 2160 };
            Assert.AreEqual(new Point(960, 4), Common.CursorParkingPoint(screen, true));
            using var blocked = FrmScreen.CursorTestMenu();
            Assert.IsFalse(blocked.DropDownItems["cursorTestBottom"]!.Enabled);
            MachineStuff.desktopBounds = screen;
            Setting.Values.HideMouse = false;
            using var off = FrmScreen.CursorTestMenu();
            Assert.IsFalse(off.DropDownItems["cursorTestBottom"]!.Enabled);
        }
        finally
        {
            MachineStuff.primaryScreenBounds = primary;
            MachineStuff.desktopBounds = desktop;
            Common.BottomParking = false;
            Setting.Values = saved;
            Directory.Delete(folder, true);
        }
    }

    [STATestMethod]
    public void WindowsReportsOutwardMotionAndCircularPathsAtBothFixedPoints()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        var original = Cursor.Position;
        var desktop = MachineStuff.desktopBounds;
        var bounds = Screen.PrimaryScreen!.Bounds;
        var screen = new MyRectangle { Right = bounds.Right, Bottom = bounds.Bottom };
        int handle = 0, samples = 0;
        Point proposed = default;
        var tag = new IntPtr(Random.Shared.Next(1, int.MaxValue));
        // Observe only this test's synthetic motion inside the x64 low-level
        // callback. Leave the physical pointer at the reference point.
        NativeMethods.HookProc observe = (code, message, data) =>
        {
            if (code < 0 || message != WM.WM_MOUSEMOVE || Marshal.ReadIntPtr(data, 24) != tag)
                return NativeMethods.CallNextHookEx(handle, code, message, data);
            proposed = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
            ++samples;
            return 1;
        };
        Point Move(Point reference, int dx, int dy)
        {
            int prior = samples;
            NativeMethods.INPUT64 input = default;
            input.mi.dwFlags = (int)NativeMethods.MOUSEEVENTF.MOVE;
            input.mi.dx = dx;
            input.mi.dy = dy;
            input.mi.dwExtraInfo = tag;
            Assert.AreEqual(1u, NativeMethods.SendInput64(1, ref input, Marshal.SizeOf<NativeMethods.INPUT64>()));
            Assert.IsTrue(SpinWait.SpinUntil(() => { Application.DoEvents(); return samples > prior; }, 1000));
            Assert.AreEqual(reference, Cursor.Position);
            return new Point(proposed.X - reference.X, proposed.Y - reference.Y);
        }

        void Note(string text)
        {
            if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string temp)
                File.AppendAllText(Path.Combine(temp, "mwb-settings-stage-cursor-motion.txt"), text + Environment.NewLine);
        }

        try
        {
            MachineStuff.desktopBounds = screen;
            handle = NativeMethods.SetWindowsHookEx(WM.WH_MOUSE_LL, observe, NativeMethods.GetModuleHandle(null), 0);
            Assert.AreNotEqual(0, handle);
            using var dot = new FormDot();
            foreach (bool bottom in new[] { false, true })
            {
                Common.BottomParking = bottom;
                Point anchor = Common.CursorParkingPoint(screen, true);
                Cursor.Position = anchor;
                dot.ShowAt(anchor);
                Application.DoEvents();
                var down = Move(anchor, 0, 12);
                var up = Move(anchor, 0, -12);
                Note($"Bottom={bottom} position={anchor} down={down.Y} up={up.Y}");
                Assert.IsTrue(down.Y > 4 && up.Y < -4, "Windows clipped vertical movement at the parking point.");
                dot.Hide();
                // One Windows desktop models a seam at x=0. Switch between
                // a neutral reference on the local half and the real parked
                // point on the remote half. No network or second PC here.
                var middle = new Point(bounds.Width / 2, bounds.Height / 2);
                foreach (int direction in new[] { 1, -1 })
                foreach (int radius in new[] { 80, 176 })
                {
                    const int steps = 96, rounds = 5;
                    Point Position(int i)
                    {
                        double t = 2 * Math.PI * (i % steps) / steps;
                        return new Point((int)Math.Round(-radius * Math.Cos(t)), (int)Math.Round(direction * radius * Math.Sin(t)));
                    }
                    bool remote = false;
                    Point previous = Position(0);
                    Cursor.Position = middle;
                    Application.DoEvents();
                    int crossings = 0, x = 0, y = 0, lost = 0;
                    var closures = new List<string>();
                    for (int i = 1; i <= rounds * steps; ++i)
                    {
                        Point next = Position(i);
                        int dx = next.X - previous.X, dy = next.Y - previous.Y;
                        Point change = Move(remote ? anchor : middle, dx, dy);
                        x += change.X;
                        y += change.Y;
                        if (Math.Abs(dy) >= 5 && dy * change.Y <= 0) lost++;
                        if (Math.Abs(dx) >= 5 && dx * change.X <= 0) lost++;
                        if ((next.X >= 0) != remote)
                        {
                            remote = !remote;
                            if (!remote) dot.Hide();
                            Cursor.Position = remote ? anchor : middle;
                            if (remote) dot.ShowAt(anchor);
                            Application.DoEvents();
                            crossings++;
                        }
                        previous = next;
                        if (i % steps == 0) closures.Add($"({x},{y})");
                    }
                    Note($"Bottom={bottom} direction={direction} r={radius} crossings={crossings} lost={lost} cumulative closure: {string.Join(" ", closures)}");
                    Assert.AreEqual(2 * rounds, crossings);
                    Assert.AreEqual(0, lost, "Lost or reversed a substantial movement component");
                }
            }
        }
        finally
        {
            if (handle != 0) NativeMethods.UnhookWindowsHookEx(handle);
            GC.KeepAlive(observe);
            Common.BottomParking = false;
            MachineStuff.desktopBounds = desktop;
            Cursor.Position = original;
        }
    }
}
