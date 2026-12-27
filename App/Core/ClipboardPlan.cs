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
    internal const int Full = 1, Quick = 2, Custom = 3;
    internal readonly Step[] Steps;
    internal readonly int Kind;
    internal readonly int Options, Size;
    internal bool Both => Kind == Full;
    internal int Transfers => Steps.Length * (Both ? 2 : 1);
    internal int Total => Transfers + (Both ? 2 * ClipboardStress.Count : 0);
    internal bool Reverse(int index) => index >= Steps.Length;
    internal Step At(int index) => Steps[index % Steps.Length];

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
        if (steps.Length is < 1 or > 24 || steps.Any(s => s != steps[0]))
            throw new ArgumentException("Unsupported custom test.");
        var first = steps[0];
        int route = Array.IndexOf(ClipboardBattery.Routes, first.Route);
        if (route < 0 || first.Pattern is < 0 or > 6 ||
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
        if (kind is Full or Quick && options == 0 && size == 0)
            return kind == Full ? Create(null) : QuickPlan();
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
        foreach (int pattern in new[] { 3, 5, 4, 6 })
        {
            Step image = ClipboardBattery.Picture(pattern);
            Compare("Images", 3, image with { Route = pattern == 3 ? "Inline" : "Background" },
                image with { Route = "Persistent" });
        }
        foreach (int delay in new[] { 0, 25, 75 })
            Compare("Rapid copy", 3, new Step(128, Route: "Inline", ReplaceMs: delay),
                new Step(128, Route: "Persistent", ReplaceMs: delay));
        Compare("Final check", 1, new Step(128));
        return list.ToArray();
    }
}
