// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace MouseWithoutBorders.Core;

internal sealed class TransferActionResult
{
    public string Id { get; set; }
    public string State { get; set; }
    public string Code { get; set; }
    public string Error { get; set; }
}

internal sealed class TransferPreviewItem
{
    public string Name { get; set; }
    public bool IsDirectory { get; set; }
}

internal sealed class TransferMessage
{
    public int Protocol { get; set; }
    public bool Create { get; set; }
    public string Version { get; set; }
    public bool StartOfferSupported { get; set; }
    public bool SourceInfoSupported { get; set; }
    public bool QueueSupported { get; set; }
    public bool PrefixProgress { get; set; }
    // Only the receiver's initial Ok opts this connection into two outstanding chunks.
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool PipelineSupported { get; set; }
    public TransferQueuePosition[] Queue { get; set; }
    public string TargetId { get; set; }
    public bool WholeGroup { get; set; }
    public bool Before { get; set; }
    public TransferGroup[] Groups { get; set; }
    public string Code { get; set; }
    public string Op { get; set; }
    public string Id { get; set; }
    public string[] Ids { get; set; }
    public TransferActionResult[] Results { get; set; }
    public int Offer { get; set; }
    public TransferJob[] Files { get; set; }
    public string[] Names { get; set; }
    public TransferPreviewItem[] PreviewItems { get; set; }
    public long Offset { get; set; }
    public int Size { get; set; }
    public string Hash { get; set; }
    public string State { get; set; }
    public string Error { get; set; }
    public string Action { get; set; }
}

internal static class TransferWire
{
    internal const int Chunk = 4 * 1024 * 1024;
    private const int MaxMessageBytes = 4 * 1024 * 1024;

    // Measure the actual UTF-8 payload including escaped names and directory paths.
    // Declare uses this same byte array for both the first attempt and a lost reply.
    internal static byte[] Encode(TransferMessage message)
    {
        if (message.Protocol == 0) message.Protocol = 2;
        byte[] json = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(message));
        if (json.Length > MaxMessageBytes)
            throw new InvalidDataException(message.Op == "Declare"
                ? "The file list exceeds 4 MiB. Select fewer folders or shorten long names, then try again."
                : "Transfer message is too large.");
        return json;
    }

    internal static void Write(Stream stream, TransferMessage message) => WriteEncoded(stream, Encode(message));

    internal static void WriteEncoded(Stream stream, byte[] json)
    {
        byte[] header = new byte[64];
        BitConverter.GetBytes(0x3542574d).CopyTo(header, 0);
        BitConverter.GetBytes(json.Length).CopyTo(header, 4);
        stream.Write(header);
        stream.Write(json);
        FileTransferEngine.WritePadding(stream, json.Length);
    }

    internal static TransferMessage Read(Stream stream) => Read(stream, out _);

    internal static TransferMessage Read(Stream stream, out int payloadBytes)
    {
        byte[] header = new byte[64]; stream.ReadExactly(header);
        int size = payloadBytes = BitConverter.ToInt32(header, 4);
        if (BitConverter.ToInt32(header, 0) != 0x3542574d || size < 2 || size > MaxMessageBytes || header.Skip(8).Any(b => b != 0))
            throw new InvalidDataException("Unsupported transfer protocol. Use compatible releases on both PCs.");
        byte[] json = new byte[size]; stream.ReadExactly(json);
        FileTransferEngine.ReadPadding(stream, size);
        var result = JsonConvert.DeserializeObject<TransferMessage>(Encoding.UTF8.GetString(json)) ?? throw new InvalidDataException("Missing transfer message.");
        if (result.Size < 0 || result.Size > Chunk) throw new InvalidDataException("Invalid file chunk size.");
        return result;
    }
}
