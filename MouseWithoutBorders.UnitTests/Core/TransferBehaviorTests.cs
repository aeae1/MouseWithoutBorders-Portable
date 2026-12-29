// Licensed under the MIT license.
using System.Net.Sockets;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TransferBehaviorTests
{
    private readonly DirectoryInfo folder = new(Path.Combine(Path.GetTempPath(), "mwb-cancel-" + Guid.NewGuid().ToString("N")));
    private TransferJob job = new() { Peer = "PC", Name = "sample.bin", Length = 8192, Protocol = 2 };
    private long transferred;

    [TestInitialize]
    public void Setup()
    {
        transferred = LinkMetrics.Bytes;
        folder.Create();
        job.Folder = folder.FullName;
        DurableTransfers.ConfigureForTests(Path.Combine(folder.FullName, "journal.json"), job);
    }

    [TestCleanup]
    public void Cleanup()
    {
        DurableTransfers.ResetAfterTests();
        typeof(LinkMetrics).GetField("bytes", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, transferred);
        folder.Delete(true);
    }

    [TestMethod]
    public void PeerCancelRetriesLockedPartialAfterRestartAndPreservesCompletedFile()
    {
        string finished = Path.Combine(folder.FullName, job.Name);
        File.WriteAllText(finished, "keep this");
        job.State = "Error";
        job.Error = "Unable to read data from the transport connection: reset";
        using (var held = new FileStream(job.Partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            held.SetLength(1024);
            job.Bytes = 1024;
            DurableTransfers.ApplyPeerActions(job.Peer, new[] { job.Id }, "cancel");
            DurableTransfers.RunMaintenanceForTests();
            Assert.AreEqual("Cancelled", job.State);
            Assert.AreEqual("", job.Error);
            Assert.IsTrue(job.CleanupPending);
            Assert.IsFalse(DurableTransfers.CanClearFinished(job));
            StringAssert.StartsWith(job.Detail, "Cleanup pending");
        }
        DurableTransfers.ReloadJournalForTests();
        job = DurableTransfers.Jobs.Single();
        Assert.IsTrue(job.CanceledByPeer);
        Assert.IsTrue(job.CleanupPending);
        DurableTransfers.RunMaintenanceForTests();
        Assert.IsFalse(job.CleanupPending);
        Assert.IsTrue(DurableTransfers.CanClearFinished(job));
        Assert.IsFalse(File.Exists(job.Partial));
        Assert.AreEqual("keep this", File.ReadAllText(finished));
    }

    [TestMethod]
    public void EchoOfLocalCancelDoesNotChangeOrigin()
    {
        job.Sending = true;
        DurableTransfers.ApplyAction(job, "cancel");
        DurableTransfers.HandleState(job, new TransferMessage { Op = "Ok", State = "Cancelled" });
        Assert.IsFalse(job.CanceledByPeer);
        Assert.IsFalse(job.CleanupPending);
    }

    [TestMethod]
    public void NetworkFailureAloneNeverImpliesCancellation()
    {
        var reset = new IOException("transport error", new SocketException((int)SocketError.ConnectionReset));
        var timeout = new IOException("transport error", new SocketException((int)SocketError.TimedOut));
        Assert.AreEqual("The connection to the other PC was lost.", TransferErrors.Describe(reset));
        StringAssert.Contains(TransferErrors.Describe(timeout), "too long");
        StringAssert.Contains(TransferErrors.Describe(new IOException("full", unchecked((int)0x80070070))), "disk space");
    }

    [TestMethod]
    [DataRow(true, 2, false)]
    [DataRow(false, 1, false)]
    [DataRow(true, 2, true)]
    public void SenderHonorsWindowAndRejectsBadFirstReceipt(bool pipeline, int window, bool premature)
    {
        job.Sending = true;
        job.Length = 2 * TransferWire.Chunk + 1;
        using var source = new MemoryStream(new byte[(int)job.Length]);
        using var input = new MemoryStream();
        TransferWire.Write(input, new TransferMessage { Op = "Ok", Offset = 2 * TransferWire.Chunk,
            State = premature ? "Completed" : "Transferring" });
        input.Position = 0;
        Assert.ThrowsException<InvalidDataException>(() =>
            DurableTransfers.SendChunks(job, source, Stream.Null, input, 0, pipeline, CancellationToken.None, () => { }));
        Assert.AreEqual((long)window * TransferWire.Chunk, source.Position);
        Assert.AreEqual(0L, job.Bytes);
        Assert.IsFalse(job.Terminal);
    }
}
