// Licensed under the MIT license.
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardReportTests
{
    private static ClipboardTrial Copy(int n, double ms) => new(n, 128, 1, 305, "Inline", "Received", ms)
    {
        Validation = "Verified", Phase = "Crossover", Row = n, Repeat = n, EmptyMs = 8.5,
        NotificationMs = 1.2, MemoryMiB = 50 + n,
    };

    [TestMethod]
    public void MedianAndNearestRankUseVerifiedMatchesOnlyAndInvariantNumbers()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var rows = Enumerable.Range(1, 20).Select(i => Copy(i, i)).ToList();
            rows.Add(Copy(21, 8000) with { Validation = "Failed", Status = "Content mismatch" });
            rows.Add(Copy(22, 4000) with { Validation = "" });
            rows.Add(Copy(23, 9.5) with { Direction = "B to A" });
            rows.Add(Copy(24, 1) with { Mode = "Queued" });
            rows.Add(Copy(25, 2) with { Connection = "Reused", Route = "Persistent" });
            rows.Reverse();
            string text = ClipboardReport.Format(rows.ToArray(), "", 25, 25);
            StringAssert.Contains(text, "Finished with issues 25/25");
            StringAssert.Contains(text, "A to B  22 verified, 1 failed, 1 unverified.");
            StringAssert.Contains(text, "first 51, last 75, peak 75");
            StringAssert.Contains(text, "B to A  1 verified");
            StringAssert.Contains(text, "20/22 10.5/19 8.5 1.2 | 1/1 9.5/9.5 8.5 1.2");
            StringAssert.Contains(text, "Queued 305 | 1/1 1/1");
            StringAssert.Contains(text, "Persistent/Reused 305 | 1/1 2/2");
            StringAssert.Contains(text, "Failure count 1  Content mismatch");
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [TestMethod]
    public void FailedReadbackKeepsReadyTimeAndRetriesButDoesNotSkewLatency()
    {
        foreach (var issue in new[] { ClipboardIssue.Unreadable, ClipboardIssue.WrongReadId, ClipboardIssue.Mismatch })
        {
            var good = Copy(1, 10) with { WriteRetries = 1 };
            var reverse = Copy(2, 70) with { Direction = "B to A", VerifyRetries = 2 };
            var failed = Copy(3, 800.75).FailedResult(issue) with
            {
                VerifyMs = 45.25, WriteRetries = 2, VerifyRetries = 4,
            };
            ClipboardTrial[] rows = [failed, reverse, good];
            var text = ClipboardReport.Format(rows, "", 3, 3);
            StringAssert.Contains(text, "A to B  1 verified, 1 failed, 0 unverified. Ready ms median 10, p95 10, max 10.");
            StringAssert.Contains(text, "Retries (total/affected rows) write 3/2, verify 4/1.");
            StringAssert.Contains(text, "Retries (total/affected rows) write 0/0, verify 2/1.");
            StringAssert.Contains(text, "Ready 800.75  Verify 45.25  Retries write 2, verify 4");
            StringAssert.Contains(text, ClipboardIssue.Label(issue));
            StringAssert.Contains(text, "1/2 10/10 8.5 1.2 | 1/1 70/70 8.5 1.2");
            Assert.AreEqual(0, ClipboardBattery.Statistics(rows, failed).Count);
            var csv = ClipboardBattery.Csv(rows).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            string[] header = csv[0].Split(','), data = csv[^1].Split(',');
            Assert.AreEqual("800.75", data[Array.IndexOf(header, "Ready ms")]);
            Assert.AreEqual("0", data[Array.IndexOf(header, "Completed repeats")]);
            Assert.AreEqual("", data[Array.IndexOf(header, "P95 ms")]);
        }
    }

    [TestMethod]
    public void StoppedRunIncludesLastAttemptAndReceiversCanReportMissingStep()
    {
        var failure = Copy(197, -1) with
        {
            Characters = 1_000_000, PackedBytes = 1_456_354, Repeat = 1, Status = "Peer skipped copy",
            Validation = "", NotificationMs = 116.061, EmptyMs = 123.972, SendMs = 633.095,
        };
        var sender = ClipboardReport.Format([failure, Copy(196, 488)], "Stopped at step 197.", 196, 776);
        StringAssert.Contains(sender, "Partial 196/776");
        StringAssert.Contains(sender, "#197 A to B Crossover Random text 1000000 Inline Classic Fast");
        StringAssert.Contains(sender, "1456354 bytes  Peer skipped copy");
        StringAssert.Contains(sender, "Empty 123.972");
        StringAssert.Contains(sender, "Send 633.095  Receive -");
        StringAssert.Contains(sender, "Ready -");
        string receiver = ClipboardReport.Format([Copy(494, 160.391) with { Direction = "B to A" }],
            "The other PC stopped the test.", 494, 776);
        StringAssert.Contains(receiver, "Next unconfirmed step 495.");
        StringAssert.Contains(receiver, "#494 B to A");
        StringAssert.Contains(receiver, "Ready 160.391");
        StringAssert.Contains(ClipboardReport.Format([], "", 0, 0), "0 saved rows");
        StringAssert.Contains(ClipboardReport.Format([], "Stopped at step 1. Peer skipped copy.", 0, 0), "Peer skipped copy.");
    }

    [TestMethod]
    public void FailedHandshakeKeepsTheStopReasonBesidePreviousRunTotals()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static;
        var stop = typeof(ClipboardRun).GetProperty("StopDetail", flags)!;
        var progress = typeof(ClipboardRun).GetProperty("Progress", flags)!;
        var maximum = typeof(ClipboardRun).GetProperty("Maximum", flags)!;
        var old = (ClipboardRun.StopDetail, ClipboardRun.Progress, ClipboardRun.Maximum);
        try
        {
            stop.SetValue(null, "Step 1 · Pairing · Response timeout");
            progress.SetValue(null, 1);
            maximum.SetValue(null, 1);
            string report = ClipboardReport.Format([Copy(1, 80)], ClipboardRun.Status, 1, 1);
            StringAssert.Contains(report, "Stopped. Retained progress 1/1");
            StringAssert.Contains(report, "Pairing · Response timeout");
        }
        finally
        {
            stop.SetValue(null, old.StopDetail);
            progress.SetValue(null, old.Progress);
            maximum.SetValue(null, old.Maximum);
        }
    }

    [TestMethod]
    public void ReportExcludesArbitraryLabelsPathsAndNamesButIncludesControlledReasons()
    {
        const string secret = "PRIVATE-HOST\\Document.txt\r\n=1+1";
        var broken = Copy(1, -1) with
        {
            Direction = secret, Phase = secret, Mode = secret, Route = secret, FirstRoute = secret, ReplaceAfterMs = 25,
            Connection = secret, Compression = secret, ReplacedState = secret, Status = "Received by " + secret,
            Failure = secret, Validation = secret, Details = new ClipboardCapture(secret, 987654321),
        };
        var local = broken with { Pattern = 7, Status = "Failed" };
        string reason = ClipboardIssue.Label(1);
        Assert.IsFalse(string.IsNullOrEmpty(reason));
        string text = ClipboardReport.Format([broken, local, broken with { FailureCode = 1, Validation = "Failed" }],
            "Stopped at step 1. " + secret, 0, 1);
        StringAssert.Contains(text, reason);
        Assert.IsFalse(text.Contains("PRIVATE-HOST") || text.Contains("Document") || text.Contains("=1+1"));
        Assert.IsFalse(text.Contains("987654321"));
        Assert.IsFalse(text.Contains("MWB-CLIP"));
    }

    private static string SuiteReport(ClipboardPlan plan)
    {
        var results = new List<ClipboardTrial>();
        for (int i = 0; i < plan.Transfers; i++)
        {
            var s = plan.At(i);
            results.Add(Copy(i + 1, 114.7) with
            {
                Characters = s.Characters, Pattern = s.Pattern, Phase = s.Phase, Mode = s.Mode, Compression = s.Compression,
                Direction = plan.Reverse(i) ? "B to A" : "A to B", Route = s.Route, ReplaceAfterMs = s.ReplaceMs,
                FirstRoute = s.ReplaceMs >= 0 ? s.Route : "", Repeat = s.Repeat, Group = s.Group,
                WriteRetries = i % 3, VerifyRetries = i % 5,
            });
        }
        foreach (string pc in new[] { "PC A", "PC B" })
        {
            for (int i = 0; plan.Simulations && i < ClipboardStress.Count; ++i)
            {
                var sim = ClipboardStress.Unpack(i, 50, 1300);
                results.Add(new ClipboardTrial(results.Count + 1, 50, 7, 0, sim.Route,
                    pc == "PC B" && i == 0 ? "Failed" : "Passed", -1)
                { Row = results.Count + 1, Direction = pc, Phase = sim.Scenario, SimulationMs = sim.ElapsedMs });
            }
        }
        results.Reverse();
        Assert.AreEqual(plan.Total, results.Count);
        return ClipboardReport.Format(results.ToArray(), "", results.Count, results.Count);
    }

    [TestMethod]
    public void FullSuiteGroupsDirectionsAndDistinguishesSimulationsFromTransfers()
    {
        var plan = ClipboardPlan.Create(null!);
        string text = SuiteReport(plan);
        StringAssert.Contains(text, "PC A simulations  " + ClipboardStress.Count + "/" + ClipboardStress.Count + " passed, 0 failed");
        StringAssert.Contains(text, "PC B failed  " + ClipboardStress.Unpack(0, 1, 0).Scenario);
        StringAssert.Contains(text, "Ordering and stale replay simulations  PASS");
        StringAssert.Contains(text, "Capture");
        StringAssert.Contains(text, "Snapshot");
        StringAssert.Contains(text, "Crossover");
        int replacements = plan.Steps.Count(s => s.ReplaceMs >= 0);
        StringAssert.Contains(text, $"Replacements {replacements}/{replacements} verified");
        Assert.IsTrue(text.Length <= ClipboardReport.MaxLength);
    }

    [TestMethod]
    public void EnduranceAndCombinedReportsFitOnePasteWithBothDirectionsAndRetries()
    {
        foreach (int kind in new[] { ClipboardPlan.Endure, ClipboardPlan.All })
        {
            var plan = ClipboardPlan.Decode(kind, 0, 0)!;
            string text = SuiteReport(plan);
            Assert.IsTrue(text.Length <= 12_000);
            StringAssert.Contains(text, $"{plan.Total}/{plan.Total} steps");
            StringAssert.Contains(text, "Endurance first 10%");
            StringAssert.Contains(text, "Endurance last 10%");
            Assert.AreEqual(2, text.Split("Retries (total/affected rows)").Length - 1);
            if (plan.Simulations) StringAssert.Contains(text, "PC B simulations");
        }
    }

    [TestMethod]
    public void ReportShowsMeasuredResourceGrowthAndSeparatesUnverifiedReplacementsFromActualMismatches()
    {
        var rows = Enumerable.Range(1, 12).Select(i => Copy(i, 11) with
        {
            Phase = "Image stress", Pattern = 6, Characters = 1920 * 1080,
            GdiCount = 40 + 2 * i, CaptureRetries = i == 1 ? 2 : 0,
        }).Reverse().ToArray();
        var text = ClipboardReport.Format(rows, "", rows.Length, rows.Length);
        StringAssert.Contains(text, "Generated 1080p images 12/12 verified");
        StringAssert.Contains(text, "GDI objects first 42, last 64, change 22, peak 64");
        StringAssert.Contains(text, "Check image resource growth");
        StringAssert.Contains(text, "Capture retries 2/1");
        var burst = Copy(1, 8) with { ReplaceAfterMs = 25 };
        string Summary(ClipboardTrial t) => ClipboardReport.Format([t], "", 1, 1);
        StringAssert.Contains(Summary(burst), "Stale text check after 150 ms  PASS");
        StringAssert.Contains(Summary(burst.FailedResult(ClipboardIssue.CaptureText)), "after 150 ms  Incomplete");
        StringAssert.Contains(Summary(burst.FailedResult(ClipboardIssue.WrongReadId)), "after 150 ms  FAIL");
    }

    [TestMethod]
    public void VeryLongHistoriesKeepTotalsAndNewestFailureBeforeTruncatingGroups()
    {
        var rows = Enumerable.Range(1, 10001).Select(i =>
            Copy(i, i) with { Phase = "Endurance", Characters = 1000 + i }).Reverse().ToArray();
        rows[0] = rows[0] with { Status = "No confirmation", Validation = "Failed", Milliseconds = -1 };
        string text = ClipboardReport.Format(rows, "", 10001, 10001);
        Assert.IsTrue(text.Length <= 12000);
        StringAssert.Contains(text, "10000 verified, 1 failed");
        StringAssert.Contains(text, "#10001 A to B Endurance");
        StringAssert.Contains(text, "No confirmation");
        StringAssert.Contains(text, "Endurance last 10%");
        Assert.IsFalse(text.Contains("Additional groups omitted."));
        text = ClipboardReport.Format(rows.Select(t => t with { Phase = "Custom" }).ToArray(), "", 10001, 10001);
        Assert.IsTrue(text.Length <= 12000);
        StringAssert.Contains(text, "Additional groups omitted.");
    }

    [TestMethod]
    public async Task CheckpointsAreWrittenInOrderToOneUniqueFilePerRun()
    {
        var folder = Directory.CreateTempSubdirectory("mwb-checkpoint-");
        try
        {
            var first = new ClipboardAutosave(folder.FullName);
            var second = new ClipboardAutosave(folder.FullName);
            Assert.AreNotEqual(first.FileName, second.FileName);
            Assert.AreEqual(Path.Combine(folder.FullName, "Clipboard-tests", first.FileName), first.FilePath);
            Assert.IsFalse(await first.SaveAsync([]));
            var start = first.SaveAsync([Copy(1, 1)]);
            var rows = new[] { Copy(2, 2), Copy(1, 1) };
            var end = first.SaveAsync(rows);
            rows[0] = Copy(99, 9);
            Assert.IsTrue(await start);
            Assert.IsTrue(await end);
            Assert.IsTrue(await second.SaveAsync([Copy(3, 3)]));
            string expected = ClipboardBattery.Csv([Copy(2, 2), Copy(1, 1)]);
            Assert.AreEqual(expected, File.ReadAllText(first.FilePath));
            Assert.AreEqual(2, Directory.GetFiles(Path.Combine(folder.FullName, "Clipboard-tests")).Length);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task CheckpointNeverOverwritesUnownedFilesAndSurvivesStorageProblems()
    {
        var folder = Directory.CreateTempSubdirectory("mwb-checkpoint-");
        try
        {
            var log = new ClipboardAutosave(folder.FullName);
            string destination = Path.Combine(folder.FullName, "Clipboard-tests");
            File.WriteAllText(destination, "occupied");
            Assert.IsFalse(await log.SaveAsync([Copy(1, 1)]));
            Assert.AreEqual("occupied", File.ReadAllText(destination));
            File.Delete(destination);
            Directory.CreateDirectory(destination);
            File.WriteAllText(log.FilePath, "pre-existing");
            Assert.IsFalse(await log.SaveAsync([Copy(1, 2)]));
            Assert.AreEqual("pre-existing", File.ReadAllText(log.FilePath));
            File.Delete(log.FilePath);
            Assert.IsTrue(await log.SaveAsync([Copy(1, 3)]));
            File.WriteAllText(log.FilePath, "edited");
            Assert.IsFalse(await log.SaveAsync([Copy(1, 4)]));
            Assert.AreEqual("edited", File.ReadAllText(log.FilePath));
            Assert.AreEqual(1, Directory.GetFiles(destination).Length);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task AutomaticCsvRetainsNumericDiagnosticsWithoutPrivateLabels()
    {
        var folder = Directory.CreateTempSubdirectory("mwb-checkpoint-");
        try
        {
            const string secret = "PRIVATE-HOST";
            var trial = Copy(1, 14.5) with
            {
                Direction = secret, Phase = secret, Route = secret, Connection = secret,
                Status = "Received by " + secret, ReplacedState = secret, Validation = secret,
                Compression = secret, FirstRoute = secret, Mode = secret, Failure = secret,
                FailureCode = ClipboardIssue.Decode, Details = new ClipboardCapture(secret, 987654321),
            };
            var sim = ClipboardStress.Unpack(0, 1, 1);
            var log = new ClipboardAutosave(folder.FullName);
            var burst = Copy(2, 15) with { Phase = "Burst", ReplacedState = "Before empty", ReplaceAfterMs = 0 };
            StringAssert.Contains(ClipboardReport.Format([burst], "", 1, 1), "Before empty 1");
            Assert.IsTrue(await log.SaveAsync([trial, burst, trial with { Pattern = 7, Phase = sim.Scenario, Status = "Passed" }]));
            string text = File.ReadAllText(log.FilePath);
            Assert.IsFalse(text.Contains(secret) || text.Contains("987654321"));
            StringAssert.Contains(text, "Decode failed");
            StringAssert.Contains(text, "Before empty");
            StringAssert.Contains(text, sim.Scenario);
            StringAssert.Contains(text, sim.Outcome);
            StringAssert.Contains(text, "14.5");
        }
        finally { folder.Delete(true); }
    }
}
