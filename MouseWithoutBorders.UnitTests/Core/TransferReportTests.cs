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
            Add("Stream", 90);
            Add("Precise", 6);
            Add("Balanced", 6);
            Add("Latency", 6);
            Add("Live", 80);
        }
        return new TransferView(false, true, true, true, "PRIVATE_PC", "PRIVATE_TEXT", rows.Count, rows.Count, rows.ToArray())
            { Succeeded = true };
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
        StringAssert.Contains(text, "1.2.8 6/6 @ 8/8 ok. Precise 6/6 @ 8/8 ok. Adaptive 11/10 @ 8/8 gain.");
        StringAssert.Contains(FirstLine(v), "Adaptive gained >5% twice");
        Second(v, "Adaptive").Rate = 6.1;
        StringAssert.Contains(FirstLine(v), "No confirmed >5% gain");
        Second(v, "Adaptive").Latency.Max = 200;
        StringAssert.Contains(TransferReport.Build(v), "Adaptive 11/6.1 @ 8/8 flag.");
        foreach (var row in v.Rows.Where(r => r.Mode == "Balanced")) row.Rate = 12;
        StringAssert.Contains(FirstLine(v), "Balanced gained >5% twice");
        Second(v, "1.2.8").Latency.Missed = 2;
        StringAssert.Contains(FirstLine(v), "comparison uncertain");
    }

    [TestMethod]
    public void OneSlowOrUnobservedPassCannotBeHiddenByAFastPass()
    {
        var v = Runs();
        var second = Second(v);
        foreach (var bad in new[]
        {
            Clean() with { P95 = 33, P99 = 41, Max = 45 },
            Clean() with { P99 = 66, Max = 70 },
            Clean() with { Max = 200 },
            Clean() with { QueuePeak = 20 },
            Clean() with { Missed = 1, Replies = 159 },
            Clean() with { Sent = 49, Replies = 49 },
            Clean() with { UdpP95 = 33, UdpMax = 34 },
            Clean() with { UdpReplies = 156, UdpMissed = 4 },
            Clean() with { UdpSent = 0, UdpReplies = 0 },
            Clean() with { P95 = double.NaN },
            Clean() with { Median = 15, P95 = 16, P99 = 17, Max = 18 },
            Clean() with { UdpMedian = 14, UdpP95 = 16, UdpMax = 19 },
        })
        {
            second.Latency = bad;
            StringAssert.Contains(FirstLine(v), "No supported start rate");
        }
        second.Latency = Clean() with { P95 = 32, P99 = 65, Max = 68, UdpP95 = 32, UdpMax = 35 };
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
    public void MostRecentPriorReferenceAccountsForNaturalLossAndLatency()
    {
        var v = Runs();
        var row = Second(v);
        var idle = Second(v, "Idle");
        var recent = Second(v, "1.2.8");
        recent.Mode = "Idle";
        recent.Latency = Clean() with { UdpSent = 281, UdpReplies = 273, UdpMissed = 8, P95 = 29, P99 = 60, Max = 75 };
        idle.Latency.Missed = 1;
        var future = Second(v, "Precise");
        future.Mode = "Idle";
        future.Latency.Missed = 1;
        row.Latency = Clean() with { UdpSent = 100, UdpReplies = 96, UdpMissed = 4, P95 = 44, P99 = 90, Max = 95 };
        Assert.AreEqual("ref", TransferReport.Check(v.Rows, recent));
        Assert.AreEqual("ok", TransferReport.Check(v.Rows.Reverse().ToArray(), row));
        row.Latency.P95 = 45;
        Assert.AreEqual("TCP p95", TransferReport.Check(v.Rows, row));
        row.Latency = Clean() with { UdpSent = 100, UdpReplies = 95, UdpMissed = 5 };
        Assert.AreEqual("UDP miss", TransferReport.Check(v.Rows, row));
        recent.Latency = Clean() with { UdpSent = 100, UdpReplies = 96, UdpMissed = 4 };
        Assert.AreEqual("bad baseline", TransferReport.Check(v.Rows, row));
        recent.Latency = Clean();
        row.Latency = Clean() with { UdpSent = 51, UdpReplies = 50, UdpMissed = 1 };
        Assert.AreEqual("ok", TransferReport.Check(v.Rows, row));
    }

    [TestMethod]
    public void SwitchUsesOnlyActiveMeasurementsAndLiveNeverWins()
    {
        var v = Runs();
        foreach (var row in v.Rows.Where(r => r.Mode is "Live" or "Stream"))
        {
            if (row.Mode == "Stream") row.Mode = "Switch Balanced";
            row.Switches = 1;
            row.ActiveMs = 2000;
            row.ActiveBytes = 40L * 1048576;
            row.Active = Clean();
            row.Latency.Max = 999;
            row.Onset = Clean() with { P95 = 29, P99 = 44, Max = 56 };
            row.ReactMs = 11;
            Assert.AreEqual("ok", TransferReport.Check(v.Rows, row));
        }
        string text = TransferReport.Build(v);
        StringAssert.Contains(text, "Switch Balanced 20/20 @ 8/8 ok.");
        StringAssert.Contains(text, "S1/11/29/56/6");
        StringAssert.Contains(FirstLine(v), "Adaptive gained >5% twice");
        var live = Second(v, "Live");
        live.Active = Clean() with { Sent = 15, Replies = 15 };
        live.Latency = Clean();
        Assert.AreEqual("sparse", TransferReport.Check(v.Rows, live));
        live.Switches = 0;
        Assert.AreEqual("no input", TransferReport.Check(v.Rows, live));
        Second(v, "Switch Balanced").Active.Max = 500;
        StringAssert.Contains(TransferReport.Build(v), "Switch Balanced 20/20 @ 8/8 flag.");
    }

    [TestMethod]
    public void FullPlanFitsCopyReportAndRetainsAllDiagnosticWindowsInCsv()
    {
        var rows = TransferPhase.Plan(true).Select(p => new TransferTrial
        {
            Step = p.Step, Mode = p.Mode, Target = p.Target, Direction = p.Direction, Pass = p.Pass,
            Seconds = 5, Rate = p.Mode == "Idle" ? 0 : 6.4, Bytes = p.Mode == "Idle" ? 0 : 32L * 1048576,
            Chunks = p.Mode == "Idle" ? 0 : 8, ChunkKiB = 4096, Switches = 2, ReactMs = 3.45,
            ActiveBytes = 16L * 1048576, ActiveMs = 2500, Active = Clean(), Onset = Clean(),
            Latency = Clean(), RequestedMs = 1444, WaitMs = 1500, SendMs = 2456, AckMs = 520, HashMs = 145,
            HighResolution = true, LowRate = 3.51, EndRate = 7.32, HighRate = 11.2, Raises = 12, Cuts = 3,
        }).ToArray();
        var link = new TransferAdapter { Kind = "Wi-Fi", Up = true, TxBps = 300_000_000, RxBps = 150_000_000 };
        var view = new TransferView(false, true, true, true, "", "", rows.Length, rows.Length, rows)
        {
            Succeeded = true, AdapterA = link, EndA = link, AdapterB = link, EndB = link with { TxBps = 120_000_000 },
        };
        string text = TransferReport.Build(view);
        Assert.IsTrue(text.Length < 14000);
        StringAssert.Contains(text, $"PC A adapter · {link.Summary()}");
        StringAssert.Contains(text, $"PC B ending rates · {view.EndB.Summary()}");
        Assert.IsFalse(text.Contains("PC A ending rates"));
        StringAssert.Contains(text, "Stream | 6.4");
        StringAssert.Contains(text, "T1500/2456/520/145 R1444");
        Assert.AreEqual("diagnostic", TransferReport.Check(rows, rows.First(r => r.Mode == "Stream")));
        string[] csv = TransferReport.Csv(view).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var labels = csv[0].Split(',');
        Assert.AreEqual(labels.Length, labels.Distinct().Count());
        var cells = csv[rows.First(r => r.Mode == "Live").Step].Split(',');
        Assert.AreEqual("6.4", cells[Array.IndexOf(labels, "Active MiB/s")]);
        Assert.AreEqual("8", cells[Array.IndexOf(labels, "Active TCP p95 ms")]);
        Assert.AreEqual("6", cells[Array.IndexOf(labels, "Onset UDP p95 ms")]);
    }

    [TestMethod]
    public void InterruptedFinalExchangeKeepsAllRowsWithoutClaimingSuccess()
    {
        var v = Runs();
        StringAssert.Contains(TransferReport.Build(v), $"Complete {v.Total}/{v.Total}");
        var interrupted = v with { Succeeded = false };
        var text = TransferReport.Build(interrupted);
        StringAssert.Contains(text, $"Partial {v.Total}/{v.Total}");
        StringAssert.Contains(text, "AB/1 F16");
        StringAssert.Contains(TransferReport.Summary(interrupted), "No rate recommendation");
        Assert.IsFalse(text.Contains("Estimated start"));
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
