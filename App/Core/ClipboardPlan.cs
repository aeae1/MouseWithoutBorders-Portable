// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using Step = MouseWithoutBorders.Core.ClipboardBattery.Step;

namespace MouseWithoutBorders.Core;

// This is a versioned recipe. Both PCs independently construct the same samples.
// Each group shares a seed (including its clipboard markers) across methods and
// directions. The independent transfer ID is what rejects stale acknowledgements.
internal sealed class ClipboardPlan
{
    internal const int Full = 1, Quick = 2, Custom = 3, Robust = 4, Endure = 5, All = 6, Images = 7, ClearTiming = 8;
    internal const int ImagePairs = 12;
    private const int RobustCount = 192 + ImagePairs * 2, EnduranceCount = 10_000;
    private const int ClearRepeats = 5, ClearPerDirection = 1 + 2 * ClearRepeats * 4;
    internal readonly Step[] Steps;
    internal readonly int Kind;
    internal readonly int Options, Size;
    internal bool Both => Kind is Full or Robust or Endure or All or Images or ClearTiming;
    internal bool Simulations => Kind is Full or Robust or All;
    // Restart timing runs from setup so each measured copy has the intended predecessor.
    internal bool Checkpointed => Both && Kind != ClearTiming;
    internal int Transfers => Kind == Full ? 2 * Steps.Length : Steps.Length;
    internal int Total => Transfers + (Simulations ? 2 * ClipboardStress.Count : 0);
    internal Step At(int index) => Steps[index % Steps.Length];

    internal bool Reverse(int index)
    {
        // Everything contains the full schedule expanded in playback order.
        // Each later phase keeps the same direction as its standalone run.
        if (Kind == Full) return index >= Steps.Length;
        if (Kind == ClearTiming) return index >= ClearPerDirection;
        if (Kind == All)
        {
            int performance = Steps.Length - RobustCount - EnduranceCount;
            if (index < performance) return index >= performance / 2;
            index -= performance;
            if (index >= RobustCount) return ReverseEndurance(index - RobustCount);
        }
        if (Kind == Endure) return ReverseEndurance(index);
        return (Kind is Robust or All or Images) && (index & 1) != 0;
    }

    // Each pair gets one turn from each PC, with a varying first sender.
    // An interrupted run can reconstruct the direction at any specific step.
    private static bool ReverseEndurance(int index) =>
        ((index & 1) != 0) ^ ((Word(index / 2) & 0x100) != 0);

    private ClipboardPlan(Step[] steps, int kind, int options = 0, int size = 0)
    {
        Steps = steps;
        Kind = kind;
        Options = options;
        Size = size;
    }

    internal static ClipboardPlan Create(Step[] steps)
    {
        if (steps == null) return new(Thorough(), Full);
        if (steps.SequenceEqual(ClipboardBattery.Plan())) return QuickPlan();
        if (steps.Length > 24)
        {
            // Accept a complete, locally defined recipe only. Callers cannot
            // send arbitrary step lists or unbounded counts to another PC.
            int kind = steps.Length switch
            {
                2 * ClearPerDirection => ClearTiming,
                RobustCount => Robust,
                EnduranceCount => Endure,
                > EnduranceCount => All,
                _ => 0,
            };
            var preset = Decode(kind, 0, 0);
            if (preset != null && preset.Steps.SequenceEqual(steps)) return preset;
            throw new ArgumentException("Unknown test schedule.");
        }
        var images = ImageChecks();
        if (steps.SequenceEqual(images)) return new(images, Images);
        if (steps.Length == 0 || steps.Any(s => s != steps[0]))
            throw new ArgumentException("Unsupported custom test.");
        var first = steps[0];
        int route = Array.IndexOf(ClipboardBattery.Routes, first.Route);
        if (route < 0 || first.Unicode || first.SplitCapture || first.Pattern is < 0 or > 6 ||
            first.Compression is not ("Fast" or "Optimal" or "PNG") ||
            ((first.Pattern >= 3) != (first.Compression == "PNG")))
            throw new ArgumentException("Unsupported custom settings.");
        int options = steps.Length | first.Pattern << 8 | route << 12 |
            (first.Compression == "Optimal" ? 1 << 16 : 0);
        return Decode(Custom, options, first.Characters) ?? throw new ArgumentException("Invalid sample size.");
    }

    private static ClipboardPlan QuickPlan() => new(ClipboardBattery.Plan()
        .Select((s,i) => s with { Phase = "Quick", Group = i + 1 }).ToArray(), Quick);

    // Accept bounded, enumerated settings only. No remote text, paths or commands.
    internal static ClipboardPlan Decode(int kind, int options, int size)
    {
        if (options == 0 && size == 0)
            return kind switch
            {
                Full => Create(null),
                Quick => QuickPlan(),
                Robust => new(Robustness(), Robust),
                Endure => new(Endurance(), Endure),
                All => new(Everything(), All),
                Images => new(ImageChecks(), Images),
                ClearTiming => new(ClearChecks(), ClearTiming),
                _ => null,
            };
        if (kind != Custom || (options & ~0x137FF) != 0) return null;
        int n = options & 255, pattern = (options >> 8) & 7;
        if (n is < 1 or > 24 || pattern > 6 || size < ClipboardSample.MinCharacters ||
            size > ClipboardSample.MaxCharacters) return null;
        string route = ClipboardBattery.Routes[(options >> 12) & 3];
        if (pattern >= 3 && (ClipboardBattery.Picture(pattern).Characters != size ||
            route != "Auto" || (options & 0x10000) != 0)) return null;
        string compression = pattern >= 3 ? "PNG" : (options & 0x10000) != 0 ? "Optimal" : "Fast";
        return new(Enumerable.Range(1, n).Select(i => new Step(size, pattern, route, compression,
            Repeat: i, Group: i)).ToArray(), Custom, options, size);
    }

    internal static int SampleId(int session, int group) =>
        1 + (int)((unchecked((uint)session + (uint)group * 2654435761u)) & 0x1FFFFFFFu);
    internal static int RowId(int session, int index) =>
        0x40000000 | (unchecked(session * 4099 + index) & 0x3FFFFFFF);

    internal static Step[] Thorough()
    {
        var list = new List<Step>();
        int group = 0;
        // Rotate order so one route does not always get the first (cold) attempt.
        void Compare(string phase, int repeats, params Step[] choices)
        {
            for (int r = 0; r < repeats; r++)
            {
                group++;
                for (int k = 0; k < choices.Length; k++)
                {
                    var s = choices[(k + r) % choices.Length];
                    list.Add(s with { Group = group, Phase = phase, Repeat = r + 1 });
                }
            }
        }
        Compare("Warmup", 2, new Step(128), new Step(16_000, Route: "Persistent"));
        foreach (int size in new[] { 128, 16_000, 100_000, 1_000_000 })
        {
            int pattern = size == 100_000 ? 0 : 1;
            var s = new Step(size, pattern, size >= 1_000_000 ? "Persistent" : "Inline");
            Compare("Capture", 6, s, s with { Mode = "Snapshot" }, s with { Mode = "Deferred" });
        }

        // About 45k random characters pack to 64 KiB on the target runtime.
        foreach (int size in new[] { 128, 4_000, 16_000, 32_000, 44_000, 46_000, 64_000,
            100_000, 256_000, 500_000, 1_000_000, 2_000_000 })
            Compare("Crossover", 6, new Step(size, Route: "Inline"), new Step(size, Route: "Persistent"));

        foreach (var (size, pattern) in new[] { (100_000, 1), (1_000_000, 0), (1_000_000, 1), (1_000_000, 2) })
            Compare("Compression", 4, new Step(size, pattern, "Inline"), new Step(size, pattern, "Persistent"),
                new Step(size, pattern, "Inline", "Optimal"), new Step(size, pattern, "Persistent", "Optimal"));
        foreach (int size in new[] { 32_000, 256_000, 1_000_000 })
            Compare("Connection", 4, new Step(size, Route: "Background"), new Step(size, Route: "Persistent"));
        foreach (int size in new[] { 2_000_000, 4_000_000, 8_000_000 })
            Compare("Large text", 3, new Step(size, Route: "Persistent"), new Step(size, Route: "Persistent", Compression: "Optimal"));
        // Images keep their normal limits. 1080p and smaller only, never screen captures.
        foreach (var (first, second) in ImageRoutes())
            Compare("Images", 3, first, second);
        foreach (int delay in new[] { 0, 25, 75 })
            Compare("Rapid copy", 3, new Step(128, Route: "Inline", ReplaceMs: delay),
                new Step(128, Route: "Persistent", ReplaceMs: delay));
        Compare("Final check", 1, new Step(128));

        // Keep the first 369 steps in their original positions for comparison
        // with clipboard.3. These pairs differ only in how the reader runs.
        foreach (int size in new[] { 128, 16_000, 100_000, 1_000_000 })
        {
            var s = new Step(size, size == 100_000 ? 0 : 1, size >= 1_000_000 ? "Persistent" : "Inline");
            Compare("Unmarked", 6, s, s with { Mode = "Queued" });
        }
        return list.ToArray();
    }

    private static IEnumerable<(Step First, Step Second)> ImageRoutes()
    {
        foreach (int pattern in new[] { 3, 5, 4, 6 })
        {
            Step image = ClipboardBattery.Picture(pattern);
            yield return (image with { Route = pattern == 3 ? "Inline" : "Background" },
                image with { Route = "Persistent" });
        }
    }

    // One pass through the same images as Full, in both directions per route.
    internal static Step[] ImageChecks()
    {
        var steps = new List<Step>();
        foreach (var (first, second) in ImageRoutes())
        {
            foreach (var image in new[] { first, second })
            {
                var sample = image with { Phase = "Images", Group = 3_000 + image.Pattern };
                steps.Add(sample);
                steps.Add(sample);
            }
        }
        return steps.ToArray();
    }

    internal static Step[] ClearChecks()
    {
        // Start and end each cycle with a small clipboard. Each of the four
        // old/new sizes occurs once, including large followed by large.
        int[] sizes = [128, 8_000_000, 8_000_000, 128];
        var steps = new List<Step>(2 * ClearPerDirection);
        for (int direction = 0; direction < 2; ++direction)
        {
            int firstGroup = 4_000 + direction * (1 + ClearRepeats * sizes.Length);
            steps.Add(new(128, Phase: "Clear setup", Group: firstGroup, Mode: "Queued"));
            for (int repeat = 0; repeat < ClearRepeats; ++repeat)
            {
                // Compare identical samples and alternate which helper goes
                // first. Reverse that order on the other PC for balance.
                for (int pass = 0; pass < 2; ++pass)
                {
                    bool split = (direction + repeat + pass) % 2 == 0;
                    for (int i = 0; i < sizes.Length; ++i)
                        steps.Add(new(sizes[i], Phase: "Clear timing", Repeat: repeat + 1,
                            Group: firstGroup + 1 + repeat * sizes.Length + i, Mode: "Queued", SplitCapture: split));
                }
            }
        }
        return steps.ToArray();
    }

    internal static Step[] Robustness()
    {
        var steps = new List<Step>(RobustCount);
        for (int round = 0; round < 4; round++)
        {
            void Pair(Step step)
            {
                // Return the same sample immediately in the opposite direction.
                // Change which sample gets an unmarked queued read each round.
                int pair = steps.Count / 2;
                var sample = step with
                {
                    Repeat = round + 1, Group = 1_000 + pair,
                    Mode = (pair + round) % 3 == 0 ? "Queued" : "Classic",
                };
                steps.Add(sample);
                steps.Add(sample);
            }

            Pair(new(128, Phase: "Alternating"));
            Pair(new(16_000, 0, Phase: "Alternating"));
            Pair(new(32_000, 2, Phase: "Alternating"));
            Pair(new(129, Phase: "Alternating"));
            foreach (int n in new[] { 128, 2_049, 44_000, 65_537 })
                Pair(new(n, Phase: "Unicode", Unicode: true));

            // The packed size depends on the sample seed and runtime.
            // Exercise automatic routing on both sides of the 64 KiB cutoff.
            foreach (int n in new[] { 44_000, 44_900, 44_999, 45_000, 45_100, 46_000 })
                Pair(new(n, Phase: "Boundary"));

            foreach (int delay in new[] { 0, 5, 25, 75 })
                Pair(new(128, Route: (round & 1) == 0 ? "Inline" : "Persistent",
                    Phase: "Burst", ReplaceMs: delay));

            foreach (int size in new[] { 1_000_000, 2_000_000 })
            {
                Pair(new(size, Route: "Inline", Phase: "Robustness"));
                Pair(new(size, Route: "Persistent", Phase: "Robustness"));
            }
            Pair(new(7_999_999, 2, Phase: "Robustness"));
            Pair(new(8_000_000, round == 0 ? 1 : 0, "Persistent", Phase: "Robustness"));
        }
        // Consecutive opaque 1080p frames on both PCs. Do not sample the screen.
        for (int i = 0; i < ImagePairs; ++i)
        {
            var frame = ClipboardBattery.Picture(6) with
            {
                Phase = "Image stress", Group = 2_000 + i, Repeat = i + 1,
            };
            steps.Add(frame);
            steps.Add(frame);
        }
        return steps.ToArray();
    }

    // Fixed integer mixing keeps the schedule independent of runtime random
    // implementations. Sample contents still vary with the session seed.
    private static uint Word(int index)
    {
        uint value = unchecked(0xA341316Cu + (uint)index * 2654435761u);
        value ^= value << 13;
        value ^= value >> 17;
        return value ^ (value << 5);
    }

    internal static Step[] Endurance()
    {
        var steps = new Step[EnduranceCount];
        for (int i = 0; i < steps.Length; i++)
        {
            uint word = Word(i);
            Step sample;
            if (i % 509 == 508)
                sample = ClipboardBattery.Picture((word & 1) == 0 ? 3 : 5) with { Phase = "Endurance" };
            else if (i % 503 == 502)
                sample = new(128, Route: (word & 1) == 0 ? "Inline" : "Persistent", Phase: "Burst",
                    ReplaceMs: (int)(word % 26));
            else
            {
                int size = (word & 127) switch
                {
                    < 72 => 128 + (int)((word >> 8) % 1_024),
                    < 110 => 1_280 + (int)((word >> 8) % 4_096),
                    < 124 => 6_000 + (int)((word >> 8) % 8_192),
                    _ => 44_000 + (int)((word >> 8) % 2_001),
                };
                if (i % 1_009 == 508) size = 1_000_000;
                bool unicode = word % 13 == 0;
                int pattern = unicode ? 1 : ((word >> 24) % 5) switch { 0 => 0, 1 => 2, _ => 1 };
                sample = new(size, pattern, Compression: (word & 0x100000) == 0 ? "Fast" : "Optimal",
                    Phase: unicode ? "Unicode" : "Endurance", Unicode: unicode,
                    Mode: (word & 0x400000) == 0 ? "Classic" : "Queued");
            }
            // Keep primary, burst precursor and other recipe IDs disjoint.
            steps[i] = sample with { Group = 30_000 + i };
        }
        return steps;
    }

    internal static Step[] Everything()
    {
        var full = Thorough();
        return [.. full, .. full, .. Robustness(), .. Endurance()];
    }
}
