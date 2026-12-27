// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ClipboardClearTimingTests
{
    private static ClipboardTrial Sample => new(456, 128, 1, 300, "Inline", "Received", 58.25)
    {
        Phase = "Clear timing", Direction = "A to B", PriorCharacters = 8_000_000, SplitCapture = true,
        Validation = "Verified", Connection = "Input", Mode = "Queued", NotificationMs = 9,
        CaptureMs = 53, VerifyMs = 0.125, LocalWriteMs = 8.375,
        Details = new ClipboardCapture("Queued", -1, Preflight: ClipboardCapture.Split),
    };

    [TestMethod]
    public void ReceiverClockCanBeArbitrarilyOffsetAndCaptureCanFinishAfterEmpty()
    {
        // All receiver values are durations. Vary its offset by multiple days.
        foreach (double clock in new[] { 0d, 20_000d, 864_000_000d })
        {
            var ack = ClipboardClearTiming.Response(clock, clock + 2.125, clock + 14.5, 1);
            var t = ClipboardClearTiming.Record(Sample, 10_000, 10_010.5, 10_011, 10_030, ack.Dispatch, ack.Attempt);
            Assert.AreEqual(1.5, t.NotifyToQueueMs);
            Assert.AreEqual(.5, t.ClearQueueMs);
            Assert.AreEqual(2.125, t.ClearDispatchMs);
            Assert.AreEqual(12.375, t.ClearAttemptMs);
            Assert.AreEqual(1, t.ClearRetries);
            Assert.AreEqual(19d, t.ClearRoundTripMs);
            Assert.AreEqual(19.5, t.ClearAckMs);
            Assert.AreEqual(21d, t.NotifyToEmptyMs);
            Assert.AreEqual(30d, t.EmptyMs);
            Assert.IsTrue(t.EmptyMs < t.CaptureMs);
            var wire = ClipboardMeasurements.Pack(t);
            Assert.AreEqual(t, ClipboardMeasurements.Unpack(Sample, wire));
            Assert.IsTrue(ClipboardReport.MeasuredClear(t));
        }
    }

    [TestMethod]
    public void MissingTimingDoesNotInventASuccessfulZeroDuration()
    {
        var blank = ClipboardClearTiming.Record(Sample, 100, 110, -1, 130, 0, 0);
        Assert.IsFalse(ClipboardReport.MeasuredClear(blank));
        Assert.AreEqual(-1d, blank.ClearQueueMs);
        Assert.AreEqual(-1d, blank.ClearRoundTripMs);
        Assert.AreEqual(-1d, blank.ClearDispatchMs);
        Assert.AreEqual(-1d, blank.ClearAttemptMs);
        Assert.AreEqual(-1, blank.ClearRetries);
        Assert.AreEqual(30d, blank.EmptyMs);
        Assert.AreEqual(-1d, (blank with { NotificationMs = -1 }).NotifyToEmptyMs);
        Assert.AreEqual(blank, ClipboardMeasurements.Unpack(Sample, ClipboardMeasurements.Pack(blank)));
        var zero = ClipboardClearTiming.Response(1, 1, 1, 0);
        var first = ClipboardClearTiming.Record(Sample, 100, 110, 110, 110, zero.Dispatch, zero.Attempt);
        Assert.IsTrue(ClipboardReport.MeasuredClear(first));
        Assert.AreEqual(0, first.ClearRetries);
        Assert.AreEqual(0d, first.ClearAttemptMs);
        Assert.IsFalse(ClipboardReport.MeasuredClear(first with { PriorCharacters = -1 }));
        Assert.IsFalse(ClipboardReport.MeasuredClear(first.FailedResult(ClipboardIssue.Helper)));
    }

    [TestMethod]
    public void BoundedRetryAndDurationFieldsCannotCorruptTheNumericReport()
    {
        var ack = ClipboardClearTiming.Response(30, 40, 126, 7);
        var t = ClipboardClearTiming.Record(Sample, 50, 75.0004, 79.0008, 180.0012, ack.Dispatch, ack.Attempt);
        Assert.AreEqual(7, t.ClearRetries);
        var wire = ClipboardMeasurements.Pack(t);
        CollectionAssert.AreEqual(wire, ClipboardMeasurements.Pack(ClipboardMeasurements.Unpack(Sample, wire)));
        foreach (var (index, value) in new[] { (42, -1), (43, 0), (44, -1), (45, int.MaxValue),
            (46, -1), (46, int.MaxValue), (47, -1), (47, 8), (48, 0), (48, 4), (49, 128) })
        {
            int[] invalid = (int[])wire.Clone();
            invalid[index] = value;
            Assert.ThrowsException<InvalidOperationException>(() => ClipboardMeasurements.Unpack(Sample, invalid));
        }
        foreach (var invalid in new[] { ClipboardClearTiming.Response(15, 10, 20, 0),
            ClipboardClearTiming.Response(10, 15, 20, 8), ClipboardClearTiming.Response(10, 15, 20, -1),
            ClipboardClearTiming.Response(0, 15, 200000, 0) })
            Assert.AreEqual((0, 0), invalid);
    }
}
