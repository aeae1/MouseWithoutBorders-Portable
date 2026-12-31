// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Setting = MouseWithoutBorders.Class.Setting;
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

    // These sessions complete with test paths. Never launch real Explorer
    // or overwrite the user's preference to exercise the receiving UI.
    internal static Task OnStaWithoutExplorer(Action test) => OnSta(() =>
    {
        var original = Setting.Values;
        var last = TransferExplorer.LastFolder;
        var temp = Directory.CreateTempSubdirectory("MWB-drops-");
        try
        {
            var path = Path.Combine(temp.FullName, "prefs.json");
            PortableApplication.SaveInitialSettings(path, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(path), false);
            Setting.Values.SetOpenReceivedFolder(false);
            test();
        }
        finally
        {
            Setting.Values = original;
            TransferExplorer.ForgetLastFolder();
            if (last != null) TransferExplorer.RestoreLastFolder(last);
            temp.Delete(true);
        }
    });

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

    private static IEnumerable<Control> AllControls(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(AllControls(c)));

    private static Button ActionButton(Control form, string name) =>
        AllControls(form).OfType<Button>().Single(b => b.Text == name);

    private static Control FileRow(Control window, string file) =>
        AllControls(window).Single(c => c.Name == "transferName" && c.Visible && c.Text == file).Parent!;

    private static Button ItemButton(Control row, string name) =>
        row.Controls.OfType<Button>().Single(b => b.Name == name && b.Visible && b.Enabled);

    private static void CheckUndoFooter(Control window, bool paged = false)
    {
        var names = new List<string> { "Clear finished", "Undo clear", "Pause all", "Cancel all" };
        if (paged) names.AddRange(new[] { "Previous", "Next" });
        var actions = names.Select(text => ActionButton(window, text)).ToArray();
        var rectangles = new List<Rectangle>();
        foreach (var button in actions)
        {
            Assert.IsTrue(button.Visible, button.Text);
            var bounds = window.RectangleToClient(button.Parent!.RectangleToScreen(button.Bounds));
            Assert.IsTrue(window.ClientRectangle.Contains(bounds), $"{button.Text} outside client area: {bounds}");
            Assert.IsTrue(button.Parent!.ClientRectangle.Contains(button.Bounds), button.Text);
            Assert.IsTrue(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width, button.Text);
            Assert.IsFalse(rectangles.Any(b => b.IntersectsWith(bounds)), button.Text);
            rectangles.Add(bounds);
        }
        Assert.AreEqual(rectangles[0].Top, rectangles[1].Top);
        Assert.IsTrue(rectangles[1].Left >= rectangles[0].Right && rectangles[1].Left - rectangles[0].Right <= actions[0].Height,
            "Keep Undo clear beside Clear finished.");
    }

    private static void CheckFinishedRow(Control row)
    {
        var status = row.Controls["transferState"]!;
        var open = ItemButton(row, "openTransferFile");
        var clear = ItemButton(row, "clearTransferItem");
        Assert.AreEqual("Open", open.Text);
        Assert.AreEqual("Clear", clear.Text);
        StringAssert.EndsWith(status.Text, "Completed");
        Assert.IsTrue(status.Width >= TextRenderer.MeasureText(status.Text, status.Font).Width + 12,
            "Completion text and check mark must fit without ellipsis.");
        foreach (var button in new[] { open, clear })
        {
            Assert.IsTrue(row.ClientRectangle.Contains(button.Bounds), button.Text);
            Assert.IsTrue(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width, button.Text);
            Assert.IsFalse(button.Bounds.IntersectsWith(status.Bounds));
            Assert.IsFalse(button.Bounds.IntersectsWith(row.Controls["transferName"]!.Bounds));
        }
        Assert.IsFalse(open.Bounds.IntersectsWith(clear.Bounds));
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
    public async Task CompletedLocationsFoldAndKeepWorkingFolderButtonsAndRealQueueOrder()
    {
        await OnSta(() =>
        {
            const long mb = 1024 * 1024;
            var dir = Directory.CreateTempSubdirectory("MWB-grouped");
            try
            {
                TransferJob FileJob(string peer, bool sending, string folder, string name, long size, long done, string state, int order) =>
                    new()
                    {
                        Peer = peer, Sending = sending, Name = name, Source = sending ? Path.Combine(folder, name) : null,
                        Folder = sending ? null : folder, Destination = sending ? null : Path.Combine(folder, name),
                        State = state, Length = size, Bytes = done, Speed = (sending ? 42 : 12) * mb,
                        Running = state == "Transferring", Order = order
                    };
                var jobs = new[]
                {
                    FileJob("LAPTOP", true, @"D:\CAD", "Workshop.step", 2048 * mb, 1393 * mb, "Transferring", 1),
                    FileJob("LAPTOP", true, @"D:\CAD", "Frame.step", 35 * mb, 35 * mb, "Completed", 2),
                    FileJob("LAPTOP", true, @"D:\Exports", "Bench drawings.zip", 830 * mb, 191 * mb, "Paused", 3),
                    FileJob("STUDIO", false, @"D:\Design", "Render.png", 186 * mb, 78 * mb, "Transferring", 4),
                    FileJob("STUDIO", false, @"D:\Design", "Plans (1).pdf", 2457 * 1024, 2457 * 1024, "Completed", 5),
                    FileJob("STUDIO", false, @"D:\Photos", "Patio.jpg", 4 * mb, 4 * mb, "Completed", 6),
                    FileJob("STUDIO", false, @"D:\Photos", "Workshop.jpg", 10 * mb, 10 * mb, "Completed", 7),
                };
                var extra = FileJob("LAPTOP", true, @"D:\CAD", "Sketch.step", mb, mb, "Completed", 0);
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "review.json"), jobs.Prepend(extra).ToArray());
                using var window = new TransferCenter(autoCloseFinished: () => true);
                window.Show(); Pump();
                Assert.IsFalse(ActionButton(window, "Undo clear").Visible);
                ItemButton(FileRow(window, extra.Name), "clearTransferItem").PerformClick(); Pump();
                Assert.IsTrue(extra.Hidden);
                CheckUndoFooter(window);
                TransferFolderBar[] Bars() => AllControls(window).OfType<TransferFolderBar>().Where(b => b.Visible).ToArray();
                Assert.AreEqual(2, AllControls(window).OfType<TransferRoute>().Count());
                CollectionAssert.AreEqual(new[] { @"D:\CAD", @"D:\Exports", @"D:\Design", @"D:\Photos" }, Bars().Select(b => b.Target.Folder).ToArray());
                Assert.AreEqual(4, Bars().Count(b => b.Controls["openTransferFolder"]!.Visible));
                var photos = Bars().Last();
                Assert.IsTrue(photos.Controls["locationCount"]!.Visible);
                Assert.IsFalse(AllControls(window).Any(c => c.Visible && c.Text == "Patio.jpg"));
                StringAssert.Contains(window.Text, "2 active");
                StringAssert.Contains(window.Text, "1 paused");
                foreach (var name in new[] { "Workshop.step", "Bench drawings.zip", "Render.png" })
                    Assert.IsFalse(FileRow(window, name).Controls.OfType<Button>()
                        .Any(b => b.Visible && b.Name is "openTransferFile" or "clearTransferItem"), name);
                Preview(window, "grouped");
                ((Button)photos.Controls["foldLocation"]!).PerformClick();
                Pump();
                Assert.IsTrue(AllControls(window).Any(c => c.Visible && c.Text == "Patio.jpg"));
                foreach (var job in jobs)
                {
                    job.State = "Completed";
                    job.Bytes = job.Length;
                    job.Running = false;
                }
                Pump();
                Assert.IsTrue(AllControls(window).OfType<TransferCountdown>().Single().Visible);
                Assert.AreEqual(7, AllControls(window).Count(c => c.Name == "transferName" && c.Visible));
                Assert.IsFalse(AllControls(window).OfType<ProgressBar>().Any(b => b.Visible));
                foreach (var file in jobs) CheckFinishedRow(FileRow(window, file.Name));
                Preview(window, "finished");
                window.ApplyTheme(new TransferTheme(Dark: true, Contrast: false));
                Pump();
                Assert.AreEqual(new TransferTheme(true, false).Canvas, window.BackColor);
                Preview(window, "finished-dark");
                jobs[1].Order = 4;
                Pump();
                CollectionAssert.AreEqual(new[] { @"D:\CAD", @"D:\Exports", @"D:\CAD", @"D:\Design", @"D:\Photos" },
                    Bars().Select(b => b.Target.Folder).ToArray());
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    [DataRow(100)]
    [DataRow(150)]
    [DataRow(200)]
    public async Task TransferPathsAndButtonsFitWithScaledTextAndGeometry(int scalePercent)
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-scaled");
            try
            {
                var job = new TransferJob { Peer = "STUDIO", Name = "Model.step", Source = @"D:\CAD\Work in progress\Model.step",
                    State = "Paused", Sending = true, Length = 200000, Bytes = 50000 };
                var done = new TransferJob { Peer = "LAPTOP", Name = "Plans.pdf", Folder = @"D:\Design\Exports",
                    Destination = @"D:\Design\Exports\Plans.pdf", State = "Completed", Length = 81920, Bytes = 81920 };
                var extra = new TransferJob { Peer = job.Peer, Name = "Sketch.step", Source = @"D:\CAD\Work in progress\Sketch.step",
                    State = "Completed", Sending = true, Length = 1024, Bytes = 1024 };
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "test.json"), job, done, extra);
                using var window = new TransferCenter(autoCloseFinished: () => false);
                float scale = scalePercent / 100f;
                using var text = new Font(window.Font.FontFamily, window.Font.SizeInPoints * scale);
                window.Scale(new SizeF(scale, scale));
                window.Font = text;
                window.Show(); Pump();
                ItemButton(FileRow(window, extra.Name), "clearTransferItem").PerformClick(); Pump();
                CheckUndoFooter(window);
                var bars = AllControls(window).OfType<TransferFolderBar>().ToArray();
                Assert.AreEqual(2, bars.Length);
                foreach (var bar in bars)
                {
                    var path = bar.Controls["transferPath"]!;
                    var open = bar.Controls["openTransferFolder"]!;
                    Assert.IsTrue(path.Width > 0 && open.Visible);
                    Assert.IsTrue(bar.ClientRectangle.Contains(open.Bounds), open.Text);
                    Assert.IsTrue(path.Right <= open.Left && path.Height >= text.Height);
                }
                var resume = ActionButton(window, "Resume");
                Assert.IsTrue(resume.Visible && resume.Width >= TextRenderer.MeasureText(resume.Text, text).Width);
                ((Button)bars.Single(b => b.Target.Folder == done.Folder).Controls["foldLocation"]!).PerformClick();
                Pump();
                Preview(window, "scale-" + scalePercent);
                CheckFinishedRow(FileRow(window, done.Name));
                window.Width = window.MinimumSize.Width;
                Pump();
                Preview(window, "minimum-" + scalePercent);
                CheckUndoFooter(window);
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task UndoStaysBesideClearWithPagingAndQueueControlsAtMinimumWidth()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-undo-footer");
            try
            {
                var jobs = Enumerable.Range(1, 52).Select(i => new TransferJob
                {
                    Peer = "PC", Name = $"Part {i}.step", Source = $@"D:\CAD\Part {i}.step", Sending = true,
                    State = i == 1 ? "Paused" : "Completed", Order = i
                }).ToArray();
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "queue.json"), jobs);
                using var window = new TransferCenter(autoCloseFinished: () => false);
                window.Width = window.MinimumSize.Width;
                window.Show(); Pump();
                ItemButton(FileRow(window, jobs[1].Name), "clearTransferItem").PerformClick(); Pump();
                CheckUndoFooter(window, paged: true);
                ActionButton(window, "Next").PerformClick(); Pump();
                var fold = (Button)AllControls(window).Single(c => c.Name == "foldLocation");
                if (fold.Visible && fold.Text == "▶") fold.PerformClick();
                Assert.IsTrue(FileRow(window, jobs.Last().Name).Visible);
                using var larger = new Font(window.Font.FontFamily, window.Font.SizeInPoints * 1.5f);
                window.Font = larger; Pump();
                Preview(window, "undo-footer");
                CheckUndoFooter(window, paged: true);
                ItemButton(FileRow(window, jobs.Last().Name), "clearTransferItem").PerformClick(); Pump();
                Assert.IsFalse(ActionButton(window, "Next").Visible);
                ActionButton(window, "Undo clear").PerformClick(); Pump();
                Assert.IsTrue(FileRow(window, jobs.Last().Name).Visible);
                Assert.IsTrue(ActionButton(window, "Previous").Enabled);
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task OpenAndClearAddressOneSavedCopyEvenAfterReopening()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-item");
            try
            {
                var first = new TransferJob { Name = "Plans.pdf", Peer = "PC", Folder = dir.FullName,
                    Destination = Path.Combine(dir.FullName, "Plans.pdf"), State = "Completed", Order = 1 };
                var second = new TransferJob { Name = first.Name, Peer = first.Peer, Folder = first.Folder,
                    Destination = Path.Combine(dir.FullName, "Plans (1).pdf"), State = "Completed", Order = 2 };
                var sent = new TransferJob { Name = "Frame.step", Peer = "PC", Sending = true,
                    Source = Path.Combine(dir.FullName, "Frame.step"), State = "Completed", Order = 3 };
                File.WriteAllText(first.Destination, "Original");
                File.WriteAllText(second.Destination, "Copy");
                File.WriteAllText(sent.Source, "Source");
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "journal.json"), first, second, sent);
                int prompts = 0;
                var opened = new List<string>();
                using var window = new TransferCenter(autoCloseFinished: () => true,
                    confirmClear: () => { prompts++; return false; }, openFile: opened.Add);
                window.Show(); Pump();
                Assert.AreEqual(0, opened.Count);
                var openCopy = ItemButton(FileRow(window, "Plans (1).pdf"), "openTransferFile");
                Assert.IsTrue(window.Controls.OfType<TransferCountdown>().Single().Visible);
                Click(openCopy); openCopy.PerformClick();
                ItemButton(FileRow(window, sent.Name), "openTransferFile").PerformClick();
                Pump();
                Assert.IsFalse(window.Controls.OfType<TransferCountdown>().Single().Visible);
                CollectionAssert.AreEqual(new[] { second.Destination, sent.Source }, opened);

                ItemButton(FileRow(window, first.Name), "clearTransferItem").PerformClick(); Pump();
                Assert.IsTrue(first.Hidden);
                Assert.IsFalse(second.Hidden || sent.Hidden);
                Assert.IsFalse(AllControls(window).Any(c => c.Name == "transferName" && c.Text == first.Name));
                Assert.AreEqual(second.Destination, AllControls(window).OfType<TransferFolderBar>()
                    .Single(b => !b.Target.Sending).Target.Selection);
                Assert.IsTrue(ActionButton(window, "Clear finished").Visible);
                window.Close();
                DurableTransfers.RunMaintenanceForTests();
                Assert.AreSame(window, TransferCenter.Review()); Pump();
                Assert.AreEqual(2, opened.Count, "Review must never launch a file.");
                var saved = FileRow(window, "Plans (1).pdf");
                ItemButton(saved, "openTransferFile").PerformClick();
                Assert.AreEqual(second.Destination, opened.Last());
                ItemButton(saved, "clearTransferItem").PerformClick(); Pump();
                Assert.AreEqual(0, prompts, "Only the bulk action requests confirmation.");
                Assert.AreEqual(sent.Name, AllControls(window).Single(c => c.Name == "transferName").Text);
                Assert.AreEqual("Original", File.ReadAllText(first.Destination));
                Assert.AreEqual("Copy", File.ReadAllText(second.Destination));
                Assert.AreEqual("Source", File.ReadAllText(sent.Source));
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task UndoRestoresTheLastClearAsOneActionWithoutRequeuingOrOpeningAnything()
    {
        await OnStaWithoutExplorer(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-undo");
            try
            {
                string journal = Path.Combine(dir.FullName, "history.json");
                TransferJob Saved(string name, int order) => new()
                {
                    Peer = "PC", State = "Completed", Name = name, Folder = dir.FullName,
                    Destination = Path.Combine(dir.FullName, name), Order = order
                };
                var jobs = new[] { Saved("A.pdf", 1), Saved("B.pdf", 2), Saved("C.pdf", 3) };
                DurableTransfers.ConfigureForTests(journal, jobs);
                var opened = new List<string>();
                int prompts = 0;
                using var window = new TransferCenter(autoCloseFinished: () => false,
                    confirmClear: () => { prompts++; return true; }, openFile: opened.Add);
                window.Show();
                using var clip = new FileTransferSession("Note.txt", 4, false);
                string received = Path.Combine(dir.FullName, "Note (1).txt");
                File.WriteAllText(received, "Note");
                clip.Report(4); clip.Complete(savedPath: received); clip.Dispose();
                Assert.AreSame(window, TransferCenter.ShowClipboard(new[] { clip })); Pump();
                string[] Names() => AllControls(window).Where(c => c.Name == "transferName" && c.Visible)
                    .Select(c => c.Text).ToArray();
                var before = Names();
                CollectionAssert.AreEquivalent(new[] { "A.pdf", "B.pdf", "C.pdf", "Note (1).txt" }, before);
                ItemButton(FileRow(window, "B.pdf"), "clearTransferItem").PerformClick(); Pump();
                var beforeBulk = Names();
                CollectionAssert.AreEquivalent(new[] { "A.pdf", "C.pdf", "Note (1).txt" }, beforeBulk);
                ActionButton(window, "Clear finished").PerformClick(); Pump();
                Assert.AreEqual(1, prompts);
                Assert.AreEqual(0, Names().Length);
                var checkpoint = File.ReadAllBytes(journal);
                var undo = ActionButton(window, "Undo clear");
                undo.PerformClick(); Pump();
                CollectionAssert.AreEqual(beforeBulk, Names(), "Undo must restore the whole bulk action and leave B cleared.");
                var restoredDrop = FileRow(window, "Note (1).txt");
                CheckFinishedRow(restoredDrop);
                Assert.AreEqual(received, restoredDrop.Controls.OfType<TransferFolderBar>().Single().Target.Selection);
                undo.PerformClick(); Pump();
                CollectionAssert.AreEqual(before, Names(), "The individual clear must restore B between its siblings.");
                Assert.IsFalse(undo.Visible);
                Assert.IsTrue(jobs.All(j => j.Hidden));
                Assert.AreEqual(0, opened.Count);
                Assert.AreEqual(1, prompts);
                CollectionAssert.AreEqual(checkpoint, File.ReadAllBytes(journal));
                ItemButton(FileRow(window, "Note (1).txt"), "openTransferFile").PerformClick();
                Assert.AreEqual(received, opened.Single());
                Assert.AreEqual("Note", File.ReadAllText(received));
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task JournalFailureDoesNotPreventClosingOrLoseTheOriginalRow()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-locked");
            try
            {
                var job = new TransferJob { Peer = "STUDIO", Name = "Part.step", State = "Completed", Sending = true };
                var path = Path.Combine(dir.FullName, "history.json");
                DurableTransfers.ConfigureForTests(path, job);
                using var window = new TransferCenter(autoCloseFinished: () => true);
                window.Show(); Pump();
                using var locked = File.Open(path + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                window.Close(); Pump();
                Assert.IsFalse(window.Visible || window.IsDisposed || job.Hidden);
                Assert.IsTrue(DurableTransfers.RecoveryError.Length > 0);
                Assert.IsTrue(TransferCenter.NeedsAttention);
                Assert.AreSame(window, TransferCenter.Review());
                Assert.IsTrue(window.Visible && AllControls(window).Any(c => c.Visible && c.Text == "Part.step"));
                Assert.IsTrue(AllControls(window).Any(c => c.Visible && c.Text == DurableTransfers.RecoveryError));
                Assert.IsFalse(AllControls(window).OfType<TransferCountdown>().Single().Visible);
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task ClearDialogCentersBothChoicesAndDefaultsToCancel()
    {
        await OnSta(() =>
        {
            using var dialog = new ClearTransfersDialog();
            dialog.Show(); Pump();
            var cancel = ActionButton(dialog, "Cancel");
            var clear = ActionButton(dialog, "Clear finished");
            Assert.AreSame(cancel, dialog.CancelButton);
            Assert.AreEqual(DialogResult.Cancel, cancel.DialogResult);
            Assert.AreEqual(DialogResult.OK, clear.DialogResult);
            Assert.AreEqual(2, AllControls(dialog).OfType<Button>().Count());
            int left = dialog.PointToClient(cancel.PointToScreen(Point.Empty)).X;
            int right = dialog.PointToClient(clear.PointToScreen(new Point(clear.Width, 0))).X;
            Preview(dialog, "confirm");
            Assert.IsTrue(left >= 0 && left < right && right <= dialog.ClientSize.Width);
            Assert.IsTrue(Math.Abs(left + right - dialog.ClientSize.Width) <= 2, "Center the pair of buttons together.");
        });
    }

    [TestMethod]
    public async Task PeerCancellationReplacesTheSocketErrorAndOlderCancellationsStayNeutral()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-peer-cancel");
            try
            {
                const string socketError = "An existing connection was forcibly closed by the remote host.";
                TransferJob Job(string name, string state, string error) => new()
                {
                    Name = name, Peer = "PC", Sending = true, Source = Path.Combine(dir.FullName, name),
                    State = state, Error = error
                };
                var interrupted = Job("Current.bin", "Error", socketError);
                var older = Job("Older.bin", "Cancelled", socketError);
                var failed = Job("Missing.bin", "Error", "The source file is missing.");
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "test.json"), interrupted, older, failed);
                using var window = new TransferCenter(autoCloseFinished: () => false);
                window.Show(); Pump();

                string Status(TransferJob job) => AllControls(FileRow(window, job.Name))
                    .Single(c => c.Visible && c.Name == "transferState").Text;
                StringAssert.Contains(Status(interrupted), "Error");
                DurableTransfers.ApplyPeerActions(interrupted.Peer, new[] { interrupted.Id }, "cancel");
                Pump();

                StringAssert.Contains(Status(interrupted), "Canceled on the other PC");
                StringAssert.EndsWith(Status(older), "Canceled");
                Assert.IsFalse(AllControls(window).Any(c => c.Visible && c.Text.Contains(socketError)));
                Assert.IsTrue(AllControls(FileRow(window, failed.Name)).Any(c => c.Visible && c.Text == failed.Error));
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task OfflineCleanupCanBeHiddenAndRestoredWithoutDiscardingWork()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-offline");
            try
            {
                var job = new TransferJob { Peer = "PC", Name = "Part.bin", State = "Cancelled",
                    Folder = @"D:\Projects", Detail = "Cleanup pending: offline drive.", CleanupPending = true };
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "test.json"), job);
                using var window = new TransferCenter(autoCloseFinished: () => true);
                window.Show(); Pump(); window.Close();
                Assert.IsFalse(window.Visible || job.Hidden);
                Assert.AreSame(window, TransferCenter.Review());
                Assert.IsTrue(job.CleanupPending);
                Assert.IsTrue(AllControls(window).Any(c => c.Visible && c.Text == job.Detail));
                Assert.IsFalse(AllControls(window).OfType<Button>()
                    .Any(b => b.Visible && b.Name is "openTransferFile" or "clearTransferItem"));
                Assert.IsFalse(AllControls(window).OfType<TransferCountdown>().Single().Visible);
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public void ExplorerOpensEachCompletedDestinationOnce()
    {
        var a = new TransferJob { Offer = 5, Peer = "B", Folder = @"C:\Received", State = "Completed", ReceivedHere = true };
        var b = new TransferJob { Offer = 5, Peer = "B", Folder = @"C:\Received", State = "Completed", ReceivedHere = true,
            IsDirectory = true, RelativePath = "", Destination = @"C:\Received\Plans (1)" };
        var c = new TransferJob { Offer = 6, Peer = "C", Folder = @"C:\Received", State = "Completed", ReceivedHere = true };
        var jobs = new[] { a, b, c };
        var opens = new List<TransferLocation>();
        TransferLocation.NotifyCompleted(jobs, opens.Add);
        TransferLocation.NotifyCompleted(jobs, opens.Add);
        CollectionAssert.AreEqual(new[] { a.Folder, b.Destination }, opens.Select(t => t.Folder).ToArray());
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
                Assert.IsFalse(timer.Visible);
                Assert.AreEqual(string.Empty, timer.Text);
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
            Assert.IsFalse(automatic.Controls.OfType<Button>().Any());
            Click(automatic);
            Assert.IsFalse(automatic.ShouldClose(true, 35000));
        });
    }

    [TestMethod]
    public async Task CompletedQueueShowsSavedNameAndKeepsOpenAfterFileClick()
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
                var header = AllControls(form).OfType<TransferFolderBar>().Single();
                Assert.IsTrue(header.Visible);
                Assert.AreEqual(folder, header.Controls["transferPath"]!.Text);
                Assert.AreEqual(file.Destination, header.Target.Selection);
                var countdown = form.Controls.OfType<TransferCountdown>().Single();
                Assert.IsTrue(countdown.Visible);
                StringAssert.Contains(countdown.Text, "Click anywhere");
                Assert.IsFalse(AllControls(form).OfType<Button>().Any(b => b.Visible && b.Text is "Close" or "Keep open" or "Cancel all" or "Pause all"));
                var row = form.Controls.OfType<FlowLayoutPanel>().Single(p => p.Dock == DockStyle.Fill).Controls[0];
                Assert.IsTrue(row.Controls.Cast<Control>().Any(c => c.Text.Contains("Bracket (1).step")));
                Preview(form, "complete");
                var fileName = row.Controls["transferName"]!;
                Assert.IsTrue(fileName.Visible);
                Assert.IsFalse(row.Controls.OfType<ProgressBar>().Single().Visible);
                Assert.IsTrue(NativeMethods.PostMessage(fileName.Handle, 0x201, (IntPtr)1, IntPtr.Zero));
                Assert.IsTrue(NativeMethods.PostMessage(fileName.Handle, 0x202, IntPtr.Zero, IntPtr.Zero));
                Pump();
                Assert.IsFalse(countdown.ShouldClose(true, Environment.TickCount64 + 15000));
                Assert.IsFalse(countdown.Visible);
                Assert.AreEqual(string.Empty, countdown.Text);
                Preview(form, "pinned");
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
                Assert.AreEqual(1, AllControls(form).OfType<TransferRoute>().Count());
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
    public Task PaintCaptureLeavesLastReceivedFolderAlone() => OnStaWithoutExplorer(() =>
    {
        TransferExplorer.ForgetLastFolder();
        TransferExplorer.RestoreLastFolder(@"D:\Received");
        using var owner = new Control();
        using var capture = new FileTransferSession("Capture.png", 512, false) { RevealOnReceive = false };
        var sessions = new ClipboardTransfers();
        sessions.AddTransfers(new[] { capture });
        capture.Report(512);
        capture.Complete(savedPath: @"D:\Captures\Capture.png");
        capture.Dispose();
        sessions.RefreshProgress(owner);
        Assert.IsTrue(sessions.Successful);
        Assert.AreEqual(@"D:\Received", TransferExplorer.LastFolder);
    });

    [TestMethod]
    public async Task LegacyDropShowsReceivingFolderAndHonorsCountdownClicks()
    {
        await OnStaWithoutExplorer(() =>
        {
            using var session = new FileTransferSession("Report.txt", 512, false);
            session.SetReceivingFolder(@"D:\Reports");
            bool enabled = false;
            var opened = new List<string>();
            using var form = new TransferCenter(autoCloseFinished: () => enabled, confirmClear: () => false, openFile: opened.Add);
            form.Show();
            Assert.AreSame(form, TransferCenter.ShowClipboard(new[] { session }));
            session.Report(512);
            session.Complete(savedPath: Path.Combine(session.Location.Folder, "Report (1).txt"));
            session.Dispose();
            Pump();
            var timer = form.Controls.OfType<TransferCountdown>().Single();
            Assert.IsFalse(timer.Visible);
            enabled = true; Pump();
            Assert.IsTrue(timer.Visible);
            var location = AllControls(form).OfType<TransferFolderBar>().Single(b => b.Visible);
            Assert.AreEqual(@"D:\Reports", location.Target.Folder);
            Assert.AreEqual(location.Target.Folder, TransferExplorer.LastFolder);
            Assert.IsTrue(location.Controls.OfType<Label>().Any(c => c.Text == "Receiving folder"));
            StringAssert.EndsWith(location.Target.Selection, "Report (1).txt");
            Assert.AreEqual("Report (1).txt", session.DisplayName);
            Preview(form, "legacy-drop");
            Click(location.Controls["openTransferFolder"]!);
            Assert.IsFalse(timer.ShouldClose(true, Environment.TickCount64 + 15000));
            Assert.IsFalse(timer.Visible);
            Assert.AreEqual(string.Empty, timer.Text);
            Assert.IsFalse(AllControls(form).OfType<Button>().Any(b => b.Visible && b.Text is "Close" or "Keep open" or "Cancel all"));
            var row = FileRow(form, session.DisplayName);
            Assert.AreEqual(0, opened.Count);
            ItemButton(row, "openTransferFile").PerformClick();
            Assert.AreEqual(location.Target.Selection, opened.Single());
            ItemButton(row, "clearTransferItem").PerformClick(); Pump();
            Assert.IsFalse(AllControls(form).Any(c => c.Name == "transferName"));
            Assert.IsFalse(ActionButton(form, "Clear finished").Visible);
        });
    }

    [TestMethod]
    public async Task ReviewKeepsLastListSeparateFromWorkAndClearsOnlyAfterConfirmation()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-review");
            try
            {
                string journal = Path.Combine(dir.FullName, "history.json");
                var finished = new TransferJob { Name = "Plans.pdf", Peer = "LAPTOP", State = "Completed",
                    Folder = @"D:\Design", Destination = @"D:\Design\Plans (1).pdf", Length = 2050, Bytes = 2050 };
                DurableTransfers.ConfigureForTests(journal, finished);
                bool accept = false;
                int prompts = 0;
                using var viewer = new TransferCenter(() => false, () => false, () => { prompts++; return accept; });
                viewer.Show(); Pump();
                var handle = viewer.Handle;
                var bar = AllControls(viewer).OfType<ProgressBar>().Single();
                var header = AllControls(viewer).OfType<TransferFolderBar>().Single();
                viewer.Location = new Point(45, 52);
                viewer.ClientSize = new Size(801, 401);
                Pump();
                var bounds = viewer.Bounds;
                Preview(viewer, "original");
                viewer.Close();
                Assert.IsFalse(viewer.Visible || viewer.IsDisposed);
                DurableTransfers.RunMaintenanceForTests();
                Assert.AreEqual(0, DurableTransfers.Jobs.Length, "The queue should still compact to receipts.");
                var savedJournal = File.ReadAllBytes(journal);
                Assert.AreSame(viewer, TransferCenter.Review());
                Pump();
                Assert.AreEqual(handle, viewer.Handle);
                Assert.AreEqual(bounds, viewer.Bounds);
                Assert.AreSame(bar, AllControls(viewer).OfType<ProgressBar>().Single());
                Assert.AreEqual(1000, bar.Value);
                Assert.AreSame(header, AllControls(viewer).OfType<TransferFolderBar>().Single());
                Assert.AreEqual(finished.Destination, header.Target.Selection);
                Assert.IsTrue(header.Visible && !bar.Visible);
                Assert.IsTrue(AllControls(viewer).Any(c => c.Text.Contains("Plans (1).pdf")));
                Assert.IsFalse(AllControls(viewer).OfType<ListView>().Any());
                Assert.IsFalse(ActionButton(viewer, "Pause all").Visible || ActionButton(viewer, "Cancel all").Visible);
                Assert.IsFalse(AllControls(viewer).OfType<TransferCountdown>().Single().Visible);
                Preview(viewer, "restored");
                ActionButton(viewer, "Clear finished").PerformClick();
                Assert.AreEqual(1, prompts); Assert.IsTrue(header.Visible);
                Assert.IsFalse(ActionButton(viewer, "Undo clear").Visible, "Declining the confirmation must not create an undo.");
                viewer.Close();
                CollectionAssert.AreEqual(savedJournal, File.ReadAllBytes(journal));
                var live = new TransferJob { Name = "Workshop.step", Source = @"D:\CAD\Workshop.step", Sending = true,
                    State = "Paused", Peer = "LAPTOP", Length = 102400, Bytes = 20480 };
                DurableTransfers.ConfigureForTests(journal, live);
                var mixed = TransferCenter.Review();
                Assert.AreSame(viewer, mixed);
                Pump();
                Assert.IsTrue(header.Visible);
                // Finished locations fold while another location has work.
                var toggle = (Button)header.Controls["foldLocation"]!;
                Assert.AreEqual("▶", toggle.Text);
                toggle.PerformClick();
                Assert.IsTrue(AllControls(mixed).Any(c => c.Visible && c.Text.Contains("Plans (1).pdf")));
                Assert.AreEqual(2, AllControls(mixed).OfType<ProgressBar>().Count());
                Assert.IsFalse(AllControls(mixed).OfType<ListView>().Any());
                Assert.IsTrue(ActionButton(mixed, "Cancel all").Visible && ActionButton(mixed, "Pause all").Visible);
                Assert.AreEqual(1, DurableTransfers.Jobs.Length);
                StringAssert.Contains(mixed.Text, "Paused");
                Preview(mixed, "review");
                accept = true;
                ActionButton(mixed, "Clear finished").PerformClick(); Pump();
                Assert.AreEqual(2, prompts);
                Assert.IsTrue(bar.IsDisposed);
                Assert.AreEqual(1, AllControls(mixed).OfType<ProgressBar>().Count());
                Assert.AreEqual("Paused", live.State); Assert.IsFalse(live.Hidden);
                Assert.IsFalse(ActionButton(mixed, "Clear finished").Visible);
                live.State = "Completed"; Pump(); Assert.IsTrue(ActionButton(mixed, "Clear finished").Visible);
                ActionButton(mixed, "Clear finished").PerformClick(); Pump();
                Assert.IsTrue(live.Hidden);
                foreach (var name in new[] { "Clear finished", "Pause all", "Cancel all" })
                    Assert.IsFalse(ActionButton(mixed, name).Visible, name);
                Assert.AreEqual("File Transfers", mixed.Text);
                Preview(mixed, "empty");
                mixed.Close();
                Assert.AreSame(mixed, TransferCenter.Review());
                Assert.IsFalse(AllControls(mixed).OfType<ProgressBar>().Any());
                var afterClear = File.ReadAllBytes(journal);
                var undo = ActionButton(mixed, "Undo clear");
                Assert.IsTrue(undo.Visible);
                undo.PerformClick(); Pump();
                Assert.AreEqual(live.Name, AllControls(mixed).Single(c => c.Name == "transferName").Text);
                Assert.IsTrue(live.Hidden, "Undo restores display history only.");
                Assert.IsTrue(undo.Visible);
                undo.PerformClick(); Pump();
                CollectionAssert.AreEquivalent(new[] { live.Name, "Plans (1).pdf" },
                    AllControls(mixed).Where(c => c.Name == "transferName").Select(c => c.Text).ToArray());
                Assert.IsFalse(undo.Visible);
                Assert.AreEqual(3, prompts, "Undo itself does not confirm or clear anything.");
                CollectionAssert.AreEqual(afterClear, File.ReadAllBytes(journal));
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task ClearAndCancelApplyOnlyToTheOriginalSelection()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-prompt-scope");
            try
            {
                string file = Path.Combine(dir.FullName, "test.json");
                TransferJob Job(string name, string state) => new() { Peer = "PC", Name = name, Sending = true, State = state };
                var done = Job("Old.txt", "Completed");
                var finishing = Job("Latest.txt", "Paused");
                var first = Job("First.txt", "Paused");
                var later = Job("Later.txt", "Paused");
                DurableTransfers.ConfigureForTests(file, done, finishing, first);
                using var session = new FileTransferSession("Another.txt", 80, true);
                bool DuringClear() { finishing.State = "Completed"; return true; }
                bool DuringCancel()
                {
                    DurableTransfers.ConfigureForTests(file, done, finishing, first, later);
                    TransferCenter.ShowClipboard(new[] { session });
                    return true;
                }
                using var window = new TransferCenter(DuringCancel, () => false, DuringClear);
                window.Show(); Pump();
                ActionButton(window, "Clear finished").PerformClick(); Pump();
                Assert.IsTrue(done.Hidden);
                Assert.IsFalse(finishing.Hidden);
                ActionButton(window, "Undo clear").PerformClick(); Pump();
                ActionButton(window, "Cancel all").PerformClick(); Pump();
                Assert.AreEqual("Cancelled", first.State);
                Assert.AreEqual("Paused", later.State);
                Assert.IsFalse(session.Token.IsCancellationRequested);
                session.Report(80); session.Complete(true); session.Dispose();
                later.State = "Completed"; Pump();
                window.Close(); Pump();
                Assert.AreSame(window, TransferCenter.Review()); Pump();
                var restored = AllControls(window).Where(c => c.Name == "transferName").Select(c => c.Text).ToArray();
                CollectionAssert.Contains(restored, done.Name);
                CollectionAssert.Contains(restored, finishing.Name);
                Assert.AreEqual(restored.Length, restored.Distinct().Count());
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task CancelAllRequiresConfirmationForQueuedAndLegacyDropsInTheSameWindow()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-confirm");
            try
            {
                bool accept = false;
                int prompts = 0;
                bool Ask() { prompts++; return accept; }
                var active = new TransferJob { Name = "File.txt", Peer = "PC", State = "Paused", Sending = true };
                var done = new TransferJob { Name = "Saved.txt", Peer = "PC", State = "Completed", Sending = true };
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "test.json"), active, done);
                using var main = new TransferCenter(Ask, () => false);
                main.Show(); Application.DoEvents();
                ActionButton(main, "Cancel all").PerformClick();
                Assert.AreEqual(1, prompts); Assert.AreEqual("Paused", active.State);
                accept = true;
                ActionButton(main, "Cancel all").PerformClick();
                Assert.AreEqual(2, prompts); Assert.AreEqual("Cancelled", active.State);
                Assert.AreEqual("Completed", done.State); main.Close();
                accept = false;
                using var session = new FileTransferSession("Report.txt", 512, true);
                var small = TransferCenter.ShowClipboard(new[] { session });
                Assert.AreSame(main, small);
                Application.DoEvents();
                ActionButton(small, "Cancel all").PerformClick();
                Assert.AreEqual(3, prompts); Assert.IsFalse(session.Token.IsCancellationRequested);
                small.Close();
                Assert.AreEqual(3, prompts); Assert.IsFalse(session.Token.IsCancellationRequested);
                Assert.IsFalse(small.Visible || small.IsDisposed);
                session.Report(256);
                Assert.AreSame(small, TransferCenter.Review());
                Assert.IsTrue(small.Visible);
                Assert.AreEqual(500, FileRow(small, "Report.txt").Controls.OfType<ProgressBar>().Single().Value);
                accept = true;
                ActionButton(small, "Cancel all").PerformClick();
                Assert.AreEqual(4, prompts); Assert.IsTrue(session.Token.IsCancellationRequested);
                session.Dispose(); Pump(); small.Close();
                Assert.AreSame(main, TransferCenter.Review());
                Assert.AreEqual("Report.txt", AllControls(main).Single(c => c.Name == "transferName").Text);
                StringAssert.Contains(AllControls(main).Single(c => c.Name == "transferState").Text, "Cancelled");
                Assert.IsFalse(AllControls(main).Any(c => c.Text.Contains("Saved.txt")));
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task ExpandedFolderSurvivesDismissalAndJournalCompaction()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-expand");
            try
            {
                var group = Guid.NewGuid().ToString("N");
                var root = new TransferJob { GroupId = group, RelativePath = "", Name = "Designs", Peer = "PC",
                    IsDirectory = true, State = "Completed", Source = @"D:\Designs", Sending = true };
                var child = new TransferJob { GroupId = group, RelativePath = "Part.step", Name = "Part.step", Peer = "PC",
                    Length = 100, Bytes = 100, State = "Completed", Source = @"D:\Designs\Part.step", Sending = true };
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "folder.json"), root, child);
                var opened = new List<string>();
                using var window = new TransferCenter(autoCloseFinished: () => true, confirmClear: () => false, openFile: opened.Add);
                window.Show(); Pump();
                var arrow = AllControls(window).OfType<Button>().Single(b => b.AccessibleName == "Expand or collapse folder");
                arrow.PerformClick();
                var bars = AllControls(window).OfType<ProgressBar>().ToArray();
                Assert.AreEqual(3, bars.Length);
                Assert.AreSame(window, TransferCenter.Review());
                Pump();
                Assert.IsFalse(window.Controls.OfType<TransferCountdown>().Single().Visible);
                window.Close();
                DurableTransfers.RunMaintenanceForTests();
                Assert.AreEqual(0, DurableTransfers.Jobs.Length);
                Assert.AreSame(window, TransferCenter.Review()); Pump();
                Assert.IsTrue(arrow.Visible && arrow.Text == "▼");
                CollectionAssert.AreEqual(bars, AllControls(window).OfType<ProgressBar>().ToArray());
                Assert.IsTrue(bars.All(b => !b.Visible && b.Value == 1000));
                Assert.IsTrue(AllControls(window).Any(c => c.Visible && c.Text.Contains("Part.step")));
                Preview(window, "folder");
                Assert.IsTrue(AllControls(window).Single(c => c.Name == "openTransferFolder").Visible);
                var open = AllControls(window).OfType<Button>().Single(b => b.Name == "openTransferFile" && b.Visible);
                Assert.AreSame(FileRow(window, child.Name), open.Parent, "The folder already has Open folder.");
                open.PerformClick();
                Assert.AreEqual(child.Source, opened.Single());
                var clear = AllControls(window).OfType<Button>().Single(b => b.Name == "clearTransferItem" && b.Visible);
                Assert.AreSame(arrow.Parent, clear.Parent, "A completed folder clears as one group.");
                clear.PerformClick(); Pump();
                Assert.IsFalse(AllControls(window).OfType<ProgressBar>().Any());
                Assert.IsFalse(ActionButton(window, "Clear finished").Visible);
                ActionButton(window, "Undo clear").PerformClick(); Pump();
                var restored = AllControls(window).OfType<Button>().Single(b => b.AccessibleName == "Expand or collapse folder");
                if (restored.Text == "▶") restored.PerformClick();
                Assert.AreEqual(3, AllControls(window).OfType<ProgressBar>().Count());
                Assert.AreEqual(root.Source, AllControls(window).OfType<TransferFolderBar>().Single().Target.Folder);
                Assert.AreEqual(1, opened.Count, "Restoring the group must not open the child again.");
                ItemButton(FileRow(window, child.Name), "openTransferFile").PerformClick();
                CollectionAssert.AreEqual(new[] { child.Source, child.Source }, opened);
                Assert.AreEqual(0, DurableTransfers.Jobs.Length, "A compacted folder must stay out of the queue.");
                Assert.IsFalse(ActionButton(window, "Undo clear").Visible);
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public async Task LegacyAndQueuedDropsShareAWindowAndKeepTheirOwnFolders()
    {
        await OnStaWithoutExplorer(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-shared");
            try
            {
                var job = new TransferJob { Name = "Workshop.step", Source = @"D:\CAD\Workshop.step",
                    State = "Paused", Sending = true, Peer = "LAPTOP", Length = 102400, Bytes = 20480 };
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "jobs.json"), job);
                using var window = new TransferCenter(() => false, () => true, () => true);
                window.Show(); Pump();
                var progress = AllControls(window).OfType<ProgressBar>().Single();
                using var clip = new FileTransferSession("Note.txt", 4096, false);
                clip.SetReceivingFolder(@"D:\Inbox");
                clip.Report(2048);
                Assert.AreSame(window, TransferCenter.ShowClipboard(new[] { clip }));
                Assert.AreSame(window, TransferCenter.Review());
                Pump();
                Assert.AreEqual(200, progress.Value);
                Assert.AreEqual(500, AllControls(window).OfType<ProgressBar>().Single(b => b != progress).Value);
                var locations = AllControls(window).OfType<TransferFolderBar>().Where(b => b.Visible).Select(b => b.Target.Folder).ToArray();
                CollectionAssert.AreEquivalent(new[] { @"D:\CAD", @"D:\Inbox" }, locations);
                Preview(window, "shared");
                clip.Report(4096); clip.Complete(savedPath: @"D:\Inbox\Note.txt"); clip.Dispose();
                Pump();
                ActionButton(window, "Clear finished").PerformClick();
                Assert.AreSame(progress, AllControls(window).OfType<ProgressBar>().Single());
                Assert.AreEqual("Paused", job.State);
                Assert.IsTrue(AllControls(window).OfType<TransferFolderBar>().Single().Visible);
                Assert.IsFalse(ActionButton(window, "Clear finished").Visible);
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
        });
    }

    [TestMethod]
    public Task HiddenLegacyDropFinishesOnlyAfterCleanupAndDoesNotNotifyAgainOnReview() => OnStaWithoutExplorer(() =>
    {
        var dir = Directory.CreateTempSubdirectory("MWB-legacy-close-");
        try
        {
            TransferExplorer.ForgetLastFolder();
            DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "jobs.json"));
            int prompts = 0;
            using var window = new TransferCenter(() => { prompts++; return true; }, () => true);
            window.Show();
            using var session = new FileTransferSession("Note.txt", 56, false);
            session.SetReceivingFolder(dir.FullName);
            Assert.AreSame(window, TransferCenter.ShowClipboard(new[] { session }));
            window.Close();
            Assert.AreEqual(0, prompts);
            Assert.IsFalse(window.Visible || session.Token.IsCancellationRequested);

            session.Report(56);
            session.Complete(savedPath: Path.Combine(dir.FullName, session.Name));
            Pump();
            Assert.IsNull(TransferExplorer.LastFolder, "Saving a file is not the end of socket cleanup.");
            session.Dispose();
            TransferDialogTests.PumpUntil(() => TransferExplorer.LastFolder == dir.FullName);
            Assert.IsFalse(window.Visible);
            TransferExplorer.ForgetLastFolder();
            Assert.AreSame(window, TransferCenter.Review());
            Pump();
            Assert.IsNull(TransferExplorer.LastFolder, "Review must not open the receiving folder twice.");
            var row = FileRow(window, session.Name);
            Assert.AreEqual(1000, row.Controls.OfType<ProgressBar>().Single().Value);
            Assert.IsFalse(ActionButton(window, "Cancel all").Visible);
            Assert.IsFalse(AllControls(window).OfType<TransferCountdown>().Single().Visible);
        }
        finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
    });

    [TestMethod]
    public async Task HiddenWindowRearmsCountdownAndClearsOnlyFinishedLegacyDrops()
    {
        await OnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory("MWB-mixed");
            try
            {
                DurableTransfers.ConfigureForTests(Path.Combine(dir.FullName, "mixed.json"));
                using var window = new TransferCenter(() => false, () => true, () => true);
                window.Show();
                using var first = new FileTransferSession(@"D:\CAD\Old.step", 512, true);
                first.Report(512); first.Complete(true); first.Dispose();
                Assert.AreSame(window, TransferCenter.ShowClipboard(new[] { first }));
                Pump();
                var timer = window.Controls.OfType<TransferCountdown>().Single();
                Assert.IsTrue(timer.Visible);
                var files = window.Controls.OfType<FlowLayoutPanel>().Single(p => p.Dock == DockStyle.Fill);
                string[] Names() => AllControls(files).Where(c => c.Name == "transferName").Select(c => c.Text).ToArray();
                Click(files); Pump();
                Assert.IsFalse(timer.Visible);
                window.Close();
                using var next = new FileTransferSession(@"D:\CAD\Next.step", 256, true);
                next.Report(64);
                Assert.AreSame(window, TransferCenter.ShowClipboard(new[] { next })); Pump();
                Assert.IsTrue(window.Visible && files.Visible);
                Assert.AreEqual(2, Names().Length);
                ActionButton(window, "Clear finished").PerformClick(); Pump();
                Assert.AreEqual(1, Names().Length);
                Assert.AreEqual("Next.step", Names().Single());
                Assert.IsFalse(next.Token.IsCancellationRequested);
                Assert.IsFalse(ActionButton(window, "Clear finished").Visible);
                next.Report(256); next.Complete(true); next.Dispose(); Pump();
                Assert.IsTrue(timer.Visible);
                Assert.AreSame(window, TransferCenter.Review()); Pump();
                Assert.IsFalse(timer.Visible);
                ActionButton(window, "Clear finished").PerformClick();
                Assert.IsFalse(files.Visible);
                Assert.AreEqual(0, Names().Length);
                var undo = ActionButton(window, "Undo clear");
                Assert.AreSame(undo, AllControls(window).OfType<Button>().Single(b => b.Visible));
                using var another = new FileTransferSession(@"D:\CAD\Another.step", 64, true);
                Assert.AreSame(window, TransferCenter.ShowClipboard(new[] { another }));
                Assert.IsTrue(files.Visible);
                Assert.AreEqual("Another.step", Names().Single());
                undo.PerformClick(); Pump();
                CollectionAssert.AreEquivalent(new[] { "Next.step", "Another.step" }, Names());
                undo.PerformClick(); Pump();
                CollectionAssert.AreEquivalent(new[] { "Old.step", "Next.step", "Another.step" }, Names());
                Assert.IsFalse(undo.Visible);
                Assert.IsFalse(another.Token.IsCancellationRequested);
                Assert.IsFalse(timer.Visible);
                another.Complete(true);
            }
            finally { DurableTransfers.ResetAfterTests(); dir.Delete(true); }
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
        sent.Source = @"D:\Originals\Models\Assembly\part.step";
        sent.GroupId = Guid.NewGuid().ToString("N");
        sent.RelativePath = @"Assembly\part.step";
        Assert.AreEqual(@"D:\Originals\Models", TransferLocation.ForJob(sent).Folder);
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
