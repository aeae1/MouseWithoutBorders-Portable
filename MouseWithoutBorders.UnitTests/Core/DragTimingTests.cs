// Licensed under the MIT license.
using System.Diagnostics;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class DragTimingTests
{
    [TestCleanup]
    public void Cleanup() => DragTiming.End("Ended");

    private static string Report(DragSample? sample = null)
    {
        var output = new StringBuilder();
        if (sample == null) DragTiming.Append(output); else sample.Append(output);
        return output.ToString();
    }

    [TestMethod]
    public void ReportKeepsThreeNewestOffersInOrderAndSeparatesRoles()
    {
        for (int i = 411; i <= 414; ++i)
            DragTiming.Begin(i, i % 2 == 0, (ID)42, "Compact").End("Cancelled");
        string output = Report();
        StringAssert.Contains(output, "Gaps include pauses");
        Assert.IsFalse(output.Contains("offer 411"));
        StringAssert.Contains(output, "offer 414 · source");
        StringAssert.Contains(output, "offer 413 · receiver");
        StringAssert.Contains(output, "offer 412 · source");
        Assert.IsTrue(output.IndexOf("offer 414", StringComparison.Ordinal) < output.IndexOf("offer 413", StringComparison.Ordinal));
        Assert.IsTrue(output.IndexOf("offer 413", StringComparison.Ordinal) < output.IndexOf("offer 412", StringComparison.Ordinal));
    }

    [TestMethod]
    public void StaleCallbacksCannotEndTheNextCrossingOfTheSameOffer()
    {
        var previous = DragTiming.Begin(187, false, (ID)42, "Legacy");
        previous.Arrived(true);
        previous.Path("Legacy", 492);
        var current = DragTiming.Begin(187, true, (ID)43, "Compact");
        string before = Report(previous);
        StringAssert.Contains(before, "Superseded");
        StringAssert.Contains(before, "preview bytes 492");
        previous.Path("Late", 16);
        previous.Details();
        previous.Arrived(false);
        previous.End("Returned");
        Assert.AreEqual(before, Report(previous));
        Assert.AreSame(current, DragTiming.For((ID)43));
        Assert.IsNull(DragTiming.For((ID)42));
        current.End("Released");
        Assert.IsNull(DragTiming.Active);
        Assert.IsFalse(current.Current);
        StringAssert.Contains(Report(current), "Released");
    }

    [TestMethod]
    public void LaterPausesAndOutOfOrderReportsDoNotDistortTheEarlyPeak()
    {
        var line = new DragSample.Timeline();
        void At(int ms) => line.Add(Stopwatch.Frequency * ms / 1000);
        var report = new StringBuilder();
        At(100);
        line.Append(report, "Moves");
        StringAssert.Contains(report.ToString(), "peak gap -");
        report.Clear();
        At(150);
        At(145);
        At(200);
        At(1200);
        At(400);
        At(2000);
        At(6120);
        line.Append(report, "Moves");
        StringAssert.Contains(report.ToString(), "first 100.00");
        StringAssert.Contains(report.ToString(), "peak gap 4120.00");
        StringAssert.Contains(report.ToString(), "first 2 s peak 1000.00");
    }

    [TestMethod]
    public void DistinguishMissingDetailsFromZeroAndRecordOnlyTheFirstPreview()
    {
        var sample = DragTiming.Begin(746, false, (ID)25, "Generic");
        string waiting = Report(sample);
        StringAssert.Contains(waiting, "Preview shown -");
        StringAssert.Contains(waiting, "details -");
        StringAssert.Contains(waiting, "preview bytes -");
        sample.Path("Legacy", 500);
        sample.Connect(DragTiming.Now);
        sample.Handshake(DragTiming.Now);
        sample.Preview();
        sample.Details();
        sample.Ui(DragTiming.Now);
        sample.Move(DragTiming.Now);
        sample.Paint(DragTiming.Now);
        string details = Report(sample).Split(Environment.NewLine)[1];
        sample.Preview();
        sample.Details();
        sample.End("Cancelled");
        string result = Report(sample);
        StringAssert.Contains(result, "Legacy · preview bytes 500");
        StringAssert.Contains(result, "Preview connect ");
        StringAssert.Contains(result, "handshake ");
        StringAssert.Contains(result, details);
        Assert.IsFalse(details.Contains('-'));
    }

    [TestMethod]
    public void SimultaneousArrivalsRemainCountedDuringMiniLogReads()
    {
        var sample = DragTiming.Begin(33, false, (ID)44, "Compact");
        Parallel.For(0, 1000, i =>
        {
            sample.Arrived((i & 1) == 0);
            sample.Applied();
            if (i % 100 == 0) _ = Report();
        });
        sample.End("Released");
        string output = Report(sample);
        StringAssert.Contains(output, "Arrived TCP 500 UDP 500");
        StringAssert.Contains(output, "Applied · 1000 moves");
    }

    [TestMethod]
    public void MovementNeverAllocatesOnAnInputThread()
    {
        var sample = DragTiming.Begin(133, true, (ID)43, "Compact");
        void Record()
        {
            long since = DragTiming.Now;
            DragTiming.Active?.Hook();
            DragTiming.For((ID)43)?.Sent(true);
            sample.Arrived(false);
            sample.Applied();
            sample.Gate(since);
            sample.SendQueue(since);
            sample.Ui(since);
            sample.Move(since);
            sample.Paint(since);
        }
        Record();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; ++i) Record();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.AreEqual(0L, allocated);
        StringAssert.Contains(Report(sample), "Sent TCP 0 UDP 4097");
    }
}
