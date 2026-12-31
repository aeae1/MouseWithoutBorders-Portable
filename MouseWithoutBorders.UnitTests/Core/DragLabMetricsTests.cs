// Licensed under the MIT license.
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class DragLabMetricsTests
{
    private static DragLabRun Start(int id, bool sending = false, int mode = 0) =>
        DragLabMetrics.Begin(id, sending, (ID)42, new DragLabOptions((DragLabMode)mode, 0, 0));

    [TestInitialize]
    public void SetUp() => Reset();

    [TestCleanup]
    public void Reset()
    {
        DragLabMetrics.End("Finished");
        DragLabMetrics.Clear();
    }

    [TestMethod]
    public void SeparateFirstTwoSecondsFromLaterPausesAndIgnoreOlderTimestamps()
    {
        var line = new DragLabRun.Timeline();
        void At(int ms) => line.Add(Stopwatch.Frequency * ms / 1000);
        At(1200);
        Assert.AreEqual(-1d, line.Gap, "First movement has no previous report.");
        At(1208);
        At(1290);
        At(1100);
        At(1390);
        Assert.AreEqual(100d, line.Early, .01);
        At(2000);
        Assert.AreEqual(610d, line.Early, .01);
        At(5800);
        Assert.AreEqual(3800d, line.Gap, .01);
        Assert.AreEqual(610d, line.Early, .01);
    }

    [TestMethod]
    public void RepeatedOfferAndLateReplyCannotContaminateAnotherCrossing()
    {
        var old = Start(337);
        old.Arrived(true);
        old.SetNote("Waiting");
        var next = Start(337, sending: true);
        old.End("Cancelled");
        old.Metadata();
        old.Arrived(true);
        old.SetNote("Unexpected update");
        var first = DragLabMetrics.Rows();
        Assert.AreEqual("Superseded", first[1].Result);
        Assert.AreEqual("Waiting", first[1].Note);
        Assert.AreEqual(-1d, first[1].MetadataMs);
        Assert.AreEqual(1L, first[1].Udp);
        old.LateReply();
        Assert.AreSame(next, DragLabMetrics.Active);
        next.Sent(false);
        next.End("Dropped");
        var final = DragLabMetrics.Rows();
        StringAssert.Contains(final[1].Details, "late replies 1");
        StringAssert.Contains(final[0].Details, "late replies 0");
        Assert.AreEqual(1L, final[0].Tcp);
        Assert.AreEqual(0L, final[0].Udp);
        Assert.AreEqual("Dropped", final[0].Result);
        Assert.IsFalse(next.Current);
        Assert.AreEqual(final[0].Details, DragLabMetrics.FirstReport());
    }

    [TestMethod]
    public void OnlyOnePayloadCanBeClaimedPerActiveCrossing()
    {
        var run = Start(81, true);
        int claims = 0;
        Parallel.For(0, 256, i =>
        {
            if (run.TryClaimPayload()) Interlocked.Increment(ref claims);
        });
        Assert.AreEqual(1, claims);
        var repeated = Start(81, true);
        Assert.IsTrue(repeated.TryClaimPayload());
        var cancelled = Start(82, true);
        cancelled.End("Cancelled");
        Assert.IsFalse(cancelled.TryClaimPayload());
    }

    [TestMethod]
    public void EndingOrReplacingAnOfferCancelsOnlyItsInFlightPreview()
    {
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        using var finished = new CancellationTokenSource();
        var old = Start(75);
        Assert.IsTrue(old.RegisterPreview(first));
        Assert.IsFalse(old.RegisterPreview(second));
        old.UnregisterPreview(second);
        var next = Start(75);
        Assert.IsTrue(first.IsCancellationRequested);
        Assert.IsFalse(second.IsCancellationRequested);
        Assert.IsFalse(old.RegisterPreview(second));
        Assert.IsTrue(next.RegisterPreview(finished));
        next.UnregisterPreview(finished);
        Assert.IsTrue(next.RegisterPreview(second));
        old.UnregisterPreview(first);
        old.End("Cancelled");
        Assert.IsFalse(second.IsCancellationRequested);
        next.End("Dropped");
        Assert.IsTrue(second.IsCancellationRequested);
        Assert.IsFalse(finished.IsCancellationRequested);
        next.UnregisterPreview(second);
    }

    [TestMethod]
    public void ClearingHistoryDoesNotChangeAnActiveExperiment()
    {
        for (int i = 1; i <= 64; i++) Start(i).End("Cancelled");
        var rows = DragLabMetrics.Rows();
        Assert.AreEqual(32, rows.Length);
        Assert.AreEqual(64, rows[0].Offer);
        Assert.AreEqual(33, rows[^1].Offer);
        var active = Start(65, true, 3);
        DragLabMetrics.Clear();
        Assert.IsTrue(active.Current);
        Assert.IsTrue(DragLabMetrics.Rows().Single().Active);
        active.End("Cancelled");
        DragLabMetrics.Clear();
        Assert.AreEqual(0, DragLabMetrics.Rows().Length);
        Assert.IsNull(DragLabMetrics.Active);
        StringAssert.Contains(DragLabMetrics.Report(), "No drags");
    }

    [TestMethod]
    public void DistinguishRequestedStressFromObservedBytesAndMissingSamples()
    {
        var options = new DragLabOptions(DragLabMode.Original, 64, 100);
        var run = DragLabMetrics.Begin(107, false, (ID)23, options);
        var initial = DragLabMetrics.Rows().Single();
        Assert.AreEqual(-1d, initial.PreviewMs);
        Assert.AreEqual(-1d, initial.MetadataMs);
        Assert.AreEqual(-1d, initial.UiMs);
        run.Bytes(87, -1);
        run.Bytes(-1, 65536);
        run.Bytes(-1, -1);
        run.Preview();
        run.Metadata();
        var snapshot = DragLabMetrics.Rows().Single();
        run.Preview();
        run.Metadata();
        run.Ui(DragLabMetrics.Now);
        run.Reply(DragLabMetrics.Now);
        run.SendQueue(DragLabMetrics.Now);
        run.End("Dropped");
        var row = DragLabMetrics.Rows().Single();
        Assert.IsTrue(row.PreviewMs >= 0 && row.MetadataMs >= row.PreviewMs && row.UiMs >= 0);
        Assert.AreEqual(snapshot.PreviewMs, row.PreviewMs);
        Assert.AreEqual(snapshot.MetadataMs, row.MetadataMs);
        StringAssert.Contains(row.Details, "64 KiB extra");
        StringAssert.Contains(row.Details, "100 ms delay");
        StringAssert.Contains(row.Details, "preview bytes 87");
        StringAssert.Contains(row.Details, "extra bytes 65536");
        StringAssert.Contains(row.Details, "added delay -");
        Assert.IsFalse(row.Details.Contains("request to decoded reply -"));
        Assert.IsFalse(row.Details.Contains("peak send queue wait -"));
        StringAssert.Contains(DragLabMetrics.Report(), "offer 107");
    }

    [TestMethod]
    public void SimultaneousArrivalStreamsCountIndependently()
    {
        var run = Start(61);
        Parallel.For(0, 1000, i =>
        {
            run.Arrived((i & 1) == 1);
            run.Applied();
            run.Recovered();
            run.Skipped(2);
            run.Combined(3);
        });
        run.End("Cancelled");
        var row = DragLabMetrics.Rows().Single();
        Assert.AreEqual(500L, row.Tcp);
        Assert.AreEqual(500L, row.Udp);
        StringAssert.Contains(row.Details, "combined 3000");
        StringAssert.Contains(row.Details, "skipped 2000");
        StringAssert.Contains(row.Details, "recovered 1000");
        Assert.IsTrue(row.GapMs >= 0);
    }

    [TestMethod]
    public void RecordingMotionDoesNotAllocateOnTheInputThread()
    {
        var run = Start(99, true);
        void Record()
        {
            long before = DragLabMetrics.Now;
            run.Hook();
            run.Sent(true);
            run.Arrived(true);
            run.Gate(before);
            run.SendQueue(before);
            run.Checkpoint(before);
            run.Applied();
            run.Ui(before);
            run.Move(before);
        }
        Record();
        long baseline = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; i++) Record();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - baseline;
        Assert.AreEqual(0L, bytes);
        Assert.AreEqual(4097L, DragLabMetrics.Rows().Single().Udp);
    }
}
