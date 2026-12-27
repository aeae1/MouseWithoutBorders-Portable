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
        Assert.AreEqual(369, plan.Steps.Length);
        Assert.AreEqual(738, plan.Transfers);
        Assert.AreEqual(738 + 2 * ClipboardStress.Count, plan.Total);
        Assert.IsTrue(plan.Total <= ClipboardTrial.Capacity);
        var other = ClipboardPlan.Decode(plan.Kind, plan.Options, plan.Size);
        Assert.IsNotNull(other);
        CollectionAssert.AreEqual(plan.Steps, other.Steps);

        var counts = plan.Steps.GroupBy(s => s.Phase).ToDictionary(g => g.Key, g => g.Count());
        foreach (var (phase, count) in new[]
        {
            ("Warmup", 4), ("Capture", 72), ("Crossover", 144), ("Compression", 64),
            ("Connection", 24), ("Large text", 18), ("Images", 24), ("Rapid copy", 18), ("Final check", 1),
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
    public void EachMethodActuallyRegeneratesTheSameTextOnBothPcs()
    {
        var local = ClipboardPlan.Create(null!);
        var remote = ClipboardPlan.Decode(ClipboardPlan.Full, 0, 0);
        foreach (var (phase, length, methods) in new[]
        {
            ("Capture", 16_000, 3), ("Crossover", 32_000, 2), ("Compression", 100_000, 4), ("Connection", 32_000, 2),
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
    public void QuickAndCustomPlansEncodeOnlyPermittedOptionsAndBounds()
    {
        var quick = ClipboardPlan.Create(ClipboardBattery.Plan());
        Assert.AreEqual(ClipboardPlan.Quick, quick.Kind);
        Assert.AreEqual(24, quick.Total);
        Assert.IsFalse(quick.Both);
        Assert.IsTrue(quick.Steps.All(s => s.Phase == "Quick"));
        CollectionAssert.AreEqual(quick.Steps, ClipboardPlan.Decode(quick.Kind, quick.Options, quick.Size).Steps);

        void Check(Step step, int repeats, int options)
        {
            var plan = ClipboardPlan.Create(Enumerable.Repeat(step, repeats).ToArray());
            Assert.AreEqual(ClipboardPlan.Custom, plan.Kind);
            Assert.AreEqual(repeats, plan.Total);
            Assert.IsFalse(plan.Both);
            Assert.AreEqual(options, plan.Options);
            Assert.AreEqual(step.Characters, plan.Size);
            var decoded = ClipboardPlan.Decode(ClipboardPlan.Custom, options, plan.Size);
            Assert.IsNotNull(decoded);
            CollectionAssert.AreEqual(plan.Steps, decoded.Steps);
            for (int i = 0; i < repeats; i++)
                Assert.AreEqual(step with { Repeat = i + 1, Group = i + 1 }, decoded.At(i));
        }
        Check(new Step(128, 0), 1, 1);
        Check(new Step(ClipboardSample.MaxCharacters, 2, "Background", "Optimal"), 24, 0x13218);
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
            (0, 0, 0), (4, 0, 0), (1, 1, 0), (2, 0, 128), (3, 0, 128), (3, 25, 128),
            (3, 1, 127), (3, 1, ClipboardSample.MaxCharacters + 1), (3, 0x701, 128),
            (3, 0x801, 128), (3, 0x4001, 128), (3, 0x20001, 128), (3, -1, 128),
            (3, 0x501, 800 * 450 - 1), (3, 0x2601, 1920 * 1080), (3, 0x10301, 640 * 360),
        })
            Assert.IsNull(ClipboardPlan.Decode(kind, options, size));

        foreach (Step[] steps in new Step[][]
        {
            [], [new(128), new(129)], Enumerable.Repeat(new Step(128), 25).ToArray(),
            [new(127)], [new(128, -1)], [new(128, 7)], [new(128, Route: "Unknown")],
            [new(128, Compression: "PNG")], [new(800 * 450, 5, Compression: "Fast")],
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
        ReplacementMs = 25.5, ReplacedState = "In flight",
        Details = new ClipboardCapture("Snapshot", 987654321, .001, .002, .003, .004, .005, .006,
            .007, .008, .009, .010, .011, .012),
    };

    [TestMethod]
    public void NumericResultsPreserveMicrosecondsAndLocalRecipeWithoutSendingAbsoluteTimeOrNames()
    {
        int[] expected =
        [
            12654, 2, 2, 9, 3, 8, 1, 125, 250, 4250, 2750, 1250, 375, 500, 3000, 2000, 1750, 625,
            29125, 875, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 25500, 1, 1, 0x1234,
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
            (6, -1), (6, 2), (18, -1), (33, -1), (33, 3), (34, 0), (34, 2), (35, 0x1235),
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
        string csv = ClipboardBattery.Csv([offline, image, Measured]);
        Assert.IsFalse(csv.Contains("PRIVATE-HOST"));
        Assert.IsFalse(csv.Contains("987654321"));
        using var parser = new TextFieldParser(new StringReader(csv));
        parser.SetDelimiters(",");
        var headers = parser.ReadFields()!;
        Assert.AreEqual(58, headers.Length);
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
        var png = Row();
        Assert.AreEqual("pixels", png["Unit"]);
        Assert.AreEqual("2073600", png["Size"]);
        Assert.AreEqual("", png["After capture to empty ms"]);
        var simulation = Row();
        Assert.AreEqual("bytes", simulation["Unit"]);
        Assert.AreEqual("Dropped, then recovered", simulation["Status"]);
        Assert.AreEqual("", simulation["Sample ID"]);
        Assert.AreEqual("", simulation["Ready ms"]);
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
