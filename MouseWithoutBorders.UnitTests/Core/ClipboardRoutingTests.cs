// Licensed under the MIT license.
using System.Net.Sockets;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardRoutingTests
{
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
    private const int Slice = 64 * 1024;

    [TestMethod]
    public void RoutingUsesCompressedBytesAndDecodedCharactersWithInclusiveLimits()
    {
        foreach (int delta in new[] { -1, 0, 1 })
        {
            string small = delta <= 0 ? "Inline" : "Background";
            Assert.AreEqual(small, Clipboard.RouteFor(3072 + delta, true, 0));
            Assert.AreEqual(small, Clipboard.RouteFor(16 * 1024 + delta, false, 256 * 1024));
            Assert.AreEqual(small, Clipboard.RouteFor(1, false, 256 * 1024 + delta));
            foreach (bool image in new[] { false, true })
                Assert.AreEqual(delta <= 0 ? "Background" : "On switch",
                    Clipboard.RouteFor(8 * 1024 * 1024 + delta, image, 0));
        }
    }

    [TestMethod]
    public void ClipboardHeadersAndDecodedTextRejectOnlyValuesAboveTheirCaps()
    {
        foreach (string format in new[] { "text", "image" })
        {
            const long cap = TransferHeader.MaxClipboardBytes;
            foreach (long length in new[] { cap - 1, cap })
            {
                var header = new TransferHeader(length, format);
                Assert.AreEqual(header, TransferHeader.Parse(header.Encode()));
            }
            Assert.ThrowsException<InvalidDataException>(() => new TransferHeader(cap + 1, format).Encode());
        }

        // Cross a decoder buffer boundary without allocating a maximum-size selection.
        const int limit = 16384;
        foreach (int count in new[] { limit - 1, limit })
        {
            string text = new('x', count);
            Assert.AreEqual(text, ClipboardTextDecoder.Decode(Clipboard.CompressText(text), limit));
        }
        byte[] tooLong = Clipboard.CompressText(new string('x', limit + 1));
        Assert.ThrowsException<InvalidDataException>(() => ClipboardTextDecoder.Decode(tooLong, limit));
    }

    [TestMethod]
    public void LateBackgroundHandshakeAndCompletionCannotReplaceNewerInlineOrLocalCopy()
    {
        // Sequence zero keeps this deterministic without reading or replacing the Windows clipboard.
        var order = typeof(Clipboard).GetField("currentOrder", PrivateStatic)!;
        long previous = (long)order.GetValue(null)!;
        try
        {
            var lateHandshake = new Clipboard.CopyStamp(previous + 1, 0);
            var inFlight = new Clipboard.CopyStamp(previous + 2, 0);
            var inline = new Clipboard.CopyStamp(previous + 3, 0);
            var local = new Clipboard.CopyStamp(previous + 4, 0);
            Assert.IsTrue(inFlight.Claim());
            Assert.IsTrue(inFlight.Current, "Reserving a later copy must not invalidate an authenticated copy.");
            Assert.IsTrue(inline.Claim());
            Assert.IsFalse(lateHandshake.Claim());
            Assert.IsFalse(inFlight.Current, "The older background transfer completed late.");
            Assert.IsTrue(inline.Current);
            Assert.IsFalse(inline.Claim(), "A duplicate cannot claim the same order twice.");
            Assert.IsTrue(local.Claim());
            Assert.IsFalse(inline.Current);
            Assert.IsFalse(inFlight.Claim());
            Assert.IsTrue(local.Current);
        }
        finally { order.SetValue(null, previous); }
    }

    [TestMethod]
    public void OlderBackgroundAndSwitchReceivesStopAtTheHeaderAfterANewerClaim()
    {
        var order = typeof(Clipboard).GetField("currentOrder", PrivateStatic)!;
        long previous = (long)order.GetValue(null)!;
        int icon = Common.toggleIconsIndex;
        try
        {
            WithSharing(() =>
            {
                var older = new Clipboard.CopyStamp(previous + 1, 0);
                var newer = new Clipboard.CopyStamp(previous + 2, 0);
                Assert.IsTrue(newer.Claim());
                foreach (bool pulled in new[] { false, true })
                {
                    // Incomplete by design so even a regression cannot set the OS clipboard.
                    using var input = new MemoryStream();
                    input.Write(new TransferHeader(100, pulled ? "image" : "text").Encode());
                    input.WriteByte(42);
                    input.Position = 0;
                    using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                    Clipboard.ReceiveAndProcessClipboardData("Peer", socket, input, ClipboardPostAction.Other, older, pulled);
                    Assert.AreEqual((long)TransferHeader.Size, input.Position);
                    Assert.IsTrue(newer.Current);
                }
            });
        }
        finally
        {
            Common.ToggleIconsIndex = icon;
            order.SetValue(null, previous);
        }
    }

    private static void WithSharing(Action run)
    {
        var original = Clipboard.Published;
        bool share = Setting.Values.ShareClipboard;
        bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
        var lastInput = typeof(LinkMetrics).GetField("lastInput", PrivateStatic)!;
        object? last = lastInput.GetValue(null);
        long bytes = LinkMetrics.Bytes;
        try
        {
            // Bypass the shared live bandwidth budgets even if a previous test sent input.
            lastInput.SetValue(null, -5000L);
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            Setting.Values.ShareClipboard = true;
            run();
        }
        finally
        {
            Clipboard.Published = original;
            Setting.Values.ShareClipboard = share;
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
            lastInput.SetValue(null, last);
            typeof(LinkMetrics).GetField("bytes", PrivateStatic)!.SetValue(null, bytes);
        }
    }

    [TestMethod]
    public void BackgroundCopyWritesHeaderExactPayloadAndFullOrPartialPadding()
    {
        WithSharing(() =>
        {
            foreach (bool image in new[] { false, true })
            foreach (int length in new[] { Slice - 1, Slice, Slice + 1, Slice * 2 + 13 })
            {
                byte[] data = new byte[length];
                new Random(length).NextBytes(data);
                var copy = Clipboard.Published = new Clipboard.CopyData(data, image);
                using var output = new MemoryStream();
                Clipboard.WriteCopy(output, copy, "Peer");
                byte[] wire = output.ToArray();
                Assert.AreEqual(new TransferHeader(length, image ? "image" : "text"),
                    TransferHeader.Parse(wire[..TransferHeader.Size]));
                int end = TransferHeader.Size + length;
                Assert.IsTrue(wire.AsSpan(TransferHeader.Size, length).SequenceEqual(data));
                CollectionAssert.AreEqual(new byte[32 - length % 32], wire[end..]);
            }
        });
    }

    // Trigger the event synchronously at a precise write boundary, without timing sleeps.
    private sealed class InterruptAfter(int offset, Action interrupt) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(buffer);
            if (Length == offset) interrupt();
        }
    }

    [TestMethod]
    public void ReplacementCancellationAndDisablingStopBeforeTheNextSliceOrPadding()
    {
        WithSharing(() =>
        {
            var payload = new byte[Slice + 13];
            foreach (int sent in new[] { 0, Slice, payload.Length })
            foreach (string reason in new[] { "replace", "cancel", "disable" })
            {
                Setting.Values.ShareClipboard = true;
                var copy = Clipboard.Published = new Clipboard.CopyData(payload, false);
                void Interrupt()
                {
                    if (reason == "replace") Clipboard.Published = new Clipboard.CopyData(payload, false);
                    else if (reason == "cancel") copy.Cancel();
                    else Setting.Values.ShareClipboard = false;
                }
                int cutoff = TransferHeader.Size + sent;
                using var output = new InterruptAfter(cutoff, Interrupt);
                Assert.ThrowsException<OperationCanceledException>(() => Clipboard.WriteCopy(output, copy, "Peer"));
                Assert.AreEqual((long)cutoff, output.Length, reason);
                Assert.IsFalse(copy.Available);
                using var retry = new MemoryStream();
                Assert.ThrowsException<OperationCanceledException>(() => Clipboard.WriteCopy(retry, copy, "Peer"));
                Assert.AreEqual(0L, retry.Length, "An unavailable copy must not send even a header.");
            }
        });
    }
}
