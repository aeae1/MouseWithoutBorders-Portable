// Licensed under the MIT license.
using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using static System.FormattableString;

namespace MouseWithoutBorders.Core;

// Both outputs use only measurements and known stage labels. The partner,
// local status, any exception text and paths never enter the copied report.
internal static class TransferReport
{
    private static readonly string Version =
        typeof(TransferReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
    private static readonly string[] Directions = ["A to B", "B to A"];

    private static bool Known(double n) => double.IsFinite(n) && n >= 0;
    private static string F(double n, string format = "0.##") =>
        Known(n) ? n.ToString(format, CultureInfo.InvariantCulture) : "-";
    private static string Direction(TransferTrial r) => r.Direction is "A to B" or "B to A" ? r.Direction : "?";
    private static string Mode(TransferTrial r) => r.Mode is "Idle" or "1.2.8" or "Fixed" or "Open" or "Adaptive" or "Disk" or "Small"
        ? r.Mode : "?";
    private static bool Complete(TransferView v) => !v.Running && v.Total > 0 && v.Total == v.Done &&
        v.Rows.Length == v.Total && v.Rows.Select(r => r.Step).Order().SequenceEqual(Enumerable.Range(1, v.Total));

    // Compare like with like. A same-direction idle measurement taken on a
    // different pass could make a congested run appear artificially good.
    internal static string Check(TransferTrial[] rows, TransferTrial r)
    {
        if (Direction(r) == "?" || Mode(r) == "?" || r.Pass is < 1 or > 2) return "unknown";
        if (!Known(r.Seconds) || r.Seconds == 0 || (r.Mode != "Idle" &&
            (!Known(r.Rate) || r.Rate == 0 || r.Bytes <= 0 || r.Chunks <= 0))) return "no data";
        var idle = rows.Where(t => t.Direction == r.Direction && t.Pass == r.Pass && t.Mode == "Idle").ToArray();
        if (idle.Length != 1) return "no baseline";
        var b = idle[0].Latency;
        var x = r.Latency;
        static string Quality(TransferLatency l)
        {
            if (l.Missed != 0 || l.Sent != l.Replies) return "TCP miss";
            if (l.Replies < 50 || !Known(l.P95) || !Known(l.P99) || l.P99 < l.P95 ||
                !Known(l.Max) || l.Max < l.P99 || !Known(l.QueuePeak)) return "sparse";
            if (l.QueuePeak >= 20) return "queue";
            if (l.Max >= 180) return "TCP spike";
            if (l.UdpSent != 0 || l.UdpMissed != 0 || l.UdpReplies != 0)
            {
                if (l.UdpMissed < 0 || (long)l.UdpReplies + l.UdpMissed != l.UdpSent ||
                    l.UdpMissed * 100L > l.UdpSent) return "UDP miss";
                if (l.UdpReplies < 50 || !Known(l.UdpP95) || !Known(l.UdpMax) || l.UdpMax < l.UdpP95)
                    return "UDP sparse";
                if (l.UdpMax >= 180) return "UDP spike";
            }
            return "";
        }
        var quality = Quality(x);
        if (quality.Length > 0) return quality;
        if (r.Mode == "Idle") return "ref";
        if (Quality(b).Length > 0 || !Known(idle[0].Seconds) || idle[0].Seconds == 0) return "bad baseline";
        if ((x.UdpSent > 0) != (b.UdpSent > 0)) return "UDP changed";
        if (x.P95 > b.P95 + 8) return "p95";
        if (x.P99 > b.P99 + 20) return "p99";
        if (x.UdpSent > 0 && x.UdpP95 > b.UdpP95 + 8) return "UDP p95";
        return "ok";
    }

    private static bool Paired(TransferTrial[] a) => a.Length == 2 && a[0].Pass == 1 && a[1].Pass == 2 &&
        (a[0].Latency.UdpSent > 0) == (a[1].Latency.UdpSent > 0);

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
        string detail = start > 0
            ? $"Fixed {F(pick.Cap)} passed twice. Slower run gave {F(pick.Rate)} MiB/s after limiting the estimate to its target."
            : "No repeated fixed rate qualified.";

        var current = rows.Where(r => r.Mode == "1.2.8").ToArray();
        var adaptive = rows.Where(r => r.Mode == "Adaptive").ToArray();
        string verdict;
        if (!Paired(current) || !Paired(adaptive) || current.Any(r => !Known(r.Rate) || r.Rate == 0 ||
            r.Chunks <= 0 || r.Bytes <= 0 || r.Latency.Replies < 50) ||
            (current[0].Latency.UdpSent > 0) != (adaptive[0].Latency.UdpSent > 0))
            verdict = "Adaptive comparison incomplete";
        else
        {
            bool safe = Qualified(adaptive);
            bool faster = adaptive.Zip(current).All(pair => pair.First.Rate > pair.Second.Rate * 1.05);
            verdict = !safe ? "Adaptive didn't qualify" : faster ? "Adaptive gained >5% twice" : "No consistent >5% gain";
            detail += $" 1.2.8 {Rates(current)} vs adaptive {Rates(adaptive)} MiB/s. " +
                $"Within limits on both passes, 1.2.8 {(Qualified(current) ? "yes" : "no")}, adaptive {(safe ? "yes" : "no")}.";
        }
        return ($"{direction}   {hint} · {verdict}", detail);

        static string Rates(TransferTrial[] group) => string.Join("/", group.Select(g => F(g.Rate)));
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
        if (complete && view.Full)
        {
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
        text.AppendLine("Test limits by pass vs idle in ms. TCP p95 +8, p99 +20, no misses, queue peak <20. UDP when present p95 +8, misses ≤1%. At least 50 replies and peaks <180 ms on each active path.");
        text.AppendLine("1.2.8 models continuous input. Fixed targets in MiB/s. Open is unpaced. Disk adds writes and flushes. Small uses 512 KiB chunks.");
        text.AppendLine("Step dir/pass mode | MiB/s MiB seconds | TCP replies/missed median/p95/p99/max jitter queue | UDP replies/missed median/p95/max | mouse events | gate");
        text.AppendLine("Totals after gate in ms cover pacing/send/ack/hash/write/flush (overlap). Adaptive low/end/high MiB/s and cuts/raises. Dash = unavailable.");
        text.AppendLine("Gap counts are 1.2.8 requests per 64 KiB at 4/12/30/100 ms, before smoothing. Pressure counts adaptive windows with sparse data/TCP delay or loss/queue/UDP issues (can overlap).");
        foreach (var r in view.Rows.OrderBy(r => r.Step))
        {
            var x = r.Latency;
            string direction = Direction(r) switch { "A to B" => "AB", "B to A" => "BA", _ => "?" };
            string label = r.Mode == "Fixed" ? "F" + F(r.Target) : Mode(r);
            string udp = x.UdpSent > 0 ? $"{x.UdpReplies}/{x.UdpMissed} {F(x.UdpMedian)}/{F(x.UdpP95)}/{F(x.UdpMax)}" : "-";
            string rate = r.Mode == "Idle" ? "-" : F(r.Rate);
            text.Append(Invariant($"{r.Step} {direction}/{r.Pass} {label} | {rate} {F(r.Bytes / 1048576d)} {F(r.Seconds)} | "));
            text.Append(Invariant($"{x.Replies}/{x.Missed} {F(x.Median)}/{F(x.P95)}/{F(x.P99)}/{F(x.Max)} {F(x.Jitter)} {F(x.QueuePeak)} | {udp} | {r.Mouse} | {Check(view.Rows, r)}"));
            if (r.Mode != "Idle")
                text.Append($" {F(r.WaitMs, "0")}/{F(r.SendMs, "0")}/{F(r.AckMs, "0")}/{F(r.HashMs, "0")}/{F(r.WriteMs, "0")}/{F(r.FlushMs, "0")}");
            if (r.Mode == "Adaptive")
                text.Append(Invariant($" {F(r.LowRate)}/{F(r.EndRate)}/{F(r.HighRate)} {r.Cuts}/{r.Raises} pressure {r.Blind}/{r.TcpPressure}/{r.QueuePressure}/{r.UdpPressure}"));
            if (r.Mode == "1.2.8")
                text.Append(Invariant($" gaps {r.Gap4}/{r.Gap12}/{r.Gap30}/{r.Gap100}"));
            text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    internal static string Csv(TransferView view)
    {
        static string N(double value) => Known(value) ? F(value, "0.######") : "";
        var text = new StringBuilder();
        text.AppendLine("Step,Direction,Pass,Mode,Target MiB/s,Seconds,Bytes,Measured MiB/s,Chunks,Chunk KiB,Mouse events,TCP sent,TCP replies,TCP missed,TCP median ms,TCP p95 ms,TCP p99 ms,TCP max ms,Jitter ms,Queue peak ms,UDP sent,UDP replies,UDP missed,UDP median ms,UDP p95 ms,UDP max ms,Wait ms,Send ms,Ack ms,Hash ms,Write ms,Flush ms,Low MiB/s,End MiB/s,High MiB/s,Cuts,Raises,Check,Gap 4 ms,Gap 12 ms,Gap 30 ms,Gap 100 ms,Sparse windows,TCP pressure,Queue pressure,UDP pressure");
        foreach (var r in view.Rows.OrderBy(r => r.Step))
        {
            var t = r.Latency;
            bool adaptive = r.Mode == "Adaptive";
            text.AppendLine(string.Join(",", r.Step, Direction(r), r.Pass, Mode(r), r.Mode == "Fixed" ? N(r.Target) : "",
                N(r.Seconds), r.Bytes, r.Mode == "Idle" ? "" : N(r.Rate), r.Chunks, r.ChunkKiB, r.Mouse,
                t.Sent, t.Replies, t.Missed, N(t.Median), N(t.P95), N(t.P99), N(t.Max), N(t.Jitter), N(t.QueuePeak),
                t.UdpSent, t.UdpReplies, t.UdpMissed, N(t.UdpMedian), N(t.UdpP95), N(t.UdpMax),
                N(r.WaitMs), N(r.SendMs), N(r.AckMs), N(r.HashMs), N(r.WriteMs), N(r.FlushMs),
                adaptive ? N(r.LowRate) : "", adaptive ? N(r.EndRate) : "", adaptive ? N(r.HighRate) : "",
                adaptive ? r.Cuts.ToString(CultureInfo.InvariantCulture) : "", adaptive ? r.Raises.ToString(CultureInfo.InvariantCulture) : "",
                Check(view.Rows, r), r.Gap4, r.Gap12, r.Gap30, r.Gap100,
                r.Blind, r.TcpPressure, r.QueuePressure, r.UdpPressure));
        }
        return text.ToString();
    }
}
