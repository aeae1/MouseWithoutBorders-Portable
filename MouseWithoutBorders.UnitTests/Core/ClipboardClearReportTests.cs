// Licensed under the MIT license.
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardClearReportTests
{
    private static ClipboardTrial Trial(int repeat = 1) => new(repeat, 128, 1, 300, "Inline", "Received", 10 + repeat)
    {
        Row = repeat, Phase = "Clear timing", Mode = "Queued", Repeat = repeat, Validation = "Verified",
        Details = new ClipboardCapture("Queued", -1, Preflight: ClipboardCapture.Combined), LocalWriteMs = .2,
        PriorCharacters = 128, NotificationMs = 0.25, ClearQueuedMs = 0.75, ClearQueueMs = 0.25,
        ClearRoundTripMs = 1 + repeat, ClearDispatchMs = 0.125, ClearAttemptMs = 0.5,
        ClearRetries = repeat == 3 ? 2 : 0, EmptyMs = 2 + repeat, CaptureMs = 8,
    };

    [TestMethod]
    public void OnePasteComparesBothDirectionsAndBothCapturePathsForAllFourTransitions()
    {
        var plan = ClipboardPlan.Decode(ClipboardPlan.ClearTiming, 0, 0)!;
        var rows = plan.Steps.Select((step, i) => Trial(step.Repeat) with
        {
            Token = i + 1, Row = i + 1, Phase = step.Phase, Mode = step.Mode, SplitCapture = step.SplitCapture,
            Details = new ClipboardCapture("Queued", -1, Preflight: step.SplitCapture ? ClipboardCapture.Split : ClipboardCapture.Combined),
            Characters = step.Characters, Direction = plan.Reverse(i) ? "B to A" : "A to B",
            PriorCharacters = step.Phase == "Clear setup" ? -1 : plan.At(i - 1).Characters,
            Milliseconds = step.Phase == "Clear setup" ? 4000 : 10 + step.Repeat,
        }).Reverse().ToArray();
        string report = ClipboardReport.Format(rows, "", rows.Length, rows.Length);
        Assert.IsTrue(report.Length <= ClipboardReport.MaxLength);
        StringAssert.Contains(report, "80/80 measured, 0 missing");
        StringAssert.Contains(report, "2 setup copies excluded");
        StringAssert.Contains(report, "Ready ms median 13, p95 15, max 15.");
        foreach (string direction in new[] { "A to B", "B to A" })
        foreach (string prior in new[] { "128", "8M" })
        foreach (string next in new[] { "128", "8M" })
        foreach (string path in new[] { "Split", "Combined" })
        {
            StringAssert.Contains(report, $"{direction} {prior}→{next} {path} 5/5  Notify 0.25/0.25  Queued 0.75/0.75  Empty 5/7" +
                "  Notify→Empty 4.75/6.75  Ready 13/15  Clear retries 2/1");
        }
        StringAssert.Contains(report, "Notify→queue 0.5/0.5  Queue wait 0.25/0.25  Round trip 4/6");
        StringAssert.Contains(report, "Dispatch 0.125/0.125  Attempts 0.5/0.5  Queue→ack 4.25/6.25");
        StringAssert.Contains(report, "Local write 0.2/0.2  Capture 8/8  Empty before capture 5/5");
    }

    [TestMethod]
    public void EveryStageUsesOnlyVerifiedRowsWithAKnownPriorAndCompleteTimings()
    {
        var good = Trial();
        var slow = Trial(99);
        ClipboardTrial[] rows =
        [
            good, slow with { Validation = "" }, slow with { FailureCode = ClipboardIssue.Mismatch },
            slow with { PriorCharacters = -1 }, slow with { ClearRetries = -1 }, slow with { ClearAttemptMs = -1 },
            slow with { ClearDispatchMs = double.NaN }, slow with { NotificationMs = 4 },
        ];
        string text = ClipboardReport.Format(rows, "", rows.Length, rows.Length);
        StringAssert.Contains(text, "1/8 measured, 7 missing (2 unverified, 1 prior unknown, 4 incomplete)");
        StringAssert.Contains(text, "128→128 Combined 1/7  Notify 0.25/0.25  Queued 0.75/0.75  Empty 3/3  Notify→Empty 2.75/2.75");
        Assert.IsFalse(text.Contains("NaN"));
        Assert.AreEqual(new ClipboardBattery.Summary(1, 11, 11, 11, 11), ClipboardBattery.Statistics(
            [.. rows, slow with { PriorCharacters = 8_000_000 }, slow with { SplitCapture = true }], good));
    }

    [TestMethod]
    public void FallbackStillVerifiesButCannotBiasTheCombinedResult()
    {
        var good = Trial();
        var other = good with { Details = good.Details with { Preflight = ClipboardCapture.Split } };
        var fallback = good with { Details = good.Details with { Preflight = ClipboardCapture.Fallback } };
        Assert.IsFalse(ClipboardReport.MeasuredClear(other));
        Assert.IsFalse(ClipboardReport.MeasuredClear(fallback));
        Assert.AreEqual("Fallback", other.CapturePath);
        var report = ClipboardReport.Format([good, other, fallback], "", 3, 3);
        StringAssert.Contains(report, "1/3 measured");
        StringAssert.Contains(report, "Fallback or unknown helper path excluded on 2 verified rows.");
    }

    [TestMethod]
    public void CsvAppendsNumericStagesAndDistinguishesEarlyClearFromMissingTimings()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            const string secret = "PRIVATE-HOST";
            var split = Trial() with
            {
                SplitCapture = true, Direction = secret, Connection = secret, Status = secret,
                Details = new ClipboardCapture(secret, 987654321, Preflight: ClipboardCapture.Split),
            };
            var setup = new ClipboardTrial(2, 128, 1, 0, "Auto", "Capturing", -1)
                { Phase = "Clear setup", CaptureMs = 1 };
            string csv = ClipboardBattery.Csv([ClipboardReport.SafeRow(setup), ClipboardReport.SafeRow(split)]);
            Assert.IsFalse(csv.Contains(secret) || csv.Contains("987654321"));
            var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            string[] header = lines[0].Split(','), measured = lines[1].Split(','), missing = lines[2].Split(',');
            Assert.AreEqual(75, header.Length);
            Assert.AreEqual(header.Length, measured.Length);
            Assert.AreEqual(header.Length, missing.Length);
            Assert.AreEqual("P95 ms", header[63]);
            CollectionAssert.AreEqual(new[] { "Prior characters", "Capture path", "Clear queued ms", "Notify to queue ms",
                "Clear queue ms", "Clear dispatch ms", "Clear attempt ms", "Clear round trip ms", "Clear ack ms",
                "Notify to empty ms", "Clear retries" }, header[64..]);
            CollectionAssert.AreEqual(new[] { "128", "Split", "0.75", "0.5", "0.25", "0.125", "0.5",
                "2", "2.25", "2.75", "0" }, measured[64..]);
            Assert.IsTrue(missing[64..].All(string.IsNullOrEmpty));
            int delta = Array.IndexOf(header, "After capture to empty ms");
            Assert.AreEqual("-5", measured[delta]);
            Assert.AreEqual("", missing[delta]);
            StringAssert.Contains(lines[1], "Clear timing");
            StringAssert.Contains(lines[2], "Clear setup");
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }
}
