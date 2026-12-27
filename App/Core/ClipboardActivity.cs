// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Metadata only. Never retain text, image data or clipboard fingerprints here.
internal static class ClipboardActivity
{
    private static readonly Queue<string> recent = new();

    internal static void Record(string route, string result, int bytes, double start, int characters = 0)
    {
        string count = characters == 0 ? "" : $"    {characters:N0} UTF-16 units";
        string line = $"{DateTime.Now:HH:mm:ss.fff}    {route}    {result}    {bytes:N0} bytes{count}    {ProbeHistory.Clock - start:N1} ms";
        lock (recent)
        {
            if (recent.Count >= 16) recent.Dequeue();
            recent.Enqueue(line);
        }
    }

    internal static void Append(StringBuilder report)
    {
        report.AppendLine("RECENT CLIPBOARD ACTIVITY");
        lock (recent)
        {
            if (recent.Count == 0) report.AppendLine("No clipboard transfers this session.");
            foreach (var item in recent) report.AppendLine(item);
        }
    }
}

internal static partial class Clipboard
{
    private readonly record struct ReceivedCopy(CopyStamp Stamp, ID Peer, double Start, string Route, int Bytes,
        PendingCopy Delivery = null, double ReceiveMs = 0, double DecodeMs = 0)
    {
        internal bool Current => Stamp.Current && CanReceive && (Delivery == null || Delivery.Active);
        internal ReceivedCopy Decoded() => this with { DecodeMs = Math.Max(0, ProbeHistory.Clock - Start - ReceiveMs) };

        internal void Failed(int issue = ClipboardIssue.BeforeWrite)
        {
            if (Delivery != null) Reject(Delivery, issue);
        }

        internal void Written(ClipboardSample sample, double writeStart, uint captured = 0, int retries = 0)
        {
            // Keep the exact sequence used by the echo filter. Logging and
            // queuing receipts may overlap a subsequent copy in another app.
            uint sequence = captured != 0 ? captured : RecordWrite();
            if (captured != 0)
            {
                // Never label a subsequent app's copy as our own.
                System.Threading.Volatile.Write(ref lastWrite, captured);
                if (GetClipboardSequenceNumber() != captured) { Failed(ClipboardIssue.DuringWrite); return; }
            }
            double written = ProbeHistory.Clock - writeStart;
            lock (copyGate)
            {
                if (Stamp.Order != currentOrder) return;
                if (Delivery != null)
                {
                    if (!ReferenceEquals(pending, Delivery)) return;
                    AdvancePermit(Delivery, sequence);
                    pending = null;
                }
                ClearOfferCore();
            }
            LastClipboardEventTime = Common.GetTick();
            ClipboardActivity.Record(Route, "Received", Bytes, Start);
            if (Delivery == null)
            {
                if (sample.Token != 0 && CanShare) ClipboardTrial.Received(sample, Route, Bytes, Peer);
                return;
            }
            if (Delivery.Test == 0) return;
            if (Delivery.Test != sample.Token)
            {
                ClipboardProtocol.Post(Delivery.Link, ClipboardProtocol.Declined, Delivery.Id, ClipboardIssue.Marker);
                return;
            }
            ClipboardProtocol.Post(Delivery.Link, ClipboardProtocol.Read, Delivery.Id,
                ClipboardProtocol.Micros(ReceiveMs), ClipboardProtocol.Micros(DecodeMs));
            ClipboardProtocol.Post(Delivery.Link, ClipboardProtocol.Ready, Delivery.Id,
                sample.Characters, ClipboardProtocol.Micros(written));
            ClipboardRun.Written(Delivery.Link, sample, sequence, retries);
        }
    }
}

// Acknowledgements are scoped to the active copy and paired test.
// All elapsed times use a monotonic clock on a single PC. No clock sync needed.
internal sealed record ClipboardTrial(int Token, int Characters, int Pattern, int PackedBytes,
    string Route, string Status, double Milliseconds)
{
    internal const int Receipt = 0x434C5031;
    private static readonly List<ClipboardTrial> trials = new();
    private static volatile bool open;
    internal static string ReadyPeer => Clipboard.CanShare ? Clipboard.Targets().FirstOrDefault(l => l.AcceptsCopies)?.ConnectedName : null;
    internal bool Pending => Deadline > 0;
    internal string Compression { get; init; } = "Fast";
    internal double EmptyMs { get; init; } = -1;
    internal int PriorCharacters { get; init; } = -1;
    internal bool SplitCapture { get; init; }
    internal bool ExpectedPreflight => Details.Preflight == (SplitCapture ? ClipboardCapture.Split : ClipboardCapture.Combined);
    internal string CapturePath => ExpectedPreflight ? (SplitCapture ? "Split" : "Combined") :
        Details.Preflight < 0 ? "Unknown" : "Fallback";
    internal double ClearQueuedMs { get; init; } = -1;
    internal double ClearQueueMs { get; init; } = -1;
    internal double ClearDispatchMs { get; init; } = -1;
    internal double ClearAttemptMs { get; init; } = -1;
    internal double ClearRoundTripMs { get; init; } = -1;
    internal int ClearRetries { get; init; } = -1;
    internal double NotifyToQueueMs => ClipboardClearTiming.Elapsed(NotificationMs, ClearQueuedMs);
    internal double NotifyToEmptyMs => ClipboardClearTiming.Elapsed(NotificationMs, EmptyMs);
    internal double ClearAckMs => ClipboardClearTiming.Elapsed(ClearQueuedMs, EmptyMs);
    internal double CaptureMs { get; init; } = -1;
    internal double IpcMs { get; init; } = -1;
    internal double CompressMs { get; init; } = -1;
    internal double ConnectMs { get; init; } = -1;
    internal double SendMs { get; init; } = -1;
    internal double ReceiveMs { get; init; } = -1;
    internal double DecodeMs { get; init; } = -1;
    internal double WriteMs { get; init; } = -1;
    internal const int Capacity = 12500;
    internal int GdiCount { get; init; } = -1;
    internal int MemoryMiB { get; init; } = -1;
    internal string Failure { get; init; } = "";
    internal int FailureCode { get; init; }
    internal int SampleId { get; init; } = Token;
    internal int Row { get; init; }
    internal int Group { get; init; }
    internal int Repeat { get; init; } = 1;
    internal string Direction { get; init; } = "A to B";
    internal string Phase { get; init; } = "Custom";
    internal string Mode { get; init; } = "Classic";
    internal string Validation { get; init; } = "";
    internal string Connection { get; init; } = "";
    internal double LocalWriteMs { get; init; } = -1;
    internal double NotificationMs { get; init; } = -1;
    internal double SimulationMs { get; init; } = -1;
    internal double VerifyMs { get; init; } = -1;
    internal int VerifyRetries { get; init; }
    internal int CaptureRetries { get; init; }
    internal int WriteRetries { get; init; }
    internal double ReplacementMs { get; init; } = -1;
    internal int ReplaceAfterMs { get; init; } = -1;
    internal string ReplacedState { get; init; } = "";
    internal string FirstRoute { get; init; } = "";
    internal int Ping { get; init; } = -1;
    internal int Jitter { get; init; } = -1;
    internal int QueueMs { get; init; } = -1;
    internal bool InputActive { get; init; }
    internal ClipboardCapture Details { get; init; } = new("Classic", -1);
    private double Started { get; init; }
    internal static void Clear() { lock (trials) trials.Clear(); }
    private int Deadline { get; init; }
    internal static bool Open
    {
        get => open;
        set
        {
            lock (trials)
            {
                open = value;
                if (!value) trials.Clear();
            }
        }
    }

    internal static ClipboardTrial[] Snapshot() => Recent(Capacity);

    internal static ClipboardTrial[] Recent(int limit)
    {
        lock (trials)
        {
            int count = Math.Min(trials.Count, Math.Max(0, limit));
            for (int i = 0; i < count; ++i)
            {
                var trial = trials[i];
                if (trial.Deadline > 0 && ProbeHistory.Clock - trial.Started > trial.Deadline)
                    trials[i] = trial with { Deadline = 0, Status = trial.PackedBytes == 0 ? "No helper response" : "No confirmation" };
            }
            return trials.Take(count).ToArray();
        }
    }

    internal static bool TrySample(string text, out ClipboardSample sample, bool requireWindow = true)
    {
        sample = default;
        if ((requireWindow && !Open) || text == null || !text.StartsWith("TXT", StringComparison.Ordinal) ||
            !text.EndsWith(Clipboard.TEXT_TYPE_SEP, StringComparison.Ordinal) || text.Length < 3 + Clipboard.TEXT_TYPE_SEP.Length)
            return false;
        return ClipboardSample.TryParse(text.AsSpan(3, text.Length - 3 - Clipboard.TEXT_TYPE_SEP.Length), out sample);
    }

    private static void Add(ClipboardTrial trial)
    {
        if (!Open) return;
        trials.RemoveAll(t => t.Token == trial.Token);
        if (trials.Count >= Capacity) trials.RemoveAt(trials.Count - 1);
        trials.Insert(0, trial);
    }

    internal static void Store(ClipboardTrial trial) { lock (trials) Add(trial); }
    internal static void TrimAfter(int row) { lock (trials) trials.RemoveAll(t => t.Row == 0 || t.Row > row); }
    internal static void Remove(int token) { lock (trials) trials.RemoveAll(t => t.Token == token); }
    internal static ClipboardTrial Find(int id) { lock (trials) return trials.Find(t => t.Token == id); }

    internal static void Start(ClipboardSample sample, double start, bool sharing, string compression = "Fast",
        double localWriteMs = -1, string mode = "Classic")
    {
        lock (trials)
        {
            for (int i = 0; i < trials.Count; ++i)
                if (trials[i].Deadline > 0) trials[i] = trials[i] with { Deadline = 0, Status = "Superseded" };
            var trial = new ClipboardTrial(sample.Token, sample.Characters, sample.Pattern, 0, "—", sharing ? "Capturing" : "Local only", -1)
                { Started = start, Deadline = sharing ? 30000 : 0, Compression = compression, LocalWriteMs = localWriteMs, Mode = mode };
            Add(ClipboardRun.Describe(trial));
        }
    }

    private static void Update(int token, Func<ClipboardTrial, ClipboardTrial> change, bool completed = false)
    {
        if (!Open || token <= 0) return;
        lock (trials)
        {
            int i = trials.FindIndex(t => t.SampleId == token && (t.Pending || completed));
            if (i >= 0) trials[i] = change(trials[i]);
        }
    }

    internal static void CaptureRetried(int token, int retries) =>
        Update(token, t => t with { CaptureRetries = retries });

    internal static void CaptureDetails(uint sequence, int token, ClipboardCapture details)
    {
        if (sequence == 0 || sequence != Clipboard.GetClipboardSequenceNumber()) return;
        Update(token, t => t.Mode != details.Mode ? t : t with
        {
            Details = details,
            NotificationMs = Math.Max(0, details.NotifiedAt - t.Started),
        });
    }

    internal static void Prepared(Clipboard.CopyData copy, string route, double capturedAt, double compressionMs,
        double serializationMs)
    {
        double arrived = ProbeHistory.Clock;
        Update(copy.Test, t => t with
        {
            PackedBytes = copy.Bytes.Length, Route = route, Status = "Awaiting receipt", Deadline = 60000,
            CaptureMs = Math.Max(0, capturedAt - t.Started), CompressMs = compressionMs,
            // Includes the small announcement RPC and the payload RPC.
            IpcMs = Math.Max(serializationMs, arrived - capturedAt - compressionMs),
        });
    }

    internal static void Sent(Clipboard.CopyData copy, LiteLink link, string route, double connectMs, double sendMs, bool reused = false)
    {
        Update(copy.Test, t => t with { Route = route, ConnectMs = connectMs, SendMs = sendMs,
            Connection = route == "Inline" ? "Input" : reused ? "Reused" : "New" }, completed: true);
        ClipboardActivity.Record(route, "Sent", copy.Bytes.Length, ProbeHistory.Clock - sendMs - connectMs);
    }

    internal static void Emptied(int token, double queued, double sent, int dispatch, int attempt)
    {
        double now = ProbeHistory.Clock;
        Update(token, t => t.EmptyMs < 0 ?
            ClipboardClearTiming.Record(t, t.Started, queued, sent, now, dispatch, attempt) : t);
    }

    internal static void ReadTimes(int token, double receiveMs, double decodeMs) =>
        Update(token, t => t with { ReceiveMs = receiveMs, DecodeMs = decodeMs });

    internal static void Fail(int token, string status, int code = 0) =>
        Update(token, t => t with { Deadline = 0, Status = status, FailureCode = code, Failure = ClipboardIssue.Label(code) });

    internal ClipboardTrial FailedResult(int code) =>
        this with { Deadline = 0, Status = "Failed", Validation = "Failed", FailureCode = code,
            Failure = ClipboardIssue.Label(code),
            Milliseconds = ClipboardIssue.VerificationFailure(code) ? Milliseconds : -1 };

    internal static void Cancel(int token)
    {
        if (token <= 0) return;
        Clipboard.CancelTest(token);
        Fail(token, "Cancelled");
    }

    internal static void Fallback(Clipboard.CopyData copy)
    {
        if (!Open || copy.Test == 0) return;
        lock (trials)
        {
            if (!ReferenceEquals(Clipboard.Published, copy) || trials.Count == 0 ||
                trials[0].Deadline == 0 || trials[0].PackedBytes != copy.Bytes.Length) return;
            trials[0] = trials[0] with { Route = "On switch", Status = "Retry on switch", Deadline = 330000 };
        }
    }

    internal static void Received(ClipboardSample sample, string route, int bytes, ID peer)
    {
        lock (trials)
        {
            if (!Open) return;
            // Inline frames contain up to 47 trailing padding bytes. Only
            // the sender knows that exact packed length.
            Add(new(sample.Token, sample.Characters, sample.Pattern, route == "Inline" ? 0 : bytes,
                route, "Received here", -1));
        }
        if (peer is ID.NONE or ID.ALL || Common.Sk?.Hub.Active is not { } links) return;
        foreach (var link in links)
            if (link.Peer == peer && link.Alive)
                link.Post(new DATA { Type = PackageType.Hi, Des = peer,
                    Md = new MOUSEDATA { dwFlags = Receipt, X = sample.Token, Y = sample.Characters } });
    }

    internal static void Confirm(int token, int characters, string name, double writeMs = -1)
    {
        if (!Open) return;
        double now = ProbeHistory.Clock;
        lock (trials)
        {
            int i = trials.FindIndex(t => t.SampleId == token && t.Characters == characters && t.PackedBytes > 0 && t.Deadline > 0);
            if (i < 0 || now - trials[i].Started > trials[i].Deadline) return;
            trials[i] = trials[i] with { Status = "Received by " + name, Milliseconds = now - trials[i].Started, WriteMs = writeMs, Deadline = 0 };
        }
    }
}
