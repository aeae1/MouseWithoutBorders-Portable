// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using static System.FormattableString;

namespace MouseWithoutBorders.Core;

// Build the short, shareable report solely from test measurements. Never
// interpolate a raw status, exception, clipboard value, host name or path.
internal static class ClipboardReport
{
    internal const int MaxLength = 12_000;
    private static readonly string Version =
        typeof(ClipboardReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
    private static readonly Dictionary<string, string> Scenarios = Enumerable.Range(0, ClipboardStress.Count)
        .Select(i => ClipboardStress.Unpack(i, 0, 0)).ToDictionary(s => s.Scenario, s => s.Outcome, StringComparer.Ordinal);

    // The tester stores newest first, including unfinished attempts. A ready
    // acknowledgement without verification does not count as a good transfer.
    internal static string Format(ClipboardTrial[] rows, string status, int completed, int total)
    {
        var report = new StringBuilder();
        var copies = rows.Where(r => r.Pattern != 7).ToArray();
        var simulations = rows.Where(r => r.Pattern == 7).ToArray();
        bool partial = total > 0 && completed < total;
        bool current = status == ClipboardRun.Status && completed == ClipboardRun.Progress && total == ClipboardRun.Maximum;
        // A failed handshake can leave a previous run's counters and rows in
        // the window. Keep the latest stop visible even for a full counter.
        string stop = current ? ClipboardRun.StopDetail : "";
        bool interrupted = !string.IsNullOrEmpty(stop);
        string source = current && (!interrupted || partial) ? ClipboardRun.Role : "";
        string role = source is "A" or "B" ? $" Copied on PC {source}." : "";
        bool issues = copies.Any(r => !Verified(r)) || simulations.Any(r => r.Status != "Passed");
        string state = partial ? "Partial" : interrupted ? "Stopped. Retained progress" :
            total <= 0 ? "History" : issues ? "Finished with issues" : "Complete";
        report.AppendLine($"MWB {Version} clipboard tests");
        report.AppendLine(Invariant($"{state} {completed}/{total} steps. {rows.Length} saved rows. PC A started the run.{role}"));
        if (partial || interrupted || (rows.Length == 0 && !string.IsNullOrWhiteSpace(status)))
        {
            // StopDetail is made from local stage labels and step counts only.
            if (partial) report.Append(Invariant($"Next unconfirmed step {completed + 1}. "));
            report.AppendLine(interrupted && stop.Length <= 240 ? stop : StopReason(status));
        }
        if (rows.Length == 0) return report.ToString().TrimEnd();

        foreach (var g in copies.GroupBy(r => Direction(r.Direction)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            int pass = g.Count(Verified), failed = g.Count(Failed);
            report.Append(Invariant($"{g.Key}  {pass} verified, {failed} failed, {g.Count() - pass - failed} unverified."));
            var ready = g.Where(t => t.Phase == "Clear timing" ? MeasuredClear(t) :
                t.Phase != "Clear setup" && Verified(t)).Select(t => t.Milliseconds).Order().ToArray();
            if (ready.Length > 0)
                report.Append($" Ready ms median {Typical(Median(ready))}, p95 {Typical(P95(ready))}, max {Typical(ready[^1])}.");
            // Count retry work even if the final readback failed. One row can
            // have retries at both stages, possibly more than once at each.
            report.Append(Invariant($" Retries (total/affected rows) write {g.Sum(t => (long)t.WriteRetries)}/{g.Count(t => t.WriteRetries > 0)}, verify {g.Sum(t => (long)t.VerifyRetries)}/{g.Count(t => t.VerifyRetries > 0)}."));
            report.Append(Invariant($" Capture retries {g.Sum(t => (long)t.CaptureRetries)}/{g.Count(t => t.CaptureRetries > 0)}."));
            var clears = g.Where(t => t.Phase == "Clear timing" && t.ClearRetries >= 0).ToArray();
            if (clears.Length > 0)
                report.Append(Invariant($" Clear retries {clears.Sum(t => (long)t.ClearRetries)}/{clears.Count(t => t.ClearRetries > 0)}."));
            var memory = g.Select(t => t.MemoryMiB).Where(m => m >= 0).ToArray();
            if (memory.Length > 0)
                report.Append(Invariant($" Sender working set (MiB) first {memory[^1]}, last {memory[0]}, peak {memory.Max()}."));
            report.AppendLine();
            var frames = g.Where(t => t.Phase == "Image stress").ToArray();
            if (frames.Length > 0)
            {
                report.Append(Invariant($"  Generated 1080p images {frames.Count(Verified)}/{frames.Length} verified."));
                var objects = frames.Select(t => t.GdiCount).Where(n => n >= 0).ToArray();
                if (objects.Length > 1)
                {
                    int change = objects[0] - objects[^1];
                    report.Append(Invariant($" Sender GDI objects first {objects[^1]}, last {objects[0]}, change {change}, peak {objects.Max()}."));
                    // Includes all process windows. Flag a sustained increase for
                    // review, but do not call it a leak on this evidence alone.
                    if (objects.Length >= 6 && change >= objects.Length)
                        report.Append(" Check image resource growth.");
                }
                report.AppendLine();
            }
            var replacements = g.Where(t => t.ReplaceAfterMs >= 0).ToArray();
            if (replacements.Length > 0)
            {
                int early = replacements.Count(t => t.ReplacedState == "Before empty");
                int active = replacements.Count(t => t.ReplacedState == "In flight");
                int late = replacements.Count(t => t.ReplacedState == "Already ready");
                report.AppendLine(Invariant($"  Replacements {replacements.Count(Verified)}/{replacements.Length} verified. Before empty {early}, in flight {active}, already ready {late}."));
                bool stale = replacements.Any(t => t.FailureCode is ClipboardIssue.Mismatch or ClipboardIssue.WrongReadId);
                string result = stale ? "FAIL" : replacements.All(Verified) ? "PASS" : "Incomplete";
                report.AppendLine($"  Stale text check after 150 ms  {result}");
            }
        }
        foreach (var g in simulations.GroupBy(r => Direction(r.Direction)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            int pass = g.Count(t => t.Status == "Passed");
            report.AppendLine(Invariant($"{g.Key} simulations  {pass}/{g.Count()} passed, {g.Count() - pass} failed."));
            var replay = g.Where(t => t.Phase is "Delayed clear and replay" or "Copy after remote clear" or
                "Simultaneous copies" or "Oversize clear and replay" or "Abort after clear").ToArray();
            if (replay.Length == 5)
                report.AppendLine($"  Ordering and stale replay simulations  {(replay.All(t => t.Status == "Passed") ? "PASS" : "FAIL")}");
        }
        foreach (var t in simulations.Where(t => t.Status != "Passed").Take(6))
        {
            string scenario = t.Phase != null && Scenarios.ContainsKey(t.Phase) ? t.Phase : "Unknown scenario";
            report.AppendLine(Invariant($"#{t.Row} {Direction(t.Direction)} failed  {scenario}, {t.Characters} bytes, {Ms(t.SimulationMs)} ms"));
        }
        if (copies.Length == 0) return report.ToString().TrimEnd();

        var errors = copies.Where(Failed).GroupBy(Outcome).OrderByDescending(g => g.Count()).Take(5);
        foreach (var g in errors)
            report.AppendLine(Invariant($"Failure count {g.Count()}  {g.Key}"));
        report.AppendLine("Latest transfer and recent issues (ms)");
        foreach (var t in copies.Where((r, i) => i == 0 || !Verified(r)).Take(3))
        {
            report.AppendLine(Invariant($"#{t.Row} {Direction(t.Direction)} {Label(t, false)} repeat {t.Repeat}  {t.PackedBytes} bytes  {Outcome(t)}"));
            report.AppendLine($"Local {Ms(t.LocalWriteMs)}  Notify {Ms(t.NotificationMs)}  Capture {Ms(t.CaptureMs)}  IPC {Ms(t.IpcMs)}  Compress {Ms(t.CompressMs)}  Empty {Ms(t.EmptyMs)}");
            report.AppendLine(Invariant($"Connect {Ms(t.ConnectMs)}  Send {Ms(t.SendMs)}  Receive {Ms(t.ReceiveMs)}  Decode {Ms(t.DecodeMs)}  Write {Ms(t.WriteMs)}  Ready {Ms(t.Milliseconds)}  Verify {Ms(t.VerifyMs)}  Retries write {t.WriteRetries}, verify {t.VerifyRetries}, capture {t.CaptureRetries}"));
            report.AppendLine($"Ping {Ms(t.Ping)}  Jitter {Ms(t.Jitter)}  Queue {Ms(t.QueueMs)}  Recent input {(t.InputActive ? "yes" : "no")}");
        }

        var diagnostics = copies.Where(t => t.Phase is "Clear setup" or "Clear timing").ToArray();
        if (diagnostics.Length > 0)
        {
            AppendClearTiming(report, diagnostics);
            copies = copies.Where(t => t.Phase is not ("Clear setup" or "Clear timing")).ToArray();
            if (copies.Length == 0) return report.ToString().TrimEnd();
        }
        report.AppendLine("Time and size statistics use verified transfers only. Times in ms. A dash means unavailable.");
        report.AppendLine("Each direction shows verified/attempts, Ready median/p95, Empty median, Notify median.");
        report.AppendLine("Phase, size (chars or pixels), route, read mode, compression, packed bytes (median) | A to B | B to A");
        report.AppendLine("Defaults omitted in the table are random text, Classic read and Fast compression.");
        // Group by the displayed test parameters, preserving the recipe order.
        // Bound the output even for long runs containing thousands of sizes.
        var ordered = copies.Reverse().ToArray();
        if (ordered.Any(IsEndurance))
        {
            report.AppendLine("Endurance size bands pool patterns and compression. First and last 10% use chronological order.");
            var soak = ordered.Where(IsEndurance).ToArray();
            int count = Math.Max(1, soak.Length / 10);
            report.AppendLine(GroupLine("Endurance first 10%", soak.Take(count)));
            report.AppendLine(GroupLine("Endurance last 10%", soak.TakeLast(count)));
        }
        var groups = ordered.GroupBy(t => Label(t, true)).ToArray();
        if (groups.Length > 100)
        {
            // A combined run may contain more distinct conditions than fit
            // in one paste. Preserve a summary of every phase at the top.
            foreach (var phase in ordered.GroupBy(Phase))
                report.AppendLine(GroupLine("All " + phase.Key, phase));
        }
        foreach (var group in groups)
        {
            string line = GroupLine(group.Key, group);
            if (report.Length + line.Length > MaxLength - 86)
            {
                report.AppendLine("Additional groups omitted. Export CSV retains the individual results.");
                break;
            }
            report.AppendLine(line);
        }
        return report.ToString().TrimEnd();
    }

    // Keep every stage on the same sample set. A failed transfer, an unknown
    // previous clipboard or an incomplete receipt must not bias one stage.
    internal static bool MeasuredClear(ClipboardTrial t)
    {
        static bool Known(double ms) => double.IsFinite(ms) && ms >= 0;
        return Verified(t) && t.PriorCharacters >= 0 && t.ClearRetries >= 0 && t.ExpectedPreflight &&
            Known(t.NotificationMs) && Known(t.ClearQueuedMs) && Known(t.EmptyMs) &&
            Known(t.NotifyToQueueMs) && Known(t.ClearQueueMs) && Known(t.ClearDispatchMs) &&
            Known(t.ClearAttemptMs) && Known(t.ClearRoundTripMs) && Known(t.ClearAckMs) && Known(t.NotifyToEmptyMs);
    }

    private static void AppendClearTiming(StringBuilder report, ClipboardTrial[] rows)
    {
        var trials = rows.Where(t => t.Phase == "Clear timing").ToArray();
        int measured = trials.Count(MeasuredClear), missing = trials.Length - measured;
        int unverified = trials.Count(t => !Verified(t)), unknown = trials.Count(t => Verified(t) && t.PriorCharacters < 0);
        report.AppendLine(Invariant($"Clear timing  {measured}/{trials.Length} measured, {missing} missing ({unverified} unverified, {unknown} prior unknown, {missing - unverified - unknown} incomplete). {rows.Length - trials.Length} setup copies excluded."));
        if (trials.Length == 0) return;
        report.AppendLine("Old→new characters, measured/attempts. 8M = 8,000,000. Split uses two helper calls. Combined uses one.");
        report.AppendLine(Invariant($"Fallback or unknown helper path excluded on {trials.Count(t => Verified(t) && !t.ExpectedPreflight)} verified rows."));
        report.AppendLine("Times in ms, median/p95. Local write, Notify, Queued, Empty and Ready start at copy. Empty confirms the remote clear.");
        report.AppendLine("Queue→ack includes queue wait and round trip. The round trip includes receiver dispatch and clear attempts.");
        static string Size(int n) => n == 8_000_000 ? "8M" : n.ToString(CultureInfo.InvariantCulture);
        var groups = trials.Where(t => t.PriorCharacters >= 0)
            .GroupBy(t => (Direction: Direction(t.Direction), t.PriorCharacters, t.Characters, t.SplitCapture))
            .OrderBy(g => g.Key.Direction, StringComparer.Ordinal).ThenBy(g => g.Key.PriorCharacters)
            .ThenBy(g => g.Key.Characters).ThenByDescending(g => g.Key.SplitCapture);
        foreach (var group in groups)
        {
            var good = group.Where(MeasuredClear).ToArray();
            string Times(Func<ClipboardTrial, double> value)
            {
                var sorted = good.Select(value).Where(v => double.IsFinite(v) && v >= 0).Order().ToArray();
                return $"{Ms(Median(sorted))}/{Ms(P95(sorted))}";
            }
            var (direction, prior, next, split) = group.Key;
            string line = Invariant($"{direction} {Size(prior)}→{Size(next)} {(split ? "Split" : "Combined")} {good.Length}/{group.Count()}");
            if (good.Length > 0)
            {
                line += $"  Notify {Times(t => t.NotificationMs)}  Queued {Times(t => t.ClearQueuedMs)}  Empty {Times(t => t.EmptyMs)}" +
                    $"  Notify→Empty {Times(t => t.NotifyToEmptyMs)}  Ready {Times(t => t.Milliseconds)}" +
                    Invariant($"  Clear retries {good.Sum(t => (long)t.ClearRetries)}/{good.Count(t => t.ClearRetries > 0)}") + Environment.NewLine +
                    $"  Notify→queue {Times(t => t.NotifyToQueueMs)}  Queue wait {Times(t => t.ClearQueueMs)}  Round trip {Times(t => t.ClearRoundTripMs)}" +
                    $"  Dispatch {Times(t => t.ClearDispatchMs)}  Attempts {Times(t => t.ClearAttemptMs)}  Queue→ack {Times(t => t.ClearAckMs)}" +
                    $"  Local write {Times(t => t.LocalWriteMs)}  Capture {Times(t => t.CaptureMs)}" +
                    Invariant($"  Empty before capture {good.Count(t => t.EmptyMs < t.CaptureMs)}/{good.Count(t => t.CaptureMs >= 0)}");
            }
            if (report.Length + line.Length > MaxLength - 86)
            {
                report.AppendLine("Additional groups omitted. Export CSV retains the individual results.");
                break;
            }
            report.AppendLine(line);
        }
    }

    private static string GroupLine(string label, IEnumerable<ClipboardTrial> group)
    {
        string packed = Number(Median(group.Where(r => Verified(r) && r.PackedBytes > 0).Select(r => (double)r.PackedBytes)), "0");
        string ab = Summary(group.Where(r => r.Direction == "A to B").ToArray());
        string ba = Summary(group.Where(r => r.Direction == "B to A").ToArray());
        return $"{label} {packed} | {ab} | {ba}";
    }

    private static double P95(double[] sorted) =>
        sorted.Length == 0 ? -1 : sorted[(int)Math.Ceiling(sorted.Length * .95) - 1];

    private static string Summary(ClipboardTrial[] trials)
    {
        if (trials.Length == 0) return "-";
        var good = trials.Where(Verified).ToArray();
        var ready = good.Select(t => t.Milliseconds).Order().ToArray();
        string empty = Typical(Median(good.Select(t => t.EmptyMs)));
        string notify = Typical(Median(good.Select(t => t.NotificationMs)));
        return Invariant($"{good.Length}/{trials.Length} {Typical(Median(ready))}/{Typical(P95(ready))} {empty} {notify}");
    }

    private static bool Verified(ClipboardTrial t) =>
        t.Validation == "Verified" && t.FailureCode == 0 && double.IsFinite(t.Milliseconds) && t.Milliseconds >= 0 && !t.Pending;

    private static bool Failed(ClipboardTrial t) => !Verified(t) && !t.Pending &&
        (t.FailureCode > 0 || t.Validation == "Failed" || t.Status == "Content mismatch" ||
        (t.Milliseconds < 0 && t.Status is not ("Capturing" or "Awaiting receipt" or "Received here" or "Local only")));

    private static string Number(double value, string format) =>
        double.IsFinite(value) && value >= 0 && value <= int.MaxValue ? value.ToString(format, CultureInfo.InvariantCulture) : "-";
    private static string Ms(double value) => Number(value, "0.###");
    private static string Typical(double value) => Number(value, "0.#");

    private static double Median(IEnumerable<double> samples)
    {
        var a = samples.Where(x => double.IsFinite(x) && x >= 0).Order().ToArray();
        return a.Length == 0 ? -1 : (a[(a.Length - 1) / 2] + a[a.Length / 2]) / 2;
    }

    private static string Direction(string value) =>
        value is "A to B" or "B to A" or "PC A" or "PC B" or "Local" ? value : "Unknown";
    private static string Route(string value) =>
        value is "Inline" or "Persistent" or "Background" or "Auto" or "On switch" or "Local" ? value : "-";

    private static bool IsEndurance(ClipboardTrial t) =>
        t.Phase == "Endurance" || (t.Group >= 30_000 && t.Phase is "Unicode" or "Burst");

    private static string Phase(ClipboardTrial t) =>
        t.Phase is "Warmup" or "Capture" or "Crossover" or "Connection" or "Compression" or
            "Large text" or "Images" or "Rapid copy" or "Final check" or "Custom" or "Quick" or "Robustness" or "Endurance" or
            "Image stress" or "Unmarked" or "Burst" or "Boundary" or "Alternating" or "Unicode" or
            "Clear setup" or "Clear timing"
            ? t.Phase : "Other";

    private static string Mode(ClipboardTrial t) =>
        t.Mode is "Snapshot" or "Deferred" or "Classic" or "Queued" ? t.Mode : "";
    private static string Codec(ClipboardTrial t) =>
        t.Compression is "PNG" or "Fast" or "Optimal" ? t.Compression : "";

    // Automatic checkpoints use the full CSV schema, with all text labels
    // derived from known test options, status codes and simulation metadata.
    internal static ClipboardTrial SafeRow(ClipboardTrial t)
    {
        bool sim = t.Pattern == 7;
        bool pass = sim && t.Status == "Passed";
        string phase = Phase(t);
        string validation = t.Validation is "Verified" or "Failed" ? t.Validation : "";
        if (sim && Scenarios.TryGetValue(t.Phase ?? "", out string outcome))
        {
            phase = t.Phase;
            validation = pass ? outcome : "Failed";
        }
        return t with
        {
            Status = sim ? (pass ? "Passed" : "Failed") : Verified(t) ? "Received" : Failed(t) ? "Failed" : Outcome(t),
            Validation = validation, Failure = ClipboardIssue.Label(t.FailureCode),
            Phase = phase, Direction = Direction(t.Direction), Mode = Mode(t), Compression = Codec(t),
            Route = string.IsNullOrEmpty(t.Route) ? "" : Route(t.Route),
            FirstRoute = string.IsNullOrEmpty(t.FirstRoute) ? "" : Route(t.FirstRoute),
            Connection = t.Connection is "New" or "Reused" or "Input" ? t.Connection : "",
            ReplacedState = t.ReplacedState is "In flight" or "Already ready" or "Before empty" ? t.ReplacedState : "",
        };
    }

    private static string Label(ClipboardTrial t, bool compact)
    {
        string phase = Phase(t);
        string pattern = t.Pattern >= 0 && t.Pattern < ClipboardBattery.Patterns.Length ? ClipboardBattery.Patterns[t.Pattern] : "Unknown";
        string mode = Mode(t);
        string compression = Codec(t);
        string connection = t.Connection is "New" or "Reused" ? "/" + t.Connection : "";
        string first = t.ReplaceAfterMs < 0 ? "" : Invariant($" first {Route(t.FirstRoute)}+{t.ReplaceAfterMs}ms");
        if (compact && IsEndurance(t))
        {
            string band = t.Pattern is >= 3 and <= 6 ? pattern : t.Characters switch
            {
                < 1280 => "<1280", < 6000 => "1280-5999", < 44000 => "6000-43999",
                <= 46000 => "44000-46000", _ => ">46000",
            };
            return $"{phase} {band} {Route(t.Route)} {mode}";
        }
        string label = phase;
        if (!compact || t.Pattern != 1) label += " " + pattern;
        label += Invariant($" {t.Characters} {Route(t.Route)}{connection}");
        if (!compact || mode != "Classic") label += " " + mode;
        if (!compact || compression != "Fast") label += " " + compression;
        return label + first;
    }

    private static string Outcome(ClipboardTrial t)
    {
        if (Verified(t)) return "Verified";
        string failure = ClipboardIssue.Label(t.FailureCode);
        if (failure.Length > 0) return failure;
        if (t.Status is "Peer skipped copy" or "No confirmation" or "No helper response" or "Content mismatch"
            or "Superseded" or "Send failed" or "Cancelled" or "Timed out" or "Windows busy") return t.Status;
        return Failed(t) ? "Failed" : "Unverified";
    }

    private static string StopReason(string status)
    {
        bool Is(string prefix) => status?.StartsWith(prefix, StringComparison.Ordinal) == true;
        if (Is("Clipboard changed")) return "Clipboard changed.";
        if (Is("Canceled") || Is("Cancelled")) return "Canceled.";
        if (Is("The other PC stopped") || Is("The other tester closed")) return "Other tester stopped.";
        if (Is("Timed out")) return "Timed out.";
        if (Is("Connection changed") || Is("Stopped because the test connection changed")) return "Connection changed.";
        if (Is("Verification failed")) return "Verification failed.";
        if (Is("Insufficient memory")) return "Insufficient memory.";
        if (Is("Stopped at step ") && status.Contains("Peer skipped copy", StringComparison.Ordinal)) return "Peer skipped copy.";
        return "Run interrupted.";
    }
}
