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
