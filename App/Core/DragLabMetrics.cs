// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace MouseWithoutBorders.Core;

// File names, paths, pointer coordinates and key contents never enter the history.
// Compare the same offer on both PCs. Their Stopwatch epochs are unrelated.
internal sealed record DragLabRow(DateTime Time, int Offer, bool Sending, DragLabOptions Options,
    string Result, string Note, bool Active, double GapMs, double EarlyGapMs, double PreviewMs,
    double MetadataMs, double UiMs, long Tcp, long Udp, string Details);

internal static class DragLabMetrics
{
    private static readonly List<DragLabRun> history = new(32);
    private static volatile DragLabRun active;
    internal static DragLabRun Active => active;
    internal static long Now => Stopwatch.GetTimestamp();
    internal static double Ms(long ticks) => ticks < 0 ? -1 : ticks * 1000d / Stopwatch.Frequency;

    internal static DragLabRun Begin(int offer, bool sending, ID peer, DragLabOptions options)
    {
        lock (history)
        {
            active?.Finish("Superseded");
            var next = new DragLabRun(offer, sending, peer, options);
            if (history.Count == 32) history.RemoveAt(0);
            history.Add(next);
            active = next;
            return next;
        }
    }

    internal static void End(string reason) => active?.End(reason);

    internal static void End(DragLabRun run, string reason)
    {
        lock (history)
        {
            // A delayed worker for an old drag must not end its replacement,
            // even when the same offer crossed back onto this PC.
            if (active != run) return;
            run.Finish(reason);
            active = null;
        }
    }

    internal static void Clear()
    {
        lock (history)
        {
            history.Clear();
            if (active != null) history.Add(active);
        }
    }

    internal static DragLabRow[] Rows()
    {
        DragLabRun[] runs;
        lock (history) runs = history.ToArray();
        Array.Reverse(runs);
        return Array.ConvertAll(runs, run => run.Snapshot());
    }

    internal static string FirstReport()
    {
        DragLabRun last;
        lock (history) last = history.LastOrDefault();
        return last?.Snapshot().Details ?? "No drags recorded.";
    }

    internal static string Report()
    {
        var rows = Rows();
        if (rows.Length == 0) return "No drags recorded.";
        return "MWB Drag Lab · newest first · match both PCs by offer number" + Environment.NewLine +
            "Times in ms from each PC’s local drag start. Gaps include pauses in your movement. A dash means no sample." +
            Environment.NewLine + Environment.NewLine +
            string.Join(Environment.NewLine + Environment.NewLine, rows.Select(x => x.Details));
    }
}

internal sealed class DragLabRun
{
    internal int Offer { get; }
    internal bool Sending { get; }
    internal ID Peer { get; }
    internal DragLabOptions Options { get; }
    internal long Started { get; } = DragLabMetrics.Now;
    internal bool Current => DragLabMetrics.Active == this && end == null;

    private readonly DateTime time = DateTime.Now;
    private sealed record EndState(long At, string Reason);
    private volatile EndState end;
    private volatile string note = "";
    private volatile DragLabRow frozen;
    private readonly object previewLock = new();
    private CancellationTokenSource pending;
    private int claimed;
    private readonly Timeline hook = new(), sent = new(), arrival = new(), applied = new();
    private long sentTcp, sentUdp, arrivedTcp, arrivedUdp, skipped, recovered, combined, late;
    private int real = -1, extra = -1;
    private long sendQueue = -1, reply = -1;
    private long gate = -1, ui = -1, move = -1, paint = -1, worker = -1, connect = -1, handshake = -1;
    private long metadataUi = -1, preview = -1, metadata = -1, delay = -1, checkpoint = -1, probe = -1;

    internal DragLabRun(int offer, bool sending, ID peer, DragLabOptions options)
    {
        Offer = offer;
        Sending = sending;
        Peer = peer;
        Options = options;
    }

    internal void End(string reason) => DragLabMetrics.End(this, reason);
    internal void Finish(string reason)
    {
        lock (previewLock)
        {
            end = new(DragLabMetrics.Now, reason ?? "Ended");
            // CancelAsync marks cancellation here but runs callbacks away
            // from the input thread. The worker owns disposal.
            if (pending != null) _ = pending.CancelAsync();
            pending = null;
        }
    }

    internal bool TryClaimPayload() => Current && Interlocked.CompareExchange(ref claimed, 1, 0) == 0;

    internal bool RegisterPreview(CancellationTokenSource source)
    {
        lock (previewLock)
        {
            if (!Current || pending != null || source == null || source.IsCancellationRequested) return false;
            pending = source;
            return true;
        }
    }

    // Call from the worker's finally block before disposing the source.
    internal void UnregisterPreview(CancellationTokenSource source)
    {
        lock (previewLock)
        {
            if (pending == source) pending = null;
        }
    }

    internal void SetNote(string text) { if (Current) note = text ?? ""; }
    internal void LateReply() { Interlocked.Increment(ref late); frozen = null; }

    // No locks, allocations or formatting in the hook, input writer or UDP
    // receive loop. Counters are observations only and never gate input.
    private static bool Raise(ref long peak, long value)
    {
        long seen = Volatile.Read(ref peak);
        while (value > seen)
        {
            long prior = Interlocked.CompareExchange(ref peak, value, seen);
            if (prior == seen) return true;
            seen = prior;
        }
        return false;
    }

    internal sealed class Timeline
    {
        private long count, first = -1, last = -1, peak = -1, peakAt = -1, early = -1, longGaps;
        internal double Gap => DragLabMetrics.Ms(Volatile.Read(ref peak));
        internal double Early => DragLabMetrics.Ms(Volatile.Read(ref early));

        internal void Add(long elapsed)
        {
            if (elapsed < 0) return;
            Interlocked.Increment(ref count);
            Interlocked.CompareExchange(ref first, elapsed, -1);
            long prior = Volatile.Read(ref last);
            // UDP and TCP can race. Never move the timestamp backwards.
            while (elapsed >= prior)
            {
                long previous = Interlocked.CompareExchange(ref last, elapsed, prior);
                if (previous == prior)
                {
                    if (prior < 0) return;
                    long gap = elapsed - prior;
                    if (Raise(ref peak, gap)) Volatile.Write(ref peakAt, prior);
                    if (elapsed <= 2 * Stopwatch.Frequency) Raise(ref early, gap);
                    if (gap > Stopwatch.Frequency / 30) Interlocked.Increment(ref longGaps);
                    return;
                }
                prior = previous;
            }
        }

        internal void Append(StringBuilder output, string label)
        {
            if (count == 0) return;
            output.AppendLine($"{label} · {count} reports · first {F(first)} · worst gap {F(peak)} starting at {F(peakAt)} · first 2 s peak {F(early)} · over 33 ms {longGaps}");
        }
    }

    internal void Hook() { if (Current) hook.Add(DragLabMetrics.Now - Started); }
    internal void Sent(bool udp)
    {
        if (!Current) return;
        sent.Add(DragLabMetrics.Now - Started);
        if (udp) Interlocked.Increment(ref sentUdp); else Interlocked.Increment(ref sentTcp);
    }
    internal void Arrived(bool udp)
    {
        if (!Current) return;
        arrival.Add(DragLabMetrics.Now - Started);
        if (udp) Interlocked.Increment(ref arrivedUdp); else Interlocked.Increment(ref arrivedTcp);
    }
    internal void Applied() { if (Current) applied.Add(DragLabMetrics.Now - Started); }

    private void Peak(ref long ticks, long since)
    {
        if (Current && since > 0) Raise(ref ticks, DragLabMetrics.Now - since);
    }

    internal void SendQueue(long since) => Peak(ref sendQueue, since);
    internal void Reply(long since) => Peak(ref reply, since);
    internal void Gate(long since) => Peak(ref gate, since);
    internal void Ui(long since) => Peak(ref ui, since);
    internal void Move(long since) => Peak(ref move, since);
    internal void Paint(long since) => Peak(ref paint, since);
    internal void Probe(long since) => Peak(ref probe, since);
    internal void Worker(long since) => Peak(ref worker, since);
    internal void Connect(long since) => Peak(ref connect, since);
    internal void Handshake(long since) => Peak(ref handshake, since);
    internal void MetadataUi(long since) => Peak(ref metadataUi, since);
    internal void Delay(long since) => Peak(ref delay, since);
    internal void Checkpoint(long since) => Peak(ref checkpoint, since);

    internal void Preview() { if (Current) Interlocked.CompareExchange(ref preview, DragLabMetrics.Now - Started, -1); }
    internal void Metadata() { if (Current) Interlocked.CompareExchange(ref metadata, DragLabMetrics.Now - Started, -1); }
    internal void Skipped(int count = 1) { if (Current && count > 0) Interlocked.Add(ref skipped, count); }
    internal void Recovered(int count = 1) { if (Current && count > 0) Interlocked.Add(ref recovered, count); }
    internal void Combined(int count = 1) { if (Current && count > 0) Interlocked.Add(ref combined, count); }

    internal void Bytes(int realBytes, int extraBytes)
    {
        if (!Current) return;
        if (realBytes >= 0) Volatile.Write(ref real, realBytes);
        if (extraBytes >= 0) Volatile.Write(ref extra, extraBytes);
    }

    private static string F(long ticks) => ticks < 0 ? "-" : DragLabMetrics.Ms(ticks).ToString("0.00", CultureInfo.InvariantCulture);
    private static string Size(int bytes) => bytes < 0 ? "-" : bytes.ToString(CultureInfo.InvariantCulture);

    // Formatting is confined to UI snapshots. Completed rows are cached
    // until a late preview reply provides a new diagnostic observation.
    internal DragLabRow Snapshot()
    {
        if (frozen is { } ready) return ready;
        var ended = end;
        string result = ended?.Reason ?? "Active";
        string message = note;
        long lateReplies = Volatile.Read(ref late);
        long duration = (ended?.At ?? DragLabMetrics.Now) - Started;
        var primary = Sending ? hook : applied;
        var output = new StringBuilder(768);
        output.AppendLine($"{time:yyyy-MM-dd HH:mm:ss.fff} · offer {Offer} · {(Sending ? "source" : "receiver")} · {(char)('A' + (int)Options.Mode)} {Options.Mode} · {result} · {F(duration)} ms");
        output.AppendLine("Local timings in ms · gaps include pauses · dash = no sample");
        if (!string.IsNullOrEmpty(message)) output.AppendLine(message);
        output.AppendLine($"Requested load · {Options.PayloadKiB} KiB extra · {Options.DelayMs} ms delay");
        output.AppendLine($"Measured · preview bytes {Size(real)} · extra bytes {Size(extra)} · added delay {F(delay)} · late replies {lateReplies}");
        output.AppendLine($"Preview · first shown {F(preview)} · details ready {F(metadata)} · Explorer probe {F(probe)}");
        output.AppendLine($"Request · worker wait {F(worker)} · connect {F(connect)} · handshake {F(handshake)} · request to decoded reply {F(reply)} · details UI wait {F(metadataUi)}");
        output.AppendLine($"Display peaks · UI wait {F(ui)} · move {F(move)} · paint {F(paint)}");
        hook.Append(output, "Local mouse");
        sent.Append(output, "Sent");
        arrival.Append(output, "Arrived");
        applied.Append(output, "Applied");
        output.AppendLine($"Movement · sent TCP {sentTcp} UDP {sentUdp} · arrived TCP {arrivedTcp} UDP {arrivedUdp} · combined {combined}");
        output.Append($"Input · peak send queue wait {F(sendQueue)} · peak gate wait {F(gate)} · peak checkpoint wait {F(checkpoint)} · skipped {skipped} · recovered {recovered}");
        var row = new DragLabRow(time, Offer, Sending, Options, result, message, ended == null, primary.Gap, primary.Early,
            DragLabMetrics.Ms(preview), DragLabMetrics.Ms(metadata), DragLabMetrics.Ms(Math.Max(ui, metadataUi)),
            Sending ? sentTcp : arrivedTcp, Sending ? sentUdp : arrivedUdp, output.ToString());
        if (ended != null)
        {
            frozen = row;
            if (lateReplies != Volatile.Read(ref late)) frozen = null;
        }
        return row;
    }
}
