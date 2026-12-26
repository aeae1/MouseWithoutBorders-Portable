// Licensed under the MIT license.
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Window = System.Windows.Forms.Form;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class TransferDialogTests
{
    private static async Task OnSta(Action test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new System.Threading.Thread(() =>
        {
            try { test(); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static void PumpUntil(Func<bool> predicate)
    {
        var clock = Stopwatch.StartNew();
        while (!predicate() && clock.ElapsedMilliseconds < 4000)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(5);
        }
        Assert.IsTrue(predicate(), "Timed out waiting for the UI dispatch.");
    }

    [TestMethod]
    public Task AdditionalJobsDoNotRestoreOrRepinEvenAfterModalDeferral() => OnSta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("MWB-quiet-");
        try
        {
            string path = Path.Combine(folder.FullName, "journal.json");
            DurableTransfers.ConfigureForTests(path);
            using var first = new FileTransferSession("First.txt", 60, true);
            using var later = new FileTransferSession("Later.txt", 100, true);
            using var window = TransferCenter.ShowClipboard(new[] { first });
            Assert.IsTrue(window.Visible && window.TopMost);
            window.TopMost = false;
            var job = new TransferJob { Name = "File.txt", Peer = "OTHER", Sending = true };
            DurableTransfers.ConfigureForTests(path, job);
            TransferCenter.ShowQueue();
            Application.DoEvents();
            Assert.IsFalse(window.TopMost, "An automatic refresh must not pin the form a second time.");
            window.WindowState = FormWindowState.Minimized;
            TransferCenter.ShowQueue();
            Assert.AreEqual(FormWindowState.Minimized, window.WindowState);
            TransferDialogs.Show(_ =>
            {
                Assert.AreSame(window, TransferCenter.ShowClipboard(new[] { later }));
                Assert.AreEqual(FormWindowState.Minimized, window.WindowState);
                return DialogResult.Cancel;
            });
            PumpUntil(() => window.Controls.Find("transferName", true).Any(c => c.Text == "Later.txt"));
            Assert.IsFalse(window.TopMost);
            Assert.AreEqual(FormWindowState.Minimized, window.WindowState);
            Assert.AreSame(window, TransferCenter.Review());
            Assert.AreEqual(FormWindowState.Normal, window.WindowState);
        }
        finally { DurableTransfers.ResetAfterTests(); folder.Delete(true); }
    });

    [TestMethod]
    public Task DismissedQueueIgnoresLateCallbacksButNewWorkCanOpenTheWindow() => OnSta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("MWB-late-");
        try
        {
            string path = Path.Combine(folder.FullName, "journal.json");
            var done = new TransferJob { Name = "Done.txt", State = "Completed", Sending = true, Peer = "OTHER" };
            DurableTransfers.ConfigureForTests(path, done);
            using var window = new TransferCenter(autoCloseFinished: () => false);
            window.Show();
            window.Close();
            Assert.IsFalse(window.Visible);
            TransferCenter.ShowQueue();
            Application.DoEvents();
            Assert.IsFalse(window.Visible);
            var next = new TransferJob { Name = "Next.txt", State = "Waiting", Sending = true, Peer = "OTHER" };
            DurableTransfers.ConfigureForTests(path, done, next);
            TransferCenter.ShowQueue();
            Assert.IsTrue(window.Visible && window.TopMost);
        }
        finally { DurableTransfers.ResetAfterTests(); folder.Delete(true); }
    });

    [TestMethod]
    public Task FailureWithoutARowWaitsForReviewAndDismissOnlyClearsWhatWasShown() => OnSta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("MWB-notice-");
        try
        {
            DurableTransfers.ConfigureForTests(Path.Combine(folder.FullName, "journal.json"));
            using var window = new TransferCenter(autoCloseFinished: () => true);
            window.Show();
            window.Close();
            Task.Run(() => TransferCenter.ReportFailure("First issue")).GetAwaiter().GetResult();
            Application.DoEvents();
            Assert.IsFalse(window.Visible);
            Assert.IsTrue(TransferCenter.HasTransferWarning);
            Assert.AreSame(window, TransferCenter.Review());
            var label = window.Controls.Find("transferFailure", true).Single();
            var dismiss = (Button)window.Controls.Find("dismissTransferFailure", true).Single();
            Assert.IsTrue(label.Visible && dismiss.Visible);
            Assert.AreEqual("First issue", label.Text);
            TransferCenter.ReportFailure("Second issue");
            dismiss.PerformClick();
            Assert.AreEqual("Second issue", label.Text);
            dismiss.PerformClick();
            Assert.IsFalse(TransferCenter.HasTransferWarning || label.Visible);
            window.TopMost = false;
            window.OpenReceivedFolder(new TransferLocation(Path.Combine(folder.FullName, "Missing")));
            PumpUntil(() => label.Visible);
            StringAssert.Contains(label.Text, "Could not open this folder");
            Assert.IsFalse(window.TopMost);
            dismiss.PerformClick();
            Assert.IsFalse(TransferCenter.HasTransferWarning);
        }
        finally { DurableTransfers.ResetAfterTests(); folder.Delete(true); }
    });

    [TestMethod]
    public void PausedIndicatorCountsEachFolderOnceAndTracksResume()
    {
        var folder = Directory.CreateTempSubdirectory("MWB-paused-");
        try
        {
            var child = new TransferJob { GroupId = "folder", State = "Paused" };
            var root = new TransferJob { GroupId = "folder", State = "Paused", IsDirectory = true };
            var file = new TransferJob { State = "Paused" };
            DurableTransfers.ConfigureForTests(Path.Combine(folder.FullName, "journal.json"), root, child, file,
                new TransferJob { State = "Completed" }, new TransferJob { State = "Paused", Hidden = true });
            Assert.AreEqual(2, DurableTransfers.PausedCount);
            root.State = "Completed";
            Assert.AreEqual(2, DurableTransfers.PausedCount);
            child.State = file.State = "Waiting";
            Assert.AreEqual(0, DurableTransfers.PausedCount);
        }
        finally { DurableTransfers.ResetAfterTests(); folder.Delete(true); }
    }

    [TestMethod]
    public Task VisibleTransfersOwnPromptsAndStopFloatingBeforeTheyAppear() => OnSta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("MWB-dialog-");
        try
        {
            DurableTransfers.ConfigureForTests(Path.Combine(folder.FullName, "journal.json"));
            using var window = new TransferCenter(autoCloseFinished: () => false);
            Assert.IsFalse(TransferDialogs.Usable(window));
            window.Show();
            Application.DoEvents();
            window.TopMost = true;
            var answer = TransferDialogs.Show(owner =>
            {
                Assert.IsTrue(TransferDialogs.Active);
                Assert.AreSame(window, owner);
                Assert.IsFalse(window.TopMost);
                return DialogResult.No;
            });
            Assert.AreEqual(DialogResult.No, answer);
            Assert.IsFalse(TransferDialogs.Active);
            window.Hide();
            Assert.IsFalse(TransferDialogs.Usable(window));
            Assert.ThrowsException<IOException>(() => TransferDialogs.Show(_ => throw new IOException()));
            Assert.IsFalse(TransferDialogs.Active);
        }
        finally { DurableTransfers.ResetAfterTests(); folder.Delete(true); }
    });

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ClipboardConsentWaitsForModalExitAndRechecksTheOffer(bool expire) => OnSta(() =>
    {
        using var ui = new Window();
        _ = ui.Handle;
        int uiThread = Environment.CurrentManagedThreadId, promptedOn = 0;
        bool valid = true, queued = false;
        Task? pending = null;
        TransferDialogs.Show(_ =>
        {
            pending = Task.Run(() => TransferDialogs.DispatchAsync(ui,
                () =>
                {
                    if (Environment.CurrentManagedThreadId == uiThread) queued = true;
                    return Volatile.Read(ref valid);
                },
                () => promptedOn = Environment.CurrentManagedThreadId));
            PumpUntil(() => queued);
            Assert.AreEqual(0, promptedOn);
            if (expire) Volatile.Write(ref valid, false);
            return DialogResult.Cancel;
        });
        PumpUntil(() => pending!.IsCompleted);
        pending!.GetAwaiter().GetResult();
        Assert.AreEqual(expire ? 0 : uiThread, promptedOn);
    });
}
