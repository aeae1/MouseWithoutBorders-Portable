// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Threading;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal enum TransferSignal { Idle, Active, Failed }

internal sealed record TransferLine(string Title, string Status, string Remaining, string Speed, string Eta,
    int Percent, bool Sending, bool Muted, bool Failed, int Queued = 0);

internal sealed record TransferActivitySnapshot(TransferSignal Signal, string ButtonText, TransferLine[] Lines, int More = 0)
{
    internal static readonly TransferActivitySnapshot Empty = new(TransferSignal.Idle, "", Array.Empty<TransferLine>());
}

internal sealed partial class TransferCenter
{
    private static readonly TrayActivitySampler activitySampler = new();
    private static readonly List<TransferProgress> progress = new();
    private static long nextActivity;
    private static TransferActivitySnapshot lastActivity = TransferActivitySnapshot.Empty;

    // The tray and settings run on the same UI thread. Read only the displayed
    // file sessions, never the clipboard, drag preview, network or file system.
    internal static TransferActivitySnapshot Activity
    {
        get
        {
            long now = Environment.TickCount64;
            if (now < nextActivity) return lastActivity;
            nextActivity = now + 500;
            progress.Clear();
            if (!DurableTransfers.TryReadProgress(progress)) return lastActivity;
            if (current is { IsDisposed: false }) current.clipboard.ReadProgress(progress);
            lastActivity = activitySampler.Summarize(progress, now, Volatile.Read(ref pendingFailure)?.TransferError == true);
            progress.Clear();
            return lastActivity;
        }
    }
}

internal sealed class TrayActivitySampler
{
    private readonly record struct Sample(long Bytes, long ChangedAt);
    private Dictionary<string, Sample> previous = new(), samples = new();

    // A job's smoothed speed can survive a socket stall. Drop it until more
    // bytes arrive. Pausing, retrying or disappearing discards the sample.
    private bool Stalled(TransferProgress item, long now)
    {
        if (item.Id == null) return false;
        if (!previous.TryGetValue(item.Id, out var sample) || sample.Bytes != item.Bytes)
            sample = new(item.Bytes, now);
        samples[item.Id] = sample;
        return now - sample.ChangedAt >= 3000;
    }

    internal TransferActivitySnapshot Summarize(List<TransferProgress> items, long now, bool failedDrop = false)
    {
        (previous, samples) = (samples, previous);
        samples.Clear();
        if (items.Count == 0 && !failedDrop) return TransferActivitySnapshot.Empty;

        var queue = new Dictionary<(bool Sending, string Peer), (TransferProgress First, int Count)>();
        var rows = new List<TransferProgress>();
        TransferProgress? failure = failedDrop ? new TransferProgress(null, null, false, "Error") : null;
        double rate = 0, seconds = 0;
        string busy = "";
        int extra = 0;

        foreach (var item in items)
        {
            switch (item.State)
            {
                case "Error":
                    if (failure.HasValue) extra++;
                    failure ??= item;
                    break;
                case "Queued":
                    var key = Route(item);
                    queue[key] = queue.TryGetValue(key, out var old) ? (old.First, old.Count + 1) : (item, 1);
                    break;
                case "Paused":
                case "Interrupted":
                    rows.Add(item);
                    break;
                case "Preparing":
                    if (busy.Length == 0) busy = "Preparing…";
                    rows.Add(item);
                    break;
                case "Saving file…":
                case "Waiting for the receiving PC to save the file…":
                case "Verifying":
                    busy = "Verifying…";
                    rows.Add(item with { State = "Verifying" });
                    break;
                case "Transferring":
                case "Sending":
                case "Receiving":
                    if (Stalled(item, now))
                    {
                        if (busy != "Verifying…") busy = "Waiting for data";
                        rows.Add(item with { State = "Stalled" });
                    }
                    else if (!double.IsFinite(item.Speed) || item.Speed <= 0 || item.Bytes <= 0 || item.Bytes >= item.Length)
                    {
                        if (busy.Length == 0) busy = "Estimating…";
                        rows.Add(item with { State = "Starting" });
                    }
                    else
                    {
                        rows.Add(item);
                        rate += item.Speed;
                        seconds = Math.Max(seconds, (item.Length - item.Bytes) / item.Speed);
                    }
                    break;
            }
        }

        var lines = new List<TransferLine>(2);
        if (failure is { } error)
        {
            string title = string.IsNullOrWhiteSpace(error.Peer) ? "Transfer failed" :
                $"Transfer {(error.Sending ? "to" : "from")} {error.Peer} failed";
            lines.Add(new(title, "", "", "", "", 0, error.Sending, false, true));
        }

        // Keep both a failure and a live transfer visible. Fold the rest of a
        // route's queue into its first line instead of drawing one per file.
        foreach (bool quiet in new[] { false, true })
        {
            foreach (var item in rows)
            {
                if ((item.State is "Paused" or "Interrupted") != quiet) continue;
                queue.Remove(Route(item), out var queued);
                if (lines.Count < 2) lines.Add(Line(item, queued.Count));
                else extra++;
            }
        }
        foreach (var queued in queue.Values)
        {
            if (lines.Count < 2) lines.Add(Line(queued.First, queued.Count - 1));
            else extra++;
        }
        if (lines.Count == 0) return TransferActivitySnapshot.Empty;
        string text = rate > 0 ? $"{Size(rate)}/s · ETA {Duration(seconds)}" : busy;
        var signal = failure.HasValue ? TransferSignal.Failed : text.Length > 0 ? TransferSignal.Active : TransferSignal.Idle;
        return new(signal, text, lines.ToArray(), extra);
    }

    private static (bool, string) Route(TransferProgress item) => (item.Sending, item.Peer?.ToUpperInvariant());

    private static TransferLine Line(TransferProgress item, int queued)
    {
        string title = (item.Sending ? "Sending to " : "Receiving from ") + (item.Peer ?? "other PC");
        string status = item.State switch
        {
            "Interrupted" => "Waiting for connection",
            "Stalled" => "Waiting for data…",
            "Starting" => "Estimating speed…",
            "Verifying" => "Verifying…",
            "Preparing" => "Preparing…",
            "Paused" or "Queued" => item.State,
            _ => "",
        };
        bool muted = item.State is "Paused" or "Interrupted" or "Stalled" or "Queued";
        long length = Math.Max(0, item.Length), done = Math.Clamp(item.Bytes, 0, length);
        int percent = length == 0 ? 0 : Math.Min(99, (int)(done * 100d / length));
        string remaining = Size(length - done) + " left";
        if (item.State == "Verifying")
        {
            percent = 100;
            remaining = Size(length) + " transferred";
        }
        else if (item.State == "Preparing" && length == 0) remaining = "";
        string speed = status == "" ? Size(item.Speed) + "/s" : "";
        string eta = status == "" ? "ETA ~" + Duration((length - done) / item.Speed) : "";
        return new(title, status, remaining, speed, eta, percent, item.Sending, muted, false, queued);
    }

    private static readonly string[] units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    private static string Size(double bytes)
    {
        int unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1) { bytes /= 1024; unit++; }
        string number = bytes < 10 && unit > 0 ? bytes.ToString("0.#") : Math.Max(bytes > 0 ? 1 : 0, Math.Round(bytes)).ToString("0");
        return number + " " + units[unit];
    }

    private static string Duration(double seconds)
    {
        double t = Math.Max(1, Math.Ceiling(seconds));
        if (t < 60) return t + "s";
        if (t < 3600) return Pair((int)t, 60, "m", "s");
        if (t >= 99 * 86400) return "99d+";
        int minutes = (int)Math.Ceiling(t / 60);
        return minutes < 1440 ? Pair(minutes, 60, "h", "m") : Pair((minutes + 59) / 60, 24, "d", "h");

        static string Pair(int value, int scale, string major, string minor) =>
            value / scale + major + (value % scale == 0 ? "" : " " + value % scale + minor);
    }
}
