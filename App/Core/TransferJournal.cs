// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json;

namespace MouseWithoutBorders.Core;

internal sealed class TransferJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Peer { get; set; }
    public string Name { get; set; }
    public string GroupId { get; set; }
    public string RelativePath { get; set; }
    public bool IsDirectory { get; set; }
    public bool Skipped { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public bool Declared { get; set; }
    public bool CleanupPending { get; set; }
    // Local history only. WireJob never imports this from a peer's manifest.
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool CanceledByPeer { get; set; }
    // The display name alone does not identify a PC after replacement.
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public Guid PeerDevice { get; set; }
    internal bool MatchesDevice(SetupBook state) =>
        state == null || (PeerDevice != Guid.Empty && state.Desk.ByName(Peer)?.Device == PeerDevice);
    public int Protocol { get; set; }
    public string Source { get; set; }
    public string Folder { get; set; }
    public string FolderIdentity { get; set; }
    public bool NeedsSourceScan { get; set; }
    public string Destination { get; set; }
    public long Length { get; set; }
    public long Bytes { get; set; }
    public string Hash { get; set; }
    public string State { get; set; } = "Waiting";
    public string Error { get; set; } = "";
    public bool Sending { get; set; }
    public int Offer { get; set; }
    public long Order { get; set; } = DateTime.UtcNow.Ticks;
    public long RootOrder { get; set; }
    public string PendingAction { get; set; }
    public bool Hidden { get; set; }
    public bool Deferred { get; set; }
    [JsonIgnore] internal DateTime RetryAfter;
    [JsonIgnore] internal bool RecoveryPause;
    [JsonIgnore] internal int CommandRevision;
    [JsonIgnore] internal bool CommandRunning;
    [JsonIgnore] internal DateTime CommandRetryAfter;
    [JsonIgnore] internal CancellationTokenSource CommandCancellation;
    public DateTime Updated { get; set; } = DateTime.UtcNow;
    [JsonIgnore] internal bool ReceivedHere;
    [JsonIgnore] internal bool Declaring;
    [JsonIgnore] internal bool Running;
    [JsonIgnore] internal readonly object Gate = new();
    [JsonIgnore] internal CancellationTokenSource Attempt;
    [JsonIgnore] internal double Speed;
    [JsonIgnore] internal string Detail = "";
    [JsonIgnore] internal bool Terminal => State is "Completed" or "Cancelled" or "Skipped";
    [JsonIgnore] internal string Partial => Path.Combine(Folder, ".mwb-" + Id + ".partial");
}

internal sealed class TransferDrop
{
    public int Offer { get; set; }
    public string Peer { get; set; }
    public string Folder { get; set; }
    public bool Accepted { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
}

internal sealed class TransferJournal
{
    public List<TransferJob> Jobs { get; set; } = new();
    public List<TransferDrop> Drops { get; set; } = new();
    public List<TransferGroup> Groups { get; set; } = new();
    public List<TransferReceipt> Receipts { get; set; } = new();

    [JsonIgnore] private bool replacingCorruptPrimary;
    internal static TransferJournal Load(string path)
    {
        if (!File.Exists(path))
        {
            if (!File.Exists(path + ".bak")) return new();
            Logger.Log("Transfers: recovering missing journal from backup.");
            return Read(path + ".bak");
        }
        try { return Read(path); }
        catch (Exception) when (File.Exists(path + ".bak")) { var recovered = Read(path + ".bak"); recovered.replacingCorruptPrimary = true; Logger.Log("Transfers: recovered damaged journal from backup."); return recovered; }
    }

    private static TransferJournal Read(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Transfer recovery journal is too large.");
        var journal = JsonConvert.DeserializeObject<TransferJournal>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid transfer recovery journal.");
        if (journal.Jobs == null || journal.Drops == null || journal.Jobs.Count > 8192 || journal.Drops.Count > 256)
            throw new InvalidDataException("Invalid transfer recovery list.");
        if (journal.Groups == null || journal.Groups.Count > 4096) throw new InvalidDataException("Invalid folder recovery list.");
        if (journal.Receipts == null || journal.Receipts.Count > 32768 || journal.Receipts.Any(r => r == null || !ValidId(r.Id)
            || string.IsNullOrWhiteSpace(r.Peer) || r.Length < 0 || r.State is not ("Completed" or "Cancelled" or "Skipped")
            || r.Signature?.Length != 64) || journal.Receipts.Select(r => r.Id).Distinct().Count() != journal.Receipts.Count)
            throw new InvalidDataException("Invalid completion receipts.");
        var groupIds = new HashSet<string>();
        foreach (var group in journal.Groups)
        {
            if (!ValidId(group.Id) || !groupIds.Add(group.Id) || !ValidName(group.Name) || string.IsNullOrWhiteSpace(group.Peer)
                || group.Directories == null || group.Directories.Count > 4096 || group.Directories.Any(p => !TransferFolders.ValidRelative(p.Key) || string.IsNullOrEmpty(p.Value))
                || (!group.Sending && !Path.IsPathFullyQualified(group.Folder ?? ""))) throw new InvalidDataException("Invalid recovered folder.");
        }
        var ids = journal.Receipts.Select(r => r.Id).ToHashSet();
        foreach (var job in journal.Jobs)
        {
            if ((!Guid.TryParseExact(job.Id, "N", out var parsedId) || parsedId.ToString("N") != job.Id) || !ids.Add(job.Id) || job.Length < 0 || job.Bytes < 0 || job.Bytes > job.Length
                || job.Order < 0 || job.RootOrder < 0 || job.Order > DateTime.MaxValue.Ticks || job.RootOrder > DateTime.MaxValue.Ticks
                || string.IsNullOrWhiteSpace(job.Peer) || !ValidName(job.Name)
                || (!job.Sending && (!Path.IsPathFullyQualified(job.Folder ?? "") || (job.Destination != null
                    && !string.Equals(Path.GetDirectoryName(job.Destination), job.Folder, StringComparison.OrdinalIgnoreCase)))))
                throw new InvalidDataException("Invalid transfer recovery entry.");
            if (job.GroupId != null && (!groupIds.Contains(job.GroupId) || !TransferFolders.ValidRelative(job.RelativePath)))
                throw new InvalidDataException("Invalid recovered folder entry.");
            // Older versions could save a socket exception just before Cancel.
            if (job.State == "Cancelled") job.Error = "";
            job.Error ??= "";
            if (!job.Terminal)
            {
                job.State = "Paused";
                job.RecoveryPause = job.Protocol == 2 && job.Declared;
                job.PendingAction = job.RecoveryPause ? "pause" : null;
                job.Detail = "Recovered — resume when ready";
            }
        }
        foreach (var drop in journal.Drops)
            if (drop.Offer == 0 || string.IsNullOrWhiteSpace(drop.Peer) || !Path.IsPathFullyQualified(drop.Folder ?? ""))
                throw new InvalidDataException("Invalid saved drop destination.");
        return journal;
    }

    internal void Save(string path)
    {
        string temp = path + ".tmp";
        byte[] json = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(this));
        if (json.Length > 16 * 1024 * 1024) throw new IOException("Transfer recovery history has reached its storage limit.");
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        { file.Write(json); file.Flush(true); }
        if (File.Exists(path))
        {
            File.Replace(temp, path, replacingCorruptPrimary ? path + ".corrupt" : path + ".bak");
            replacingCorruptPrimary = false;
        }
        else File.Move(temp, path);
    }

    internal static bool ValidId(string id) => Guid.TryParseExact(id, "N", out var parsed) && parsed.ToString("N") == id;

    internal static bool ValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name)) return false;
        try { _ = new TransferHeader(0, @"file\" + name).Encode(); return true; }
        catch (Exception) { return false; }
    }

    private static readonly string EmptyHash = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>()));

    internal static string HashStream(Stream source, long count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0) return EmptyHash;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var buffer = new TransferBuffer(count, 1024 * 1024);
        while (count > 0)
        {
            token.ThrowIfCancellationRequested();
            int read = source.Read(buffer.Bytes, 0, (int)Math.Min(buffer.Capacity, count));
            if (read == 0) throw new EndOfStreamException("The file changed or is incomplete.");
            hash.AppendData(buffer.Bytes, 0, read);
            count -= read;
        }
        token.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

// Do not expose the pool's rounded-up size to the chunk protocol. Clear any
// file data before returning the array for another transfer.
internal sealed class TransferBuffer : IDisposable
{
    internal readonly byte[] Bytes;
    internal readonly int Capacity;

    internal TransferBuffer(long remaining, int limit = TransferWire.Chunk)
    {
        Capacity = (int)Math.Min(remaining, limit);
        Bytes = Capacity == 0 ? Array.Empty<byte>() : ArrayPool<byte>.Shared.Rent(Capacity);
    }

    public void Dispose()
    {
        if (Capacity > 0) ArrayPool<byte>.Shared.Return(Bytes, clearArray: true);
    }
}
