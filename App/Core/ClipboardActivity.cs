// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Text;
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
    private readonly record struct ReceivedCopy(CopyStamp Stamp, ID Peer, double Start, string Route, int Bytes)
    {
        internal bool Current => Stamp.Current && Setting.Values.ShareClipboard &&
            !Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop;

        internal void Written(ClipboardSample sample)
        {
            RecordWrite();
            lock (copyGate)
            {
                if (Stamp.Order != currentOrder) return;
                ClearOfferCore();
            }
            LastClipboardEventTime = Common.GetTick();
            ClipboardActivity.Record(Route, "Received", Bytes, Start);
            if (sample.Token != 0 && CanShare)
                ClipboardTrial.Received(sample, Route, Bytes, Peer);
        }
    }
}

// The test window is opt-in on both ends. An older peer ignores unknown Hi
// subtypes. Only send a test ID and count after a successful Windows write.
internal sealed record ClipboardTrial(int Token, int Characters, int Pattern, int PackedBytes,
    string Route, string Status, double Milliseconds)
{
    internal const int Receipt = 0x434C5031;
    private static readonly List<ClipboardTrial> trials = new();
    private static volatile bool open;
    private double Started { get; init; }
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

    internal static ClipboardTrial[] Snapshot()
    {
        lock (trials)
        {
            for (int i = 0; i < trials.Count; ++i)
            {
                var trial = trials[i];
                if (trial.Deadline > 0 && ProbeHistory.Clock - trial.Started > trial.Deadline)
                    trials[i] = trial with { Deadline = 0, Status = trial.PackedBytes == 0 ? "No helper response" : "No confirmation" };
            }
            return trials.ToArray();
        }
    }

    internal static bool TrySample(string text, out ClipboardSample sample)
    {
        sample = default;
        if (!Open || text == null || !text.StartsWith("TXT", StringComparison.Ordinal) ||
            !text.EndsWith(Clipboard.TEXT_TYPE_SEP, StringComparison.Ordinal) || text.Length < 3 + Clipboard.TEXT_TYPE_SEP.Length)
            return false;
        return ClipboardSample.TryParse(text.AsSpan(3, text.Length - 3 - Clipboard.TEXT_TYPE_SEP.Length), out sample);
    }

    private static void Add(ClipboardTrial trial)
    {
        if (!Open) return;
        trials.RemoveAll(t => t.Token == trial.Token);
        if (trials.Count == 24) trials.RemoveAt(23);
        trials.Insert(0, trial);
    }

    internal static void Start(ClipboardSample sample, double start, bool sharing)
    {
        lock (trials)
        {
            for (int i = 0; i < trials.Count; ++i)
                if (trials[i].Deadline > 0) trials[i] = trials[i] with { Deadline = 0, Status = "Superseded" };
            Add(new(sample.Token, sample.Characters, sample.Pattern, 0, "—", sharing ? "Capturing" : "Local only", -1)
                { Started = start, Deadline = sharing ? 30000 : 0 });
        }
    }

    internal static void Prepared(string text, Clipboard.CopyData copy)
    {
        if (!TrySample(text, out var sample)) return;
        lock (trials)
        {
            int i = trials.FindIndex(t => t.Token == sample.Token && t.Deadline > 0);
            if (i < 0) return;
            bool delayed = copy.Route == "On switch";
            trials[i] = trials[i] with
            {
                Route = copy.Route, PackedBytes = copy.Bytes.Length,
                Deadline = delayed ? 330000 : 60000,
                Status = delayed ? "Switch PCs now" : "Awaiting receipt",
            };
        }
    }

    internal static void Fallback(Clipboard.CopyData copy)
    {
        if (!Open) return;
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

    internal static void Confirm(int token, int characters, string name)
    {
        if (!Open) return;
        double now = ProbeHistory.Clock;
        lock (trials)
        {
            int i = trials.FindIndex(t => t.Token == token && t.Characters == characters && t.PackedBytes > 0 && t.Deadline > 0);
            if (i < 0 || now - trials[i].Started > trials[i].Deadline) return;
            trials[i] = trials[i] with { Status = "Received by " + name, Milliseconds = now - trials[i].Started, Deadline = 0 };
        }
    }
}
