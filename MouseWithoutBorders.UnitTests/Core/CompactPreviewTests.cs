// Licensed under the MIT license.
using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class CompactPreviewTests
{
    private static TransferPreviewItem[] Decode(CompactPreview preview) =>
        CompactPreview.Decode(preview.Body, preview.Total, preview.Checksum);

    private static int Checksum(byte[] body) => BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(body));

    [TestMethod]
    public void SingleLeafPreservesUnicodeCaptionAndDirectoryFlagWithoutKeepingMutableItems()
    {
        foreach (string name in new[] { "x", "text", "image", "Résumé 🎉.pdf", new string('界', 255) })
        foreach (bool directory in new[] { false, true })
        {
            var item = new TransferPreviewItem { Name = name, IsDirectory = directory };
            var preview = CompactPreview.Prepare([item]);
            Assert.IsNotNull(preview);
            item.Name = "modified";
            item.IsDirectory = !directory;
            Assert.AreEqual(1, preview.Total);
            Assert.AreEqual(Encoding.UTF8.GetByteCount(name) + 1, preview.Body.Length);
            Assert.IsTrue(preview.Body.Length <= CompactPreview.Limit);
            if (name.Length == 255) Assert.AreEqual(766, preview.Body.Length);
            var result = Decode(preview).Single();
            Assert.AreEqual(name, result.Name);
            Assert.AreEqual(directory, result.IsDirectory);
        }
    }

    [TestMethod]
    public void MaximumSelectionUsesOnlyFolderAndDistinctTypePlaceholders()
    {
        var items = Enumerable.Range(0, QueuedFileTransfer.MaxFiles)
            .Select(i => new TransferPreviewItem { Name = $"private-{i}.txt" }).ToArray();
        items[1] = new() { Name = "private.TXT" };
        items[^3] = new() { Name = "private.png" };
        items[^2] = new() { Name = "private.pdf" };
        items[^1] = new() { Name = "private", IsDirectory = true };
        var preview = CompactPreview.Prepare(items);
        Assert.AreEqual(QueuedFileTransfer.MaxFiles, preview.Total);
        Assert.IsTrue(preview.Body.Length < 32);
        Assert.IsFalse(Encoding.UTF8.GetString(preview.Body).Contains("private"));
        var icons = Decode(preview);
        Assert.IsTrue(icons[0].IsDirectory);
        CollectionAssert.AreEqual(new[] { "folder", "file.txt", "file.png" }, icons.Select(x => x.Name).ToArray());
        Assert.IsTrue(icons.Skip(1).All(i => !i.IsDirectory));
    }

    [TestMethod]
    public void SameTypeFilesKeepTheirStackAndLongExtensionsDegradeToGeneric()
    {
        foreach (int n in new[] { 2, 3, 4 })
        {
            string[] names = Enumerable.Range(1, n).Select(i => i + ".log").ToArray();
            var preview = CompactPreview.Prepare(names.Select(name => new TransferPreviewItem { Name = name }).ToArray());
            Assert.AreEqual(n, preview.Total);
            var icons = Decode(preview);
            Assert.AreEqual(Math.Min(3, n), icons.Length);
            Assert.IsTrue(icons.All(i => i.Name == "file.log"));
        }
        var stack = CompactPreview.Prepare([new() { Name = "demo." + new string('a', 32) }, new() { Name = "photo.jpg" }]);
        CollectionAssert.AreEqual(new[] { "file", "file.jpg" }, Decode(stack).Select(i => i.Name).ToArray());
    }

    [TestMethod]
    public void InvalidOrExcessiveLocalSelectionsSkipThePreview()
    {
        Assert.IsNull(CompactPreview.Prepare([]));
        Assert.IsNull(CompactPreview.Prepare([null!]));
        Assert.IsNull(CompactPreview.Prepare(new TransferPreviewItem[QueuedFileTransfer.MaxFiles + 1]));
        foreach (string name in new[] { "", "a\0b", @"..\photo.jpg", @"C:\private\data.xlsx", "NUL", "\ud800", new string('x', 256) })
            Assert.IsNull(CompactPreview.Prepare([new() { Name = name }]));
    }

    [TestMethod]
    public void UnreadableDetailsCannotSupplyUntrustedNamesOrReplaceTheGenericCard()
    {
        byte[] body = "ffile.txt"u8.ToArray();
        foreach (int total in new[] { -1, 0, 257, int.MaxValue })
            Assert.AreEqual(0, CompactPreview.Decode(body, total, Checksum(body)).Length);
        Assert.AreEqual(0, CompactPreview.Decode(body, 1, Checksum(body) ^ 1).Length);
        foreach (byte[] bad in new[] { Array.Empty<byte>(), "f"u8.ToArray(), new byte[] { (byte)'f', 255 }, new byte[CompactPreview.Limit + 1] })
            Assert.AreEqual(0, CompactPreview.Decode(bad, 1, Checksum(bad)).Length);
        foreach (string name in new[] { @"f..\secret", "fNUL", "d.", "xtest", "ffoo\0fbar", "f" + new string('a', 256) })
        {
            var bad = Encoding.UTF8.GetBytes(name);
            Assert.AreEqual(0, CompactPreview.Decode(bad, 1, Checksum(bad)).Length);
        }
        foreach (string text in new[] { "fsecret.txt", "dsecret", "ffile.a.b", "ffile\0ffile\0ffile\0ffile", "ffile\0" })
        {
            var bad = Encoding.UTF8.GetBytes(text);
            Assert.AreEqual(0, CompactPreview.Decode(bad, 4, Checksum(bad)).Length);
        }
    }

    [TestMethod, Timeout(30000)]
    public void PreviewLookupNeverWaitsOrConsumesAnOfferAndFollowsItsLifetime()
    {
        bool share = Setting.Values.ShareClipboard, transfer = Setting.Values.TransferFile;
        bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
        string path = Path.GetTempFileName();
        int first = 0, other = 0;
        try
        {
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
            first = QueuedFileTransfer.Offer([path]);
            other = QueuedFileTransfer.Offer([path]);
            var cached = QueuedFileTransfer.TryPreview(first);
            Assert.IsNotNull(cached);
            Assert.AreEqual(Path.GetFileName(path), Decode(cached).Single().Name);
            Assert.AreSame(cached, QueuedFileTransfer.TryPreview(first));
            Assert.IsNull(QueuedFileTransfer.TryPreview(first, DateTime.UtcNow.AddMinutes(11)));
            Assert.IsNull(QueuedFileTransfer.TryPreview(0));

            var sync = typeof(QueuedFileTransfer).GetField("Sync", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            CompactPreview? busy = cached;
            var writer = new System.Threading.Thread(() => busy = QueuedFileTransfer.TryPreview(first)) { IsBackground = true };
            lock (sync)
            {
                writer.Start();
                Assert.IsTrue(writer.Join(TimeSpan.FromSeconds(5)), "Input writer blocked on the selection lock.");
                Assert.IsNull(busy);
            }

            Assert.AreSame(cached, QueuedFileTransfer.TryPreview(first));
            Assert.AreEqual(Path.GetFileName(path), QueuedFileTransfer.PreviewItems(first).Single().Name);
            QueuedFileTransfer.RevokeOffer(first);
            Assert.IsNull(QueuedFileTransfer.TryPreview(first));
            Assert.IsNotNull(QueuedFileTransfer.TryPreview(other));
            CollectionAssert.AreEqual(new[] { path }, QueuedFileTransfer.TakeDurableOffer(other));
            Assert.IsNull(QueuedFileTransfer.TryPreview(other));
            Assert.IsTrue(File.Exists(path));
        }
        finally
        {
            if (first > 0) QueuedFileTransfer.RevokeOffer(first);
            if (other > 0) QueuedFileTransfer.RevokeOffer(other);
            Setting.Values.ShareClipboard = share;
            Setting.Values.TransferFile = transfer;
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
            File.Delete(path);
        }
    }
}
