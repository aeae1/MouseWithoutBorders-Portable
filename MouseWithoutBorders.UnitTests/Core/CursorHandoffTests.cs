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
    public void AReturnOrNewTargetInvalidatesQueuedParkingImmediately()
    {
        var requests = new CursorHideRequest();
        int first = requests.StartCover();
        Assert.IsTrue(requests.IsCurrent(first));
        Action? queued = null;
        requests.Post(a => queued = a, () => Assert.Fail("Late return hid the next handoff."));
        Assert.IsFalse(requests.IsCurrent(first));
        int second = requests.StartCover();
        Assert.IsNotNull(queued, "The return should be queued before starting the next handoff.");
        queued();
        Assert.IsTrue(requests.IsCurrent(second));
        requests.Visible = false;
        Assert.IsFalse(requests.IsCurrent(second));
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
            using var handoff = new CursorParking();
            var target = new Point(450, 4);
            for (int i = 0; i < 24; i++)
            {
                var from = new Point(220 + i, 180);
                Cursor.Position = from;
                Application.DoEvents();
                int moves = 0;
                Assert.IsTrue(handoff.Park(target, () => true, to =>
                {
                    Assert.AreEqual(from, Cursor.Position);
                    Assert.IsTrue(handoff.Blank, "Pointer still visible before parking.");
                    moves++;
                    Cursor.Position = to;
                }));
                Assert.AreEqual(1, moves);
                Application.DoEvents();
                Assert.IsTrue(handoff.Blank);
                Assert.AreEqual(target, Cursor.Position);
                Assert.IsTrue(handoff.Park(target, () => true, _ => Assert.Fail("Redundant parking.")));
                handoff.Hide();
                Assert.IsFalse(handoff.Active);
                Assert.IsFalse(handoff.Blank);
                Cursor.Position = from;
                Application.DoEvents();
                int checks = 0;
                Assert.IsFalse(handoff.Park(target, () => ++checks == 1, _ => Assert.Fail("Late move.")));
                Assert.AreEqual(2, checks);
                Assert.AreEqual(from, Cursor.Position);
                Assert.IsFalse(handoff.Active);
                Assert.IsFalse(handoff.Blank);
            }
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
