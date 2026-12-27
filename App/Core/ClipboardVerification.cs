// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WindowsClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.Core;

internal static class ClipboardVerification
{
    private static readonly int[] BackoffMs = [15, 30, 45, 75, 120];
    private const int ClipboardCannotOpen = unchecked((int)0x800401D0);
    private const int WindowsBusy = unchecked((int)0x800700AA);

    internal static Task<(int Issue, int Retries)> ReadAsync(ClipboardSample sample, uint sequence,
        CancellationToken token, IntPtr reader = default) =>
        ReadAsync(sample, sequence, token, Clipboard.GetClipboardSequenceNumber,
            static () => WindowsClipboard.GetText(TextDataFormat.UnicodeText), () => Clipboard.ReadBitmap(sequence, out _, reader), Task.Delay);

    // Reads and retries stay on the caller's STA. Only the comparison of
    // captured data runs off-thread. Never write or re-request the sample.
    internal static async Task<(int Issue, int Retries)> ReadAsync(ClipboardSample sample, uint sequence,
        CancellationToken token, Func<uint> currentSequence, Func<string> readText, Func<Image> readImage,
        Func<int, CancellationToken, Task> wait)
    {
        bool Current() => sequence != 0 && currentSequence() == sequence;
        long start = Environment.TickCount64;
        int retries = 0;
        token.ThrowIfCancellationRequested();
        if (!Current()) return (ClipboardIssue.Changed, retries);
        while (true)
        {
            string text = null;
            Image image = null;
            try
            {
                if (sample.Pattern < 3) text = readText();
                else image = readImage();
            }
            catch (ExternalException ex) when (ex.ErrorCode is ClipboardCannotOpen or WindowsBusy)
            {
                // Another clipboard listener may still have the selection open.
            }
            using (image)
            {
                token.ThrowIfCancellationRequested();
                if (!Current()) return (ClipboardIssue.Changed, retries);
                if (!string.IsNullOrEmpty(text) || image != null)
                {
                    int issue = await Task.Run(() => Compare(sample, text, image), token);
                    token.ThrowIfCancellationRequested();
                    return (Current() ? issue : ClipboardIssue.Changed, retries);
                }
            }
            // WinForms may already have spent time retrying a busy provider.
            if (retries == BackoffMs.Length || Environment.TickCount64 - start >= 300)
                return (ClipboardIssue.Unreadable, retries);
            await wait(BackoffMs[retries], token);
            token.ThrowIfCancellationRequested();
            if (!Current()) return (ClipboardIssue.Changed, retries);
            retries++;
        }
    }

    private static int Compare(ClipboardSample sample, string text, Image image)
    {
        if (sample.Pattern < 3)
        {
            if (!ClipboardSample.TryParse(text, out var parsed) || parsed != sample) return ClipboardIssue.Marker;
            return string.Equals(sample.Generate(), text, StringComparison.Ordinal) ? 0 : ClipboardIssue.Mismatch;
        }
        if (image is not Bitmap bitmap || !ClipboardPicture.TrySample(bitmap, out var picture) || picture != sample)
            return ClipboardIssue.Marker;
        return ClipboardPicture.Matches(bitmap, sample) ? 0 : ClipboardIssue.Mismatch;
    }
}
