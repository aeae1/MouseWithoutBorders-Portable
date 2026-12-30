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
    public Task RemoteTargetCapturesStationaryOleDragBeforeButtonRelease() => RunOnDesktop(false, false);

    [TestMethod]
    public Task LocalHelperCapturesTextAtTheParkedCursorWithoutDroppingIt() => RunOnDesktop(true, false);

    [TestMethod]
    public Task RemoteHelperCapturesTextAtTheSeamWithoutDroppingIt() => RunOnDesktop(true, true);

    private static async Task RunOnDesktop(bool selection, bool returning)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new System.Threading.Thread(() =>
        {
            try { RunDrag(selection, returning); finished.SetResult(); }
            catch (Exception error) { finished.SetException(error); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static void RunDrag(bool selection, bool returning)
    {
        Application.OleRequired();
        var screen = Screen.PrimaryScreen!.Bounds;
        bool local = selection && !returning;
        var edge = local ? new Point(screen.Left + screen.Width / 2, screen.Bottom - 1)
            : new Point(screen.Left, screen.Top + screen.Height / 2);
        Window Surface(int offset) => new()
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, AutoScaleMode = AutoScaleMode.None,
            TopMost = local,
            Bounds = new Rectangle(edge.X + offset, local ? screen.Bottom - 240 : edge.Y - 120, 240, 240)
        };

        using var source = Surface(local ? -300 : 250);
        using var underneath = Surface(0);
        using var helper = Surface(0);
        using var reachedEdge = new ManualResetEventSlim();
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
            const string text = "A short passage · 日本語";
            var data = new DataObject();
            if (selection)
            {
                data.SetData(DataFormats.UnicodeText, false, text);
                data.SetData(DataFormats.Html, false, "<b>A short passage</b>");
            }
            else data.SetData(DataFormats.FileDrop, new[] { file });
            bool pressed = false, dropped = false;
            string[]? captured = null;
            source.MouseDown += (_, e) => pressed = e.Button == MouseButtons.Left;
            underneath.AllowDrop = helper.AllowDrop = true;
            underneath.DragEnter += (_, e) => { reachedEdge.Set(); e.Effect = DragDropEffects.Copy; };
            underneath.DragOver += (_, e) => e.Effect = DragDropEffects.Copy;
            underneath.DragDrop += (_, _) => dropped = true;
            helper.DragEnter += (_, e) =>
            {
                e.Effect = DragDropEffects.None;
                if (Drag.RemoteTicket(helper.Handle) != (local ? 0 : ticket)) return;
                if (selection)
                {
                    if (Drag.SelectionTicket(helper.Handle) != 37 || WindowFromPoint(Cursor.Position) != helper.Handle) return;
                    var copy = SelectionContent.TryCapture(e.Data, false);
                    if (copy == null || !Release()) return;
                    var value = copy.CreateDataObject();
                    captured = [(string)value.GetData(DataFormats.UnicodeText)!];
                    return;
                }
                var paths = e.Data?.GetData(DataFormats.FileDrop) as string[];
                if (Release()) captured = paths;
            };
            helper.Opacity = 0.11;
            IntPtr target = helper.Handle;
            underneath.Show();
            source.Show();
            source.Activate();
            Cursor.Position = source.PointToScreen(new Point(120, local ? 54 : 120));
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

            // Native DoDragDrop owns this thread's message loop. The controller
            // and the helper-positioning worker are independent of that loop.
            var drive = Task.Run(() =>
            {
                try
                {
                    System.Threading.Thread.Sleep(100);
                    Cursor.Position = edge;
                    if (!reachedEdge.Wait(TimeSpan.FromSeconds(2)))
                        throw new InvalidOperationException($"OLE did not see the underlying target at {Cursor.Position}.");
                    System.Threading.Thread.Sleep(100);
                    Assert.AreEqual(edge, Cursor.Position);
                    if (selection) Drag.SetSelectionTicket(target, 37);
                    if (local)
                    {
                        const uint flags = 0x4000 | 0x0010;
                        NativeMethods.SetWindowPos(target, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags | NativeMethods.SWP_SHOWWINDOW);
                        for (int i = -10; i < 10 && Volatile.Read(ref held) != 0; ++i)
                        {
                            NativeMethods.SetWindowPos(target, NativeMethods.HWND_TOPMOST, edge.X - 100 + i, edge.Y - 100 + i, 200, 200, flags);
                            System.Threading.Thread.Sleep(20);
                        }
                        return;
                    }
                    Drag.SetRemoteTicket(target, ticket);
                    Drag.PositionRemoteTarget(target, edge, ticket, () => Volatile.Read(ref held) != 0);
                }
                catch
                {
                    Release();
                    throw;
                }
            });
            var effect = source.DoDragDrop(data, DragDropEffects.Copy);
            while (!drive.IsCompleted && clock.ElapsedMilliseconds < 7000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(5);
            }
            drive.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
            Assert.IsTrue(reachedEdge.IsSet, "The OLE drag did not reach the stationary edge.");
            Assert.IsFalse(dropped, "Releasing the drag dropped the file in the underlying window.");
            Assert.AreEqual(DragDropEffects.None, effect);
            Assert.IsNotNull(captured, "The overlay did not receive OLE DragEnter.");
            CollectionAssert.AreEqual(new[] { selection ? text : file }, captured);
            Assert.AreEqual("Original", File.ReadAllText(file));
        }
        finally
        {
            Release();
            if (helper.IsHandleCreated)
            {
                Drag.ForgetRemoteTarget(helper.Handle);
                Drag.SetSelectionTicket(helper.Handle, 0);
            }
            Cursor.Position = original;
            Common.Is64bitOS = previousBitness;
            Common.PaintCount = previousPaintCount;
            directory.Delete(true);
        }
    }
}
