// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TransferActivityTests
{
    private const int Size = TrialPacer.Slice;
    private static TransferProbes.Series.Point Point(double start, double rtt) => new(start, true, .1, rtt, rtt);

    [TestMethod]
    public void ScheduledTransitionsMeasureLateWriterAndFirstSecondSeparately()
    {
        var activity = new TransferActivity(0, false, 256 * 1048576);
        Assert.IsFalse(activity.BeforeSlice(0, 0, Size, true));
        Assert.IsTrue(activity.BeforeSlice(2050, Size, Size, false));
        Assert.IsTrue(activity.Changed);
        Assert.IsTrue(activity.BeforeSlice(3050, 2 * Size, Size, false));
        Assert.IsFalse(activity.Changed);
        Assert.IsFalse(activity.BeforeSlice(6050, 3 * Size, Size, true));
        Assert.IsTrue(activity.BeforeSlice(8051, 4 * Size, Size, false));
        var row = new TransferTrial();
        activity.Finish(row, 12000, [Point(1500, 120), Point(2001, 32), Point(3000, 62), Point(6050, 150), Point(8051, 22)]);
        Assert.AreEqual(2, row.Switches);
        Assert.AreEqual(50d, row.ReactMs);
        Assert.AreEqual(8000d, row.ActiveMs);
        Assert.AreEqual(3L * Size, row.ActiveBytes);
        Assert.AreEqual(3, row.Active.Sent);
        Assert.AreEqual(62d, row.Active.Max);
        Assert.AreEqual(2, row.Onset.Sent);
        Assert.AreEqual(32d, row.Onset.Max);
    }

    [TestMethod]
    public void FastLanKeepsBudgetForTheTwoActivityPeriods()
    {
        var activity = new TransferActivity(0, false, 16 * Size);
        Assert.IsFalse(activity.BeforeSlice(10, 3 * Size, Size, true));
        Assert.IsTrue(activity.BeforeSlice(20, 4 * Size, Size, false));
        Assert.IsFalse(activity.BeforeSlice(4020, 8 * Size, Size, true));
        Assert.IsTrue(activity.BeforeSlice(4030, 12 * Size, Size, false));
        activity.BeforeSlice(8030, 15 * Size, Size, false);
        Assert.IsTrue(activity.Finished);
    }

    [TestMethod]
    public void LiveUsesObservedInputAndIdleDoesNotInventMeasurements()
    {
        var a = new TransferActivity(0, true, 1048576);
        var empty = new TransferTrial();
        Assert.IsFalse(a.BeforeSlice(3000, 0, Size, false));
        a.Finish(empty, 3000, [Point(10, 2)]);
        Assert.AreEqual(-1d, empty.ReactMs);
        Assert.AreEqual(0, empty.Switches);
        Assert.AreEqual(0, empty.Active.Sent);
        a.Sample(3300, true);
        Assert.IsTrue(a.BeforeSlice(3330, Size, Size, true));
        a.Sample(4200, false);
        Assert.IsFalse(a.BeforeSlice(4201, 2 * Size, Size, false));
        var row = new TransferTrial();
        a.Finish(row, 4500, [Point(3299, 60), Point(3300, 5), Point(4100, 8), Point(4200, 100)]);
        Assert.AreEqual(1, row.Switches);
        Assert.AreEqual(30d, row.ReactMs);
        Assert.AreEqual(900d, row.ActiveMs);
        Assert.AreEqual(8d, row.Active.Max);
    }

    [TestMethod]
    public void AdapterExchangeChecksStageAndMetadata()
    {
        var info = new TransferAdapter { Kind = "Wi-Fi", Model = "Intel AX210", TxBps = 433000000, Up = true };
        static TransferAdapter Read(TransferAdapter remote, bool ending)
        {
            using var response = new MemoryStream();
            using var output = new MemoryStream();
            TransferWire.Write(response, new TransferMessage { Op = "AdapterStart",
                Action = Newtonsoft.Json.JsonConvert.SerializeObject(remote) });
            response.Position = 0;
            return TransferLab.ExchangeAdapter(response, output, new TransferAdapter(), ending);
        }
        Assert.AreEqual(info, Read(info, false));
        Assert.ThrowsException<InvalidDataException>(() => Read(info, true));
        Assert.ThrowsException<InvalidDataException>(() => Read(info with { Model = "Private network name" }, false));
    }
}
