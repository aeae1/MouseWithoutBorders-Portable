// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace MouseWithoutBorders.Core;

// An offline receiver exercise. Feed the actual frame readers synthetic,
// already decrypted bytes. Keep selection state and delivery entirely local.
internal static class ClipboardStress
{
    internal sealed record Result(string Scenario, string Route, int Bytes, double ElapsedMs, bool Passed, string Outcome);

    private enum Mode
    {
        Normal, Bursts, Limited, Drop, Replace, Disable, Corrupt, Order, Reuse,
        Cancel, Late, Padding, Truncate, File, Duplicate, WrongReply, BadControl,
        Opposing, Busy, BusyChanged, Rich, Below, Exact, Above,
        Replay, DelayedClear, NewLocal, Tie, Oversized, Aborted, RichExact, RichOver, Separator, BusyRead, BusyNew,
    }

    private sealed record Scenario(string Name, string Route, Mode Mode, string Outcome);
    private static readonly Scenario[] Plan =
    [
        new("Bursts and pauses", "Inline", Mode.Bursts, "All bytes matched"),
        new("Drop during a slice", "Inline", Mode.Drop, "Recovered on fresh stream"),
        new("Replace between slices", "Inline", Mode.Replace, "Only new copy delivered"),
        new("Sharing off then on", "Inline", Mode.Disable, "Old bytes drained and ignored"),
        new("Damaged slice", "Inline", Mode.Corrupt, "Checksum rejected"),
        new("Skipped slice", "Inline", Mode.Order, "Bad offset rejected"),
        new("256 KiB/s limit", "Persistent", Mode.Limited, "All bytes matched"),
        new("Two copies in one stream", "Persistent", Mode.Reuse, "Both copies matched"),
        new("Drop halfway through", "Persistent", Mode.Drop, "Recovered on fresh stream"),
        new("Cancel during a read", "Persistent", Mode.Cancel, "No partial delivery"),
        new("New inline copy arrives", "Persistent", Mode.Replace, "Only new copy delivered"),
        new("Replace at final byte", "Persistent", Mode.Late, "Old copy never committed"),
        new("Corrupt control frame", "Persistent", Mode.BadControl, "Rejected before payload"),
        new("Unexpected file", "Persistent", Mode.File, "File header rejected"),
        new("Missing final byte", "Persistent", Mode.Truncate, "No completion reply"),
        new("Invalid padding", "Persistent", Mode.Padding, "No completion reply"),
        new("Lost reply and replay", "Persistent", Mode.Duplicate, "Exactly one delivery"),
        new("Wrong reply ID", "Persistent", Mode.WrongReply, "No payload sent"),
        new("One-shot short reads", "Background", Mode.Bursts, "One copy, then closed"),
        new("Local copy at final byte", "Persistent", Mode.Opposing, "Local selection kept"),
        new("Busy clipboard", "Inline", Mode.Busy, "Retry delivered once"),
        new("Local copy during retry", "Inline", Mode.BusyChanged, "Stale retry skipped"),
        new("Rich Unicode snapshot", "Inline", Mode.Rich, "Text, RTF and HTML matched"),
        new("65,535 packed bytes", "Inline", Mode.Below, "Inline data matched"),
        new("65,536 packed bytes", "Inline", Mode.Exact, "Inline data matched"),
        new("65,537 packed bytes", "Persistent", Mode.Above, "Persistent data matched"),
        new("Delayed clear and replay", "Inline", Mode.DelayedClear, "Newer copy stayed available"),
        new("Copy after remote clear", "Inline", Mode.NewLocal, "New local copy won"),
        new("Simultaneous copies", "Local", Mode.Tie, "Both peers chose the same winner in 512 races"),
        new("Oversize clear and replay", "Inline", Mode.Oversized, "No old text delivered"),
        new("Abort after clear", "Persistent", Mode.Aborted, "No partial or late text delivered"),
        new("8.8M formatted text", "Local", Mode.RichExact, "All formats matched"),
        new("Above formatting allowance", "Local", Mode.RichOver, "No partial text encoded"),
        new("Delimiter inside text", "Local", Mode.Separator, "Text and formatting preserved"),
        new("Empty clipboard read", "Local", Mode.BusyRead, "Recovered after one retry"),
        new("Copy during capture retry", "Local", Mode.BusyNew, "Abandoned outdated capture"),
    ];

    internal static int Count => Plan.Length;

    // The peer runs the same ordered scenarios. Exchange only a byte count,
    // success bit and elapsed time. Labels are derived from the local recipe.
    internal static (int Count, int Duration) Pack(Result result) =>
        (result.Passed ? result.Bytes : ~result.Bytes, ClipboardProtocol.Micros(result.ElapsedMs));

    internal static Result Unpack(int index, int count, int duration)
    {
        bool passed = count >= 0;
        int bytes = passed ? count : ~count;
        if ((uint)index >= (uint)Count || bytes > 16 * 1024 * 1024 || duration < 0)
            throw new InvalidOperationException("Invalid simulation result.");
        var scenario = Plan[index];
        return new Result(scenario.Name, scenario.Route, bytes, duration / 1000.0, passed,
            passed ? scenario.Outcome : "Failed on the other PC");
    }

    internal static void Run(Action<Result> report, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(report);
        token.ThrowIfCancellationRequested();
        var first = new Sample(41, 270_000);
        var next = new Sample(42, 18_000);
        foreach (var scenario in Plan)
        {
            token.ThrowIfCancellationRequested();
            var probe = new Probe(first, next, token);
            double start = ProbeHistory.Clock;
            bool passed = false;
            string outcome = scenario.Outcome;
            try
            {
                probe.Check(scenario);
                passed = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                // No input bytes, file names, stack traces or exception messages.
                outcome = error is InvalidOperationException ? "Unexpected delivery or reply" : error.GetType().Name;
            }
            token.ThrowIfCancellationRequested();
            report(new Result(scenario.Name, scenario.Route, probe.Bytes, ProbeHistory.Clock - start, passed, outcome));
        }
    }

    private sealed class Sample
    {
        internal readonly int Id;
        internal readonly string Text;
        internal readonly byte[] Packed;

        internal Sample(int id, int characters)
        {
            Id = id;
            Text = "TXT" + new ClipboardSample(id, characters, 1).Generate() + Clipboard.TEXT_TYPE_SEP;
            Packed = Clipboard.CompressText(Text, fast: true);
        }

        internal Sample(int id, string text, byte[] packed) => (Id, Text, Packed) = (id, text, packed);

        // Stored DEFLATE blocks give exact sizes independent of the compressor.
        // The optional empty block keeps the UTF-16 body an even length.
        internal static Sample Boundary(int length)
        {
            int blocks = length % 2 == 0 ? 2 : 1;
            int characters = (length - blocks * 5) / 2 - 3 - Clipboard.TEXT_TYPE_SEP.Length;
            string text = "TXT" + new ClipboardSample(47, characters, 1).Generate() + Clipboard.TEXT_TYPE_SEP;
            byte[] raw = System.Text.Encoding.Unicode.GetBytes(text);
            byte[] packed = new byte[length];
            int offset = 0;
            for (int i = 0; i < blocks; ++i)
            {
                bool last = i == blocks - 1;
                ushort count = checked((ushort)(last ? raw.Length : 0));
                packed[offset++] = (byte)(last ? 1 : 0);
                BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(offset), count);
                BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(offset + 2), unchecked((ushort)~count));
                offset += 4;
            }
            Require(raw.Length + offset == length);
            raw.CopyTo(packed, offset);
            return new Sample(47, text, packed);
        }
    }

    // Short reads never return zero before EOF. Interrupt at known byte
    // positions instead of racing a timer against a fast machine.
    private sealed class Feed(ReadOnlyMemory<byte> data, CancellationToken token, Mode mode, Action<int> progress) : Stream
    {
        private readonly double started = ProbeHistory.Clock;
        private int reads, offset;
        public override int Read(byte[] buffer, int start, int count) => Read(buffer.AsSpan(start, count));
        public override int Read(Span<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (offset == data.Length || buffer.IsEmpty) return 0;
            ReadOnlySpan<int> sizes = [1, 3, 19, 1397, 7, 4091, 67, 811, 8192];
            int count = Math.Min(Math.Min(buffer.Length, data.Length - offset), sizes[reads++ % sizes.Length]);
            int wait = mode switch
            {
                Mode.Bursts when reads % 43 == 0 => 27,
                Mode.Limited => (int)Math.Ceiling((offset + count) * 1000.0 / (256 * 1024) - (ProbeHistory.Clock - started)),
                _ => 0,
            };
            if (wait > 0 && token.WaitHandle.WaitOne(wait)) token.ThrowIfCancellationRequested();
            data.Span.Slice(offset, count).CopyTo(buffer);
            offset += count;
            progress(count);
            return count;
        }

        public override long Position { get => offset; set => throw new NotSupportedException(); }
        public override long Length => data.Length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException();
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException();
    }

    private sealed class Probe(Sample first, Sample next, CancellationToken token)
    {
        private Sample current;
        private int delivered, lastId;
        internal int Bytes { get; private set; }

        private void Accept(int id, byte[] data, bool image, string route, string expectedRoute)
        {
            Require(current != null && current.Id == id && !image && route == expectedRoute);
            Require(data.AsSpan().SequenceEqual(current.Packed) && ClipboardTextDecoder.Decode(data) == current.Text);
            delivered++;
            lastId = id;
            current = null;
        }

        internal void Check(Scenario scenario)
        {
            current = first;
            var mode = scenario.Mode;
            if (mode is Mode.DelayedClear or Mode.NewLocal or Mode.Tie or Mode.Oversized)
            {
                Ordering(mode);
                return;
            }
            if (mode == Mode.Aborted) { AbortedTransfer(); return; }
            if (mode is Mode.RichExact or Mode.RichOver or Mode.Separator) { Formats(mode); return; }
            if (mode is Mode.BusyRead or Mode.BusyNew) { Capture(mode); return; }
            if (mode is Mode.Below or Mode.Exact or Mode.Above)
            {
                Boundary(scenario);
                return;
            }
            if (mode is Mode.Rich or Mode.Busy or Mode.BusyChanged)
            {
                Isolated(() =>
                {
                    if (mode == Mode.Rich) RichSnapshot();
                    else Contention(mode);
                });
                return;
            }
            if (scenario.Route == "Inline") Inline(mode);
            else Channel(mode, scenario.Route == "Persistent");
            switch (mode)
            {
                case Mode.Reuse:
                    Require(delivered == 2 && lastId == next.Id);
                    break;
                case Mode.Replace or Mode.Late or Mode.Drop or Mode.Disable:
                    Require(delivered == 1 && lastId == next.Id);
                    break;
                case Mode.Bursts or Mode.Limited or Mode.Duplicate:
                    Require(delivered == 1 && lastId == first.Id);
                    break;
                default:
                    Require(delivered == 0);
                    break;
            }
        }

        // Use the shipping clock and two independent endpoints. The pending
        // data itself is handled by the production inline / stream readers.
        private void Ordering(Mode mode)
        {
            var a = new ClipboardClock();
            var b = new ClipboardClock();
            var older = a.Local(8);
            if (mode == Mode.Tie)
            {
                for (uint i = 1; i <= 512; i++)
                {
                    token.ThrowIfCancellationRequested();
                    uint sender = i % 2 == 0 ? 3u : 7u;
                    uint other = 10 - sender;
                    var left = new ClipboardClock();
                    var right = new ClipboardClock();
                    left.Synchronize(i);
                    right.Synchronize(i);
                    var x = left.Local(sender);
                    var y = right.Local(other);
                    bool xWon = right.Accept(x), yWon = left.Accept(y);
                    Require(xWon == (sender > other) && yWon != xWon);
                    Require(!left.Accept(y) && !right.Accept(x));
                    var later = right.Local(other);
                    Require(later.Counter > x.Counter && left.Accept(later));
                    Require(!right.Accept(x) && !left.Accept(y));
                }
                return;
            }
            if (mode == Mode.DelayedClear)
            {
                var newer = a.Local(8);
                Require(b.Accept(newer));
                current = next;
                Slices(Reader(), next, Mode.Normal);
                Require(!b.Accept(older) && !b.Accept(newer));
            }
            else
            {
                Require(b.Accept(older));
                if (mode == Mode.Oversized)
                {
                    var clear = a.Local(8);
                    Require(!ClipboardTextPolicy.Fits(8_000_001, 0, 0));
                    Require(b.Accept(clear) && !b.Accept(older));
                    current = null;
                }
                else
                {
                    var local = b.Local(2);
                    Require(a.Accept(local) && !b.Accept(older));
                    current = next;
                    Slices(Reader(), next, Mode.Normal);
                }
            }

            // A late old frame must be drained without a second delivery.
            Slices(Reader(), first, Mode.Replay);
            if (mode == Mode.Oversized) Require(delivered == 0 && lastId == 0);
            else Require(delivered == 1 && lastId == next.Id);
        }

        private void Formats(Mode mode)
        {
            if (mode == Mode.RichOver)
            {
                Require(!ClipboardTextPolicy.Fits(8_000_000, 400_000, 400_001));
                Require(!ClipboardTextPolicy.Fits(128, int.MaxValue, int.MaxValue));
                Expect<InvalidDataException>(() => ClipboardTextPolicy.Encode(
                    new string('p', 8_000_000), new string('r', 400_000), new string('h', 400_001)));
                return;
            }
            bool large = mode == Mode.RichExact;
            string plain = large ? new string('p', 8_000_000) : "prefix" + Clipboard.TEXT_TYPE_SEP + "suffix";
            string rich = large ? new string('r', 400_000) : @"{\rtf1 " + Clipboard.TEXT_TYPE_SEP + "}";
            string html = large ? new string('h', 400_000) : "<b>Résumé</b>";
            string wire = ClipboardTextPolicy.Encode(plain, rich, html);
            var packed = Clipboard.CompressText(wire, fast: true);
            Bytes = packed.Length;
            var copy = ClipboardTextPolicy.Decode(ClipboardTextDecoder.Decode(packed, ClipboardTextPolicy.MaxWire));
            Require(copy.Plain == plain && copy.Rtf == rich && copy.Html == html);
        }

        private void Capture(Mode mode)
        {
            int attempts = 0, waits = 0;
            bool valid = true;
            int result = ClipboardCaptureRecovery.RetryAsync(() => valid,
                _ => ++attempts == 1 ? ClipboardIssue.CaptureText : 0,
                ms =>
                {
                    waits++;
                    Require(ms > 0);
                    if (mode == Mode.BusyNew) valid = false;
                    return System.Threading.Tasks.Task.CompletedTask;
                }).GetAwaiter().GetResult();
            Require(waits == 1);
            if (mode == Mode.BusyNew) Require(attempts == 1 && result == ClipboardIssue.Changed);
            else Require(attempts == 2 && result == 0);
            uint seen = 18;
            Require(ClipboardCaptureRecovery.Observe(ref seen, 19, true));
            Require(!ClipboardCaptureRecovery.Observe(ref seen, 19, false));
        }

        private void AbortedTransfer()
        {
            // At the first pause revoke the active receive ID. The stream may
            // still have queued bytes. Neither partial nor late data may land.
            byte[] wire = Frame(first, true, Mode.Normal);
            using var input = new Feed(wire, token, Mode.Bursts, count =>
            {
                Bytes += count;
                if (Bytes >= 65536) current = null;
            });
            using var replies = new MemoryStream();
            Require(!ClipboardChannel.ReceiveOne(input, replies, id => current?.Id == id,
                (id, data, image, route, _) => Accept(id, data, image, route, "Persistent")));
            Require(input.Position < wire.Length && delivered == 0);
            Require(replies.ToArray().AsSpan().SequenceEqual(Ready(first.Id)));
            Slices(Reader(), first, Mode.Replay);
            Require(delivered == 0);
        }

        private void Boundary(Scenario scenario)
        {
            int length = scenario.Mode switch { Mode.Below => 65535, Mode.Exact => 65536, _ => 65537 };
            var sample = current = Sample.Boundary(length);
            Require(Clipboard.NewRoute(sample.Packed.Length, "Auto") == scenario.Route);
            if (scenario.Route == "Inline") Slices(Reader(), sample, Mode.Normal);
            else
            {
                using var input = new Feed(Frame(sample, true, Mode.Normal), token, Mode.Normal, count => Bytes += count);
                using var replies = new MemoryStream();
                Require(ClipboardChannel.ReceiveOne(input, replies, id => current?.Id == id,
                    (id, data, image, route, _) => Accept(id, data, image, route, "Persistent")));
                Require(input.Position == input.Length && replies.Length == 2 * Package.PACKAGE_SIZE);
            }
            Require(delivered == 1 && lastId == sample.Id);
        }

        // Retry pumps messages. Keep that pump and the synthetic DataObject
        // on a dedicated STA with no application windows or real clipboard.
        private static void Isolated(Action action)
        {
            Exception failure = null;
            var worker = new System.Threading.Thread(() =>
            {
                try { action(); }
                catch (Exception error) { failure = error; }
            }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            if (!worker.Join(5000)) throw new TimeoutException();
            if (failure != null) throw failure;
        }

        private void RichSnapshot()
        {
            var source = new System.Windows.Forms.DataObject();
            string plain = new ClipboardSample(46, 4097, 1, true).Generate();
            const string rtf = @"{\rtf1\ansi\b Test}";
            const string html = "<html><b>日本語</b></html>";
            source.SetData(System.Windows.Forms.DataFormats.UnicodeText, false, plain);
            source.SetData(System.Windows.Forms.DataFormats.Rtf, false, rtf);
            source.SetData(System.Windows.Forms.DataFormats.Html, false, html);
            var capture = new ClipboardCapture("Snapshot", ProbeHistory.Clock);
            string text = FormHelper.GetClipboardText(source, ref capture);
            string sep = Clipboard.TEXT_TYPE_SEP;
            Require(text == $"TXT{plain}{sep}RTF{rtf}{sep}HTM{html}{sep}");
            var sample = current = new Sample(46, text, Clipboard.CompressText(text, fast: true));
            Slices(Reader(), sample, Mode.Normal);
            Require(delivered == 1 && lastId == sample.Id);
        }

        private void Contention(Mode mode)
        {
            int attempts = 0;
            var reader = new ClipboardInline((_, id, bytes, image, route, _) =>
            {
                bool success = IpcChannelHelper.Retry("Simulated write", () =>
                {
                    attempts++;
                    if (current?.Id != id) return false;
                    if (attempts == 1) throw new System.Runtime.InteropServices.ExternalException();
                    Accept(id, bytes, image, route, "Inline");
                    return true;
                }, _ => { }, () => { if (mode == Mode.BusyChanged) current = next; });
                Require(success == (mode == Mode.Busy));
            }, (_, id) => current?.Id == id);
            Slices(reader, first, Mode.Normal);
            Require(attempts == 2);
            if (mode == Mode.Busy) Require(delivered == 1 && lastId == first.Id);
            else Require(delivered == 0 && current == next);
        }

        private ClipboardInline Reader() => new(
            (_, id, bytes, image, route, _) => Accept(id, bytes, image, route, "Inline"),
            (_, id) => current?.Id == id);

        private void Inline(Mode mode)
        {
            var reader = Reader();
            if (mode == Mode.Drop)
            {
                Expect<EndOfStreamException>(() => Slices(reader, first, mode));
                Require(Bytes == ClipboardInline.Slice + 13);
                reader = Reader();
            }
            else if (mode is Mode.Order or Mode.Corrupt)
            {
                Expect<InvalidDataException>(() => Slices(reader, first, mode));
                Require(Bytes == ClipboardInline.Slice * (mode == Mode.Order ? 1 : 2));
                return;
            }
            else Slices(reader, first, mode);
            if (mode is Mode.Disable or Mode.Replace or Mode.Drop)
            {
                Require(delivered == 0);
                current = next;
                Slices(reader, next, Mode.Normal);
            }
        }

        private void Slices(ClipboardInline reader, Sample sample, Mode mode)
        {
            const int slice = ClipboardInline.Slice;
            int total = sample.Packed.Length;
            byte[] wire = new byte[ClipboardInline.Padded(total)];
            sample.Packed.CopyTo(wire, 0);
            if (mode == Mode.Corrupt) wire[slice + 13] ^= 1;
            int end = mode == Mode.Drop ? slice + 13 : wire.Length;
            using var input = new Feed(wire.AsMemory(0, end), token, mode, count => Bytes += count);
            Span<byte> hash = stackalloc byte[32];
            for (int offset = 0; offset < total; offset += slice)
            {
                if (mode == Mode.Replace && offset == 2 * slice) return;
                SHA256.HashData(sample.Packed.AsSpan(offset, Math.Min(slice, total - offset)), hash);
                var header = new DATA
                {
                    Type = PackageType.Hi, Id = sample.Id,
                    Md = new MOUSEDATA { dwFlags = ClipboardInline.Tag, X = total,
                        Y = mode == Mode.Order && offset == slice ? 2 * slice : offset,
                        WheelDelta = BinaryPrimitives.ReadInt32LittleEndian(hash) },
                };
                bool enabled = mode == Mode.Replay ? current?.Id == sample.Id : !(mode == Mode.Disable && offset == slice);
                reader.ReadSlice(input, (ID)7, header, enabled);
            }
            Require(input.Position == input.Length);
        }

        // Supply the server's READY in memory to exercise the real request
        // encoder. No machine identity, live offer or send budget is involved.
        private static byte[] Ready(int id)
        {
            byte[] reply = new byte[Package.PACKAGE_SIZE];
            "MWBCLIP1"u8.CopyTo(reply);
            BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(8), id);
            reply[12] = 3;
            return reply;
        }

        private static byte[] Frame(Sample sample, bool reuse, Mode mode)
        {
            using var wire = new MemoryStream();
            using var ready = new MemoryStream(Ready(sample.Id));
            ClipboardChannel.Begin(wire, ready, sample.Id, reuse);
            wire.Write(new TransferHeader(sample.Packed.Length, mode == Mode.File ? "unexpected.bin" : "text").Encode());
            wire.Write(sample.Packed);
            FileTransferEngine.WritePadding(wire, sample.Packed.Length);
            var bytes = wire.ToArray();
            if (mode == Mode.BadControl) bytes[0] ^= 1;
            if (mode == Mode.Padding) bytes[^1] ^= 1;
            return bytes;
        }

        private void Channel(Mode mode, bool reuse)
        {
            if (mode == Mode.WrongReply)
            {
                using var reply = new Feed(Ready(next.Id), token, mode, count => Bytes += count);
                using var request = new MemoryStream();
                Expect<InvalidDataException>(() => ClipboardChannel.Begin(request, reply, first.Id, reuse));
                Require(request.Length == Package.PACKAGE_SIZE);
                return;
            }
            byte[] wire = Frame(first, reuse, mode);
            if (mode == Mode.Reuse) wire = [.. wire, .. Frame(next, true, Mode.Normal)];
            int end = mode switch { Mode.Drop => wire.Length / 2, Mode.Truncate => wire.Length - 1, _ => wire.Length };
            using var local = CancellationTokenSource.CreateLinkedTokenSource(token);
            void Progress(int count)
            {
                Bytes += count;
                if (mode == Mode.Cancel && Bytes >= 65536) local.Cancel();
                if (mode == Mode.Opposing && Bytes == end) current = next;
                if (current == first && ((mode == Mode.Replace && Bytes >= 65536) || (mode == Mode.Late && Bytes == end)))
                {
                    current = next;
                    Slices(Reader(), next, Mode.Normal);
                }
            }
            using var input = new Feed(wire.AsMemory(0, end), local.Token, mode, Progress);
            using var replies = new MemoryStream();
            bool Receive() => ClipboardChannel.ReceiveOne(input, replies, id => current?.Id == id,
                (id, data, image, route, _) => Accept(id, data, image, route, reuse ? "Persistent" : "Background"));
            switch (mode)
            {
                case Mode.Drop or Mode.Truncate:
                    Expect<EndOfStreamException>(() => Receive());
                    Require(input.Position == end);
                    break;
                case Mode.Cancel:
                    Expect<OperationCanceledException>(() => Receive());
                    Require(local.IsCancellationRequested && input.Position < end);
                    break;
                case Mode.File or Mode.Padding or Mode.BadControl:
                    Expect<InvalidDataException>(() => Receive());
                    Require(input.Position == (mode switch
                    {
                        Mode.BadControl => Package.PACKAGE_SIZE,
                        Mode.File => Package.PACKAGE_SIZE + TransferHeader.Size,
                        _ => end,
                    }));
                    break;
                case Mode.Replace or Mode.Late or Mode.Opposing:
                    Require(!Receive());
                    Require(mode == Mode.Replace ? input.Position < end : input.Position == end);
                    if (mode == Mode.Opposing) Require(current == next);
                    break;
                default:
                    Require(Receive() == reuse);
                    if (mode == Mode.Reuse) { current = next; Require(Receive()); }
                    Require(input.Position == input.Length);
                    CheckReplies(replies, mode);
                    return;
            }
            if (mode == Mode.BadControl) Require(replies.Length == 0);
            else Require(replies.ToArray().AsSpan().SequenceEqual(Ready(first.Id)));
            if (mode == Mode.Drop)
            {
                current = next;
                using var fresh = new Feed(Frame(next, true, Mode.Normal), token, Mode.Normal, count => Bytes += count);
                using var ack = new MemoryStream();
                Require(ClipboardChannel.ReceiveOne(fresh, ack, id => current?.Id == id,
                    (id, data, image, route, _) => Accept(id, data, image, route, "Persistent")));
                Require(fresh.Position == fresh.Length && ack.Length == 2 * Package.PACKAGE_SIZE);
            }
        }

        private void CheckReplies(MemoryStream replies, Mode mode)
        {
            replies.Position = 0;
            void Check(int id)
            {
                byte[] ready = new byte[Package.PACKAGE_SIZE];
                replies.ReadExactly(ready);
                Require(ready.AsSpan().SequenceEqual(Ready(id)));
                if (mode == Mode.Duplicate)
                {
                    // Delivery succeeded, but the client loses the DONE frame.
                    Require(replies.Length == 2 * Package.PACKAGE_SIZE);
                    replies.SetLength(replies.Position);
                    Expect<EndOfStreamException>(() => ClipboardChannel.Finish(replies, id));
                }
                else ClipboardChannel.Finish(replies, id);
            }
            Check(first.Id);
            if (mode == Mode.Reuse) Check(next.Id);
            Require(replies.Position == replies.Length);
            if (mode != Mode.Duplicate) return;
            using var replay = new Feed(Frame(first, true, Mode.Normal), token, Mode.Normal, count => Bytes += count);
            using var refused = new MemoryStream();
            Require(!ClipboardChannel.ReceiveOne(replay, refused, id => current?.Id == id,
                (_, _, _, _, _) => throw new InvalidOperationException()));
            Require(replay.Position == Package.PACKAGE_SIZE && refused.Length == 0);
        }
    }
}
