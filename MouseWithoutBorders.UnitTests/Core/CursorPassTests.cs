// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class CursorPassTests
{
    private static readonly Rectangle ScreenArea = new(0, 0, 1920, 1080);
    private static readonly Point Current = new(1907, 374);
    private static readonly Point Exit = new(1919, 374);

    [TestMethod]
    public void PlanSeparatesPhysicalExitFromLastPositionAndReceiver()
    {
        Point?[] outbound = [null, null, new(1915, 374), new(1903, 374), Current, new(1915, 374)];
        Point?[] inbound = [null, null, new(1915, 374), new(1903, 374), Current, Current];
        foreach (var mode in Enum.GetValues<CursorMode>())
        {
            Assert.AreEqual(outbound[(int)mode], CursorPass.Plan(mode, false, ScreenArea, Current, Exit));
            Assert.AreEqual(inbound[(int)mode], CursorPass.Plan(mode, true, ScreenArea, Current, null));
            Assert.IsNull(CursorPass.Plan(mode, false, ScreenArea, Current, null), "Keyboard shortcut");
        }
        Assert.AreEqual(new Point(1915, 374), CursorPass.Plan(CursorMode.Edge4, false, ScreenArea, Current, new Point(1960, 374)));
        Assert.AreEqual(new Point(16, 374), CursorPass.Plan(CursorMode.Edge16, false, ScreenArea, Current, new Point(-55, 374)));
        var middle = new Point(861, 492);
        Assert.AreEqual(middle, CursorPass.Plan(CursorMode.Edge4, true, ScreenArea, middle, null));
    }

    [TestMethod]
    public void OneMoveAtMostEvenWithClippingOrFailure()
    {
        var clipped = new Point(1909, 374);
        foreach (bool ok in new[] { true, false })
        {
            foreach (bool readable in new[] { true, false })
            {
                var pass = new CursorPass(CursorMode.Edge4, (ID)2);
                int requests = 0;
                for (int i = 0; i < 3; i++)
                    pass.Place(Current, Exit, (x, y) => { requests++; return ok; }, () => readable ? clipped : null);
                Assert.AreEqual(1, requests);
                Assert.AreEqual(1, pass.Attempts);
                Assert.AreEqual(readable ? clipped : ok ? Exit : Current, pass.Anchor);
            }
        }
    }

    [TestMethod]
    public void RapidReversalsPreserveTheOriginAndNeverQueueAnotherReposition()
    {
        int calls = 0;
        var modes = new[] { CursorMode.Edge4, CursorMode.Edge16, CursorMode.Freeze, CursorMode.Hybrid };
        for (int i = 0; i < 10000; i++)
        {
            bool right = (i & 1) == 1;
            bool receiver = (i & 2) != 0;
            int y = 50 + i % 980;
            var exit = new Point(right ? 1919 : 0, y);
            var point = new Point(right ? 1911 : 8, y);
            var pass = new CursorPass(modes[(i / 4) % modes.Length], receiver ? ID.NONE : (ID)2);
            var plan = CursorPass.Plan(pass.Mode, receiver, ScreenArea, point, exit);
            pass.Place(point, plan, (x, dy) => { calls++; point = new Point(x, dy); return true; }, () => point);
            pass.Place(point, new Point(960, 4), (_, _) => throw new Exception("Second move"), () => null);
            Assert.AreEqual(y, point.Y);
            Assert.AreEqual(point, pass.Anchor);
            Assert.AreEqual(pass.Mode == CursorMode.Freeze || (pass.Mode == CursorMode.Hybrid && receiver) ? 0 : 1, pass.Attempts);
        }
        Assert.AreEqual(6250, calls);
    }

    [TestMethod]
    public void StaleHideRequestsCannotOverrideOtherInput()
    {
        const ID local = (ID)1, peer = (ID)2, other = (ID)3;
        Assert.IsTrue(CursorTrial.AcceptHide(peer, peer, local, local, local));
        Assert.IsFalse(CursorTrial.AcceptHide(peer, ID.NONE, local, local, local));
        Assert.IsFalse(CursorTrial.AcceptHide(peer, other, local, local, local));
        Assert.IsFalse(CursorTrial.AcceptHide(peer, peer, other, local, local));
        Assert.IsFalse(CursorTrial.AcceptHide(peer, peer, local, other, local));
        Assert.IsFalse(CursorTrial.AcceptHide(peer, peer, ID.ALL, ID.ALL, local));
        Assert.IsFalse(CursorTrial.AcceptHide(ID.NONE, ID.NONE, local, local, local));
    }

    private sealed class CoverWindow : System.Windows.Forms.Form
    {
        internal int Releases;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x408) { Releases++; return; }
            base.WndProc(ref m);
        }
    }

    [STATestMethod]
    public void FirstLocalOrRemoteInputReleasesCoverOnceWithoutWaitingForAnotherMove()
    {
        using var window = new CoverWindow();
        CursorTrial.Remember(window.Handle, (uint)Environment.ProcessId);
        try
        {
            int count = 0;
            foreach (var owner in new[] { ID.NONE, (ID)2, (ID)3, ID.NONE })
            {
                CursorTrial.MarkCovered();
                CursorTrial.InputFrom(owner);
                CursorTrial.InputFrom(owner);
                Application.DoEvents();
                Assert.AreEqual(++count, window.Releases);
            }
        }
        finally
        {
            CursorTrial.Remember(IntPtr.Zero, 0);
            CursorTrial.InputFrom(ID.NONE);
        }
    }

    [STATestMethod]
    public void ActiveDesktopCanParkHideAndReturnInEveryNewMode()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        Point original = Cursor.Position;
        var monitor = Screen.PrimaryScreen!.Bounds;
        using var dot = new FormDot();
        try
        {
            foreach (var mode in new[] { CursorMode.Edge4, CursorMode.Edge16, CursorMode.Freeze, CursorMode.Hybrid })
            foreach (bool passive in new[] { false, true })
            foreach (bool right in new[] { false, true })
            {
                var edge = new Point(right ? monitor.Right - 1 : monitor.Left, monitor.Top + monitor.Height / 2);
                var current = CursorEdge.Inset(monitor, edge, 10);
                Cursor.Position = current;
                Application.DoEvents();
                var pass = new CursorPass(mode, passive ? ID.NONE : (ID)2);
                pass.Park(passive ? null : edge);
                bool freeze = mode == CursorMode.Freeze || (passive && mode == CursorMode.Hybrid);
                var expected = freeze ? current : CursorEdge.Inset(monitor, edge, mode == CursorMode.Edge16 ? 16 : 4);
                Assert.AreEqual(expected, pass.Anchor);
                Assert.AreEqual(freeze ? 0 : 1, pass.Attempts);
                Assert.IsTrue(CursorTrial.StillAt(expected));
                Common.HideMouseCursor(passive, pass);
                Common.HideMouseCursor(passive, pass);
                dot.ShowAt(expected);
                Application.DoEvents();
                Assert.AreEqual(expected, Cursor.Position);
                Assert.AreEqual(dot.Cursor.Handle, Cursor.Current?.Handle ?? IntPtr.Zero);
                dot.ReleaseCover();
                Cursor.Position = CursorEdge.Inset(monitor, edge, 2);
                Application.DoEvents();
                Assert.IsFalse(CursorTrial.StillAt(expected));
                Assert.AreNotEqual(dot.Cursor.Handle, Cursor.Current?.Handle ?? IntPtr.Zero);
            }
        }
        finally { Cursor.Position = original; }
    }
}
