// Licensed under the MIT license.
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TransferReportTests
{
    private static TransferLatency Clean() => new()
    {
        Sent = 160, Replies = 160, Median = 4, P95 = 8, P99 = 12, Max = 16, Jitter = 1, QueuePeak = 3,
        UdpSent = 160, UdpReplies = 160, UdpMedian = 3, UdpP95 = 6, UdpMax = 11,
    };

    private static TransferView Runs()
    {
        var rows = new List<TransferTrial>();
        foreach (int pass in new[] { 1, 2 })
        foreach (string direction in new[] { "A to B", "B to A" })
        {
            void Add(string mode, double speed, double target = 0)
            {
                int chunks = mode == "Idle" ? 0 : (int)Math.Ceiling(speed);
                rows.Add(new TransferTrial
                {
                    Direction = direction, Mode = mode, Rate = speed, Seconds = chunks > 0 ? 4 * chunks / speed : 4,
                    Step = rows.Count + 1, Pass = pass, Target = target, Bytes = chunks * 4194304L, Chunks = chunks,
                    ChunkKiB = 4096, Latency = Clean(),
                });
            }
            Add("Idle", 0);
            Add("1.2.8", 6);
            Add("Fixed", direction == "A to B" ? (pass == 1 ? 14 : 12.5) : 5, 16);
            Add("Adaptive", pass == 1 ? 11 : 10);
            Add("Open", 130);
            Add("Disk", 90);
        }
        return new TransferView(false, true, true, true, "PRIVATE_PC", "PRIVATE_TEXT", rows.Count, rows.Count, rows.ToArray());
    }

    private static TransferTrial Second(TransferView v, string mode = "Fixed") =>
        v.Rows.Single(r => r.Direction == "A to B" && r.Pass == 2 && r.Mode == mode);
    private static string FirstLine(TransferView v) => TransferReport.Summary(v).Split(Environment.NewLine)[0];

    [TestMethod]
    public void SlowerRepeatedGoodputDrivesEachStartAndAdaptiveMustWinTwice()
    {
        var v = Runs();
        string text = TransferReport.Build(v);
        StringAssert.Contains(text, "A to B   Estimated start 10 MiB/s");
        StringAssert.Contains(text, "B to A   Estimated start 4 MiB/s");
        StringAssert.Contains(text, "1.2.8 6/6 vs adaptive 11/10 MiB/s");
        StringAssert.Contains(FirstLine(v), "Adaptive gained >5% twice");
        Second(v, "Adaptive").Rate = 6.1;
        StringAssert.Contains(FirstLine(v), "No consistent >5% gain");
        Second(v, "Adaptive").Latency.Max = 200;
        StringAssert.Contains(FirstLine(v), "Adaptive didn't qualify");
    }

    [TestMethod]
    public void OneSlowOrUnobservedPassCannotBeHiddenByAFastPass()
    {
        var v = Runs();
        var second = Second(v);
        foreach (var bad in new[]
        {
            Clean() with { P95 = 17, P99 = 19, Max = 25 },
            Clean() with { P99 = 33, Max = 42 },
            Clean() with { Max = 200 },
            Clean() with { QueuePeak = 20 },
            Clean() with { Missed = 1, Replies = 159 },
            Clean() with { Sent = 49, Replies = 49 },
            Clean() with { UdpP95 = 15, UdpMax = 16 },
            Clean() with { UdpReplies = 158, UdpMissed = 2 },
            Clean() with { UdpSent = 0, UdpReplies = 0 },
            Clean() with { P95 = double.NaN },
        })
        {
            second.Latency = bad;
            StringAssert.Contains(FirstLine(v), "No supported start rate");
        }
        second.Latency = Clean() with { P95 = 16, P99 = 32, Max = 34, UdpP95 = 14, UdpMax = 15 };
        StringAssert.Contains(FirstLine(v), "Estimated start 10 MiB/s");
        Second(v, "Idle").Latency.Missed = 1;
        StringAssert.Contains(FirstLine(v), "No supported start rate");
        Second(v, "Idle").Latency = Clean();
        second.Pass = 1;
        StringAssert.Contains(FirstLine(v), "No supported start rate");
    }

    [TestMethod]
    public void LowerCapWinsAPlateauAndTcpOnlyLinksCanBeMeasured()
    {
        var v = Runs();
        foreach (var r in v.Rows)
        {
            r.Latency = r.Latency with { UdpSent = 0, UdpReplies = 0, UdpP95 = -1, UdpMedian = -1, UdpMax = -1 };
            if (r.Mode == "Open")
            {
                r.Mode = "Fixed";
                r.Target = 40;
                r.Rate = 13;
            }
        }
        StringAssert.Contains(FirstLine(v), "Estimated start 10 MiB/s");
        StringAssert.Contains(TransferReport.Build(v), "Fixed 16 passed twice");
        Second(v, "Idle").Mode = "Open";
        StringAssert.Contains(FirstLine(v), "No supported start rate");
    }

    [TestMethod]
    public void PartialOrQuickRunsGiveDataWithoutAdvice()
    {
        var v = Runs();
        foreach (var incomplete in new[] { v with { Running = true }, v with { Full = false },
            v with { Done = v.Total - 1 }, v with { Rows = v.Rows[..^1] } })
        {
            var text = TransferReport.Build(incomplete);
            Assert.IsFalse(text.Contains("Estimated start"));
            StringAssert.Contains(text, "AB/1 F16");
        }
        var none = v with { Rows = [], Done = 0, Total = 0 };
        Assert.IsFalse(TransferReport.Build(none).Contains("Estimated start"));
        Assert.AreEqual("", TransferReport.Summary(none));
    }

    [TestMethod]
    public void ReportsPreserveStageDataAndDoNotIncludeMachineNamesOrArbitraryStrings()
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var v = Runs();
            var row = Second(v);
            row.HashMs = 12.7654;
            row.Latency.P95 = -1;
            row.Mode = "=PRIVATE_LABEL";
            row.Direction = "PRIVATE_DIRECTION";
            string text = TransferReport.Build(v);
            string csv = TransferReport.Csv(v);
            Assert.IsFalse(text.Contains("PRIVATE"));
            Assert.IsFalse(csv.Contains("PRIVATE"));
            string[][] table = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(',')).ToArray();
            Assert.AreEqual(v.Rows.Length + 1, table.Length);
            Assert.IsTrue(table.All(fields => fields.Length == table[0].Length));
            string Cell(string label) => table[row.Step][Array.IndexOf(table[0], label)];
            Assert.AreEqual("12.7654", Cell("Hash ms"));
            Assert.AreEqual("", Cell("TCP p95 ms"));
            Assert.AreEqual("unknown", Cell("Check"));
        }
        finally { CultureInfo.CurrentCulture = prev; }
    }
}
