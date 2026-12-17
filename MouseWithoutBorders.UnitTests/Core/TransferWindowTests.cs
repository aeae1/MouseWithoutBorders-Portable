// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;
using Thread = System.Threading.Thread;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class TransferWindowTests
{
    private static async Task OnSta(Action test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { test(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static void Pump()
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 450) { Application.DoEvents(); Thread.Sleep(10); }
    }

    private static void Click(Control target, int message = 0x201)
    {
        var mouse = Message.Create(target.Handle, message, IntPtr.Zero, IntPtr.Zero);
        Assert.IsFalse(Application.FilterMessage(ref mouse), "The original click must still reach the control.");
    }

    private static void Preview(System.Windows.Forms.Form form, string name)
    {
        var folder = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        bitmap.Save(Path.Combine(folder, $"transfer-{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    [TestMethod]
    public async Task OnlyClicksInsideTheCountingWindowPinIt()
    {
        await OnSta(() =>
        {
            using var other = new System.Windows.Forms.Form();
            other.Show();
            using var form = new System.Windows.Forms.Form { ClientSize = new Size(675, 320) };
            var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var label = new Label { Text = "Transfer status" };
            var bar = new ProgressBar { Top = 35 };
            var button = new Button { Top = 95 };
            body.Controls.AddRange(new Control[] { label, bar, button });
            form.Controls.Add(body);
            form.Show();
            foreach (var (target, code) in new (Control, int)[] { (form, 0x201), (label, 0x201), (body, 0x201),
                (bar, 0x201), (body, 0xA1), (button, 0x201), (label, 0x204), (bar, 0x246) })
            {
                using var timer = new TransferCountdown();
                form.Controls.Add(timer);
                Assert.IsFalse(timer.ShouldClose(true, 0));
                Click(target, code);
                Assert.IsFalse(timer.ShouldClose(true, 11000), target.GetType().Name);
                StringAssert.Contains(timer.Controls["closeNotice"]!.Text, "stay open");
            }
            using var automatic = new TransferCountdown();
            form.Controls.Add(automatic);
            Assert.IsFalse(automatic.ShouldClose(true, 0));
            Click(other);
            Click(bar, 0x200); // moving without clicking
            Assert.IsFalse(automatic.ShouldClose(true, 9999));
            Assert.IsTrue(automatic.ShouldClose(true, 10000));
            Assert.IsFalse(automatic.ShouldClose(true, 11000));
            Assert.IsFalse(automatic.ShouldClose(false, 20500)); // more work arrived
            Assert.IsFalse(automatic.ShouldClose(true, 22000));
            Assert.IsFalse(automatic.ShouldClose(true, 31000));
            ((Button)automatic.Controls["keepOpen"]!).PerformClick();
            Assert.IsFalse(automatic.ShouldClose(true, 35000));
        });
    }

    [TestMethod]
    public async Task CompletedQueueShowsSavedNameAndKeepsOpenAfterProgressClick()
    {
        await OnSta(() =>
        {
            const string folder = @"D:\Projects\Workshop & CAD\Exports";
            var file = new TransferJob { Peer = "LAPTOP", Name = "Bracket.step", Folder = folder,
                Destination = Path.Combine(folder, "Bracket (1).step"), Length = 4211200, Bytes = 4211200, State = "Completed" };
            try
            {
                DurableTransfers.ConfigureForTests(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), file);
                using var form = new TransferCenter(() => false, () => true);
                form.Show(); Pump();
                var header = form.Controls.OfType<TransferFolderBar>().Single();
                Assert.IsTrue(header.Visible);
                Assert.AreEqual(folder, header.Controls["transferPath"]!.Text);
                Assert.AreEqual(file.Destination, header.Target.Selection);
                var countdown = form.Controls.OfType<TransferCountdown>().Single();
                Assert.IsTrue(countdown.Visible);
                StringAssert.Contains(countdown.Controls["closeNotice"]!.Text, "Click anywhere");
                var row = form.Controls.OfType<FlowLayoutPanel>().Single(p => p.Dock == DockStyle.Fill).Controls[0];
                Assert.IsTrue(row.Controls.Cast<Control>().Any(c => c.Text.Contains("Bracket (1).step")));
                Preview(form, "complete");
                var progress = row.Controls.OfType<ProgressBar>().Single();
                Assert.IsTrue(NativeMethods.PostMessage(progress.Handle, 0x201, (IntPtr)1, IntPtr.Zero));
                Assert.IsTrue(NativeMethods.PostMessage(progress.Handle, 0x202, IntPtr.Zero, IntPtr.Zero));
                Pump();
                Assert.IsFalse(countdown.ShouldClose(true, Environment.TickCount64 + 15000));
                StringAssert.Contains(countdown.Controls["closeNotice"]!.Text, "stay open");
                Assert.IsTrue(form.Visible);
            }
            finally { DurableTransfers.ResetAfterTests(); }
        });
    }

    [TestMethod]
    public async Task DifferentDestinationsStayWithTheirRows()
    {
        await OnSta(() =>
        {
            var a = new TransferJob { Peer = "LAPTOP", Name = "Vacation.jpg", Folder = @"D:\Photos\December", State = "Paused" };
            var b = new TransferJob { Peer = "LAPTOP", Name = "Plans.pdf", Folder = @"C:\Users\Test\Documents\Plans", State = "Paused" };
            try
            {
                DurableTransfers.ConfigureForTests(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), a, b);
                using var form = new TransferCenter(() => false, () => true);
                form.Show(); Pump();
                Assert.IsFalse(form.Controls.OfType<TransferFolderBar>().Single().Visible);
                var rows = form.Controls.OfType<FlowLayoutPanel>().Single(p => p.Dock == DockStyle.Fill).Controls.Cast<Control>().ToArray();
                foreach (float size in new[] { 9f, 14f })
                {
                    using var font = new Font(form.Font.FontFamily, size);
                    form.Font = font; form.PerformLayout(); Application.DoEvents();
                    var bars = rows.Select(row => row.Controls.OfType<TransferFolderBar>().Single()).ToArray();
                    CollectionAssert.AreEquivalent(new[] { a.Folder, b.Folder }, bars.Select(bar => bar.Target.Folder).ToArray());
                    foreach (var bar in bars)
                    {
                        Assert.IsTrue(bar.Visible && bar.Bottom <= bar.Parent!.Height);
                        Assert.IsTrue(bar.ClientRectangle.Contains(bar.Controls["openTransferFolder"]!.Bounds));
                    }
                    if (size == 9f) Preview(form, "mixed");
                    form.Font = SystemFonts.MessageBoxFont;
                }
            }
            finally { DurableTransfers.ResetAfterTests(); }
        });
    }

    [TestMethod]
    public async Task ClipboardShowsStagingAndHonorsCountdownClicks()
    {
        await OnSta(() =>
        {
            using var session = new FileTransferSession("Report.txt", 512, false);
            session.SetReceivingFolder(@"C:\Users\Test\Desktop\MouseWithoutBorders\ScreenCaptures", staging: true);
            bool enabled = false;
            using var form = new FileTransferForm(new[] { session }, () => enabled);
            form.Show();
            session.Report(512);
            session.Complete(savedPath: Path.Combine(session.Location.Folder, "Report (1).txt"));
            session.Dispose();
            Pump();
            var timer = form.Controls.OfType<TransferCountdown>().Single();
            Assert.IsFalse(timer.Visible);
            enabled = true; Pump();
            Assert.IsTrue(timer.Visible);
            var location = form.Controls.OfType<TransferFolderBar>().Single();
            Assert.IsTrue(location.Target.Staging && location.Visible);
            StringAssert.EndsWith(location.Target.Selection, "Report (1).txt");
            Assert.AreEqual("Report (1).txt", session.DisplayName);
            Preview(form, "clipboard");
            Click(location.Controls["openTransferFolder"]!);
            Assert.IsFalse(timer.ShouldClose(true, Environment.TickCount64 + 15000));
            StringAssert.Contains(timer.Controls["closeNotice"]!.Text, "stay open");
        });
    }

    [TestMethod]
    public void SuccessfulBatchOpensOnceAfterCleanupAndNeverDuringRecovery()
    {
        var a = new TransferJob { Offer = 5, Peer = "B", Folder = @"C:\Received", State = "Completed", ReceivedHere = true };
        var b = new TransferJob { Offer = 5, Peer = "B", Folder = a.Folder, State = "Verifying" };
        var jobs = new[] { a, b };
        var opens = new List<TransferLocation>();
        TransferLocation.NotifyCompleted(jobs, opens.Add);
        b.State = "Completed"; b.Running = true; b.ReceivedHere = true;
        TransferLocation.NotifyCompleted(jobs, opens.Add);
        Assert.AreEqual(0, opens.Count);
        b.Running = false;
        TransferLocation.NotifyCompleted(jobs, opens.Add);
        TransferLocation.NotifyCompleted(jobs, opens.Add);
        Assert.AreEqual(a.Folder, opens.Single().Folder);
        b.State = "Cancelled"; a.ReceivedHere = true;
        TransferLocation.NotifyCompleted(jobs, opens.Add);
        Assert.AreEqual(1, opens.Count);
        var sent = new TransferJob { Sending = true, Source = @"D:\Originals\file.txt", Folder = @"C:\Other", State = "Completed" };
        Assert.AreEqual(@"D:\Originals", TransferLocation.ForJob(sent).Folder);
        var group = new TransferGroup { Folder = @"C:\Received\Photos (2)" };
        Assert.AreEqual(group.Folder, TransferLocation.ForJob(a, group).Folder);
    }

    [TestMethod]
    public async Task HostedDesktopReusesMinimizedExplorer()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB folder & space ");
            string saved = Path.Combine(dir.FullName, "Example (1).txt");
            File.WriteAllText(saved, "Temporary test document");
            string second = Path.Combine(dir.FullName, "Another file (2).txt");
            File.WriteAllText(second, "Second temporary document");
            var location = new TransferLocation(dir.FullName, saved);
            IntPtr handle = IntPtr.Zero;
            bool WaitFor(Func<bool> condition, int timeout)
            {
                var clock = Stopwatch.StartNew();
                do
                {
                    Application.DoEvents();
                    if (condition()) return true;
                    Thread.Sleep(100);
                } while (clock.ElapsedMilliseconds < timeout);
                return false;
            }
            try
            {
                TransferExplorer.Show(location, TransferExplorer.Activate, info => Process.Start(info)?.Dispose());
                Assert.IsTrue(WaitFor(() => TransferExplorer.FindWindow((hwnd, path, _) =>
                {
                    if (!dir.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)) return false;
                    handle = hwnd;
                    return true;
                }) != null, 8000), "Explorer did not show the requested folder.");
                Assert.IsTrue(dir.FullName.Equals(TransferExplorer.FindDropTarget(handle), StringComparison.OrdinalIgnoreCase));
                NativeMethods.ShowWindow(handle, 6);
                Assert.IsTrue(WaitFor(() => TransferExplorer.IsIconic(handle), 2000), "Explorer did not minimize.");
                using var owner = new System.Windows.Forms.Form();
                owner.Show(); owner.Activate(); Application.DoEvents();
                TransferExplorer.Show(new TransferLocation(dir.FullName, second), TransferExplorer.Activate,
                    _ => Assert.Fail("Attempted to open a duplicate window."));
                Assert.IsTrue(WaitFor(() => !TransferExplorer.IsIconic(handle), 2500), "Explorer stayed minimized.");
                bool foreground = WaitFor(() => NativeMethods.GetForegroundWindow() == handle, 1500);
                bool selected = WaitFor(() => TransferExplorer.FindWindow((hwnd, _, window) =>
                {
                    if (hwnd != handle) return false;
                    dynamic selection = ((dynamic)window).Document.SelectedItems();
                    return selection.Count == 1 && second.Equals((string)selection.Item(0).Path, StringComparison.OrdinalIgnoreCase);
                }) != null, 2000);
                Assert.IsTrue(selected, "The already open folder did not select the new copy.");
                File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, "mwb-explorer-result.txt"),
                    $"Explorer opened the folder, matched the drop target, restored the same window and selected the new copy. Foreground = {foreground}");
            }
            finally
            {
                if (handle != IntPtr.Zero) NativeMethods.PostMessage(handle, 0x10, IntPtr.Zero, IntPtr.Zero);
                dir.Delete(true);
            }
        });
    }

    [TestMethod]
    public void ExplorerPrefersExistingFolderAndOnlySelectsTheActualSavedFile()
    {
        var dir = Directory.CreateTempSubdirectory("MWB received & copied ");
        try
        {
            string saved = Path.Combine(dir.FullName, "Test (1).exe");
            File.WriteAllText(saved, "placeholder");
            var location = new TransferLocation(dir.FullName, saved);
            bool reused = false;
            TransferExplorer.Show(location, (path, file) =>
            {
                Assert.AreEqual(dir.FullName, path); Assert.AreEqual(saved, file);
                reused = true; return true;
            }, _ => Assert.Fail("Must not launch another window."));
            Assert.IsTrue(reused);
            TransferExplorer.Show(location, (_, _) => false, info =>
            {
                Assert.AreEqual("explorer.exe", Path.GetFileName(info.FileName));
                Assert.AreEqual("/select,\"" + saved + "\"", info.Arguments);
                Assert.IsFalse(info.UseShellExecute);
            });
            File.Delete(saved);
            TransferExplorer.Show(location, (_, _) => false, info => Assert.AreEqual(dir.FullName, info.ArgumentList.Single()));
            dir.Delete();
            Assert.ThrowsException<DirectoryNotFoundException>(() => TransferExplorer.Show(location, (_, _) => false, _ => Assert.Fail()));
        }
        finally { if (Directory.Exists(dir.FullName)) dir.Delete(true); }
    }
}
