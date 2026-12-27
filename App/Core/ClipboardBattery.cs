// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MouseWithoutBorders.Core;

internal static class ClipboardBattery
{
    internal static readonly string[] Patterns = ["Log lines", "Random text", "Repeating", "Flat image", "Detail image", "800×450", "1920×1080", "Simulation"];
    internal static readonly string[] Routes = ["Auto", "Inline", "Persistent", "Background"];
    internal static readonly string[] Compressions = ["Fast", "Optimal"];

    internal readonly record struct Step(int Characters, int Pattern = 1, string Route = "Auto", string Compression = "Fast",
        string Phase = "Custom", int Repeat = 1, int Group = 0, string Mode = "Classic", int ReplaceMs = -1, bool Unicode = false,
        bool SplitCapture = false);

    internal static Step Picture(int pattern) => pattern switch
    {
        3 => new(640 * 360, 3, Compression: "PNG"),
        4 => new(1280 * 720, 4, Compression: "PNG"),
        5 => new(800 * 450, 5, Compression: "PNG"),
        6 => new(1920 * 1080, 6, Compression: "PNG"),
        _ => throw new ArgumentOutOfRangeException(nameof(pattern)),
    };

    internal static Step[] Plan()
    {
        // Retain the earlier 24-item suite for quick comparisons
        // twice so a new connection can be compared with a reused connection.
        Step[] pairs =
        [
            new(128), new(16_000), new(32_000), new(100_000, 0), new(100_000),
            new(1_000_000, Route: "Inline"), new(1_000_000, Route: "Persistent"),
            new(1_000_000, Route: "Background"), new(1_000_000, Route: "Inline", Compression: "Optimal"),
        ];
        return [.. pairs.SelectMany(step => new[] { step, step }),
            new(1_000_000, 2), Picture(3), Picture(4), new(2_000_000), new(4_000_000), new(8_000_000)];
    }

    internal readonly record struct Summary(int Count, double Min, double Max, double Average, double P95);

    private static (int, int, string, string, string, string, string, string, string, string, int, int, bool) Key(ClipboardTrial t)
        => (t.Pattern, t.Characters, t.Route, t.Compression, t.Status, t.Direction, t.Mode,
            t.Phase, t.Connection, t.FirstRoute, t.ReplaceAfterMs, t.Phase == "Clear timing" ? t.PriorCharacters : -1, t.SplitCapture);

    // Use the nearest rank. Failed transfers never contribute to latency.
    private static Summary Summarize(IEnumerable<ClipboardTrial> trials)
    {
        var values = trials.Where(t => t.Phase == "Clear timing" ? ClipboardReport.MeasuredClear(t) :
                t.Milliseconds >= 0 && t.Validation != "Failed" && t.FailureCode == 0)
            .Select(t => t.Milliseconds).Order().ToArray();
        return values.Length == 0 ? default : new Summary(values.Length, values[0], values[^1], values.Average(),
            values[(int)Math.Ceiling(values.Length * .95) - 1]);
    }

    internal static Summary Statistics(IEnumerable<ClipboardTrial> results, ClipboardTrial trial) =>
        Summarize(results.Where(t => Key(t) == Key(trial)));

    private static string Field(string value)
    {
        // Status may contain a peer name. Quoting alone does not stop spreadsheet formulas.
        value = (value ?? "").Replace('\r', ' ').Replace('\n', ' ').TrimStart();
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    internal static string Csv(ClipboardTrial[] rows)
    {
        static string Ms(double value) => !double.IsFinite(value) || value < 0 ? "" : value.ToString("0.###", CultureInfo.InvariantCulture);
        // A clear can be acknowledged before capture completes. Negative
        // differences are measurements, while missing endpoints stay blank.
        static string AfterCapture(ClipboardTrial t) =>
            t.Pattern < 3 && t.CaptureMs >= 0 && t.EmptyMs >= 0 && double.IsFinite(t.CaptureMs) && double.IsFinite(t.EmptyMs)
                ? (t.EmptyMs - t.CaptureMs).ToString("0.###", CultureInfo.InvariantCulture) : "";
        var text = new StringBuilder();
        text.AppendLine("Test ID,Pattern,Size,Unit,Packed bytes,Route,Compression,Status," +
            "Direction,Step,Phase,Group,Repeat,Sample ID,Read mode,Connection,Validation,Verify ms,Write retries,Verify retries," +
            "Local write ms,Notification ms,Sequence ms,Choose mode ms,Snapshot ms,File check ms,Text check ms,Image check ms," +
            "Plain read ms,RTF read ms,HTML read ms,Image read ms,Assemble ms,Begin RPC ms,After capture to empty ms,Empty to ready ms," +
            "Ping ms,Jitter ms,Queue ms,Recent input,First route,Replacement target ms,Actual replacement ms,First state,Simulation ms,Capture retries,Sender GDI objects,Memory MiB,Failure," +
            "Empty ms,Capture ms,IPC ms,Compress ms,Connect ms,Send ms,Receive ms,Decode ms,Write ms,Ready ms,Completed repeats,Min ms,Max ms,Average ms,P95 ms," +
            "Prior characters,Capture path,Clear queued ms,Notify to queue ms,Clear queue ms,Clear dispatch ms,Clear attempt ms," +
            "Clear round trip ms,Clear ack ms,Notify to empty ms,Clear retries");
        var groups = rows.GroupBy(Key).ToDictionary(g => g.Key, g => Summarize(g));
        foreach (var t in rows.Reverse())
        {
            var stats = groups[Key(t)];
            var d = t.Details;
            bool simulated = t.Pattern == 7;
            text.AppendLine(string.Join(",",
                t.Token.ToString("X8"), Field(Patterns[t.Pattern]), t.Characters.ToString(CultureInfo.InvariantCulture),
                simulated ? "bytes" : t.Pattern >= 3 ? "pixels" : "characters", t.PackedBytes > 0 ? t.PackedBytes.ToString(CultureInfo.InvariantCulture) : "",
                Field(t.Route), Field(t.Compression), Field(t.Status.StartsWith("Received by ", StringComparison.Ordinal) ? "Received" : t.Status),
                Field(t.Direction), t.Row, Field(t.Phase), t.Group, t.Repeat, simulated ? "" : t.SampleId.ToString("X8"),
                Field(t.Mode), Field(t.Connection), Field(t.Validation), Ms(t.VerifyMs),
                simulated ? "" : t.WriteRetries.ToString(CultureInfo.InvariantCulture),
                simulated ? "" : t.VerifyRetries.ToString(CultureInfo.InvariantCulture),
                Ms(t.LocalWriteMs), Ms(t.NotificationMs), Ms(d.SequenceMs), Ms(d.ModeMs), Ms(d.SnapshotMs), Ms(d.FileDropMs),
                Ms(d.TextProbeMs), Ms(d.ImageProbeMs), Ms(d.PlainMs), Ms(d.RtfMs), Ms(d.HtmlMs), Ms(d.ImageMs), Ms(d.AssembleMs),
                Ms(d.BeginTextMs), AfterCapture(t),
                t.EmptyMs < 0 ? "" : Ms(t.Milliseconds - t.EmptyMs), Ms(t.Ping), Ms(t.Jitter), Ms(t.QueueMs),
                simulated ? "" : t.InputActive ? "Yes" : "No", Field(t.FirstRoute), Ms(t.ReplaceAfterMs), Ms(t.ReplacementMs),
                Field(t.ReplacedState), Ms(t.SimulationMs),
                simulated ? "" : t.CaptureRetries.ToString(CultureInfo.InvariantCulture),
                simulated || t.GdiCount < 0 ? "" : t.GdiCount.ToString(CultureInfo.InvariantCulture),
                Ms(t.MemoryMiB), Field(t.Failure),
                Ms(t.EmptyMs), Ms(t.CaptureMs), Ms(t.IpcMs), Ms(t.CompressMs), Ms(t.ConnectMs),
                Ms(t.SendMs), Ms(t.ReceiveMs), Ms(t.DecodeMs), Ms(t.WriteMs), Ms(t.Milliseconds),
                stats.Count.ToString(CultureInfo.InvariantCulture), stats.Count == 0 ? "" : Ms(stats.Min),
                stats.Count == 0 ? "" : Ms(stats.Max), stats.Count == 0 ? "" : Ms(stats.Average),
                stats.Count == 0 ? "" : Ms(stats.P95),
                simulated || t.PriorCharacters < 0 ? "" : t.PriorCharacters.ToString(CultureInfo.InvariantCulture),
                !simulated && t.Phase == "Clear timing" ? (t.SplitCapture ? "Split" : "Combined") : "",
                Ms(t.ClearQueuedMs), Ms(t.NotifyToQueueMs), Ms(t.ClearQueueMs), Ms(t.ClearDispatchMs),
                Ms(t.ClearAttemptMs), Ms(t.ClearRoundTripMs), Ms(t.ClearAckMs), Ms(t.NotifyToEmptyMs),
                simulated || t.ClearRetries < 0 ? "" : t.ClearRetries.ToString(CultureInfo.InvariantCulture)));
        }
        return text.ToString();
    }
}
