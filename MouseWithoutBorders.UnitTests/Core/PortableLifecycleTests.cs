// Licensed under the MIT license.
using System.Diagnostics;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class PortableLifecycleTests
{
    [TestMethod]
    public void LiteralExceptionMessagesDoNotTriggerStringFormatting()
    {
        Logger.Log(new IOException(@"C:\Work\{draft}\{0}\part.step"));
        Logger.Log(new IOException("Unmatched brace {"));
    }

    [TestMethod]
    public void OrdinaryUserWithSystemInNameLaunchesSamePortableExeDirectly()
    {
        const string exe = @"C:\Users\system-user\MWB Portable\MouseWithoutBorders.exe";
        var start = PortableClipboardProcess.StartInfo(exe);
        using var self = Process.GetCurrentProcess();
        Assert.AreEqual(PortableClipboardProcess.Identity(self), start.Environment[PortableClipboardProcess.ParentVariable]);
        Assert.AreEqual(exe, start.FileName);
        Assert.AreEqual(PortableApplication.ClipboardHelperArgument, start.Arguments);
        Assert.IsFalse(start.UseShellExecute);
        Assert.IsTrue(string.IsNullOrEmpty(start.UserName));
        Assert.AreEqual(1, PortableClipboardProcess.RetrySeconds(1));
        Assert.AreEqual(4, PortableClipboardProcess.RetrySeconds(3));
        Assert.AreEqual(32, PortableClipboardProcess.RetrySeconds(1000));
    }

    [STATestMethod]
    public void ClipboardHelperFollowsOnlyItsOriginalParentAndFindsOnlyItsOwnWindow()
    {
        using var parent = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
        })!;
        using var input = parent.StandardInput;
        using var exited = new ManualResetEventSlim();
        string identity = PortableClipboardProcess.Identity(parent);
        Assert.IsNull(PortableClipboardProcess.WatchParent(null, exited.Set));
        Assert.IsNull(PortableClipboardProcess.WatchParent(identity + "0", exited.Set));
        using var watcher = PortableClipboardProcess.WatchParent(identity, exited.Set);
        Assert.IsNotNull(watcher);
        Assert.IsFalse(exited.IsSet);

        using var self = Process.GetCurrentProcess();
        using var window = new System.Windows.Forms.Form { Text = Helper.HELPER_FORM_TEXT + "x" };
        var handle = window.Handle;
        Assert.AreEqual(IntPtr.Zero, PortableClipboardProcess.FindWindowForChild(self));
        window.Text = Helper.HELPER_FORM_TEXT;
        Assert.AreEqual(IntPtr.Zero, PortableClipboardProcess.FindWindowForChild(parent));
        Assert.AreEqual(handle, PortableClipboardProcess.FindWindowForChild(self));

        // No shutdown message or clipboard activity: the process exit alone must signal the helper.
        input.Close();
        Assert.IsTrue(parent.WaitForExit(5000));
        Assert.IsTrue(exited.Wait(TimeSpan.FromSeconds(5)));
        Assert.IsNull(PortableClipboardProcess.WatchParent(identity, exited.Set));
    }

    [TestMethod]
    public void UnavailableOrUnresponsiveHelperDoesNotHangDiagnostics()
    {
        Assert.AreEqual(-1, PortableClipboardProcess.Send(0x400, IntPtr.Zero, IntPtr.Zero, true));
        using var ready = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var handle = IntPtr.Zero;
        var worker = new System.Threading.Thread(() =>
        {
            using var window = new System.Windows.Forms.Form();
            handle = window.Handle;
            ready.Set();
            // Avoid pumping cross-thread messages during a managed STA wait.
            var limit = Stopwatch.StartNew();
            while (!finish.IsSet && limit.Elapsed < TimeSpan.FromSeconds(10))
                System.Threading.Thread.Sleep(25);
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        try
        {
            Assert.IsTrue(ready.Wait(TimeSpan.FromSeconds(5)));
            var watch = Stopwatch.StartNew();
            Assert.AreEqual(-1, PortableClipboardProcess.SendBounded(handle, 0x400, IntPtr.Zero, IntPtr.Zero));
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(3));
        }
        finally
        {
            finish.Set();
            Assert.IsTrue(worker.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [TestMethod]
    public void InstallPreservesExistingStartupAndDesktopChoicesForSelectedDirectory()
    {
        using var folder = new TemporaryFolder();
        string target = Path.Combine(folder.Path, "MouseWithoutBorders.exe");
        Assert.AreEqual((false, true), PortableApplication.InstallChoices(folder.Path, _ => true, _ => false));
        File.WriteAllText(target, "");
        foreach (var startup in new[] { false, true })
        foreach (var desktop in new[] { false, true })
        {
            var actual = PortableApplication.InstallChoices(folder.Path,
                path => { Assert.AreEqual(target, path); return startup; },
                path => { Assert.AreEqual(target, path); return desktop; });
            Assert.AreEqual((startup, desktop), actual);
        }
    }

    [TestMethod]
    public void UninstallWaitsForExitAndChecksTargetsBeforeRemovingAnything()
    {
        string script = PortableApplication.UninstallScript(@"C:\O'Neil\MWB.exe", @"C:\O'Neil\prefs.json",
            @"C:\Menu\MWB.lnk", @"C:\Desktop\MWB.lnk", 123, false);
        int exitGuard = script.IndexOf("exit 1", StringComparison.Ordinal);
        Assert.IsTrue(exitGuard > 0 && script.IndexOf("Remove-Item", StringComparison.Ordinal) > exitGuard);
        StringAssert.Contains(script, @"C:\O''Neil\MWB.exe");
        StringAssert.Contains(script, "Trim([char]34) -eq $exe");
        StringAssert.Contains(script, "TargetPath -eq $exe");
        Assert.IsFalse(script.Contains("prefs.json", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FailedInstallCheckpointAllowsManualRecoveryWithoutRestart()
    {
        using var folder = new TemporaryFolder();
        string file = Path.Combine(folder.Path, "journal.json");
        var job = new TransferJob { Name = "part.step", Peer = "LAPTOP", Sending = true, Protocol = 2, Declared = true };
        DurableTransfers.ConfigureForTests(file, job);
        try
        {
            using (var blocked = new FileStream(file + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var transaction = new PortableInstallTransaction())
                Assert.ThrowsException<IOException>(transaction.PauseTransfers);
            Assert.AreEqual("Paused", job.State);
            DurableTransfers.Change(job, "resume");
            Assert.AreEqual("Waiting", job.State);
            DurableTransfers.Change(job, "cancel");
            Assert.AreEqual("Cancelled", job.State);
        }
        finally { DurableTransfers.ResetAfterTests(); }
    }

    [TestMethod]
    public void InvalidTileLeavesPreviousLayoutSavable()
    {
        using var folder = new TemporaryFolder();
        string file = Path.Combine(folder.Path, "prefs.json");
        PortableApplication.SaveInitialSettings(file, PortableApplication.AppModePortable);
        var settings = new MouseWithoutBorders.Class.Settings(new SettingsUtils(file), watchChanges: false) { PauseInstantSaving = true };
        string[] original = { "PC-1", "PC-2", "", "" };
        settings.MachineLayout = original;
        Assert.ThrowsException<ArgumentException>(() => settings.MachineLayout = new[] { "PC-1", "PC,2", "", "" });
        Assert.ThrowsException<ArgumentException>(() => settings.MachineMatrixString = "PC-1,PC,2,,");
        settings.SaveSettingsSynchronously();
        CollectionAssert.AreEqual(original, PortableSettingsStore.Read(file).Properties.MachineMatrixString);
    }

    [TestMethod]
    public void SelectionLimitDistinguishesRootsFromFolderContents()
    {
        var paths = Enumerable.Repeat(Path.GetFullPath(Path.GetTempPath()), QueuedFileTransfer.MaxFiles).ToArray();
        Assert.IsTrue(LocalSelection.Valid(paths));
        var tooMany = paths.Append(paths[0]).ToArray();
        Assert.IsFalse(LocalSelection.Valid(tooMany));
        StringAssert.Contains(LocalSelection.RejectionReason(tooMany), "256");
        StringAssert.Contains(LocalSelection.RejectionReason(tooMany), TransferFolders.MaxEntries.ToString("N0"));
    }

    private sealed class TemporaryFolder : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("mwb-lifecycle-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
