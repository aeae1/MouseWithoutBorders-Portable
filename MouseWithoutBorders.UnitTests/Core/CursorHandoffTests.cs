// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using System.Drawing.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class CursorHandoffTests
{
    [TestMethod]
    public void HandoffPreservesTheRelativeMotionOriginAndHideDisabledPosition()
    {
        var primary = new MyRectangle { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        Assert.AreEqual(new Point(960, 4), Common.CursorParkingPoint(primary, hide: true));
        Assert.AreEqual(new Point(960, 540), Common.CursorParkingPoint(primary, hide: false));

        var offset = new MyRectangle { Left = -1919, Top = -100, Right = 0, Bottom = 979 };
        Assert.AreEqual(new Point(-960, 4), Common.CursorParkingPoint(offset, hide: true));
        Assert.AreEqual(new Point(-960, 439), Common.CursorParkingPoint(offset, hide: false));
    }

    [STATestMethod]
    public void HelperCentersBeforeShowAndReusesOneAlmostInvisibleWindow()
    {
        using var dot = new FormDot();
        IntPtr window = dot.Handle;
        IntPtr cursor = dot.Cursor.Handle;
        Assert.IsTrue(dot.TopMost);
        Assert.IsFalse(dot.ShowInTaskbar);
        Assert.AreEqual(1, (int)(255 * dot.Opacity));
        foreach (Point center in new[] { new Point(960, 4), new Point(-960, 4), new Point(1920, 4) })
        {
            dot.SetPosition(center);
            Assert.AreEqual(new Rectangle(center.X - 2, center.Y - 2, 4, 4), dot.Bounds);
            Assert.AreEqual(window, dot.Handle);
            Assert.AreEqual(cursor, dot.Cursor.Handle);
            Assert.IsFalse(dot.Visible);
        }
    }

    [STATestMethod]
    public void NativeHandoffCursorPreservesEveryBackgroundPixel()
    {
        using var dot = new FormDot();
        var cursor = dot.Cursor;
        using var canvas = new Bitmap(cursor.Size.Width, cursor.Size.Height, PixelFormat.Format24bppRgb);
        foreach (Color background in new[] { Color.Black, Color.White, Color.FromArgb(46, 139, 87) })
        {
            using (var graphics = Graphics.FromImage(canvas))
            {
                graphics.Clear(background);
                cursor.Draw(graphics, new Rectangle(Point.Empty, canvas.Size));
            }

            for (int y = 0; y < canvas.Height; y++)
            {
                for (int x = 0; x < canvas.Width; x++)
                {
                    Assert.AreEqual(background.ToArgb(), canvas.GetPixel(x, y).ToArgb(), $"Changed pixel at {x}, {y}.");
                }
            }
        }
    }

    [TestMethod]
    public void EarlyHintsMustBeFreshAndNewerThanTheLastReturn()
    {
        Assert.IsTrue(CursorTrial.Fresh(101, 100, 101));
        Assert.IsTrue(CursorTrial.Fresh(101, 100, 101 + CursorTrial.MaxAgeMs));
        Assert.IsFalse(CursorTrial.Fresh(101, 100, 102 + CursorTrial.MaxAgeMs));
        Assert.IsFalse(CursorTrial.Fresh(100, 100, 101));
        Assert.IsFalse(CursorTrial.Fresh(99, 100, 101));
        Assert.IsFalse(CursorTrial.Fresh(102, 100, 101));
    }

    [STATestMethod]
    public void CursorTrialStartsStandardAndCanSwitchBackWithoutRestart()
    {
        Assert.AreEqual(CursorMode.Standard, CursorTrial.Mode);
        using var menu = FrmScreen.CursorTestMenu();
        var standard = (ToolStripMenuItem)menu.DropDownItems["cursorTestStandard"]!;
        var early = (ToolStripMenuItem)menu.DropDownItems["cursorTestEarly"]!;
        try
        {
            Assert.IsTrue(standard.Checked && !early.Checked);
            early.PerformClick();
            Assert.IsTrue(CursorTrial.Mode == CursorMode.Early && early.Checked && !standard.Checked);
            standard.PerformClick();
            Assert.IsTrue(CursorTrial.Mode != CursorMode.Early && !early.Checked && standard.Checked);
        }
        finally { CursorTrial.Mode = CursorMode.Standard; }
    }

    private sealed class HintReceiver : System.Windows.Forms.Form
    {
        internal int? Coordinate;
        internal long Sent;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == CursorTrial.PrepareMessage)
            {
                Coordinate = m.WParam.ToInt32();
                Sent = m.LParam.ToInt64();
                return;
            }
            base.WndProc(ref m);
        }
    }

    [STATestMethod]
    public void HintsDoNotWaitForTheReceiverAndRejectUnrelatedWindows()
    {
        using var window = new HintReceiver();
        uint pid = (uint)Environment.ProcessId;
        try
        {
            CursorTrial.Remember(window.Handle, pid + 1);
            Assert.IsFalse(CursorTrial.TryPost(600));
            CursorTrial.Remember(window.Handle, pid);
            long first = Environment.TickCount64;
            Assert.IsTrue(CursorTrial.TryPost(-500));
            Assert.IsNull(window.Coordinate, "The input path waited on the receiver.");
            Application.DoEvents();
            Assert.AreEqual(-500, window.Coordinate.GetValueOrDefault());
            Assert.IsTrue(window.Sent >= first && window.Sent <= Environment.TickCount64);
            window.Dispose();
            Assert.IsFalse(CursorTrial.TryPost(600));
        }
        finally { CursorTrial.Remember(IntPtr.Zero, 0); }
        Assert.IsFalse(CursorTrial.TryPost(600));
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);

    [STATestMethod]
    public void ActiveConsoleHandoffBlanksAndRestoresTheCursorEvenWithoutMotion()
    {
        // Never move the pointer on a developer's workstation.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires the disposable Windows runner's active console.");

        var previous = Cursor.Position;
        try
        {
            using var desktop = new System.Windows.Forms.Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(100, 100, 300, 200),
                Cursor = Cursors.Cross,
            };
            desktop.Show();
            using var dot = new FormDot();
            var handle = dot.Handle;
            var blank = dot.Cursor.Handle;
            for (int i = 0; i < 24; i++)
            {
                var point = new Point(200 + i, 200);
                Cursor.Position = point;
                Application.DoEvents();
                dot.ShowAt(point);
                Application.DoEvents();
                Assert.AreEqual(handle, dot.Handle);
                Assert.AreEqual(point, Cursor.Position);
                Assert.AreEqual(blank, Cursor.Current?.Handle ?? IntPtr.Zero, $"Handoff {i}");
                Assert.IsTrue(GetLayeredWindowAttributes(handle, out _, out var alpha, out _));
                Assert.AreEqual((byte)1, alpha);
                dot.Hide();
                Assert.AreNotEqual(blank, Cursor.Current?.Handle ?? IntPtr.Zero, $"Return {i}");
                Application.DoEvents();
            }
            // An unconfirmed cover must leave input and focus where they
            // were, even if the normal handoff is never delivered.
            var anchor = new Point(450, 4);
            Point origin = Cursor.Position;
            IntPtr focus = NativeMethods.GetForegroundWindow();
            dot.Prepare(anchor, Environment.TickCount64 - 200);
            Assert.IsFalse(dot.Visible);
            long sent = Environment.TickCount64;
            dot.Prepare(anchor, sent);
            Assert.IsTrue(dot.Prepared && dot.Visible);
            Assert.AreEqual(focus, NativeMethods.GetForegroundWindow());
            Assert.AreEqual(origin, Cursor.Position);
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                return !dot.Visible;
            }, 1500), "Unconfirmed cover remained active.");
            Assert.AreEqual(origin, Cursor.Position);
            dot.Prepare(anchor, sent);
            Assert.IsFalse(dot.Visible);

            // An ordinary commit owns the cover from this point onward.
            using var trial = new FormDot();
            trial.Prepare(anchor, Environment.TickCount64);
            Assert.IsTrue(trial.Prepared);
            Cursor.Position = anchor;
            trial.ShowAt(anchor);
            Assert.IsFalse(trial.Prepared);
            long confirmation = Environment.TickCount64;
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                return Environment.TickCount64 - confirmation > 130;
            }, 1500));
            Assert.IsTrue(trial.Visible);
            Assert.AreEqual(anchor, Cursor.Position);
            Assert.AreEqual(trial.Cursor.Handle, Cursor.Current?.Handle ?? IntPtr.Zero);
            long oldHint = Environment.TickCount64;
            trial.ReleaseCover();
            trial.Prepare(anchor, oldHint);
            Assert.IsFalse(trial.Visible || trial.Prepared);
            Assert.AreNotEqual(trial.Cursor.Handle, Cursor.Current?.Handle ?? IntPtr.Zero);
            Cursor.Position = origin;
            Application.DoEvents();

            // A late handoff message must not blank the pointer at its new location.
            dot.ShowAt(new Point(350, 250));
            Application.DoEvents();
            Assert.AreNotEqual(blank, Cursor.Current?.Handle ?? IntPtr.Zero);
            dot.Hide();
        }
        finally
        {
            Cursor.Position = previous;
        }
    }
}
