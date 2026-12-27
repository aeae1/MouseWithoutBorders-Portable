// Licensed under the MIT license.
using System;

namespace MouseWithoutBorders.Core;

// Fixed numeric records for the reporting PC. Never transmit machine names,
// absolute clocks, clipboard data, exception strings or paths in results.
// The local recipe supplies labels and dimensions. Unknown fields fail closed.
internal static class ClipboardMeasurements
{
    internal const int Count = 50;

    // The test receipt fits one control message. The other word holds
    // the full duration in microseconds, including failed readbacks.
    internal static int Receipt(int index, int writes, int reads, int issue)
    {
        if ((uint)index >= ClipboardTrial.Capacity || (uint)writes > 10 || (uint)reads > 10 ||
            (issue != 0 && !ClipboardIssue.VerificationFailure(issue)))
            throw new InvalidOperationException("Invalid readback receipt.");
        return index | writes << 16 | reads << 20 | issue << 24;
    }

    internal static ClipboardTrial ApplyReceipt(ClipboardTrial trial, int index, int receipt, int duration)
    {
        int writes = receipt >> 16 & 15, reads = receipt >> 20 & 15, issue = receipt >> 24;
        if (duration < 0 || receipt != Receipt(index, writes, reads, issue))
            throw new InvalidOperationException("Unexpected readback receipt.");
        var result = trial with
        {
            VerifyMs = Ms(duration), VerifyRetries = reads, WriteRetries = writes,
            Validation = "Verified", Status = "Received",
        };
        return issue == 0 ? result : result.FailedResult(issue);
    }

    internal static int Time(double ms) => ms < 0 ? -1 : ClipboardProtocol.Micros(ms);
    internal static double Ms(int value) => value < 0 ? -1 : value / 1000.0;

    internal static int[] Pack(ClipboardTrial t)
    {
        var d = t.Details;
        return
        [
            t.PackedBytes, Array.IndexOf(ClipboardBattery.Routes, t.Route),
            t.Connection == "Reused" ? 2 : t.Connection == "New" ? 1 : 0,
            t.Ping, t.Jitter, t.QueueMs, t.InputActive ? 1 : 0,
            Time(t.LocalWriteMs), Time(t.NotificationMs), Time(t.EmptyMs), Time(t.CaptureMs),
            Time(t.CompressMs), Time(t.IpcMs), Time(t.ConnectMs), Time(t.SendMs),
            Time(t.ReceiveMs), Time(t.DecodeMs), Time(t.WriteMs), Time(t.Milliseconds),
            Time(t.VerifyMs), Time(d.SequenceMs), Time(d.ModeMs), Time(d.SnapshotMs),
            Time(d.FileDropMs), Time(d.TextProbeMs), Time(d.ImageProbeMs), Time(d.PlainMs),
            Time(d.RtfMs), Time(d.HtmlMs), Time(d.ImageMs), Time(d.AssembleMs), Time(d.BeginTextMs),
            Time(t.ReplacementMs), t.ReplacedState == "In flight" ? 1 : t.ReplacedState == "Already ready" ? 2 : t.ReplacedState == "Before empty" ? 3 : 0,
            t.Validation == "Verified" ? 1 : 0, t.MemoryMiB, t.FailureCode, t.WriteRetries, t.VerifyRetries,
            t.CaptureRetries, t.GdiCount, t.SampleId,
            Time(t.ClearQueuedMs), Time(t.ClearQueueMs), Time(t.ClearDispatchMs),
            Time(t.ClearAttemptMs), Time(t.ClearRoundTripMs), t.ClearRetries,
            d.Preflight, t.PriorCharacters,
        ];
    }

    internal static ClipboardTrial Unpack(ClipboardTrial template, int[] a, int issue = 0)
    {
        bool failed = issue != 0;
        bool readback = ClipboardIssue.VerificationFailure(issue);
        if (a == null || a.Length != Count || a[0] is < 0 or > 68 * 1024 * 1024 ||
            a[1] is < 0 or > 3 || a[2] is < 0 or > 2 || a[6] is < 0 or > 1 ||
            ((!failed || readback) && (a[0] == 0 || a[1] == 0 || a[18] < 0 || a[19] < 0)) ||
            (failed && !readback && (!ClipboardIssue.Recoverable(issue) || a[18] != -1)) ||
            a[33] is < 0 or > 3 || a[34] != (failed ? 0 : 1) || a[35] > 1_048_576 ||
            a[36] != issue || (uint)a[37] > 10 || (uint)a[38] > 10 || a[41] != template.SampleId ||
            (uint)a[39] > 4 || a[40] > 65535 ||
            !ClipboardClearTiming.Valid(a) || !ClipboardCapture.ValidPreflight(a[48]) || a[49] != template.PriorCharacters ||
            Array.Exists(a, n => n < -1)) throw new InvalidOperationException("Malformed test result.");
        var details = new ClipboardCapture(template.Mode, -1, Ms(a[20]), Ms(a[21]), Ms(a[22]),
            Ms(a[23]), Ms(a[24]), Ms(a[25]), Ms(a[26]), Ms(a[27]), Ms(a[28]), Ms(a[29]), Ms(a[30]), Ms(a[31]), a[48]);
        return template with
        {
            PackedBytes = a[0], Route = ClipboardBattery.Routes[a[1]],
            Connection = a[2] == 2 ? "Reused" : a[2] == 1 ? "New" : "Input",
            Ping = a[3], Jitter = a[4], QueueMs = a[5], InputActive = a[6] == 1,
            LocalWriteMs = Ms(a[7]), NotificationMs = Ms(a[8]), EmptyMs = Ms(a[9]), CaptureMs = Ms(a[10]),
            CompressMs = Ms(a[11]), IpcMs = Ms(a[12]), ConnectMs = Ms(a[13]), SendMs = Ms(a[14]),
            ReceiveMs = Ms(a[15]), DecodeMs = Ms(a[16]), WriteMs = Ms(a[17]), Milliseconds = Ms(a[18]),
            VerifyMs = Ms(a[19]), Details = details, ReplacementMs = Ms(a[32]),
            ReplacedState = a[33] == 1 ? "In flight" : a[33] == 2 ? "Already ready" : a[33] == 3 ? "Before empty" : "",
            CaptureRetries = a[39], GdiCount = a[40],
            ClearQueuedMs = Ms(a[42]), ClearQueueMs = Ms(a[43]), ClearDispatchMs = Ms(a[44]),
            ClearAttemptMs = Ms(a[45]), ClearRoundTripMs = Ms(a[46]), ClearRetries = a[47],
            MemoryMiB = a[35], WriteRetries = a[37], VerifyRetries = a[38], FailureCode = issue, Failure = ClipboardIssue.Label(issue),
            Validation = failed ? "Failed" : "Verified", Status = failed ? "Failed" : "Received",
        };
    }
}
