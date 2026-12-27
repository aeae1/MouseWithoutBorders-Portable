// Licensed under the MIT license.
using System;
using System.Globalization;

namespace MouseWithoutBorders.Core;

internal readonly record struct ClipboardSample(int Token, int Characters, int Pattern, bool Unicode = false)
{
    internal const int MinCharacters = 128;
    internal static int MaxCharacters => ClipboardTextDecoder.MaxCharacters - 3 - Clipboard.TEXT_TYPE_SEP.Length;
    private const string Prefix = "MWB-CLIP/1 ";
    private const string Trailer = "\r\nMWB-END ";
    private const int TokenWidth = 8;

    // Use the same canonical envelope when generating and recognizing samples.
    private int WriteMarkers(Span<char> text, out int tail)
    {
        tail = Trailer.Length + TokenWidth;
        if (!text.TryWrite(CultureInfo.InvariantCulture, $"{Prefix}{Token:X8} {(Unicode ? 8 : Pattern)} {Characters:D8}\r\n", out int head)
            || !text[^tail..].TryWrite(CultureInfo.InvariantCulture, $"{Trailer}{Token:X8}", out _))
            throw new InvalidOperationException("Clipboard sample markers did not fit.");
        return head;
    }

    internal static bool TryParse(string text, out ClipboardSample sample) => TryParse(text.AsSpan(), out sample);

    // Inspect only the markers and length. A full paste comparison is separate.
    internal static bool TryParse(ReadOnlySpan<char> text, out ClipboardSample sample)
    {
        sample = default;
        if (text.Length < MinCharacters || text.Length > MaxCharacters || !text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        int pattern = text[Prefix.Length + TokenWidth + 1] - '0';
        if (pattern is not (0 or 1 or 2 or 8) || !int.TryParse(text.Slice(Prefix.Length, TokenWidth),
            NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int token) || token <= 0)
            return false;

        var candidate = new ClipboardSample(token, text.Length, pattern == 8 ? 1 : pattern, pattern == 8);
        Span<char> markers = stackalloc char[64];
        int head = candidate.WriteMarkers(markers, out int tail);
        if (!text.StartsWith(markers[..head]) || !text.EndsWith(markers[^tail..])) return false;
        sample = candidate;
        return true;
    }

    internal string Generate()
    {
        if (Token <= 0) throw new ArgumentOutOfRangeException(nameof(Token));
        if (Characters < MinCharacters || Characters > MaxCharacters) throw new ArgumentOutOfRangeException(nameof(Characters));
        if (Pattern is < 0 or > 2 || (Unicode && Pattern != 1)) throw new ArgumentOutOfRangeException(nameof(Pattern));
        return string.Create(Characters, this, static (text, sample) =>
        {
            int head = sample.WriteMarkers(text, out int tail);
            Span<char> body = text[head..^tail];
            if (sample.Unicode)
            {
                const string phrase = "café e\u0301 日本語 Ελληνικά مرحبا שלום 🚲 🐾 ☃️\r\n";
                while (body.Length >= phrase.Length)
                {
                    phrase.AsSpan().CopyTo(body);
                    body = body[phrase.Length..];
                }
                body.Fill('λ');
                return;
            }
            uint state = (uint)sample.Token;
            switch (sample.Pattern)
            {
                case 0:
                    WriteLog(body, state);
                    break;
                case 1:
                    const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
                    for (int i = 0; i < body.Length; i++) body[i] = alphabet[(int)(Next(ref state) >> 26)];
                    break;
                case 2:
                    body.Fill('A');
                    break;
            }
        });
    }

    // Fixed xorshift32 sequence so the other PC can reproduce the sample
    // independently of the runtime's Random implementation.
    private static uint Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    private static void WriteLog(Span<char> body, uint state)
    {
        Span<char> row = stackalloc char[128];
        int ms = 0;
        while (!body.IsEmpty)
        {
            ms += 25 + (int)(Next(ref state) % 475);
            int size = 1 + (int)(Next(ref state) % 99999);
            int delay = 1 + (int)(Next(ref state) % 20);
            if (!row.TryWrite(CultureInfo.InvariantCulture,
                $"18:{ms / 60000 % 60:D2}:{ms / 1000 % 60:D2}.{ms % 1000:D3}  INFO  Desktop-02 -> Laptop-01  Clipboard sent {size} bytes in {delay} ms over TCP   Status=OK\r\n",
                out int written)) throw new InvalidOperationException("Clipboard sample line did not fit.");
            int count = Math.Min(written, body.Length);
            row[..count].CopyTo(body);
            if (body[count - 1] == '\r') body[count - 1] = ' ';
            body = body[count..];
        }
    }
}
