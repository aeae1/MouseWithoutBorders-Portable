// Licensed under the MIT license.
using System.Diagnostics;
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class ClipboardSafetyTests
{
    private static string Stage(string root)
    {
        var folder = ClipboardCache.CreateFolder(root);
        string destination = Path.Combine(folder, "File café.txt");
        using var received = new ReceivedDestinationFile(destination, File.Delete, (source, target) => File.Move(source, target));
        received.Stream.Write(new byte[] { 1, 2, 3 });
        var identity = SafeTransferFile.Info(received.Stream.SafeFileHandle);
        received.Complete();
        ClipboardCache.Track(destination, identity);
        return destination;
    }

    [TestMethod]
    public void CleanupOnlyRemovesOwnedUnchangedExpiredFiles()
    {
        var temp = Directory.CreateTempSubdirectory("MWB staging ");
        try
        {
            string root = temp.FullName;
            string original = Path.Combine(root, "Keep.txt");
            File.WriteAllText(original, "permanent");
            File.SetCreationTimeUtc(original, DateTime.UtcNow.AddDays(-30));
            string expired = Stage(root), edited = Stage(root), replaced = Stage(root);
            string nested = Path.Combine(Path.GetDirectoryName(expired)!, "My files");
            Directory.CreateDirectory(nested);
            var nestedFile = Path.Combine(nested, "private.txt");
            File.WriteAllText(nestedFile, "permanent");
            File.WriteAllText(edited, "changed");
            File.Move(replaced, replaced + ".old");
            File.WriteAllText(replaced, "new");

            ClipboardCache.Sweep(root, DateTime.UtcNow);
            Assert.IsTrue(File.Exists(expired));
            ClipboardCache.Sweep(root, DateTime.UtcNow.AddDays(2));
            Assert.IsFalse(File.Exists(expired), "The completed, tracked copy should expire.");
            Assert.AreEqual("permanent", File.ReadAllText(original));
            Assert.AreEqual("permanent", File.ReadAllText(nestedFile));
            Assert.AreEqual("changed", File.ReadAllText(edited));
            Assert.AreEqual("new", File.ReadAllText(replaced));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void CacheRejectsCopiedReceiptsAndRetainsUntrackedCopies()
    {
        var temp = Directory.CreateTempSubdirectory("MWB receipts ");
        try
        {
            var path = Stage(temp.FullName);
            var marker = Path.GetDirectoryName(path) + ".mwb";
            Assert.IsTrue(File.Exists(marker));
            File.Move(marker, marker + ".old");
            File.Copy(marker + ".old", marker);
            ClipboardCache.Sweep(temp.FullName, DateTime.UtcNow.AddDays(3));
            Assert.IsTrue(File.Exists(path));
            File.Delete(marker);
            ClipboardCache.Sweep(temp.FullName, DateTime.UtcNow.AddDays(4));
            Assert.IsTrue(File.Exists(path));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void NewerClipboardAndBusyClipboardKeepTheAlreadySavedFileAvailable()
    {
        int writes = 0;
        Assert.IsFalse(Clipboard.PublishIfCurrent(17, 18, () => { writes++; return true; }));
        Assert.AreEqual(0, writes);
        Assert.IsFalse(Clipboard.PublishIfCurrent(18, 18, () => false));
        using var session = new FileTransferSession("photo.png", 33, false) { Peer = "Laptop" };
        session.BeginCommit();
        session.FinishStaging(@"D:\Cache\photo.png", false);
        Assert.IsTrue(session.Snapshot.Finished);
        Assert.IsFalse(session.Snapshot.Succeeded);
        Assert.AreEqual("Saved · Copy again", session.Snapshot.Status);
        Assert.AreEqual(@"D:\Cache\photo.png", session.Location.Selection);
        Assert.IsTrue(session.Location.Staging);
        session.Dispose();
        session.MarkAsCopied();
        Assert.IsTrue(session.Snapshot.Succeeded);
        Assert.AreEqual("Ready to paste", session.Snapshot.Status);
    }

    [TestMethod]
    public async Task HostedWindowsClipboardPreservesNewerTextAndAcceptsUnicodeFileDrop()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Process.GetCurrentProcess().SessionId != NativeMethods.WTSGetActiveConsoleSessionId())
            Assert.Inconclusive("Requires a disposable hosted Windows desktop.");

        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var temp = Directory.CreateTempSubdirectory("MWB Paste ");
                bool share = Setting.Values.ShareClipboard, transfer = Setting.Values.TransferFile;
                try
                {
                    Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
                    using var owner = new System.Windows.Forms.Form();
                    var handle = owner.Handle;
                    var path = Path.Combine(temp.FullName, "café 東京.txt");
                    File.WriteAllText(path, "Test");
                    uint sequence = Clipboard.GetClipboardSequenceNumber();
                    WindowsClipboard.SetText("New local text");
                    Assert.IsFalse(Clipboard.PublishFile(handle, path, sequence, background: false));
                    Assert.AreEqual("New local text", WindowsClipboard.GetText());
                    Assert.IsTrue(Clipboard.PublishFile(handle, path, Clipboard.GetClipboardSequenceNumber(), background: true));
                    Assert.AreEqual(path, WindowsClipboard.GetFileDropList()[0]);
                }
                finally
                {
                    Setting.Values.ShareClipboard = share;
                    Setting.Values.TransferFile = transfer;
                    WindowsClipboard.Clear();
                    temp.Delete(true);
                }
                result.SetResult();
            }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [TestMethod]
    public void ASecondOfferIsPromptedOnceAndOldRevocationCannotDismissIt()
    {
        var offers = new ClipboardOffers();
        offers.Replace(new((ID)2, 123, 1, 1000));
        Assert.IsTrue(offers.Request((ID)2, out var first));
        offers.Replace(new((ID)2, 124, 3, 2000));
        Assert.IsTrue(offers.Request((ID)2, out var wait));
        Assert.IsNull(wait);
        Assert.IsFalse(offers.Current(first, 2000));
        offers.Revoke((ID)2, 123);
        var second = offers.Finish(first);
        Assert.IsNotNull(second);
        Assert.AreEqual(124, second.Offer);
        Assert.IsTrue(offers.Current(second, 2000));
        Assert.IsFalse(offers.Current(second, 33000));
        Assert.IsNull(offers.Finish(second));
        Assert.IsFalse(offers.Request(ID.NONE, out _));
    }

    [TestMethod]
    public void AThirdComputerCannotCancelAnUnrelatedOffer()
    {
        var offers = new ClipboardOffers();
        offers.Replace(new((ID)2, 123, 1, 1000));
        offers.Revoke((ID)3, 123);
        Assert.IsTrue(offers.Request((ID)2, out var first));
        offers.Replace(new((ID)3, 456, 1, 2000));
        Assert.IsNull(offers.Finish(first));
        Assert.IsFalse(offers.Request((ID)2, out _));
        Assert.IsTrue(offers.Request((ID)3, out var later));
        offers.Revoke((ID)3, 456);
        Assert.IsFalse(offers.Current(later, 3000));
        Assert.IsNull(offers.Finish(later));
    }

    [TestMethod]
    public void DropUsesReleaseWindowAndAsksIfItChangesOrHasAmbiguousTabs()
    {
        var target = new TransferDropDestination.Drop(new Point(-101, 123), (IntPtr)41, (IntPtr)32, 1, "CabinetWClass", "A");
        string? Lookup(IntPtr window) => window == (IntPtr)41 ? "A" : "B";
        string? Choose(Func<TransferDropDestination.Drop, bool> valid, Func<IntPtr, string?> lookup) =>
            TransferDropDestination.Choose(target, valid, lookup!, () => "Default", () => "Ask");
        Assert.AreEqual("A", Choose(_ => true, Lookup));
        Assert.AreEqual("Ask", Choose(_ => false, Lookup));
        int checks = 0;
        Assert.AreEqual("Ask", Choose(_ => ++checks == 1, Lookup));
        Assert.AreEqual("Ask", Choose(_ => true, _ => null));
        Assert.AreEqual("Default", TransferDropDestination.Choose(target with { ClassName = "Progman" },
            _ => true, _ => "A", () => "Default", () => "Ask"));
    }
}
