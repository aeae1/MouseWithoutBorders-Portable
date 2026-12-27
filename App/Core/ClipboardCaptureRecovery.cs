// Licensed under the MIT license.
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MouseWithoutBorders.Core;

// Updates and the watchdog both run on the helper's STA. A changed sequence
// supersedes pending reads even when the next WM_CLIPBOARDUPDATE is delayed.
internal static class ClipboardCaptureRecovery
{
    private static readonly int[] Delays = [10, 25, 50, 90];

    internal static bool Observe(ref uint seen, uint current, bool polling)
    {
        if (current == 0 || seen == current) return false;
        bool baseline = polling && seen == 0;
        seen = current;
        return !baseline;
    }

    internal static async Task<int> RetryAsync(Func<bool> current, Func<int, int> attempt, Func<int, Task> wait)
    {
        long start = Environment.TickCount64;
        for (int i = 0; ; i++)
        {
            if (!current()) return ClipboardIssue.Changed;
            int issue = attempt(i);
            if (!current()) return ClipboardIssue.Changed;
            if (!ClipboardIssue.RetryCapture(issue)
                || i >= Delays.Length || Environment.TickCount64 - start >= 350) return issue;
            // Preserve the STA and let newer notifications cancel this read.
            await wait(Delays[i]);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    // Query the format IDs only. Do not read file paths or shell data.
    private static class Formats
    {
        internal static readonly uint Shell = (uint)DataFormats.GetFormat("Shell IDList Array").Id;
        internal static readonly uint Group = (uint)DataFormats.GetFormat("FileGroupDescriptor").Id;
        internal static readonly uint GroupW = (uint)DataFormats.GetFormat("FileGroupDescriptorW").Id;
        internal static readonly uint Rtf = (uint)DataFormats.GetFormat(DataFormats.Rtf).Id;
        internal static readonly uint Html = (uint)DataFormats.GetFormat(DataFormats.Html).Id;
    }

    internal static bool Files => IsClipboardFormatAvailable(15) || IsClipboardFormatAvailable(Formats.Shell)
        || IsClipboardFormatAvailable(Formats.GroupW) || IsClipboardFormatAvailable(Formats.Group);

    internal static bool Text => IsClipboardFormatAvailable(13); // CF_UNICODETEXT
    internal static bool Bitmap => IsClipboardFormatAvailable(2) || IsClipboardFormatAvailable(8)
        || IsClipboardFormatAvailable(17); // CF_BITMAP, CF_DIB, CF_DIBV5
    internal static bool Rtf => IsClipboardFormatAvailable(Formats.Rtf);
    internal static bool Html => IsClipboardFormatAvailable(Formats.Html);
}

internal static partial class Clipboard
{
    internal static void ReportCaptureRetries(uint sequence, int retries)
    {
        if (sequence == 0 || retries is < 1 or > 4) return;
        lock (copyGate)
        {
            if (sequence != GetClipboardSequenceNumber()) return;
            int token = preparing?.Stamp.Sequence == sequence ? preparing.Test :
                testSequence == sequence ? testToken : 0;
            if (token > 0) ClipboardTrial.CaptureRetried(token, retries);
        }
    }
}
