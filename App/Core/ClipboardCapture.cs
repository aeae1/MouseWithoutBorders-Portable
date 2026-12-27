// Licensed under the MIT license.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SystemClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.Core;

// Local helper timings only. Both processes use the same monotonic Windows
// performance counter. A negative duration means the stage did not run.
internal readonly record struct ClipboardCapture(
    string Mode, double NotifiedAt, double SequenceMs = -1, double ModeMs = -1,
    double SnapshotMs = -1, double FileDropMs = -1, double TextProbeMs = -1,
    double ImageProbeMs = -1, double PlainMs = -1, double RtfMs = -1,
    double HtmlMs = -1, double ImageMs = -1, double AssembleMs = -1, double BeginTextMs = -1,
    int Preflight = -1)
{
    // Observed on the helper, independently of the requested test method.
    internal const int Combined = 1, Split = 2, Fallback = 3;
    internal static bool ValidPreflight(int value) => value is -1 or Combined or Split or Fallback;
    private const string Marker = "MouseWithoutBorders.ClipboardCapture.v1";
    private static readonly uint MarkerId = (uint)DataFormats.GetFormat(Marker).Id;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    // Query format availability without opening the clipboard. Never read or
    // deserialize the marker. Only the controller can authorize a test mode
    // for this exact clipboard sequence.
    internal static bool HasSnapshotMarker() => IsClipboardFormatAvailable(MarkerId);

    internal static void WriteSnapshotText(string text)
    {
        var data = new DataObject();
        data.SetText(text, TextDataFormat.UnicodeText);
        using var marker = new MemoryStream(new byte[] { 1 }, writable: false);
        data.SetData(Marker, false, marker);
        // The caller rechecks the selection before retrying a busy clipboard.
        SystemClipboard.SetDataObject(data, true, 0, 0);
    }

    // Keep the local RPC contract primitive. A bad diagnostic sample must
    // never interfere with delivery of a valid clipboard item.
    internal double[] ToArray() => [NotifiedAt, SequenceMs, ModeMs, SnapshotMs, FileDropMs,
        TextProbeMs, ImageProbeMs, PlainMs, RtfMs, HtmlMs, ImageMs, AssembleMs, BeginTextMs, Preflight];

    internal static bool TryRead(string mode, double[] data, out ClipboardCapture capture)
    {
        capture = default;
        if (mode is not ("Classic" or "Snapshot" or "Deferred" or "Queued") ||
            data is not { Length: 14 } || data[0] < 0 || data[13] is not (-1 or 1 or 2 or 3)) return false;
        foreach (double value in data)
            if (!double.IsFinite(value) || (value < 0 && value != -1)) return false;
        capture = new ClipboardCapture(mode, data[0], data[1], data[2], data[3], data[4],
            data[5], data[6], data[7], data[8], data[9], data[10], data[11], data[12], (int)data[13]);
        return true;
    }
}
