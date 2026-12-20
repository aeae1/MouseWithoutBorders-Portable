// Licensed under the MIT license.
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class TransferMaintenanceTests
{
    private string root = null!;
    private string Journal => Path.Combine(root, "queue.json");

    [TestInitialize]
    public void Setup()
    {
        root = Directory.CreateTempSubdirectory("mwb-maintenance-").FullName;
        DurableTransfers.ConfigureForTests(Journal);
    }

    [TestCleanup]
    public void Cleanup()
    {
        DurableTransfers.ResetAfterTests();
        Directory.Delete(root, true);
    }

    private TransferJob StartFolder()
    {
        string source = Path.Combine(root, "Source");
        Directory.CreateDirectory(Path.Combine(source, "Empty"));
        File.WriteAllText(Path.Combine(source, "later.txt"), "");
        string destination = Directory.CreateDirectory(Path.Combine(root, "Destination")).FullName;
        var scan = TransferFolders.Scan(new[] { source }, "PEER", 12, CancellationToken.None);
        DurableTransfers.RememberDrop(12, "PEER", destination);
        DurableTransfers.AcceptManifest("PEER", new TransferMessage { Offer = 12, Create = true, Files = scan.Jobs, Groups = scan.Groups });
        foreach (var job in DurableTransfers.Jobs.Where(j => j.IsDirectory))
        {
            using var input = new MemoryStream();
            using var output = new MemoryStream();
            DurableTransfers.ReceiveFile(job, "", input, output, CancellationToken.None, () => { });
            job.Updated = DateTime.UtcNow.AddHours(-1);
        }
        DurableTransfers.ClearFinished();
        DurableTransfers.RunMaintenanceForTests();
        Assert.IsTrue(DurableTransfers.Jobs.Where(j => j.IsDirectory).All(j => j.Hidden));
        return DurableTransfers.Jobs.Single(j => !j.IsDirectory);
    }

    [TestMethod]
    public void ClearAndRestartBeforeCancelPreservesCompletedEmptyFolders()
    {
        _ = StartFolder();
        DurableTransfers.ReloadJournalForTests();
        string folder = DurableTransfers.Groups.Single().Folder;
        DurableTransfers.Change(DurableTransfers.Jobs.Single(j => !j.IsDirectory), "cancel");
        DurableTransfers.RunMaintenanceForTests();
        Assert.IsTrue(Directory.Exists(Path.Combine(folder, "Empty")));
        Assert.IsTrue(DurableTransfers.LocalCleanupFinished);
    }

    [TestMethod]
    public void ClearedRootRemainsAvailableForSuccessfulExplorerNotification()
    {
        var last = StartFolder();
        string folder = DurableTransfers.Groups.Single().Folder;
        last.State = "Completed";
        last.ReceivedHere = true;
        DurableTransfers.RunMaintenanceForTests();
        var openings = new List<TransferLocation>();
        TransferLocation.NotifyCompleted(DurableTransfers.Jobs, openings.Add);
        TransferLocation.NotifyCompleted(DurableTransfers.Jobs, openings.Add);
        Assert.AreEqual(folder, openings.Single().Folder);
        DurableTransfers.RunMaintenanceForTests();
        Assert.AreEqual(1, DurableTransfers.Jobs.Length);
    }

    [TestMethod]
    public void FailedDismissAndClearKeepTheOriginalRows()
    {
        var job = new TransferJob { Peer = "PEER", Sending = true, Name = "done.txt", State = "Completed" };
        DurableTransfers.ConfigureForTests(Journal, job);
        using (var blocked = new FileStream(Journal + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsException<IOException>(() => DurableTransfers.DismissVisible());
            Assert.IsFalse(job.Hidden);
            Assert.ThrowsException<IOException>(() => DurableTransfers.ClearFinished());
            Assert.IsFalse(job.Hidden);
        }
        DurableTransfers.DismissVisible();
        Assert.IsTrue(job.Hidden);
    }

    [TestMethod]
    public void ActualUtf8DeclarationSizeLimitsLargeSelectionsBeforeEnqueue()
    {
        var group = new TransferGroup { Name = "Long names" };
        string prefix = new string('字', 180);
        var entries = Enumerable.Range(0, 4095).Select(i => new TransferJob
        {
            Name = prefix + i, RelativePath = prefix + i, GroupId = group.Id,
        }).Prepend(new TransferJob { IsDirectory = true, GroupId = group.Id, Name = group.Name, RelativePath = "" }).ToArray();
        var error = Assert.ThrowsException<InvalidDataException>(() =>
            DurableTransfers.EncodeDeclaration(12, entries, new[] { group }));
        StringAssert.Contains(error.Message, "4 MiB");
        Assert.IsFalse(File.Exists(Journal));
        byte[] valid = DurableTransfers.EncodeDeclaration(12, entries[..2], new[] { group });
        using var wire = new MemoryStream();
        TransferWire.WriteEncoded(wire, valid);
        wire.Position = 0;
        var reply = TransferWire.Read(wire);
        Assert.AreEqual(2, reply.Protocol);
        Assert.AreEqual(entries[1].Id, reply.Files[1].Id);
        Assert.AreEqual(entries[1].Name, reply.Files[1].Name);
    }

    [TestMethod]
    public void DefiniteRejectionIsNeverRetriedAndLostAcceptanceReplaysTheSameOffer()
    {
        int requests = 0;
        Assert.ThrowsException<DurableTransfers.DeclarationRejectedException>(() => DurableTransfers.ConfirmDeclaration(() =>
        {
            requests++;
            return new TransferMessage { Op = "Error", Error = "No space" };
        }, CancellationToken.None));
        Assert.AreEqual(1, requests);
        requests = 0;
        var job = new TransferJob { Name = "test.txt" };
        var message = new TransferMessage { Offer = 24, Create = true, Files = new[] { job } };
        DurableTransfers.RememberDrop(24, "PEER", root);
        DurableTransfers.ConfirmDeclaration(() =>
        {
            bool added = DurableTransfers.AcceptManifest("PEER", message);
            if (++requests == 1)
            {
                Assert.IsTrue(added);
                throw new EndOfStreamException();
            }
            Assert.IsFalse(added);
            return new TransferMessage { Op = "Ok" };
        }, CancellationToken.None);
        Assert.AreEqual(2, requests);
        Assert.AreEqual(job.Id, DurableTransfers.Jobs.Single().Id);
    }

    [TestMethod]
    public void OneUnconfirmedOfferUsesOneCommandSlotAndPausesOnUncertainty()
    {
        var jobs = Enumerable.Range(0, 24).Select(i => new TransferJob
        {
            Peer = "PEER", Sending = true, Protocol = 2, Offer = 52, Name = i + ".txt", PendingAction = "resume",
        }).ToArray();
        DurableTransfers.ConfigureForTests(Journal, jobs);
        Assert.AreEqual(1, DurableTransfers.ReadyCommands(jobs, 4).Length);
        jobs[0].CommandRunning = true;
        Assert.AreEqual(0, DurableTransfers.ReadyCommands(jobs, 4).Length);
        jobs[0].CommandRunning = false;
        DurableTransfers.Change(jobs[1], "cancel");
        DurableTransfers.PauseUnconfirmed(jobs, new EndOfStreamException());
        Assert.IsTrue(jobs.Where(j => j != jobs[1]).All(j => j.State == "Paused" && j.PendingAction == null));
        Assert.AreEqual("cancel", DurableTransfers.ReadyCommands(jobs, 4).Single().PendingAction);
        Assert.AreEqual(0, DurableTransfers.ReadyJobs(jobs).Length);
    }

    [TestMethod]
    public void ResumeSupersedesARecoveryPauseAlreadyInFlight()
    {
        var job = new TransferJob { Peer = "PEER", Sending = true, Protocol = 2, Declared = true, Name = "file.txt" };
        DurableTransfers.ConfigureForTests(Journal, job);
        DurableTransfers.Stop();
        DurableTransfers.ResumeService();
        DurableTransfers.ReloadJournalForTests();
        job = DurableTransfers.Jobs.Single();
        Assert.IsTrue(job.RecoveryPause);
        int pauseRevision = job.CommandRevision;
        job.CommandRunning = true;
        var result = DurableTransfers.ApplyPeerActions("PEER", new[] { job.Id }, "resume");
        Assert.AreEqual("Waiting", result.Single().State);
        DurableTransfers.ConfirmAction(job, pauseRevision, "pause", new TransferActionResult { State = "Paused" });
        job.CommandRunning = false;
        Assert.AreEqual("resume", job.PendingAction);
        Assert.AreEqual(0, DurableTransfers.ReadyJobs(new[] { job }).Length);
        DurableTransfers.ConfirmAction(job, job.CommandRevision, "resume", new TransferActionResult { State = "Waiting" });
        Assert.AreSame(job, DurableTransfers.ReadyJobs(new[] { job }).Single());
    }

    [TestMethod]
    public void EarlyRecoveryPauseConvergesWithResumeAndStaleAcksCannotUndoLocalChoices()
    {
        var job = new TransferJob { Peer = "PEER", Sending = true, Protocol = 2, Declared = true, Name = "file.txt" };
        DurableTransfers.ConfigureForTests(Journal, job);
        DurableTransfers.Change(job, "resume");
        int revision = job.CommandRevision;
        DurableTransfers.ApplyPeerActions("PEER", new[] { job.Id }, "pause");
        DurableTransfers.ConfirmAction(job, revision, "resume", new TransferActionResult { State = "Waiting" });
        Assert.AreEqual("Waiting", job.State);
        Assert.IsNull(job.PendingAction);
        DurableTransfers.Change(job, "pause");
        DurableTransfers.Change(job, "resume");
        DurableTransfers.ConfirmAction(job, revision, "resume", new TransferActionResult { State = "Paused" });
        Assert.AreEqual("resume", job.PendingAction);
        DurableTransfers.Change(job, "cancel");
        DurableTransfers.ConfirmAction(job, revision, "resume", new TransferActionResult { State = "Waiting" });
        Assert.AreEqual("cancel", job.PendingAction);
        Assert.AreEqual("Cancelled", job.State);
    }

    [TestMethod]
    public void SchedulerGivesOtherPeersATurnWithoutReorderingFiles()
    {
        var jobs = Enumerable.Range(1, 7).Select(i => new TransferJob
        {
            Peer = i < 5 ? "A" : "B", Sending = true, Order = i,
        }).ToArray();
        jobs[0].Declaring = true;
        var selected = DurableTransfers.ReadyJobs(jobs, "A");
        Assert.AreSame(jobs[4], selected.First());
        CollectionAssert.AreEqual(new long[] { 5, 2, 6, 3 }.Take(selected.Length).ToArray(), selected.Select(j => j.Order).ToArray());
    }

    [TestMethod]
    public void EmptyPrefixAndSmallFilesAvoidLargeTransientBuffers()
    {
        using var tiny = new TransferBuffer(1024);
        Assert.AreEqual(1024, tiny.Capacity);
        Assert.IsTrue(tiny.Bytes.Length < 1024 * 1024);
        using var empty = new TransferBuffer(0);
        Assert.AreEqual(0, empty.Bytes.Length);
        using var source = new MemoryStream("hello"u8.ToArray());
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(Array.Empty<byte>())), TransferJournal.HashStream(source, 0, CancellationToken.None));
        Assert.AreEqual(0L, source.Position);
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData("hello"u8)), TransferJournal.HashStream(source, 5, CancellationToken.None));
        Assert.ThrowsException<OperationCanceledException>(() => TransferJournal.HashStream(source, 0, new CancellationToken(true)));
    }
}
