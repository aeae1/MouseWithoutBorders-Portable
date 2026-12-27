// Licensed under the MIT license.
using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using static System.FormattableString;

namespace MouseWithoutBorders.Core;

// Use measurements, known stage labels and adapter summaries. The partner
// name, local status, exception text and paths never enter the report.
internal static class TransferReport
{
    private static readonly string Version =
        typeof(TransferReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
    private static readonly string[] Directions = ["A to B", "B to A"];

    private static bool Known(double n) => double.IsFinite(n) && n >= 0;
    private static string F(double n, string format = "0.##") =>
        Known(n) ? n.ToString(format, CultureInfo.InvariantCulture) : "-";
    private static string Direction(TransferTrial r) => r.Direction is "A to B" or "B to A" ? r.Direction : "?";
    private static string Mode(TransferTrial r) => r.Mode is "Idle" or "1.2.8" or "Precise" or "Fixed" or "Open" or "Stream" or
        "Adaptive" or "Balanced" or "Latency" or "Switch 1.2.8" or "Switch Balanced" or "Switch Latency" or "Live"
        ? r.Mode : "?";
    private static bool Segment(TransferTrial r) => r.Mode is "Switch 1.2.8" or "Switch Balanced" or "Switch Latency" or "Live";
    private static bool Controlled(TransferTrial r) => r.Mode is "Adaptive" or "Balanced" or "Latency" or
        "Switch Balanced" or "Switch Latency" or "Live";
    private static TransferLatency Sample(TransferTrial r) => Segment(r) ? r.Active : r.Latency;
    private static double Speed(TransferTrial r) => !Segment(r) ? r.Rate :
        r.ActiveMs > 0 && r.ActiveBytes > 0 ? r.ActiveBytes * 1000d / 1048576 / r.ActiveMs : -1;
    private static bool Complete(TransferView v) => v.Succeeded && !v.Running && v.Total > 0 && v.Total == v.Done &&
        v.Rows.Length == v.Total && v.Rows.Select(r => r.Step).Order().SequenceEqual(Enumerable.Range(1, v.Total));

    private static string Quality(TransferLatency x, bool idle)
    {
        if (x.Missed != 0 || x.Sent != x.Replies) return "TCP miss";
        if (x.Replies < 50 || !Known(x.Median) || !Known(x.P95) || x.P95 < x.Median ||
            !Known(x.P99) || x.P99 < x.P95 || !Known(x.Max) || x.Max < x.P99 || !Known(x.QueuePeak)) return "sparse";
        if (x.QueuePeak >= 20) return "queue";
        if (x.Max >= 180) return "TCP spike";
        if (idle && (x.Median > 50 || x.P95 > 80 || x.P99 > 120)) return "busy idle";
        if (x.UdpSent == 0 && x.UdpMissed == 0 && x.UdpReplies == 0) return "";
        if (x.UdpMissed < 0 || (long)x.UdpReplies + x.UdpMissed != x.UdpSent ||
            x.UdpMissed * 100L > (idle ? 3L : 5L) * x.UdpSent) return "UDP miss";
        if (x.UdpReplies < 50 || !Known(x.UdpMedian) || !Known(x.UdpP95) || x.UdpP95 < x.UdpMedian ||
            !Known(x.UdpMax) || x.UdpMax < x.UdpP95) return "UDP sparse";
        if (x.UdpMax >= 180) return "UDP spike";
        if (idle && (x.UdpMedian > 50 || x.UdpP95 > 80)) return "busy idle";
        return "";
    }

    // Never use a future idle or silently skip a poor reference. Switch and
    // Live have an unpaced phase that must not inflate the active goodput.
    internal static string Check(TransferTrial[] rows, TransferTrial r)
    {
        if (Direction(r) == "?" || Mode(r) == "?" || r.Pass is < 1 or > 2) return "unknown";
        if (!Known(r.Seconds) || r.Seconds == 0) return "no data";
        if (r.Mode == "Stream") return "diagnostic";
        if (Segment(r) && r.Switches <= 0) return "no input";
        if (r.Mode != "Idle" && (!Known(Speed(r)) || Speed(r) == 0 || r.Bytes <= 0 || r.Chunks <= 0)) return "no data";
        var x = Sample(r);
        var quality = Quality(x, r.Mode == "Idle");
        if (quality.Length > 0) return quality;
        if (r.Mode == "Idle") return "ref";
        var idle = rows.Where(t => t.Direction == r.Direction && t.Pass == r.Pass &&
            t.Mode == "Idle" && t.Step < r.Step).MaxBy(t => t.Step);
        if (idle == null) return "no baseline";
        var b = idle.Latency;
        if (Quality(b, true).Length > 0 || !Known(idle.Seconds) || idle.Seconds == 0) return "bad baseline";
        if ((x.UdpSent > 0) != (b.UdpSent > 0)) return "UDP changed";
        if (x.Median > b.Median + 10) return "TCP median";
        if (x.P95 > Math.Max(32, b.P95 + 15)) return "TCP p95";
        if (x.P99 > Math.Max(65, b.P99 + 30)) return "TCP p99";
        if (x.UdpSent > 0)
        {
            if (x.UdpMissed > 1 && 100L * x.UdpMissed * b.UdpSent >
                (100L * b.UdpMissed + 2L * b.UdpSent) * x.UdpSent) return "UDP miss";
            if (x.UdpMedian > b.UdpMedian + 10) return "UDP median";
            if (x.UdpP95 > Math.Max(32, b.UdpP95 + 15)) return "UDP p95";
        }
        return "ok";
    }

    private static bool Paired(TransferTrial[] a) => a.Length == 2 && a[0].Pass == 1 && a[1].Pass == 2 &&
        (Sample(a[0]).UdpSent > 0) == (Sample(a[1]).UdpSent > 0);

    private static (string Line, string Detail) Analyze(TransferView v, string direction)
    {
        var rows = v.Rows.Where(r => r.Direction == direction).OrderBy(r => r.Pass).ToArray();
        bool Qualified(TransferTrial[] group) => Paired(group) && group.All(r => Check(rows, r) == "ok");

        // Require both repeats to clear the latency limits. Rank by the
        // slower repeat, and avoid higher caps with only a marginal gain.
        var candidates = rows.Where(r => r.Mode == "Fixed" && Known(r.Target) && r.Target > 0)
            .GroupBy(r => r.Target).Select(g => g.ToArray()).Where(Qualified)
            .Select(g => (Cap: g[0].Target, Rate: g.Min(r => Math.Min(r.Rate, r.Target)))).ToArray();
        double best = candidates.Length == 0 ? 0 : candidates.Max(c => c.Rate);
        var pick = candidates.Where(c => c.Rate >= .95 * best).OrderBy(c => c.Cap).FirstOrDefault();
        double start = Math.Floor(8 * pick.Rate) / 10;
        string hint = start > 0 ? $"Estimated start {F(start)} MiB/s" : "No supported start rate";
        var detail = new StringBuilder(start > 0 ? $"Fixed {F(pick.Cap)} passed twice." : "No repeated fixed rate qualified.");
        var current = rows.Where(r => r.Mode == "1.2.8").ToArray();
        bool comparable = Qualified(current);
        string winner = null;
        double bestRate = 0;
        foreach (string mode in new[] { "1.2.8", "Precise", "Adaptive", "Balanced", "Latency",
            "Switch 1.2.8", "Switch Balanced", "Switch Latency" })
        {
            var pair = rows.Where(r => r.Mode == mode).ToArray();
            if (!Paired(pair))
            {
                detail.Append($" {mode} incomplete.");
                continue;
            }
            var a = pair[0];
            var b = pair[1];
            bool pass = Qualified(pair);
            bool gain = comparable && pass && !Segment(a) && (Sample(current[0]).UdpSent > 0) == (Sample(a).UdpSent > 0) &&
                pair.Zip(current).All(t => t.First.Rate > 1.05 * t.Second.Rate);
            detail.Append($" {mode} {F(Speed(a))}/{F(Speed(b))} @ {F(Sample(a).P95, "0.#")}/{F(Sample(b).P95, "0.#")} " +
                (gain ? "gain." : pass ? "ok." : "flag."));
            if (gain && Math.Min(a.Rate, b.Rate) > bestRate)
            {
                winner = mode;
                bestRate = Math.Min(a.Rate, b.Rate);
            }
        }
        string verdict = winner != null ? $"{winner} gained >5% twice" :
            !comparable ? "1.2.8 comparison uncertain" : "No confirmed >5% gain";
        return ($"{direction}   {hint} · {verdict}", detail.ToString());
    }

    internal static string Summary(TransferView view)
    {
        if (view.Running) return "Collecting transfer rates and input-channel round trips…";
        if (!Complete(view)) return view.Rows.Length == 0 ? "" : "Incomplete run. No rate recommendation.";
        if (!view.Full) return "Quick test complete. Run the full test for a repeated comparison.";
        return string.Join(Environment.NewLine, Directions.Select(d => Analyze(view, d).Line));
    }

    internal static string Build(TransferView view)
    {
        bool complete = Complete(view);
        var text = new StringBuilder();
        text.AppendLine($"MWB {Version} transfer tests · {(view.Full ? "Full" : "Quick")} · {(complete ? "Complete" : "Partial")} {view.Done}/{view.Total}");
        text.AppendLine("PC A started. Input probes measure network round trips including queuing. Display delay is unmeasured. No settings changed.");
        void Adapter(string side, string start, string end)
        {
            if (!string.IsNullOrWhiteSpace(start)) text.AppendLine($"PC {side} adapter · {start}");
            if (!string.IsNullOrWhiteSpace(end) && start != end) text.AppendLine($"PC {side} ending rates · {end}");
        }
        Adapter("A", view.AdapterA?.Summary(), view.EndA?.Summary());
        Adapter("B", view.AdapterB?.Summary(), view.EndB?.Summary());
        if (complete && view.Full)
        {
            text.AppendLine("Pass 1/2 MiB/s @ TCP p95 ms. Gain = >5% faster than 1.2.8 twice with both modes within limits. Summary ranks gains by the slower pass.");
            foreach (string d in Directions)
            {
                var result = Analyze(view, d);
                text.AppendLine(result.Line);
                text.AppendLine(result.Detail);
            }
            text.AppendLine("Start estimate = 80% of slower pass, rounded down to 0.1 MiB/s. Lowest qualifying cap within 5% of best.");
        }
        else text.AppendLine(Summary(view));
        if (view.Rows.Length == 0) return text.ToString().TrimEnd();
        text.AppendLine("Stream measures unpaced encrypted memory throughput with one final receipt, no per-block hashes or receipts.");
        text.AppendLine("Most recent idle in same direction/pass. TCP and available UDP need 50 replies, median ≤idle+10, p95 ≤max(32,idle+15), peaks <180 ms.");
        text.AppendLine("TCP p99 ≤max(65,idle+30), queue <20, no misses. UDP loss ≤3% idle, ≤2 percentage points above idle under load or one miss, ≤5% total.");
        text.AppendLine("Step direction/pass mode | MiB/s MiB sec | TCP replies/misses median/p95/p99/max queue | UDP replies/misses median/p95/max | mouse events, check. Times in ms. Dash = unavailable.");
        text.AppendLine("Switch and Live show active only. Live needs real input and is unranked. S = starts/worst reaction/first-second TCP p95/max/UDP p95. F = fixed cap.");
        text.AppendLine("Whole-stage totals T = wait/send/ack/hash, R = requested wait, H = high-resolution timer, G = gap counts 4/12/30/100 ms. C = low/end/high MiB/s cuts/raises/emergency sparse/TCP/queue/UDP counts.");
        foreach (var r in view.Rows.OrderBy(r => r.Step))
        {
            var x = Sample(r);
            string direction = Direction(r) switch { "A to B" => "AB", "B to A" => "BA", _ => "?" };
            string label = r.Mode == "Fixed" ? "F" + F(r.Target) : Mode(r);
            static string T(double n) => F(n, "0.#");
            string udp = x.UdpSent > 0 ? $"{x.UdpReplies}/{x.UdpMissed} {T(x.UdpMedian)}/{T(x.UdpP95)}/{T(x.UdpMax)}" : "-";
            string rate = r.Mode == "Idle" ? "-" : F(Speed(r));
            double bytes = Segment(r) ? r.ActiveBytes : r.Bytes;
            double seconds = Segment(r) ? r.ActiveMs / 1000 : r.Seconds;
            text.Append(Invariant($"{r.Step} {direction}/{r.Pass} {label} | {rate} {T(bytes / 1048576)} {F(seconds)} | "));
            text.Append(Invariant($"{x.Replies}/{x.Missed} {T(x.Median)}/{T(x.P95)}/{T(x.P99)}/{T(x.Max)} {T(x.QueuePeak)} | {udp} | {r.Mouse} {Check(view.Rows, r)}"));
            if (Segment(r))
                text.Append(Invariant($" S{r.Switches}/{T(r.ReactMs)}/{T(r.Onset.P95)}/{T(r.Onset.Max)}/{T(r.Onset.UdpP95)}"));
            if (r.Mode != "Idle")
                text.Append($" T{F(r.WaitMs, "0")}/{F(r.SendMs, "0")}/{F(r.AckMs, "0")}/{F(r.HashMs, "0")}");
            if (r.Mode is "1.2.8" or "Switch 1.2.8" or "Precise")
                text.Append(Invariant($" R{F(r.RequestedMs, "0")} G{r.Gap4}/{r.Gap12}/{r.Gap30}/{r.Gap100}"));
            if (r.HighResolution) text.Append(" H");
            if (Controlled(r))
                text.Append(Invariant($" C{T(r.LowRate)}/{T(r.EndRate)}/{T(r.HighRate)} {r.Cuts}/{r.Raises}/{r.Emergency} {r.Blind}/{r.TcpPressure}/{r.QueuePressure}/{r.UdpPressure}"));
            text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    internal static string Csv(TransferView view)
    {
        static string N(double value) => Known(value) ? F(value, "0.######") : "";
        var text = new StringBuilder();
        static string Samples(TransferLatency t) => string.Join(",", t.Sent, t.Replies, t.Missed,
            N(t.Median), N(t.P95), N(t.P99), N(t.Max), N(t.Jitter), N(t.QueuePeak), t.UdpSent, t.UdpReplies,
            t.UdpMissed, N(t.UdpMedian), N(t.UdpP95), N(t.UdpMax));
        const string fields = "TCP sent,TCP replies,TCP missed,TCP median ms,TCP p95 ms,TCP p99 ms,TCP max ms,Jitter ms,Queue peak ms,UDP sent,UDP replies,UDP missed,UDP median ms,UDP p95 ms,UDP max ms";
        static string Prefix(string name) => string.Join(",", fields.Split(',').Select(f => name + " " + f));
        text.AppendLine("Step,Direction,Pass,Mode,Target MiB/s,Seconds,Bytes,Measured MiB/s,Chunks,Chunk KiB,Mouse events," + fields + ",Wait ms,Send ms,Ack ms,Hash ms,Write ms,Flush ms,Low MiB/s,End MiB/s,High MiB/s,Cuts,Raises,Check,Gap 4 ms,Gap 12 ms,Gap 30 ms,Gap 100 ms,Sparse windows,TCP pressure,Queue pressure,UDP pressure," +
            "High resolution,Emergency,Requested ms,Switches,Active ms,Active bytes,Active MiB/s,React ms," + Prefix("Active") + "," + Prefix("Onset"));
        foreach (var r in view.Rows.OrderBy(r => r.Step))
        {
            var t = r.Latency;
            bool adaptive = Controlled(r);
            text.AppendLine(string.Join(",", r.Step, Direction(r), r.Pass, Mode(r), r.Mode == "Fixed" ? N(r.Target) : "",
                N(r.Seconds), r.Bytes, r.Mode == "Idle" ? "" : N(r.Rate), r.Chunks, r.ChunkKiB, r.Mouse,
                Samples(t),
                N(r.WaitMs), N(r.SendMs), N(r.AckMs), N(r.HashMs), N(r.WriteMs), N(r.FlushMs),
                adaptive ? N(r.LowRate) : "", adaptive ? N(r.EndRate) : "", adaptive ? N(r.HighRate) : "",
                adaptive ? r.Cuts.ToString(CultureInfo.InvariantCulture) : "", adaptive ? r.Raises.ToString(CultureInfo.InvariantCulture) : "",
                Check(view.Rows, r), r.Gap4, r.Gap12, r.Gap30, r.Gap100,
                r.Blind, r.TcpPressure, r.QueuePressure, r.UdpPressure,
                r.HighResolution, r.Emergency, N(r.RequestedMs), r.Switches, N(r.ActiveMs), r.ActiveBytes,
                Segment(r) ? N(Speed(r)) : "", N(r.ReactMs), Samples(r.Active), Samples(r.Onset)));
        }
        return text.ToString();
    }
}
