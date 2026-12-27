// Licensed under the MIT license.
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using MouseWithoutBorders.Class;
using DataObject = System.Windows.Forms.DataObject;
using SystemClipboard = System.Windows.Forms.Clipboard;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    private static readonly object copyGate = new();
    private static long nextOrder, currentOrder;
    private static uint testSequence;
    private static int testToken;

    // Reserve arrival order before waiting for a handshake, a receive slot or
    // the UI thread. Unauthenticated connections cannot claim the clipboard.
    internal readonly record struct CopyStamp(long Order, uint Sequence)
    {
        internal bool Matches => Sequence == 0 || Sequence == GetClipboardSequenceNumber();
        internal bool Current => Order == Volatile.Read(ref currentOrder) && Matches;
        internal bool Claim()
        {
            lock (copyGate)
            {
                if (Order <= currentOrder || !Matches) return false;
                Volatile.Write(ref currentOrder, Order);
                return true;
            }
        }
    }

    internal static CopyStamp ReserveCopy()
    {
        // Legacy receivers also need a sequence from outside a write/clear.
        lock (copyGate) return new(Interlocked.Increment(ref nextOrder), GetClipboardSequenceNumber());
    }

    // One attempt only. A newer offer must see either the whole write and
    // updated receipt or neither. Never hold the gate while waiting to retry.
    internal static bool TryCommitIncoming(Func<bool> current, Action write, Action written)
    {
        lock (copyGate)
        {
            if (!current()) return false;
            write();
            written();
            return true;
        }
    }

    private static void ClearOfferCore()
    {
        if (!DragDrop.IsDragging && !DragDrop.IsDropping) LastDragDropFile = null;
        preparing = null;
        var old = Published;
        Published = null;
        old?.Cancel();
        clipboardCopiedTime = 0;
    }

    internal static void ClearOldOffer()
    {
        lock (copyGate)
        {
            Volatile.Write(ref currentOrder, Interlocked.Increment(ref nextOrder));
            ClearOfferCore();
        }
    }

    internal static void InvalidateLocalCopy(uint sequence)
    {
        lock (copyGate)
            if (sequence == GetClipboardSequenceNumber() && !IsOurWrite(sequence)) ClearOldOffer();
    }

    private static int nextCopyId = Random.Shared.Next(1, int.MaxValue);
    private static int NextCopyId()
    {
        int id;
        do id = Interlocked.Increment(ref nextCopyId) & int.MaxValue; while (id == 0);
        return id;
    }

    private sealed record Selection(CopyStamp Stamp, int Id, int Characters, int Test, string Request, string Compression,
        LiteLink[] Modern, LiteLink[] Legacy, double Started);
    private static Selection preparing;
    private static string testPeer, testRoute, testCompression, testMode;

    internal static string CaptureMode(uint sequence)
    {
        lock (copyGate)
        {
            if (sequence == testSequence) return testToken > 0 ? testMode : "Classic";
            // Never republish a received copy. The helper can avoid opening
            // the clipboard at all when it sees our own completed write.
            return IsOurWrite(sequence) ? "Ignore" : "Queued";
        }
    }

    internal static LiteLink[] Targets() => Common.Sk?.Hub.Active
        .Where(link => link.Alive && MachineStuff.InMachineMatrix(link.Name)).ToArray() ?? Array.Empty<LiteLink>();

    // Only the user's explicit Copy all action may share the diagnostic report.
    internal static void CopyUserText(string text)
    {
        double start = ProbeHistory.Clock;
        uint sequence;
        int ticket;
        lock (copyGate)
        {
            SystemClipboard.SetText(text);
            sequence = RecordWrite();
            ticket = BeginSelection(sequence, text.Length + 3 + TEXT_TYPE_SEP.Length, 0, explicitCopy: true);
        }
        if (ticket == 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                double encode = ProbeHistory.Clock;
                byte[] bytes = CompressText("TXT" + text + TEXT_TYPE_SEP, true);
                PackedText(sequence, ticket, bytes, start, ProbeHistory.Clock - encode, ProbeHistory.Clock);
            }
            catch (Exception error) { ClipboardActivity.Record("Mini Log", error.GetType().Name, 0, start); }
        });
    }

    internal static void CopyTestText(string text, ClipboardSample sample) =>
        _ = CopyTestText(text, sample, 0, null);

    internal static uint CopyTestText(string text, ClipboardSample sample, uint expectedSequence, string peer,
        string route = "Auto", string compression = "Fast", string mode = "Classic")
    {
        if (!ClipboardSample.TryParse(text, out var test) || test != sample) throw new ArgumentException("Invalid text sample.");
        return WriteTest(() =>
        {
            if (mode is "Snapshot" or "Deferred") ClipboardCapture.WriteSnapshotText(text);
            else
            {
                var data = new DataObject();
                data.SetText(text, System.Windows.Forms.TextDataFormat.UnicodeText);
                SystemClipboard.SetDataObject(data, true, 0, 0);
            }
        }, sample, expectedSequence, peer, route, compression, mode, text);
    }

    internal static uint CopyTestImage(Bitmap image, ClipboardSample sample, uint expectedSequence, string peer, string route = "Auto")
    {
        if (!ClipboardPicture.TrySample(image, out var test) || test != sample) throw new ArgumentException("Invalid image sample.");
        return WriteTest(() =>
        {
            var data = new DataObject();
            data.SetImage(image);
            SystemClipboard.SetDataObject(data, true, 0, 0);
        }, sample, expectedSequence, peer, route, "PNG", "Classic");
    }

    private static uint WriteTest(Action write, ClipboardSample sample, uint expected, string peer, string route, string compression, string mode,
        string plain = null)
    {
        // Never let an internal WinForms retry overwrite a newer user copy.
        // A zero expectation means a standalone test, still bound to the
        // sequence at its first attempt. Do not sleep while holding copyGate.
        if (expected == 0) expected = GetClipboardSequenceNumber();
        double start = 0;
        for (int attempt = 0; ; attempt++)
        {
            if (attempt != 0) System.Threading.Thread.Sleep(12);
            lock (copyGate)
            {
                if (peer != null && (!CanShare || !Targets().Any(l => l.AcceptsCopies && l.ConnectedName == peer))) return 0;
                if (expected != GetClipboardSequenceNumber()) return 0;
                if (attempt == 0) start = ProbeHistory.Clock;
                try
                {
                    if (plain != null && mode is ("Classic" or "Queued") &&
                        Common.MainForm is { IsHandleCreated: true, IsDisposed: false } form)
                    {
                        if (!TryWritePlain(form.Handle, plain, expected, out uint committedSequence) ||
                            committedSequence != GetClipboardSequenceNumber()) return 0;
                        testSequence = committedSequence;
                    }
                    else
                    {
                        // A marked comparison, bitmap or isolated test fixture.
                        write();
                        testSequence = GetClipboardSequenceNumber();
                    }
                }
                catch (ExternalException) when (attempt < 8) { continue; }
                double written = ProbeHistory.Clock - start;
                testToken = CanShare ? sample.Token : 0;
                testPeer = peer;
                testRoute = route;
                testCompression = compression;
                testMode = mode;
                ClipboardTrial.Start(sample, start, testToken != 0, compression, written, mode);
                if (testToken == 0) ClearOldOffer();
                return testSequence;
            }
        }
    }

    // A positive ticket requests fast compression, a negative one optimal.
    // Returning zero avoids sending stale or reflected selections over IPC.
    internal static int BeginText(uint sequence, int characters, int sample) =>
        BeginSelection(sequence, characters, sample);

    private static int BeginSelection(uint sequence, int characters, int sample, bool explicitCopy = false, bool image = false,
        int imageSize = 0)
    {
        lock (copyGate)
        {
            if (sequence == 0 || sequence != GetClipboardSequenceNumber()) return 0;
            bool testing = testToken > 0 && sequence == testSequence && !explicitCopy;
            if (testing)
            {
                if (testToken != sample) return 0;
                testToken = 0;
                Volatile.Write(ref lastWrite, sequence);
            }
            else if (!explicitCopy && IsOurWrite(sequence)) return 0;
            if (!CanShare || (!image && (characters <= 0 || characters > ClipboardTextDecoder.MaxCharacters)))
            {
                ClearOldOffer();
                return 0;
            }
            if (preparing?.Stamp.Sequence == sequence || Published?.Sequence == sequence) return 0;
            // A synthetic clipboard item cannot be forwarded to another peer
            // by a reflected clipboard event or an automatic delayed pull.
            if (!testing && sample != 0) return 0;
            var stamp = new CopyStamp(Interlocked.Increment(ref nextOrder), sequence);
            if (!stamp.Claim()) return 0;
            ClearOfferCore();
            var links = Targets();
            if (testing) links = links.Where(l => l.ConnectedName == testPeer && l.AcceptsCopies).Take(1).ToArray();
            int id = NextCopyId(), token = testing ? sample : 0;
            // PNGs keep their existing thresholds. Large images continue to
            // be offered on switch. FileDrop never enters this path.
            bool negotiate = !image || imageSize <= AutomaticLimit;
            var modern = links.Where(l => negotiate && l.Announce(id, token, image)).ToArray();
            var legacy = testing ? Array.Empty<LiteLink>() : links.Where(l => !negotiate || !l.ClipboardReady).ToArray();
            preparing = new Selection(stamp, id, characters, token, testing ? testRoute : "Auto",
                image ? "PNG" : testing ? testCompression : "Fast", modern, legacy, ProbeHistory.Clock);
            return preparing.Compression == "Optimal" ? -id : id;
        }
    }

    // Keep the existing helper entry point for previous callbacks and images.
    internal static void CaptureLocalCopy(ByteArrayOrString data, uint sequence)
    {
        double start = ProbeHistory.Clock;
        if (data.IsByteArray)
        {
            PackedImage(sequence, data.GetByteArray(), 0, start, 0, start);
            return;
        }
        string text = data.GetString();
        ClipboardTrial.TrySample(text, out var sample);
        int ticket = BeginText(sequence, text?.Length ?? 0, sample.Token);
        if (ticket == 0) return;
        byte[] packed = CompressText(text, ticket > 0);
        PackedText(sequence, Math.Abs(ticket), packed, start, ProbeHistory.Clock - start, ProbeHistory.Clock);
    }

    internal static void PackedImage(uint sequence, byte[] data, int token, double capturedAt, double compressionMs, double sentAt)
    {
        if (data == null || data.Length == 0 || data.Length > 50 * 1024 * 1024) return;
        int ticket = BeginSelection(sequence, 0, token, image: true, imageSize: data.Length);
        if (ticket != 0) PackedText(sequence, ticket, data, capturedAt, compressionMs, sentAt);
    }

    internal static void PackedText(uint sequence, int id, byte[] bytes, double capturedAt, double compressionMs, double sentAt)
    {
        double arrived = ProbeHistory.Clock;
        lock (copyGate)
        {
            var selection = preparing;
            if (selection == null || selection.Id != id || selection.Stamp.Sequence != sequence ||
                !selection.Stamp.Current || !CanShare || bytes is not { Length: > 0 and <= 68 * 1024 * 1024 }) return;
            preparing = null;
            HasSwitchedMachineSinceLastCopy = false;
            var copy = new CopyData(bytes, selection.Characters == 0, null, selection.Characters, sequence)
            {
                Id = id, Test = selection.Test, Request = selection.Request, Modern = selection.Modern,
            };
            Published = copy;
            string route = copy.Modern.Length > 0 ? copy.FastRoute : copy.Route;
            ClipboardActivity.Record(route, "Prepared", bytes.Length, selection.Started, copy.Characters);
            ClipboardTrial.Prepared(copy, route, capturedAt, compressionMs, Math.Max(0, arrived - sentAt));
            foreach (var link in selection.Modern) link.QueueClipboard(copy);
            foreach (var link in selection.Legacy)
            {
                if (!link.Alive || !copy.Available) continue;
                if (bytes.Length > AutomaticLimit) Common.SendPackage(link.Peer, PackageType.Clipboard);
                else link.QueueClipboard(copy);
            }
            Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE] { bytes.Length > AutomaticLimit ?
                Common.ICON_BIG_CLIPBOARD : Common.ICON_SMALL_CLIPBOARD, -1, -1, -1 });
        }
    }

    internal static void CancelTest(int token)
    {
        lock (copyGate)
        {
            if (testToken == token)
            {
                testToken = 0;
                if (testSequence == GetClipboardSequenceNumber()) Volatile.Write(ref lastWrite, testSequence);
            }
            if (preparing?.Test == token || Published?.Test == token) ClearOldOffer();
        }
    }
}
