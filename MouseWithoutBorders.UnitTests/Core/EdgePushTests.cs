// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class EdgePushTests
{
    private static readonly MyRectangle Desktop = new() { Left = -1600, Top = -900, Right = 1920, Bottom = 1080 };
    private const ID Here = (ID)1, There = (ID)2;

    [STATestMethod]
    public void WindowsDeliversSustainedOutwardMotionAtAllFourEdges()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        var original = Cursor.Position;
        var screen = Screen.PrimaryScreen!.Bounds;
        var bounds = new MyRectangle { Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom };
        int handle = 0, samples = 0;
        Point proposed = default;
        var tag = new IntPtr(Random.Shared.Next(1, int.MaxValue));
        // Capture only our tagged movement before clipping. Swallowing it
        // keeps the pointer at the edge between consecutive reports.
        NativeMethods.HookProc observe = (code, message, data) =>
        {
            if (code < 0 || message != WM.WM_MOUSEMOVE || Marshal.ReadIntPtr(data, 24) != tag)
                return NativeMethods.CallNextHookEx(handle, code, message, data);
            proposed = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
            ++samples;
            return 1;
        };
        static int Encode(int delta) => delta + (delta < 0 ? -Event.MOVE_MOUSE_RELATIVE : Event.MOVE_MOUSE_RELATIVE);

        try
        {
            handle = NativeMethods.SetWindowsHookEx(WM.WH_MOUSE_LL, observe, NativeMethods.GetModuleHandle(null), 0);
            Assert.AreNotEqual(0, handle);
            foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
            {
                var anchor = new Point(
                    dx == 0 ? screen.Width / 2 : dx < 0 ? screen.Left : screen.Right - 1,
                    dy == 0 ? screen.Height / 2 : dy < 0 ? screen.Top : screen.Bottom - 1);
                Cursor.Position = anchor;
                Application.DoEvents();
                var local = new EdgePush();
                var remote = new EdgePush();
                Assert.IsFalse(local.Allow(2, Here, There, bounds, anchor.X, anchor.Y, null, 0));
                Assert.IsFalse(remote.Allow(2, There, Here, bounds, anchor.X, anchor.Y, Point.Empty, 0));
                int pushed = 0;
                for (int tick = 1; tick <= 24 && pushed < 24; ++tick)
                {
                    int prior = samples;
                    NativeMethods.INPUT64 input = default;
                    input.mi.dwFlags = (int)NativeMethods.MOUSEEVENTF.MOVE;
                    input.mi.dx = dx * 8;
                    input.mi.dy = dy * 8;
                    input.mi.dwExtraInfo = tag;
                    Assert.AreEqual(1u, NativeMethods.SendInput64(1, ref input, Marshal.SizeOf<NativeMethods.INPUT64>()));
                    Assert.IsTrue(SpinWait.SpinUntil(() => { Application.DoEvents(); return samples > prior; }, 1000));
                    Assert.AreEqual(anchor, Cursor.Position);
                    Assert.AreEqual(anchor, EdgePush.OnScreen(bounds, proposed.X, proposed.Y));
                    int mx = proposed.X - anchor.X, my = proposed.Y - anchor.Y;
                    int travel = mx * dx + my * dy;
                    Assert.IsTrue(travel > 0, $"Lost outward movement at {anchor}, got {proposed}.");
                    pushed += travel;
                    var motion = EdgePush.DecodeMotion(Encode(mx), Encode(my));
                    Assert.AreEqual(pushed >= 24, local.Allow(2, Here, There, bounds, proposed.X, proposed.Y, null, tick));
                    Assert.AreEqual(pushed >= 24, remote.Allow(2, There, Here, bounds, anchor.X, anchor.Y, motion, tick));
                }
                Assert.IsTrue(pushed >= 24);
            }
        }
        finally
        {
            if (handle != 0) NativeMethods.UnhookWindowsHookEx(handle);
            GC.KeepAlive(observe);
            Cursor.Position = original;
        }
    }

    [TestMethod]
    public void DiagonalOvershootNeverPutsAnEntryPointBeyondTheScreen()
    {
        Assert.AreEqual(new Point(-1600, -900), EdgePush.OnScreen(Desktop, -1999, -1001));
        Assert.AreEqual(new Point(1919, 1079), EdgePush.OnScreen(Desktop, 2000, 1100));
        Assert.AreEqual(new Point(1919, 42), EdgePush.OnScreen(Desktop, 2100, 42));
        Assert.AreEqual(new Point(-75, -65), EdgePush.OnScreen(Desktop, -75, -65));
    }

    [TestMethod]
    [DataRow(1, 8)]
    [DataRow(2, 24)]
    public void ContactNeverCrossesAndOnlyAdditionalOutwardPixelsCount(int level, int threshold)
    {
        foreach (var (x, y, dx, dy) in new[]
        {
            (-1600, 100, -1, 0), (1919, 100, 1, 0), (100, -900, 0, -1), (100, 1079, 0, 1),
        })
        foreach (bool remote in new[] { false, true })
        {
            var push = new EdgePush();
            bool Move(int pixels, long tick)
            {
                var delta = new Point(dx * pixels, dy * pixels);
                return remote
                    ? push.Allow(level, There, Here, Desktop, x, y, delta, tick)
                    : push.Allow(level, Here, There, Desktop, x + delta.X, y + delta.Y, null, tick);
            }
            Assert.IsFalse(Move(400, 0), "Even a fast move must first touch the edge.");
            Assert.IsFalse(Move(threshold - 1, 1));
            Assert.IsFalse(Move(0, 2));
            Assert.IsTrue(Move(1, 2), "High-frequency samples can share a clock tick.");
            Assert.IsFalse(Move(400, 3), "A completed push cannot trigger a second crossing.");
        }
    }

    [TestMethod]
    public void MotionParallelToTheEdgeAndWaitingDoNotCrossOrKeepAnOldPushAlive()
    {
        var push = new EdgePush();
        bool Slide(int dx, int y, long tick) =>
            push.Allow(1, There, Here, Desktop, 1919, y, new Point(dx, 37), tick);
        Assert.IsFalse(Slide(1, 0, 0));
        Assert.IsFalse(Slide(7, 37, 10));
        for (int i = 2; i <= 23; i++) Assert.IsFalse(Slide(0, i * 37, i * 10));
        Assert.IsFalse(Slide(1, 900, 235));
        Assert.IsFalse(Slide(7, 900, 500));
        Assert.IsFalse(Slide(7, 900, 501));
        Assert.IsTrue(Slide(1, 900, 502));
    }

    [TestMethod]
    public void DirectionScreenTargetAndStrengthChangesDiscardThePartialPush()
    {
        var push = new EdgePush();
        bool Move(int dx, int x = 1919, int level = 1, ID target = There) =>
            push.Allow(level, Here, target, Desktop, x, 100, new Point(dx, 0), 42);
        Assert.IsFalse(Move(0));
        Assert.IsFalse(Move(7));
        Assert.IsFalse(Move(-1));
        Assert.IsFalse(Move(8));
        Assert.IsFalse(Move(7));
        Assert.IsFalse(Move(0, 1890));
        Assert.IsFalse(Move(8));
        Assert.IsFalse(Move(7));
        Assert.IsFalse(Move(-8, -1600));
        Assert.IsFalse(Move(-7, -1600));
        Assert.IsFalse(Move(1));
        Assert.IsFalse(Move(7));
        Assert.IsFalse(Move(1, target: (ID)3));
        Assert.IsFalse(Move(24, level: 2, target: (ID)3));
        Assert.IsFalse(Move(23, level: 2, target: (ID)3));
        Assert.IsTrue(Move(1, level: 2, target: (ID)3));
        Assert.IsTrue(Move(0, level: 0));
        Assert.IsTrue(Move(0, level: 0));
    }

    [TestMethod]
    public void RelativeMovementRetainsBothSignsAndDoesNotSharePressureBetweenControllers()
    {
        int bias = Event.MOVE_MOUSE_RELATIVE;
        Assert.AreEqual(new Point(-6, 7), EdgePush.DecodeMotion(-bias - 6, bias + 7));
        Assert.AreEqual(new Point(9, -4), EdgePush.DecodeMotion(bias + 9, -bias - 4));
        Assert.AreEqual(Point.Empty, EdgePush.DecodeMotion(-bias, bias));
        Assert.AreEqual(Point.Empty, EdgePush.DecodeMotion(0, 0));
        var first = new PacketWindow();
        var second = new PacketWindow();
        bool Push(PacketWindow peer) =>
            peer.RelativePush.Allow(1, There, Here, Desktop, 100, -900, EdgePush.DecodeMotion(bias, -bias - 4), 50);
        Assert.IsFalse(Push(first));
        Assert.IsFalse(Push(first));
        Assert.IsFalse(Push(second));
        Assert.IsFalse(Push(second));
        Assert.IsTrue(Push(first));
        Assert.IsTrue(Push(second));
    }

    [TestMethod]
    public void OldAndUnknownSettingsDefaultToNoneAndChangesAreDurableOrRolledBack()
    {
        string folder = Directory.CreateTempSubdirectory("mwb-push-").FullName;
        try
        {
            string path = Path.Combine(folder, "prefs.json");
            MouseWithoutBorders.Class.Settings Read() => new(new SettingsUtils(path), false);
            PortableSettingsStore.Write(path, """{"properties":{"SecurityKey":{"value":"test-key"},"MachineMatrixString":[]}}""");
            Assert.AreEqual(0, Read().EdgeResistance);
            PortableSettingsStore.Write(path, """{"properties":{"SecurityKey":{"value":"test-key"},"MachineMatrixString":[],"EdgeResistance":99}}""");
            var settings = Read();
            Assert.AreEqual(0, settings.EdgeResistance);
            settings.EdgeResistance = 1;
            Assert.AreEqual(1, Read().EdgeResistance);
            settings.EdgeResistance = 2;
            Assert.AreEqual(2, Read().EdgeResistance);
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => settings.EdgeResistance = -1);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.ThrowsException<IOException>(() => settings.EdgeResistance = 0);
            Assert.AreEqual(2, settings.EdgeResistance);
            Assert.AreEqual(2, Read().EdgeResistance);
            settings.EdgeResistance = 0;
            Assert.AreEqual(0, Read().EdgeResistance);
        }
        finally { Directory.Delete(folder, true); }
    }
}
