// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ClipboardSampleTests
{
    [TestMethod]
    public void SamplesHaveExactLengthsAndOnlyWindowsLineBreaks()
    {
        // Sweep the lengths where a log line may be cut between CR and LF.
        for (int pattern = 0; pattern <= 2; pattern++)
        for (int length = 128; length <= 384; length++)
        {
            var sample = new ClipboardSample(int.MaxValue, length, pattern);
            string plain = sample.Generate();
            Assert.AreEqual(length, plain.Length);
            Assert.AreEqual(plain, sample.Generate());
            Assert.IsTrue(plain.EndsWith("7FFFFFFF", StringComparison.Ordinal));
            Assert.IsFalse(plain.Replace("\r\n", "").AsSpan().ContainsAny('\r', '\n', '\0'));
            Assert.IsTrue(ClipboardSample.TryParse(plain, out var parsed));
            Assert.AreEqual(sample, parsed);
        }
    }

    private static int RoundTrip(int characters, int pattern)
    {
        var sample = new ClipboardSample(0x1234ABCD, characters, pattern);
        string wire = "TXT" + sample.Generate() + Clipboard.TEXT_TYPE_SEP;
        byte[] compressed = Clipboard.CompressText(wire);
        string decoded = ClipboardTextDecoder.Decode(compressed);
        Assert.IsTrue(string.Equals(wire, decoded, StringComparison.Ordinal), "Decoded clipboard text changed.");
        Assert.IsTrue(ClipboardSample.TryParse(decoded.AsSpan(3, characters), out var parsed));
        Assert.AreEqual(sample, parsed);
        return compressed.Length;
    }

    [TestMethod]
    public void PatternsExerciseDifferentCompressedSizes()
    {
        int log = RoundTrip(100_000, 0);
        Assert.IsTrue(log is > 10 * 1024 and < 15 * 1024, $"Log compressed to {log} bytes.");
        Assert.IsTrue(RoundTrip(100_000, 2) < 1024);
        Assert.IsTrue(RoundTrip(ClipboardSample.MaxCharacters, 1) > 4 * 1024 * 1024);
    }

    [TestMethod]
    public void UnicodeSamplesKeepExactCodeUnitLengthAndCompleteSurrogatePairs()
    {
        var strict = new System.Text.UnicodeEncoding(false, false, true);
        foreach (int size in new[] { 128, 129, 130, 2049, 44000, 65537 })
        {
            var sample = new ClipboardSample(42, size, 1, true);
            string text = sample.Generate();
            Assert.AreEqual(size, text.Length);
            StringAssert.Contains(text, "🚲");
            Assert.AreEqual(text, strict.GetString(strict.GetBytes(text)));
            Assert.IsTrue(ClipboardSample.TryParse(text, out var parsed));
            Assert.AreEqual(sample, parsed);
            string wire = "TXT" + text + Clipboard.TEXT_TYPE_SEP;
            Assert.AreEqual(wire, ClipboardTextDecoder.Decode(Clipboard.CompressText(wire, true)));
        }
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => new ClipboardSample(42, 128, 0, true).Generate());
    }

    [TestMethod]
    public void MarkerCheckRejectsTruncationInvalidFieldsAndUnrelatedText()
    {
        string plain = new ClipboardSample(0x1234ABCD, 500, 2).Generate();
        foreach (string invalid in new[]
        {
            "", new string('a', 500), "TXT" + plain + Clipboard.TEXT_TYPE_SEP,
            plain[..^1], plain[1..], plain.Remove(200, 1), plain.Insert(200, "a"),
            plain.Replace("MWB-CLIP/1", "MWB-CLIP/2"), plain.Replace(" 2 ", " 3 "),
            plain.Replace("00000500", "00000501"), plain.Replace("1234ABCD", "00000000"),
            plain.Replace("1234ABCD", "80000000"), plain.Replace("1234ABCD", "1234abcd"),
            plain.Replace("1234ABCD", "1234ABCG"), plain[..^8] + "1234ABCE",
        })
        {
            Assert.IsFalse(ClipboardSample.TryParse(invalid, out var rejected));
            Assert.AreEqual(default(ClipboardSample), rejected);
        }

        // Marker recognition alone is not proof that the paste is intact.
        string changed = plain[..200] + "B" + plain[201..];
        Assert.IsTrue(ClipboardSample.TryParse(changed, out var parsed));
        Assert.AreNotEqual(changed, parsed.Generate());
    }

    [TestMethod]
    public void BoundsReserveThePlainTextWrapper()
    {
        int limit = ClipboardSample.MaxCharacters;
        Assert.AreEqual(ClipboardTextDecoder.MaxCharacters, 3 + limit + Clipboard.TEXT_TYPE_SEP.Length);
        Assert.IsTrue(ClipboardSample.TryParse(new ClipboardSample(1, limit, 2).Generate(), out var parsed));
        Assert.AreEqual(limit, parsed.Characters);
        foreach (var invalid in new[]
        {
            new ClipboardSample(0, 128, 0), new ClipboardSample(-1, 128, 0),
            new ClipboardSample(1, 127, 0), new ClipboardSample(1, limit + 1, 0),
            new ClipboardSample(1, 128, -1), new ClipboardSample(1, 128, 3),
        })
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => invalid.Generate());
    }
}
