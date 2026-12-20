// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Common = MouseWithoutBorders.Core.Common;
using Drag = MouseWithoutBorders.Core.DragDrop;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;
using Window = System.Windows.Forms.Form;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class ExplorerHandoffTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    private static bool LeftButton(NativeMethods.MOUSEEVENTF flag)
    {
        NativeMethods.INPUT64 input = default;
        input.mi.dwFlags = (int)flag;
        return NativeMethods.SendInput64(1, ref input, Marshal.SizeOf<NativeMethods.INPUT64>()) == 1;
    }

    [TestMethod]
    public async Task RemoteTargetCapturesStationaryOleDragBeforeButtonRelease()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new System.Threading.Thread(() =>
        {
            try { RunDrag(); finished.SetResult(); }
            catch (Exception error) { finished.SetException(error); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static void RunDrag()
    {
        Application.OleRequired();
        var screen = Screen.PrimaryScreen!.Bounds;
        var edge = new Point(screen.Left, screen.Top + screen.Height / 2);
        Window Surface(int offset) => new()
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.None,
            Bounds = new Rectangle(edge.X + offset, edge.Y - 120, 240, 240)
        };

        using var source = Surface(250);
        using var underneath = Surface(0);
        using var helper = Surface(0);
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        const int ticket = 17;
        var original = Cursor.Position;
        bool previousBitness = Common.Is64bitOS;
        int previousPaintCount = Common.PaintCount;
        var directory = Directory.CreateTempSubdirectory("MWB-ole-");
        int held = 0;
        bool Release()
        {
            if (Interlocked.Exchange(ref held, 0) == 0) return false;
            if (LeftButton(NativeMethods.MOUSEEVENTF.LEFTUP)) return true;
            Volatile.Write(ref held, 1);
            return false;
        }

        try
        {
            // The test host skips the application startup that selects SendInput64.
            Common.Is64bitOS = Environment.Is64BitProcess;
            var file = Path.Combine(directory.FullName, "sample.txt");
            File.WriteAllText(file, "Original");
            var data = new DataObject(DataFormats.FileDrop, new[] { file });
            bool pressed = false, moved = false, reached = false, armed = false, dropped = false;
            string[]? captured = null;
            source.MouseDown += (_, e) => pressed = e.Button == MouseButtons.Left;
            underneath.AllowDrop = helper.AllowDrop = true;
            underneath.DragEnter += (_, e) => { reached = true; e.Effect = DragDropEffects.Copy; };
            underneath.DragOver += (_, e) => e.Effect = DragDropEffects.Copy;
            underneath.DragDrop += (_, _) => dropped = true;
            helper.DragEnter += (_, e) =>
            {
                e.Effect = DragDropEffects.None;
                if (Drag.RemoteTicket(helper.Handle) != ticket) return;
                var paths = e.Data?.GetData(DataFormats.FileDrop) as string[];
                if (Release()) captured = paths;
            };
            helper.Opacity = 0.11;
            IntPtr target = helper.Handle;
            underneath.Show();
            source.Show();
            source.Activate();
            Cursor.Position = source.PointToScreen(new Point(120, 120));
            Application.DoEvents();
            Assert.AreEqual(source.Handle, WindowFromPoint(Cursor.Position));
            Assert.AreEqual(underneath.Handle, WindowFromPoint(edge));
            Assert.AreEqual(MouseButtons.None, Control.MouseButtons);
            Assert.IsTrue(LeftButton(NativeMethods.MOUSEEVENTF.LEFTDOWN));
            held = 1;
            using var watchdog = new System.Threading.Timer(_ => Release(), null, 6000, Timeout.Infinite);
            var clock = Stopwatch.StartNew();
            while (!pressed && clock.ElapsedMilliseconds < 1500)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(5);
            }
            Assert.IsTrue(pressed, "The source window never received the press.");

            // OLE pumps the timer. Stop movement at a real, accepting drop target
            // and wait another tick before showing the nonaccepting capture window.
            timer.Tick += (_, _) =>
            {
                if (clock.ElapsedMilliseconds > 4500) { timer.Stop(); Release(); return; }
                if (!moved) { moved = true; Cursor.Position = edge; }
                else if (reached && Cursor.Position == edge)
                {
                    timer.Stop();
                    armed = true;
                    Drag.ShowRemoteTarget(target, edge, ticket);
                }
            };
            timer.Start();
            var effect = source.DoDragDrop(data, DragDropEffects.Copy);
            timer.Stop();
            Assert.IsTrue(reached && armed, "The OLE drag did not reach the stationary edge.");
            Assert.IsFalse(dropped, "Releasing the drag dropped the file in the underlying window.");
            Assert.AreEqual(DragDropEffects.None, effect);
            Assert.IsNotNull(captured, "The overlay did not receive OLE DragEnter.");
            CollectionAssert.AreEqual(new[] { file }, captured);
            Assert.AreEqual("Original", File.ReadAllText(file));
        }
        finally
        {
            timer.Stop();
            Release();
            if (helper.IsHandleCreated) Drag.ForgetRemoteTarget(helper.Handle);
            Cursor.Position = original;
            Common.Is64bitOS = previousBitness;
            Common.PaintCount = previousPaintCount;
            directory.Delete(true);
        }
    }
}
