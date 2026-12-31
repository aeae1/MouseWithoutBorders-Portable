// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MouseWithoutBorders.Core;

// Prepared once with the offer. The input writer only needs the bounded bytes,
// their checksum and the count, even for a full 256-item selection.
internal sealed class CompactPreview
{
    internal const int Limit = 768; // Type prefix and up to 255 UTF-16 units in UTF-8.
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] body;
    internal ReadOnlySpan<byte> Body => body;
    internal int Total { get; }
    internal int Checksum { get; }

    private CompactPreview(byte[] bytes, int total)
    {
        body = bytes;
        Total = total;
        Checksum = ComputeChecksum(bytes);
    }

    private static int ComputeChecksum(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return BinaryPrimitives.ReadInt32LittleEndian(hash);
    }

    // A single item needs its caption. For stacks, only the icons and count
    // are displayed. Substitute type placeholders for the original names.
    private static string Describe(TransferPreviewItem item, int total)
    {
        if (total == 1) return (item.IsDirectory ? "d" : "f") + item.Name;
        if (item.IsDirectory) return "dfolder";
        string suffix = Path.GetExtension(item.Name);
        return suffix.Length <= 32 ? "ffile" + suffix : "ffile";
    }

    internal static CompactPreview Prepare(TransferPreviewItem[] items)
    {
        if (items == null || items.Length is < 1 or > QueuedFileTransfer.MaxFiles) return null;
        foreach (var item in items)
            if (item?.Name is not { Length: > 0 and <= 255 } name || name.Contains('\0') ||
                Path.GetFileName(name) != name) return null;
        if (items.Length == 1 && !TransferJournal.ValidName(items[0].Name)) return null;
        var icons = items.Length == 1 ? items : DragPreviewSelection.Representatives(items);
        string text = string.Join("\0", icons.Select(item => Describe(item, items.Length)));
        try
        {
            byte[] bytes = Utf8.GetBytes(text);
            return bytes.Length is >= 2 and <= Limit ? new CompactPreview(bytes, items.Length) : null;
        }
        catch (EncoderFallbackException) { return null; }
    }

    // The caller already consumed the complete frame. Invalid optional data
    // leaves the generic card in place without affecting the real drop.
    internal static TransferPreviewItem[] Decode(ReadOnlySpan<byte> body, int total, int checksum)
    {
        if (body.Length is < 2 or > Limit || total is < 1 or > QueuedFileTransfer.MaxFiles ||
            ComputeChecksum(body) != checksum) return [];
        string[] fields;
        try { fields = Utf8.GetString(body).Split('\0', 4); }
        catch (DecoderFallbackException) { return []; }
        if (fields.Length > Math.Min(3, total)) return [];
        var items = new TransferPreviewItem[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            string field = fields[i];
            if (field.Length < 2 || field[0] is not ('d' or 'f')) return [];
            var item = new TransferPreviewItem { Name = field[1..], IsDirectory = field[0] == 'd' };
            if (item.Name.Length > 255 || field != Describe(item, total) || !TransferJournal.ValidName(item.Name)) return [];
            items[i] = item;
        }
        return items;
    }
}
