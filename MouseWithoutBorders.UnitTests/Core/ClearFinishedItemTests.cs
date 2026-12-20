// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class ClearFinishedItemTests
{
    private string root = null!;
    private string Journal => Path.Combine(root, "queue.json");

    [TestInitialize]
    public void Setup()
    {
        root = Directory.CreateTempSubdirectory("mwb-clear-").FullName;
        DurableTransfers.ConfigureForTests(Journal);
    }

    [TestCleanup]
    public void Cleanup()
    {
        DurableTransfers.ResetAfterTests();
        Directory.Delete(root, true);
    }

    [TestMethod]
    public void ClearingOneReceivedFilePreservesOtherRowsSavedDataAndReplayProtection()
    {
        var files = new[] { new TransferJob { Name = "one.txt" }, new TransferJob { Name = "two.txt" } };
        var manifest = new TransferMessage { Offer = 50, Create = true, Files = files };
        DurableTransfers.RememberDrop(50, "PC", root);
        DurableTransfers.AcceptManifest("PC", manifest);
        var jobs = DurableTransfers.Jobs;
        var first = jobs[0];
        first.Destination = Path.Combine(root, "one (1).txt");
        File.WriteAllText(first.Destination, "Saved copy");
        first.State = "Completed";
        jobs[1].State = "Paused";
        Assert.IsTrue(DurableTransfers.ClearFinishedItem(first));
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(first));
        Assert.IsTrue(first.Hidden);
        Assert.IsFalse(jobs[1].Hidden);
        Assert.AreEqual("Paused", jobs[1].State);
        DurableTransfers.RunMaintenanceForTests();
        Assert.AreEqual(2, DurableTransfers.Jobs.Length, "The unfinished batch still needs both identities.");
        jobs[1].State = "Completed";
        DurableTransfers.RunMaintenanceForTests();
        DurableTransfers.ReloadJournalForTests();
        Assert.IsFalse(DurableTransfers.AcceptManifest("PC", manifest));
        Assert.AreEqual(first.Id, TransferJournal.Load(Journal).Receipts.Single().Id);
        Assert.AreEqual(jobs[1].Id, DurableTransfers.Jobs.Single().Id);
        Assert.AreEqual("Saved copy", File.ReadAllText(first.Destination));
    }

    [TestMethod]
    public void ClearFolderIsAtomicAcrossChildrenAndLeavesOtherFilesAndPreparationsAlone()
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "Source")).FullName;
        string path = Path.Combine(source, "photo.png");
        File.WriteAllText(path, "Original");
        var scan = TransferFolders.Scan(new[] { source, path }, "PC", 20, CancellationToken.None);
        DurableTransfers.RememberDrop(20, "PC", Directory.CreateDirectory(Path.Combine(root, "Inbox")).FullName);
        DurableTransfers.AcceptManifest("PC", new TransferMessage { Offer = 20, Create = true, Files = scan.Jobs, Groups = scan.Groups });
        var folder = DurableTransfers.Groups.Single();
        var parent = DurableTransfers.Jobs.Single(j => j.IsDirectory);
        var child = DurableTransfers.Jobs.Single(j => j.GroupId != null && !j.IsDirectory);
        var loose = DurableTransfers.Jobs.Single(j => j.GroupId == null);
        using var prep = DurableTransfers.BeginPreparation(21, "PC", true);
        prep.Fail(new IOException("Unrelated preparation failed"));
        parent.State = loose.State = "Completed";
        foreach (var state in new[] { "Waiting", "Transferring", "Paused", "Error" })
        {
            child.State = state;
            Assert.IsFalse(DurableTransfers.ClearFinishedItem(parent));
        }
        child.State = "Completed";
        folder.CleanupPending = true;
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(child));
        folder.CleanupPending = false;
        Assert.IsTrue(DurableTransfers.Jobs.All(j => !j.Hidden));
        Assert.IsTrue(DurableTransfers.ClearFinishedItem(child));
        Assert.IsTrue(parent.Hidden && child.Hidden);
        Assert.IsFalse(loose.Hidden || prep.Hidden);
        Assert.AreEqual("Original", File.ReadAllText(path));
        Assert.IsTrue(Directory.Exists(folder.Folder));
    }

    [TestMethod]
    public void StaleOrPendingRowsCannotClearTheLiveItem()
    {
        var job = new TransferJob { Peer = "PC", Name = "one.txt", Sending = true, State = "Cancelled" };
        DurableTransfers.ConfigureForTests(Journal, job);
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(new TransferJob { Id = job.Id, State = "Cancelled" }));
        job.Running = true;
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(job));
        job.Running = false;
        job.Declaring = true;
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(job));
        job.Declaring = false;
        job.CleanupPending = true;
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(job));
        job.CleanupPending = false;
        job.CommandRunning = true;
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(job));
        job.CommandRunning = false;
        job.PendingAction = "cancel";
        Assert.IsFalse(DurableTransfers.ClearFinishedItem(job));
        Assert.IsFalse(job.Hidden);
        job.PendingAction = null;
        Assert.IsTrue(DurableTransfers.ClearFinishedItem(job));
    }

    [TestMethod]
    public void FailedIndividualSaveRestoresOnlyTheRowsItTriedToHide()
    {
        string id = Guid.NewGuid().ToString("N");
        var members = Enumerable.Range(0, 3).Select(i => new TransferJob
        {
            Peer = "PC", Name = i + ".txt", Sending = true, State = "Completed", GroupId = id, Hidden = i == 0,
        }).ToArray();
        DurableTransfers.ConfigureForTests(Journal, members);
        using (new FileStream(Journal + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsException<IOException>(() => DurableTransfers.ClearFinishedItem(members[1]));
        Assert.IsTrue(members[0].Hidden);
        Assert.IsFalse(members[1].Hidden || members[2].Hidden);
        Assert.IsTrue(DurableTransfers.ClearFinishedItem(members[1]));
        Assert.IsTrue(members.All(j => j.Hidden));
    }
}
