// Licensed under the MIT license.
using System;
using System.Globalization;
using System.IO;

namespace MouseWithoutBorders.Core;

// Limits apply to the actual text in UTF-16 code units before compression.
// Count the wrapper separately so the boundary is the same on both endpoints.
internal static class ClipboardTextPolicy
{
    internal const int PlainLimit = 8_000_000;
    internal const int FormattedLimit = 8_800_000;
    internal const int MaxWire = FormattedLimit + 3 * (3 + 38);
    private const string Sep = Clipboard.TEXT_TYPE_SEP;
    private const int Header = 3 + 3 * 8;

    internal static bool Fits(int plain, int rtf, int html) =>
        plain is > 0 and <= PlainLimit && rtf >= 0 && html >= 0 && (long)plain + rtf + html <= FormattedLimit;

    internal static string Encode(string plain, string rtf, string html)
    {
        int p = plain?.Length ?? 0, r = rtf?.Length ?? 0, h = html?.Length ?? 0;
        if (!Fits(p, r, h) || Invalid(plain) || Invalid(rtf) || Invalid(html))
            throw new InvalidDataException("Invalid clipboard text.");
        // A literal separator is legal text, including inside HTML and RTF.
        // Only negotiated receivers understand this bounded alternate framing.
        if (Collision(plain) || Collision(rtf) || Collision(html))
            return string.Concat(FormattableString.Invariant($"MW6{p:D8}{r:D8}{h:D8}"), plain, rtf, html);
        if (r == 0 && h == 0) return "TXT" + plain + Sep;
        return string.Create(p + r + h + (1 + (r > 0 ? 1 : 0) + (h > 0 ? 1 : 0)) * (3 + Sep.Length),
            (plain, rtf, html), static (destination, parts) =>
            {
                Write(ref destination, "TXT", parts.plain);
                Write(ref destination, "RTF", parts.rtf);
                Write(ref destination, "HTM", parts.html);
            });
    }

    private static bool Collision(string text) => text?.Contains(Sep, StringComparison.Ordinal) == true;
    private static bool Invalid(string text) => text?.Contains('\0') == true;
    private static void Write(ref Span<char> buffer, string kind, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        kind.AsSpan().CopyTo(buffer);
        value.AsSpan().CopyTo(buffer[3..]);
        Sep.AsSpan().CopyTo(buffer[(3 + value.Length)..]);
        buffer = buffer[(3 + value.Length + Sep.Length)..];
    }

    internal static (string Plain, string Rtf, string Html) Decode(string wire)
    {
        static InvalidDataException InvalidWire() => new("Invalid clipboard envelope.");
        if (string.IsNullOrEmpty(wire) || wire.Length > MaxWire || Invalid(wire)) throw InvalidWire();
        if (wire.StartsWith("MW6", StringComparison.Ordinal))
        {
            int Size(int offset) => int.TryParse(wire.AsSpan(offset, 8), NumberStyles.None,
                CultureInfo.InvariantCulture, out int n) ? n : -1;
            if (wire.Length < Header) throw InvalidWire();
            int p = Size(3), r = Size(11), h = Size(19);
            if (!Fits(p, r, h) || Header + p + r + h != wire.Length) throw InvalidWire();
            return (wire.Substring(Header, p), r == 0 ? null : wire.Substring(Header + p, r),
                h == 0 ? null : wire.Substring(Header + p + r, h));
        }

        string plain = null, rtf = null, html = null;
        int start = 0;
        while (start < wire.Length)
        {
            int end = wire.IndexOf(Sep, start, StringComparison.Ordinal);
            if (end <= start + 3) throw InvalidWire();
            int count = end - start - 3;
            switch (wire.AsSpan(start, 3))
            {
                case "TXT" when plain == null && count <= PlainLimit: plain = wire.Substring(start + 3, count); break;
                case "RTF" when rtf == null: rtf = wire.Substring(start + 3, count); break;
                case "HTM" when html == null: html = wire.Substring(start + 3, count); break;
                default: throw InvalidWire();
            }
            start = end + Sep.Length;
        }
        if (!Fits(plain?.Length ?? 0, rtf?.Length ?? 0, html?.Length ?? 0)) throw InvalidWire();
        return (plain, rtf, html);
    }
}
