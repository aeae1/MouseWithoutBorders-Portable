// Licensed under the MIT license.
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class PreviewIconCacheTests
{
    [TestMethod]
    public void AlphaCropRetainsFaintOuterRowsAndHandlesEmptyIcons()
    {
        using var image = new Bitmap(29, 40);
        Assert.IsNull(DragPreviewIcons.CropVisible(image));
        image.SetPixel(23, 7, Color.FromArgb(1, 10, 20, 30));
        image.SetPixel(0, 38, Color.White);
        using var cropped = DragPreviewIcons.CropVisible(image);
        Assert.IsNotNull(cropped);
        Assert.AreEqual(new Size(24, 32), cropped.Size);
        Assert.AreEqual(1, cropped.GetPixel(23, 0).A);
        Assert.AreEqual(255, cropped.GetPixel(0, 31).A);
    }

    [TestMethod]
    public void SlowFolderLookupDoesNotBlockOrShowFileArtwork()
    {
        using var ready = new AutoResetEvent(false);
        using var wait = new ManualResetEventSlim(false);
        string? requested = null;
        int requests = 0;
        using var cache = new TransferIconCache((name, folder) =>
        {
            requested = name;
            Interlocked.Increment(ref requests);
            if (folder) wait.Wait(TimeSpan.FromSeconds(5));
            return new Bitmap(folder ? 55 : 44, 32);
        });
        cache.Changed += () => ready.Set();
        Assert.IsNull(cache.Get("private", false));
        Assert.IsTrue(ready.WaitOne(5000));
        Assert.AreEqual("file.mwb-unknown", requested);
        Assert.AreEqual(44, cache.Get("README", false).Width);
        try
        {
            for (int i = 0; i < 10; i++) Assert.IsNull(cache.Get("private folder " + i, true));
        }
        finally { wait.Set(); }
        Assert.IsTrue(ready.WaitOne(5000));
        Assert.AreEqual("folder", requested);
        Assert.AreEqual(55, cache.Get("another folder", true).Width);
        Assert.AreEqual(2, requests);
    }

    [TestMethod]
    public void ClosingDuringLookupSuppressesLateRedrawsAndStopsTheWorker()
    {
        using var entered = new ManualResetEventSlim(false);
        using var resume = new ManualResetEventSlim(false);
        Thread? worker = null;
        int updates = 0;
        using var cache = new TransferIconCache((name, folder) =>
        {
            worker = Thread.CurrentThread;
            entered.Set();
            resume.Wait(TimeSpan.FromSeconds(5));
            return new Bitmap(24, 24);
        });
        cache.Changed += () => Interlocked.Increment(ref updates);
        cache.Get("file.txt", false);
        try
        {
            Assert.IsTrue(entered.Wait(5000));
            cache.Dispose();
        }
        finally { resume.Set(); }
        Assert.IsNotNull(worker);
        Assert.IsTrue(worker.Join(5000));
        Assert.AreEqual(0, updates);
        Assert.IsNull(cache.Get("file.txt", false));
    }

    [TestMethod]
    public void NewTypesStillLoadAfterCapacityAndRecentlyUsedIconsSurvive()
    {
        using var ready = new AutoResetEvent(false);
        using var cache = new TransferIconCache((name, folder) => new Bitmap(15, 15));
        cache.Changed += () => ready.Set();
        for (int i = 0; i < 128; i++)
        {
            cache.Get("file.x" + i, false);
            Assert.IsTrue(ready.WaitOne(5000));
        }
        var borrowed = cache.Get("selected.X0", false);
        Assert.IsNotNull(borrowed);
        cache.Get("selected.new", false);
        cache.Get("selected.next", false);
        Assert.AreEqual(15, borrowed.Width);
        Assert.AreSame(borrowed, cache.Get("file.x0", false));
        Assert.IsTrue(SpinWait.SpinUntil(() => cache.Get("file.NEW", false) != null && cache.Get("file.next", false) != null, 5000));
    }
}
