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
        Assert.AreEqual(DragAction.Continue, drag.Query(false, 1, Destination, WindowA, 152));
        drag.Feedback(DragDropEffects.Copy, Destination, WindowA, 155);
        Assert.AreEqual(DragAction.Drop, drag.Query(false, 1, Destination, WindowA, 160));
        Assert.IsTrue(drag.Committed);
        Assert.AreEqual(DragAction.Cancel, drag.Query(false, 0, Destination, WindowA, 170));
    }

    [TestMethod]
    public void OnlyFreshFeedbackForTheReleaseTargetCanAuthorizeCopy()
    {
        SelectionDrop.Gesture Start()
        {
            var drag = new SelectionDrop.Gesture(0);
            drag.Arm();
            drag.Feedback(DragDropEffects.Copy, Destination, WindowA, 9);
            Assert.IsTrue(drag.Release(Destination, WindowA, 10));
            // An earlier DragOver may still be completing on the STA.
            drag.Feedback(DragDropEffects.Copy, Destination, WindowA, 11);
            Assert.AreEqual(DragAction.Continue, drag.Query(false, 0, Destination, WindowA, 12));
            return drag;
        }

        var stalled = Start();
        Assert.AreEqual(DragAction.Continue, stalled.Query(false, 0, Destination, WindowA, 13));
        Assert.AreEqual(DragAction.Cancel, stalled.Query(false, 0, Destination, WindowA, 360));
        var switched = Start();
        switched.Feedback(DragDropEffects.Copy, Destination, (IntPtr)2, 13);
        Assert.IsTrue(switched.Cancelled);
        var moved = Start();
        moved.Feedback(DragDropEffects.Copy, Point.Empty, WindowA, 13);
        Assert.IsTrue(moved.Cancelled);
        var queued = Start();
        queued.Feedback(DragDropEffects.Copy, Destination, WindowA, 13, Point.Empty);
        Assert.AreEqual(DragAction.Continue, queued.Query(false, 0, Destination, WindowA, 14, Destination));
        queued.Feedback(DragDropEffects.Copy, Destination, WindowA, 15, Destination);
        Assert.AreEqual(DragAction.Continue, queued.Query(false, 0, Destination, WindowA, 16, Point.Empty));
        Assert.AreEqual(DragAction.Cancel, queued.Query(false, 0, Destination, WindowA, 500, Destination));
        var refused = Start();
        refused.Feedback(DragDropEffects.None, Destination, WindowA, 13);
        Assert.IsTrue(refused.Cancelled);
        var lost = Start();
        lost.Feedback(DragDropEffects.Copy, Destination, WindowA, 13);
        lost.Feedback(DragDropEffects.Move, Destination, WindowA, 14);
        Assert.IsTrue(lost.Cancelled);
        var replaced = Start();
        replaced.Feedback(DragDropEffects.Copy, Destination, WindowA, 13);
        Assert.AreEqual(DragAction.Cancel, replaced.Query(false, 0, Destination, (IntPtr)2, 14));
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
        // Keep both hit-test areas on the same visible top-level surface.
        // Desktop fly-outs can cover a separate window near a screen edge.
        using var host = new Window
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterScreen,
            AutoScaleMode = AutoScaleMode.None,
            ClientSize = new Size(510, 250),
            TopMost = true,
        };
        using var blank = new Panel { Bounds = new Rectangle(0, 0, 160, 250) };
        using var target = new Panel { Bounds = new Rectangle(160, 0, 350, 250), AllowDrop = true };
        host.Controls.AddRange([blank, target]);

        const string sample = "A selection from another PC · 日本語";
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, false, sample);
        var content = SelectionContent.TryCapture(data, pictures: false);
        Assert.IsNotNull(content);
        string? received = null;
        Color? pixel = null;
        using var original = new Bitmap(50, 40);
        original.SetPixel(12, 17, Color.OrangeRed);
        var pictureData = new DataObject();
        pictureData.SetData(DataFormats.Bitmap, false, original);
        var picture = SelectionContent.TryCapture(pictureData, true);
        Assert.IsNotNull(picture);
        int clicks = 0, drops = 0, entries = 0, overs = 0, leaves = 0;
        DragDropEffects allowed = DragDropEffects.None;
        target.MouseDown += (_, _) => clicks++;
        target.MouseUp += (_, _) => clicks++;
        target.DragEnter += (_, e) =>
        {
            entries++;
            allowed = e.AllowedEffect;
            e.Effect = DragDropEffects.Copy;
        };
        target.DragOver += (_, e) => { overs++; e.Effect = DragDropEffects.Copy; };
        target.DragLeave += (_, _) => leaves++;
        target.DragDrop += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.Bitmap, false) == true)
            {
                using var image = e.Data.GetData(DataFormats.Bitmap, false) as Bitmap;
                pixel = image?.GetPixel(12, 17);
            }
            else received = e.Data?.GetData(DataFormats.UnicodeText) as string;
            drops++;
            e.Effect = DragDropEffects.Copy;
        };

        static void PumpUntil(Func<bool> complete, string reason, Func<string> details)
        {
            var clock = Stopwatch.StartNew();
            while (!complete() && clock.ElapsedMilliseconds < 3000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(5);
            }
            Assert.IsTrue(complete(), reason + " " + details());
        }

        SelectionDrop? current = null;
        try
        {
            host.Show();
            host.Activate();
            var location = target.PointToScreen(new Point(80, 120));
            Cursor.Position = location;
            Application.DoEvents();
            Assert.AreEqual(target.Handle, WindowFromPoint(location));
            Assert.AreEqual(MouseButtons.None, Control.MouseButtons);
            var foreground = GetForegroundWindow();
            for (int iteration = 0; iteration < 10; iteration++)
            {
                bool cancel = iteration % 4 == 0;
                bool move = iteration % 3 == 2 || iteration == 9;
                bool image = iteration == 9;
                if (move)
                {
                    var start = blank.PointToScreen(new Point(80, 120));
                    Cursor.Position = start;
                    PumpUntil(() => Cursor.Position == start && WindowFromPoint(start) == blank.Handle,
                        "Non-droppable surface was obscured before starting a drag.",
                        () => $"point={Cursor.Position}, expected={start}, blank={blank.Handle}, hit={WindowFromPoint(start)}");
                }
                int before = entries;
                int previousDrops = drops;
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                current = SelectionDrop.TryStart(image ? picture : content, preview: iteration % 4 != 3, success => done.TrySetResult(success));
                Assert.IsNotNull(current);
                string Details() => $"iteration={iteration}, cancel={cancel}, move={move}, entered={entries - before}, overs={overs}, " +
                    $"leaves={leaves}, drops={drops}, ready={current.Ready}, done={done.Task.IsCompleted}, " +
                    $"target={target.Handle}, hit={WindowFromPoint(Cursor.Position)}, pointer={Cursor.Position}, " +
                    $"foreground={GetForegroundWindow()}, {current.Diagnostics}";
                if (move)
                {
                    PumpUntil(() => current.Ready, "A drag could not begin above a non-droppable window.", Details);
                    Cursor.Position = location;
                }
                PumpUntil(() => (entries > before && current.Ready) || done.Task.IsCompleted,
                    "OLE never entered the waiting target.", Details);
                Assert.IsFalse(done.Task.IsCompleted, "OLE finished without a release. " + Details());
                Assert.IsNull(SelectionDrop.TryStart(content, true, _ => { }));
                Assert.AreEqual(DragDropEffects.Copy, allowed);
                Assert.AreEqual(foreground, GetForegroundWindow(), "The drag preview stole focus.");
                Assert.AreEqual(target.Handle, WindowFromPoint(location));
                Assert.AreEqual(previousDrops, drops);

                if (cancel) current.Cancel();
                else Assert.IsTrue(current.Release(location), Details());
                PumpUntil(() => done.Task.IsCompleted, "The stationary OLE loop did not finish.", Details);
                Assert.AreEqual(!cancel, done.Task.Result, Details());
                Assert.AreEqual(previousDrops + (cancel ? 0 : 1), drops, Details());
                Assert.AreEqual(0, clicks);
                Assert.AreEqual(location, Cursor.Position);
            }
            Assert.AreEqual(sample, received);
            Assert.IsTrue(pixel.HasValue, "No bitmap was delivered.");
            Assert.AreEqual(Color.OrangeRed.ToArgb(), pixel.Value.ToArgb());
        }
        finally
        {
            current?.Cancel();
            Cursor.Position = saved;
        }
    }
}
