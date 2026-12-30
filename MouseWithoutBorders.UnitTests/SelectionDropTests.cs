// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;
using Window = System.Windows.Forms.Form;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class SelectionDropTests
{
    private static readonly Point Destination = new(-120, 150);
    private static readonly IntPtr WindowA = (IntPtr)1;

    [TestMethod]
    public void NoButtonStateAloneCanAuthorizeADrop()
    {
        var drag = new SelectionDrop.Gesture(0);
        foreach (int keys in new[] { 0, 1, 0, 4, 8, 0 })
            Assert.AreEqual(DragAction.Continue, drag.Query(false, keys, Destination, IntPtr.Zero, 100));
        Assert.IsTrue(drag.Ready, "A drag may begin above an invalid drop target.");
        Assert.IsTrue(drag.Release(Destination, WindowA, 150));
        Assert.IsFalse(drag.Release(Point.Empty, (IntPtr)2, 151));
        Assert.AreEqual(DragAction.Drop, drag.Query(false, 1, Destination, WindowA, 160));
        Assert.IsTrue(drag.Committed);
        Assert.AreEqual(DragAction.Cancel, drag.Query(false, 0, Destination, WindowA, 170));
    }

    [TestMethod]
    public void EarlyUpAndDisconnectCannotBeRearmed()
    {
        var early = new SelectionDrop.Gesture(0);
        Assert.IsFalse(early.Release(Destination, WindowA, 10));
        early.Arm();
        Assert.IsFalse(early.Ready);
        Assert.AreEqual(DragAction.Cancel, early.Query(false, 0, Destination, WindowA, 11));

        var disconnect = new SelectionDrop.Gesture(0);
        disconnect.Arm();
        Assert.IsTrue(disconnect.Release(Destination, WindowA, 10));
        disconnect.Cancel();
        disconnect.Arm();
        Assert.AreEqual(DragAction.Cancel, disconnect.Query(false, 0, Destination, WindowA, 11));
        Assert.IsFalse(disconnect.Committed);
    }

    [TestMethod]
    public void LateOrMisdirectedDropsAndCompetingInputFailClosed()
    {
        void Check(Point position, IntPtr window, int keys = 0, bool escape = false, long now = 11)
        {
            var drag = new SelectionDrop.Gesture(0);
            drag.Arm();
            Assert.IsTrue(drag.Release(Destination, WindowA, 10));
            Assert.AreEqual(DragAction.Cancel, drag.Query(escape, keys, position, window, now));
            Assert.IsTrue(drag.Cancelled);
        }

        Check(Destination, (IntPtr)2);
        Check(Destination, IntPtr.Zero);
        Check(new Point(-125, 150), WindowA);
        Check(new Point(-120, 175), WindowA);
        Check(Destination, WindowA, escape: true);
        Check(Destination, WindowA, keys: 2);
        Check(Destination, WindowA, keys: 16);
        Check(Destination, WindowA, now: 360);
        var idle = new SelectionDrop.Gesture(0);
        idle.Arm();
        idle.Expire(30_000);
        Assert.IsTrue(idle.Cancelled);
        Assert.IsFalse(idle.Release(Destination, WindowA, 30_001));
        var invalid = new SelectionDrop.Gesture(0);
        invalid.Arm();
        Assert.IsFalse(invalid.Release(Destination, IntPtr.Zero, 1));
        Assert.IsTrue(invalid.Cancelled);
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    [TestMethod]
    public async Task NativeOleTracksTargetsAndCopiesOnlyOnAuthorizedRelease()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new System.Threading.Thread(() =>
        {
            try { RunNativeDrag(); finished.SetResult(); }
            catch (Exception error) { finished.SetException(error); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(25));
    }

    private static void RunNativeDrag()
    {
        Application.OleRequired();
        var saved = Cursor.Position;
        var screen = Screen.PrimaryScreen!.Bounds;
        using var blank = new Window
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            AutoScaleMode = AutoScaleMode.None,
            Bounds = new Rectangle(screen.Left + 10, screen.Top + 100, 80, 250),
            TopMost = true,
        };
        using var target = new Window
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            AutoScaleMode = AutoScaleMode.None,
            Bounds = new Rectangle(screen.Left + 100, screen.Top + 100, 350, 250),
            TopMost = true,
            AllowDrop = true,
        };

        const string sample = "A selection from another PC · 日本語";
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, false, sample);
        var content = SelectionContent.TryCapture(data, pictures: false);
        Assert.IsNotNull(content);
        string? received = null;
        int clicks = 0, drops = 0, entries = 0;
        DragDropEffects allowed = DragDropEffects.None;
        target.MouseDown += (_, _) => clicks++;
        target.MouseUp += (_, _) => clicks++;
        target.DragEnter += (_, e) =>
        {
            entries++;
            allowed = e.AllowedEffect;
            e.Effect = DragDropEffects.Copy;
        };
        target.DragOver += (_, e) => e.Effect = DragDropEffects.Copy;
        target.DragDrop += (_, e) =>
        {
            received = e.Data?.GetData(DataFormats.UnicodeText) as string;
            drops++;
            e.Effect = DragDropEffects.Copy;
        };

        static void PumpUntil(Func<bool> complete, string reason)
        {
            var clock = Stopwatch.StartNew();
            while (!complete() && clock.ElapsedMilliseconds < 3000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(5);
            }
            Assert.IsTrue(complete(), reason);
        }

        SelectionDrop? current = null;
        try
        {
            blank.Show();
            target.Show();
            target.Activate();
            var location = target.PointToScreen(new Point(80, 120));
            Cursor.Position = location;
            Application.DoEvents();
            Assert.AreEqual(target.Handle, WindowFromPoint(location));
            Assert.AreEqual(MouseButtons.None, Control.MouseButtons);
            var foreground = GetForegroundWindow();
            foreach (var (cancel, move) in new[] { (true, false), (false, false), (false, true) })
            {
                if (move)
                {
                    Cursor.Position = blank.PointToScreen(new Point(40, 120));
                    Application.DoEvents();
                    Assert.AreEqual(blank.Handle, WindowFromPoint(Cursor.Position));
                }
                int before = entries;
                int previousDrops = drops;
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                current = SelectionDrop.TryStart(content, preview: !cancel, success => done.TrySetResult(success));
                Assert.IsNotNull(current);
                if (move)
                {
                    PumpUntil(() => current.Ready, "A drag could not begin above a non-droppable window.");
                    Cursor.Position = location;
                }
                PumpUntil(() => (entries > before && current.Ready) || done.Task.IsCompleted,
                    "OLE never entered the waiting target.");
                Assert.IsFalse(done.Task.IsCompleted, "OLE finished without a release.");
                Assert.IsNull(SelectionDrop.TryStart(content, true, _ => { }));
                Assert.AreEqual(DragDropEffects.Copy, allowed);
                Assert.AreEqual(foreground, GetForegroundWindow(), "The drag preview stole focus.");
                Assert.AreEqual(target.Handle, WindowFromPoint(location));
                Assert.AreEqual(previousDrops, drops);

                if (cancel) current.Cancel();
                else Assert.IsTrue(current.Release(location));
                PumpUntil(() => done.Task.IsCompleted, "The stationary OLE loop did not finish.");
                Assert.AreEqual(!cancel, done.Task.Result);
                Assert.AreEqual(previousDrops + (cancel ? 0 : 1), drops);
                Assert.AreEqual(0, clicks);
                Assert.AreEqual(location, Cursor.Position);
            }
            Assert.AreEqual(sample, received);
        }
        finally
        {
            current?.Cancel();
            Cursor.Position = saved;
        }
    }
}
