// Licensed under the MIT license.
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.VisualBasic.FileIO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;
using Step = MouseWithoutBorders.Core.ClipboardBattery.Step;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ClipboardPlanTests
{
    private const int Session = 0x7FFFFFFA;
    private static ClipboardSample Sample(Step step) =>
        new(ClipboardPlan.SampleId(Session, step.Group), step.Characters, step.Pattern);

    [TestMethod]
    public void FullRecipeMatchesDirectionsAndKeepsRowIdsSeparateFromSamples()
    {
        var plan = ClipboardPlan.Create(null!);
        Assert.AreEqual(ClipboardPlan.Full, plan.Kind);
        Assert.IsTrue(plan.Both);
        Assert.IsTrue(plan.Simulations && plan.Checkpointed);
        Assert.AreEqual(417, plan.Steps.Length);
        Assert.AreEqual(834, plan.Transfers);
        Assert.AreEqual(834 + 2 * ClipboardStress.Count, plan.Total);
        var original = plan.At(196);
        Assert.AreEqual("Crossover", original.Phase);
        Assert.AreEqual(1_000_000, original.Characters);
        Assert.AreEqual("Inline", original.Route);
        Assert.AreEqual("Final check", plan.At(368).Phase);
        Assert.AreEqual("Unmarked", plan.At(369).Phase);
        Assert.IsTrue(plan.Total <= ClipboardTrial.Capacity);
        var other = ClipboardPlan.Decode(plan.Kind, plan.Options, plan.Size);
        Assert.IsNotNull(other);
        CollectionAssert.AreEqual(plan.Steps, other.Steps);

        var counts = plan.Steps.GroupBy(s => s.Phase).ToDictionary(g => g.Key, g => g.Count());
        foreach (var (phase, count) in new[]
        {
            ("Warmup", 4), ("Capture", 72), ("Crossover", 144), ("Compression", 64),
            ("Connection", 24), ("Large text", 18), ("Images", 24), ("Rapid copy", 18), ("Final check", 1),
            ("Unmarked", 48),
        })
            Assert.AreEqual(count, counts[phase], phase);

        var rows = new HashSet<int>();
        for (int i = 0; i < plan.Total; i++)
        {
            int id = ClipboardPlan.RowId(Session, i);
            Assert.IsTrue(id >= 0x40000000 && rows.Add(id));
        }
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            int reverse = i + plan.Steps.Length;
            Assert.IsFalse(plan.Reverse(i));
            Assert.IsTrue(other.Reverse(reverse));
            Assert.AreEqual(plan.At(i), other.At(reverse));
            var step = plan.At(i);
            Assert.IsTrue(step.Characters is >= 128 and <= 8_000_000);
            Assert.IsTrue(step.Pattern is >= 0 and <= 6);
            Assert.IsTrue(step.Repeat is >= 1 and <= 6);
            Assert.AreEqual(step.Pattern >= 3, step.Compression == "PNG");
        }

        var ids = new HashSet<int>();
        foreach (var group in plan.Steps.GroupBy(s => s.Group))
        {
            var first = group.First();
            var sample = Sample(first);
            Assert.IsTrue(sample.Token > 0 && !rows.Contains(sample.Token) && ids.Add(sample.Token));
            if (first.Phase == "Warmup") continue;
            Assert.IsTrue(group.All(s => s.Phase == first.Phase && s.Repeat == first.Repeat && Sample(s) == sample));
            Assert.AreEqual(group.Count(), group.Select(s => (s.Mode, s.Route, s.Compression)).Distinct().Count());
        }
        CollectionAssert.AreEquivalent(new[] { 0, 25, 75 }, plan.Steps.Where(s => s.Phase == "Rapid copy")
            .Select(s => s.ReplaceMs).Distinct().ToArray());
        CollectionAssert.AreEquivalent(new[] { "Classic", "Snapshot", "Deferred" },
            plan.Steps.Where(s => s.Phase == "Capture").Select(s => s.Mode).Distinct().ToArray());
        var pairs = plan.Steps.Where(s => s.Phase == "Crossover" && s.Characters == 16_000)
            .GroupBy(s => s.Repeat).ToArray();
        Assert.AreEqual(6, pairs.Length);
        Assert.AreEqual(3, pairs.Count(g => g.First().Route == "Inline"));
        foreach (var pair in pairs)
            CollectionAssert.AreEquivalent(new[] { "Inline", "Persistent" }, pair.Select(s => s.Route).ToArray());
    }

    [TestMethod]
    public void UnmarkedReadPairsKeepFormatSizeAndTransportFixed()
    {
        var steps = ClipboardPlan.Thorough().Skip(369).ToArray();
        foreach (int size in new[] { 128, 16_000, 100_000, 1_000_000 })
        {
            var pairs = steps.Where(s => s.Characters == size).GroupBy(s => s.Group).ToArray();
            Assert.AreEqual(6, pairs.Length);
            Assert.AreEqual(3, pairs.Count(g => g.First().Mode == "Classic"));
            foreach (var pair in pairs)
            {
                var classic = pair.Single(s => s.Mode == "Classic");
                Assert.AreEqual(classic with { Mode = "Queued" }, pair.Single(s => s.Mode == "Queued"));
            }
        }
    }

    [TestMethod]
    public void ExtendedRecipesAcceptOnlyTheAgreedLocalSchedules()
    {
        foreach (var (kind, steps, count, simulate) in new[]
        {
            (ClipboardPlan.Images, ClipboardPlan.ImageChecks(), 16, false),
            (ClipboardPlan.Robust, ClipboardPlan.Robustness(), 216, true),
            (ClipboardPlan.Endure, ClipboardPlan.Endurance(), 10_000, false),
            (ClipboardPlan.All, ClipboardPlan.Everything(), 11_050, true),
        })
        {
            var plan = ClipboardPlan.Create(steps);
            var peer = ClipboardPlan.Decode(kind, 0, 0);
            Assert.IsNotNull(peer);
            Assert.AreEqual(kind, plan.Kind);
            Assert.IsTrue(plan.Both && plan.Checkpointed);
            Assert.AreEqual(simulate, plan.Simulations);
            Assert.AreEqual(count, plan.Transfers);
            Assert.AreEqual(count + (simulate ? 2 * ClipboardStress.Count : 0), plan.Total);
            Assert.IsTrue(plan.Total < 12_500);
            CollectionAssert.AreEqual(steps, peer.Steps);
            Assert.AreEqual(count / 2, Enumerable.Range(0, count).Count(plan.Reverse));
            Assert.IsTrue(Enumerable.Range(0, count).All(i => peer.Reverse(i) == plan.Reverse(i)));
            Assert.IsNull(ClipboardPlan.Decode(kind, 1, 0));
            Assert.IsNull(ClipboardPlan.Decode(kind, 0, 128));
            Assert.IsNull(ClipboardPlan.Decode(kind, -1, -1));

            // Never accept an edited sample as an authorized predefined run.
            steps[^1] = steps[^1] with { Characters = 127 };
            Assert.ThrowsException<ArgumentException>(() => ClipboardPlan.Create(steps));
            Assert.AreNotEqual(127, plan.At(count - 1).Characters);
        }
    }

    [TestMethod]
    public void RobustnessSwitchesSendersAndExercisesBurstAndBoundaryCases()
    {
        var plan = ClipboardPlan.Create(ClipboardPlan.Robustness());
        for (int i = 0; i < plan.Transfers; i += 2)
        {
            Assert.IsFalse(plan.Reverse(i));
            Assert.IsTrue(plan.Reverse(i + 1));
            Assert.AreEqual(plan.At(i), plan.At(i + 1));
        }
        Assert.AreEqual(64, plan.Steps.Count(s => s.Mode == "Queued"));
        var images = plan.Steps.Where(s => s.Phase == "Image stress").ToArray();
        Assert.AreEqual(24, images.Length);
        Assert.IsTrue(images.All(s => s.Pattern == 6 && s.Characters == 1920 * 1080 && s.Compression == "PNG"));
        Assert.AreEqual(12, images.Select(s => s.Group).Distinct().Count());
        Assert.IsTrue(plan.Steps.Any(s => s.Phase == "Alternating"));
        Assert.IsTrue(plan.Steps.Any(s => s.Unicode));
        Assert.IsTrue(plan.Steps.All(s => !s.Unicode || (s.Phase == "Unicode" && s.Pattern == 1)));
        Assert.IsTrue(plan.Steps.Any(s => s.Characters == 8_000_000));
        var boundary = plan.Steps.Where(s => s.Phase == "Boundary").ToArray();
        Assert.IsTrue(boundary.Any(s => s.Characters == 44_000));
        Assert.IsTrue(boundary.Any(s => s.Characters == 46_000));
        Assert.IsTrue(boundary.All(s => s.Route == "Auto"));
        foreach (string route in new[] { "Inline", "Persistent" })
        {
            var chosen = plan.Steps.Where(s => s.Route == route).ToArray();
            CollectionAssert.AreEquivalent(new[] { 0, 5, 25, 75 }, chosen.Where(s => s.Phase == "Burst")
                .Select(s => s.ReplaceMs).Distinct().ToArray());
            foreach (int size in new[] { 1_000_000, 2_000_000 })
                Assert.IsTrue(chosen.Any(s => s.Characters == size));
        }
    }

    [TestMethod]
    public void EnduranceUsesBoundedMixedLoadsInBothDirections()
    {
        var plan = ClipboardPlan.Create(ClipboardPlan.Endurance());
        int switches = Enumerable.Range(1, plan.Transfers - 1).Count(i => plan.Reverse(i - 1) != plan.Reverse(i));
        Assert.IsTrue(switches > 5_000 && switches < 10_000);
        Assert.IsTrue(plan.Steps.Count(s => s.Characters < 16_000) > 9_000);
        long raw = plan.Steps.Sum(s => s.Characters * (s.Pattern >= 3 ? 4L : 2L) +
            (s.ReplaceMs >= 0 ? 2_000_000L : 0L));
        Assert.IsTrue(raw < 200_000_000L, $"Raw sample bytes {raw}");
        foreach (bool reverse in new[] { false, true })
        {
            var sending = plan.Steps.Where((s, i) => plan.Reverse(i) == reverse).ToArray();
            Assert.IsTrue(sending.Any(s => s.Pattern >= 3 && s.Compression == "PNG"));
            Assert.IsTrue(sending.Any(s => s.Unicode));
            Assert.IsTrue(sending.Any(s => s.ReplaceMs >= 0));
            Assert.IsTrue(sending.Any(s => s.Compression == "Optimal"));
            Assert.IsTrue(sending.Any(s => s.Compression == "Fast"));
            Assert.IsTrue(sending.Any(s => s.Characters is >= 44_000 and <= 46_000));
            Assert.IsTrue(sending.Any(s => s.Characters == 1_000_000));
        }
    }

    [TestMethod]
    public void EverythingPreservesPlaybackOrderAndDoesNotReuseBurstTokens()
    {
        var all = ClipboardPlan.Create(ClipboardPlan.Everything());
        int index = 0;
        foreach (var kind in new[] { ClipboardPlan.Full, ClipboardPlan.Robust, ClipboardPlan.Endure })
        {
            var part = ClipboardPlan.Decode(kind, 0, 0);
            for (int i = 0; i < part.Transfers; i++, index++)
            {
                Assert.AreEqual(part.At(i), all.At(index));
                Assert.AreEqual(part.Reverse(i), all.Reverse(index));
            }
        }
        Assert.AreEqual(all.Transfers, index);
        Assert.IsTrue(all.Steps.All(s => s.Characters >= 128 && s.Characters <= 8_000_000));
        var ids = all.Steps.Select(s => ClipboardPlan.SampleId(Session, s.Group)).ToHashSet();
        Assert.IsTrue(all.Steps.Where(s => s.ReplaceMs >= 0).All(s =>
            !ids.Contains(ClipboardPlan.SampleId(Session, 10_000 + s.Group))));
    }

    [TestMethod]
    public void EachMethodActuallyRegeneratesTheSameTextOnBothPcs()
    {
        var local = ClipboardPlan.Create(null!);
        var remote = ClipboardPlan.Decode(ClipboardPlan.Full, 0, 0);
        foreach (var (phase, length, methods) in new[]
        {
            ("Capture", 16_000, 3), ("Unmarked", 16_000, 2), ("Crossover", 32_000, 2), ("Compression", 100_000, 4), ("Connection", 32_000, 2),
        })
        {
            var start = local.Steps.First(s => s.Phase == phase && s.Characters == length);
            var expected = Sample(start).Generate();
            int count = 0;
            for (int i = 0; i < local.Transfers; i++)
            {
                var step = local.Reverse(i) ? remote.At(i) : local.At(i);
                if (step.Group != start.Group) continue;
                string actual = Sample(step).Generate();
                Assert.IsTrue(string.Equals(expected, actual, StringComparison.Ordinal));
                string wire = "TXT" + actual + Clipboard.TEXT_TYPE_SEP;
                var packed = Clipboard.CompressText(wire, step.Compression == "Fast");
                Assert.IsTrue(string.Equals(wire, ClipboardTextDecoder.Decode(packed), StringComparison.Ordinal));
                count++;
            }
            Assert.AreEqual(2 * methods, count);
        }
    }

    [TestMethod]
    public void ImageChecksCoverEveryGeneratedResolutionWithBothRoutesInBothDirections()
    {
        var plan = ClipboardPlan.Create(ClipboardPlan.ImageChecks());
        var full = ClipboardPlan.Create(null!);
        int index = 0;
        foreach (int pattern in new[] { 3, 5, 4, 6 })
        {
            int group = plan.At(index).Group;
            foreach (string route in new[] { pattern == 3 ? "Inline" : "Background", "Persistent" })
            {
                var image = ClipboardBattery.Picture(pattern) with { Phase = "Images", Route = route, Group = group };
                Assert.AreEqual(image, plan.At(index));
                Assert.AreEqual(image, plan.At(index + 1));
                Assert.IsFalse(plan.Reverse(index));
                Assert.IsTrue(plan.Reverse(index + 1));
                Assert.AreEqual(3, full.Steps.Count(s => s.Phase == "Images" && s.Pattern == pattern && s.Route == route));
                index += 2;
            }
        }
        Assert.AreEqual(plan.Total, index);
    }

    [TestMethod]
    public void ClearTimingRepeatsEachTransitionForBothMethodsInEachDirection()
    {
        var steps = ClipboardPlan.ClearChecks();
        var plan = ClipboardPlan.Create(steps);
        Assert.AreEqual(ClipboardPlan.ClearTiming, plan.Kind);
        Assert.IsTrue(plan.Both);
        Assert.IsFalse(plan.Checkpointed || plan.Simulations);
        Assert.AreEqual(82, plan.Total);
        Assert.AreEqual(82, plan.Transfers);
        var peer = ClipboardPlan.Decode(plan.Kind, plan.Options, plan.Size);
        Assert.IsNotNull(peer);
        CollectionAssert.AreEqual(steps, peer.Steps);
        Assert.IsNull(ClipboardPlan.Decode(plan.Kind, 1, 0));
        Assert.IsNull(ClipboardPlan.Decode(plan.Kind, 0, 128));
        Assert.IsTrue(steps.All(s => s.Pattern == 1 && s.Mode == "Queued" && s.Route == "Auto" &&
            s.Compression == "Fast" && !s.Unicode && s.ReplaceMs < 0));
        var groups = new HashSet<int>();
        for (int direction = 0; direction < 2; ++direction)
        {
            int start = direction * 41;
            for (int i = start; i < start + 41; ++i)
            {
                Assert.AreEqual(direction == 1, plan.Reverse(i));
                Assert.AreEqual(plan.Reverse(i), peer.Reverse(i));
            }
            Assert.AreEqual("Clear setup", steps[start].Phase);
            Assert.AreEqual(128, steps[start].Characters);
            Assert.IsTrue(groups.Add(steps[start].Group));
            for (int repeat = 0; repeat < 5; ++repeat)
            {
                int first = start + 1 + repeat * 8;
                bool splitFirst = steps[first].SplitCapture;
                if (repeat > 0) Assert.AreNotEqual(steps[first - 8].SplitCapture, splitFirst);
                if (direction > 0) Assert.AreNotEqual(steps[first - 41].SplitCapture, splitFirst);
                var transitions = new HashSet<(int From, int To)>();
                for (int i = first; i < first + 4; ++i)
                {
                    var sample = steps[i];
                    Assert.AreEqual("Clear timing", sample.Phase);
                    Assert.AreEqual(repeat + 1, sample.Repeat);
                    Assert.AreEqual(splitFirst, sample.SplitCapture);
                    Assert.IsTrue(groups.Add(sample.Group));
                    Assert.AreEqual(sample with { SplitCapture = !splitFirst }, steps[i + 4]);
                    Assert.AreEqual(steps[i - 1].Characters, steps[i + 3].Characters);
                    transitions.Add((steps[i - 1].Characters, sample.Characters));
                }
                Assert.IsTrue(transitions.SetEquals([(128, 128), (128, 8_000_000),
                    (8_000_000, 8_000_000), (8_000_000, 128)]));
                Assert.AreEqual(128, steps[first + 7].Characters);
            }
        }
        Assert.IsFalse(ClipboardPlan.Everything().Concat(ClipboardPlan.ImageChecks()).Any(s => groups.Contains(s.Group)));
        steps[1] = steps[1] with { SplitCapture = !steps[1].SplitCapture };
        Assert.ThrowsException<ArgumentException>(() => ClipboardPlan.Create(steps));
        Assert.ThrowsException<ArgumentException>(() => ClipboardPlan.Create(steps[..^1]));
        Assert.AreNotEqual(steps[1], plan.At(1));
    }

    [TestMethod]
    public void QuickAndCustomPlansEncodeOnlyPermittedOptionsAndBounds()
    {
        var quick = ClipboardPlan.Create(ClipboardBattery.Plan());
        Assert.AreEqual(ClipboardPlan.Quick, quick.Kind);
        Assert.AreEqual(24, quick.Total);
        Assert.IsFalse(quick.Both || quick.Checkpointed || quick.Simulations);
        Assert.IsTrue(quick.Steps.All(s => s.Phase == "Quick"));
        CollectionAssert.AreEqual(quick.Steps, ClipboardPlan.Decode(quick.Kind, quick.Options, quick.Size).Steps);

        void Check(Step step, int repeats, int options)
        {
            var plan = ClipboardPlan.Create(Enumerable.Repeat(step, repeats).ToArray());
            Assert.AreEqual(ClipboardPlan.Custom, plan.Kind);
            Assert.AreEqual(repeats, plan.Total);
            Assert.IsFalse(plan.Both || plan.Checkpointed || plan.Simulations);
            Assert.AreEqual(options, plan.Options);
            Assert.AreEqual(step.Characters, plan.Size);
            var decoded = ClipboardPlan.Decode(ClipboardPlan.Custom, options, plan.Size);
            Assert.IsNotNull(decoded);
            CollectionAssert.AreEqual(plan.Steps, decoded.Steps);
            for (int i = 0; i < repeats; i++)
                Assert.AreEqual(step with { Repeat = i + 1, Group = i + 1 }, decoded.At(i));
        }
        Check(new Step(128, 0), 1, 1);
        Assert.AreEqual(8_000_000, ClipboardSample.MaxCharacters);
        Check(new Step(8_000_000, 2, "Background", "Optimal"), 24, 0x13218);
        Assert.IsNull(ClipboardPlan.Decode(ClipboardPlan.Custom, 1, 8_000_001));
        Check(new Step(12345, 1, "Inline"), 4, 0x1104);
        Check(new Step(12345, 1, "Persistent"), 3, 0x2103);
        for (int pattern = 3; pattern <= 6; ++pattern)
            Check(ClipboardBattery.Picture(pattern), 2, (pattern << 8) | 2);
    }

    [TestMethod]
    public void UnknownRecipesFlagsDimensionsAndRepeatCountsAreRejected()
    {
        foreach (var (kind, options, size) in new[]
        {
            (0, 0, 0), (9, 0, 0), (1, 1, 0), (2, 0, 128), (3, 0, 128), (3, 25, 128),
            (3, 1, 127), (3, 1, ClipboardSample.MaxCharacters + 1), (3, 0x701, 128),
            (3, 0x801, 128), (3, 0x4001, 128), (3, 0x20001, 128), (3, -1, 128),
            (3, 0x501, 800 * 450 - 1), (3, 0x2601, 1920 * 1080), (3, 0x10301, 640 * 360),
        })
            Assert.IsNull(ClipboardPlan.Decode(kind, options, size));

        foreach (Step[] steps in new Step[][]
        {
            [], [new(128), new(129)], Enumerable.Repeat(new Step(128), 25).ToArray(),
            [new(127)], [new(128, -1)], [new(128, 7)], [new(128, Route: "Unknown")],
            [new(128, SplitCapture: true)], [new(128, Unicode: true)], [new(128, Compression: "PNG")], [new(800 * 450, 5, Compression: "Fast")],
            [new(128, Compression: "Unknown")], [new(1920 * 1080, 5, Compression: "PNG")],
        })
            Assert.ThrowsException<ArgumentException>(() => ClipboardPlan.Create(steps));
    }

    private static ClipboardTrial Template => new(0x40000001, 32_000, 1, 0, "Auto", "Waiting", -1)
    {
        Direction = "B to A", Phase = "Rapid copy", Group = 15, Repeat = 3, Row = 109, SampleId = 0x1234,
        FirstRoute = "Inline", Mode = "Snapshot", ReplaceAfterMs = 25,
    };

    private static ClipboardTrial Measured => Template with
    {
        Status = "Received by PRIVATE-HOST", Validation = "Verified", PackedBytes = 12654,
        Route = "Persistent", Connection = "Reused", Ping = 9, Jitter = 3, QueueMs = 8, InputActive = true,
        LocalWriteMs = 0.125, NotificationMs = 0.25, EmptyMs = 4.25, CaptureMs = 2.75,
        CompressMs = 1.25, IpcMs = 0.375, ConnectMs = 0.5, SendMs = 3, ReceiveMs = 2,
        DecodeMs = 1.75, WriteMs = 0.625, Milliseconds = 29.125, VerifyMs = 0.875,
        ReplacementMs = 25.5, ReplacedState = "In flight", CaptureRetries = 2, GdiCount = 133,
        Details = new ClipboardCapture("Snapshot", 987654321, .001, .002, .003, .004, .005, .006,
            .007, .008, .009, .010, .011, .012),
    };

    [TestMethod]
    public void NumericResultsPreserveMicrosecondsAndLocalRecipeWithoutSendingAbsoluteTimeOrNames()
    {
        int[] expected =
        [
            12654, 2, 2, 9, 3, 8, 1, 125, 250, 4250, 2750, 1250, 375, 500, 3000, 2000, 1750, 625,
            29125, 875, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 25500, 1, 1, -1, 0, 0, 0, 2, 133, 0x1234,
            -1, -1, -1, -1, -1, -1, -1, -1,
        ];
        Assert.AreEqual(expected.Length, ClipboardMeasurements.Count);
        var packed = ClipboardMeasurements.Pack(Measured);
        CollectionAssert.AreEqual(expected, packed);
        var decoded = ClipboardMeasurements.Unpack(Template, packed);
        Assert.AreEqual(Measured with { Status = "Received", Details = Measured.Details with { NotifiedAt = -1 } }, decoded);
        CollectionAssert.AreEqual(packed, ClipboardMeasurements.Pack(decoded));
        Assert.AreEqual(-1, ClipboardMeasurements.Time(-1));
        Assert.AreEqual(-1d, ClipboardMeasurements.Ms(-1));
        Assert.AreEqual(int.MaxValue, ClipboardMeasurements.Time(9_999_999));
        foreach (var (route, connection, state) in new[] { ("Inline", "Input", ""), ("Background", "New", "Already ready") })
        {
            var trial = decoded with { Route = route, Connection = connection, ReplacedState = state,
                InputActive = false, ConnectMs = -1, ReplacementMs = -1, Ping = -1 };
            Assert.AreEqual(trial, ClipboardMeasurements.Unpack(Template, ClipboardMeasurements.Pack(trial)));
        }
    }

    [TestMethod]
    public void MalformedOrMismatchedMeasurementRecordsDoNotBecomeResults()
    {
        var packed = ClipboardMeasurements.Pack(Measured);
        void Reject(int[] values) => Assert.ThrowsException<InvalidOperationException>(() =>
            ClipboardMeasurements.Unpack(Template, values));
        Reject(null!);
        Reject(packed[..^1]);
        Reject([.. packed, 0]);
        foreach (var (index, value) in new[]
        {
            (0, 0), (0, 68 * 1024 * 1024 + 1), (1, 0), (1, 4), (2, -1), (2, 3),
            (6, -1), (6, 2), (18, -1), (33, -1), (33, 4), (34, 0), (34, 2), (35, 1_048_577), (36, int.MaxValue), (37, 11), (38, 11), (41, 0x1235), (39, 5), (40, 65536),
        })
        {
            int[] bad = (int[])packed.Clone();
            bad[index] = value;
            Reject(bad);
        }
        for (int index = 0; index < packed.Length; ++index)
        {
            int[] bad = (int[])packed.Clone();
            bad[index] = -2;
            Reject(bad);
        }
    }

    [TestMethod]
    public void ReadbackReceiptsPreserveFailuresAndRetryCountsOnBothPcs()
    {
        foreach (int issue in new[] { 0, ClipboardIssue.Unreadable, ClipboardIssue.WrongReadId, ClipboardIssue.Mismatch })
        {
            int receipt = ClipboardMeasurements.Receipt(11025, 8, 5, issue);
            var row = ClipboardMeasurements.ApplyReceipt(Measured, 11025, receipt, 304987);
            Assert.AreEqual(8, row.WriteRetries);
            Assert.AreEqual(5, row.VerifyRetries);
            Assert.AreEqual(304.987, row.VerifyMs);
            Assert.AreEqual(Measured.Milliseconds, row.Milliseconds);
            Assert.AreEqual(issue == 0 ? "Verified" : "Failed", row.Validation);
            var wire = ClipboardMeasurements.Pack(row);
            var peer = ClipboardMeasurements.Unpack(Template, wire, issue);
            CollectionAssert.AreEqual(wire, ClipboardMeasurements.Pack(peer));
            Assert.AreEqual(row.FailureCode, peer.FailureCode);
            Assert.ThrowsException<InvalidOperationException>(() =>
                ClipboardMeasurements.ApplyReceipt(Measured, 11024, receipt, 304987));
        }
        foreach (int invalid in new[] { 11 << 16, 11 << 20, ClipboardIssue.Busy << 24, -1 })
            Assert.ThrowsException<InvalidOperationException>(() =>
                ClipboardMeasurements.ApplyReceipt(Measured, 0, invalid, 8));
        Assert.ThrowsException<InvalidOperationException>(() =>
            ClipboardMeasurements.ApplyReceipt(Measured, 0, 0, -1));
    }

    [TestMethod]
    public void RecoverableFailuresPreserveTheReasonMemoryAndMissingTimings()
    {
        foreach (int issue in new[] { ClipboardIssue.Busy, ClipboardIssue.Decode, ClipboardIssue.Expired,
            ClipboardIssue.Sender, ClipboardIssue.Helper, ClipboardIssue.Receipt, ClipboardIssue.Windows, ClipboardIssue.Clear,
            ClipboardIssue.CaptureText, ClipboardIssue.CaptureProbe, ClipboardIssue.CaptureImage, ClipboardIssue.CaptureLimit, ClipboardIssue.CapturePack,
            ClipboardIssue.BitmapBusy, ClipboardIssue.BitmapMissing, ClipboardIssue.BitmapConvert, ClipboardIssue.BitmapPixels })
        {
            var failed = Template.FailedResult(issue) with { MemoryMiB = 190 };
            var wire = ClipboardMeasurements.Pack(failed);
            var peer = ClipboardMeasurements.Unpack(Template, wire, issue);
            Assert.AreEqual(190, peer.MemoryMiB);
            Assert.AreEqual(ClipboardIssue.Label(issue), peer.Failure);
            Assert.AreEqual(issue, peer.FailureCode);
            Assert.AreEqual("Failed", peer.Validation);
            Assert.AreEqual(-1d, peer.Milliseconds);
            Assert.AreEqual(-1d, peer.SendMs);
            CollectionAssert.AreEqual(wire, ClipboardMeasurements.Pack(peer));
            Assert.ThrowsException<InvalidOperationException>(() => ClipboardMeasurements.Unpack(Template, wire));
        }
        foreach (int issue in new[] { ClipboardIssue.Changed, ClipboardIssue.Mismatch, ClipboardIssue.Cancel,
            ClipboardIssue.Connection, ClipboardIssue.Protocol, int.MaxValue })
        {
            var wire = ClipboardMeasurements.Pack(Template.FailedResult(issue));
            Assert.ThrowsException<InvalidOperationException>(() => ClipboardMeasurements.Unpack(Template, wire, issue));
        }
    }

    [TestMethod]
    public void StatisticsKeepDirectionsCaptureMethodsAndReplacementConditionsSeparate()
    {
        var t = Measured;
        ClipboardTrial[] trials =
        [
            .. Enumerable.Range(1, 20).Select(i => t with { Token = i, SampleId = i, Repeat = i, Group = i, Milliseconds = i }),
            t with { Milliseconds = -1 }, t with { Phase = "Connection" }, t with { Mode = "Deferred" },
            t with { Direction = "A to B" }, t with { Connection = "New" }, t with { FirstRoute = "Persistent" },
            t with { ReplaceAfterMs = 75 }, t with { Status = "Cancelled" },
        ];
        Assert.AreEqual(new ClipboardBattery.Summary(20, 1, 20, 10.5, 19), ClipboardBattery.Statistics(trials, t));
    }

    [TestMethod]
    public void CsvHasFixedColumnsAndNoPeerOrLocalClockForTransfersAndSimulations()
    {
        var image = Measured with { Token = 2, Pattern = 6, Characters = 1920 * 1080, Compression = "PNG" };
        var offline = new ClipboardTrial(3, 8193, 7, 0, "Inline", "Dropped, then recovered", -1)
            { SimulationMs = 1.125, Direction = "Offline" };
        var transfer = Measured with { WriteRetries = 2, VerifyRetries = 5 };
        string csv = ClipboardBattery.Csv([offline, image, transfer]);
        Assert.IsFalse(csv.Contains("PRIVATE-HOST"));
        Assert.IsFalse(csv.Contains("987654321"));
        using var parser = new TextFieldParser(new StringReader(csv));
        parser.SetDelimiters(",");
        var headers = parser.ReadFields()!;
        Assert.AreEqual(75, headers.Length);
        int empty = Array.IndexOf(headers, "Empty ms");
        Assert.AreEqual("Memory MiB", headers[empty - 2]);
        Assert.AreEqual("Failure", headers[empty - 1]);
        Assert.AreEqual(headers.Length, headers.Distinct().Count());
        Dictionary<string, string> Row()
        {
            string[] fields = parser.ReadFields()!;
            Assert.AreEqual(headers.Length, fields.Length);
            return headers.Zip(fields).ToDictionary(pair => pair.First, pair => pair.Second);
        }
        var text = Row();
        Assert.AreEqual("Received", text["Status"]);
        Assert.AreEqual("00001234", text["Sample ID"]);
        Assert.AreEqual("characters", text["Unit"]);
        Assert.AreEqual("1.5", text["After capture to empty ms"]);
        Assert.AreEqual("24.875", text["Empty to ready ms"]);
        Assert.AreEqual("0.012", text["Begin RPC ms"]);
        Assert.AreEqual("Yes", text["Recent input"]);
        Assert.AreEqual("25.5", text["Actual replacement ms"]);
        Assert.AreEqual("1", text["Completed repeats"]);
        Assert.AreEqual("29.125", text["P95 ms"]);
        Assert.AreEqual("2", text["Write retries"]);
        Assert.AreEqual("5", text["Verify retries"]);
        Assert.AreEqual("2", text["Capture retries"]);
        Assert.AreEqual("133", text["Sender GDI objects"]);
        var png = Row();
        Assert.AreEqual("pixels", png["Unit"]);
        Assert.AreEqual("2073600", png["Size"]);
        Assert.AreEqual("", png["After capture to empty ms"]);
        var simulation = Row();
        Assert.AreEqual("bytes", simulation["Unit"]);
        Assert.AreEqual("Dropped, then recovered", simulation["Status"]);
        Assert.AreEqual("", simulation["Sample ID"]);
        Assert.AreEqual("", simulation["Ready ms"]);
        Assert.AreEqual("", simulation["Write retries"]);
        Assert.AreEqual("", simulation["Verify retries"]);
        Assert.AreEqual("", simulation["Capture retries"]);
        Assert.AreEqual("", simulation["Sender GDI objects"]);
        Assert.AreEqual("1.125", simulation["Simulation ms"]);
        Assert.AreEqual("0", simulation["Completed repeats"]);
        Assert.IsTrue(parser.EndOfData);
    }

    [TestMethod]
    public void NewPictureSizesFitAutomaticTransferAndVerifyPixelsAcrossDirections()
    {
        var plan = ClipboardPlan.Create(null!);
        foreach (var (pattern, width, height) in new[] { (5, 800, 450), (6, 1920, 1080) })
        {
            int i = Array.FindIndex(plan.Steps, step => step.Pattern == pattern);
            Assert.IsTrue(i >= 0);
            var source = Sample(plan.At(i));
            var target = Sample(plan.At(i + 1 + plan.Steps.Length));
            Assert.AreEqual(source, target);
            Assert.AreNotEqual(plan.At(i).Route, plan.At(i + 1).Route);
            using var image = ClipboardPicture.Generate(source);
            Assert.AreEqual(new Size(width, height), image.Size);
            using var buffer = new MemoryStream();
            image.Save(buffer, ImageFormat.Png);
            Assert.IsTrue(buffer.Length > 3072 && buffer.Length < 8 * 1024 * 1024, $"Packed size {buffer.Length} bytes.");
            buffer.Position = 0;
            using var decoded = new Bitmap(buffer);
            Assert.IsTrue(ClipboardPicture.TrySample(decoded, out var observed));
            Assert.AreEqual(target, observed);
            Assert.IsTrue(ClipboardPicture.Matches(decoded, target));
            Color last = decoded.GetPixel(width - 1, height - 1);
            decoded.SetPixel(width - 1, height - 1, Color.FromArgb(last.R ^ 1, last.G, last.B));
            Assert.IsFalse(ClipboardPicture.Matches(decoded, target));
        }
    }
}
