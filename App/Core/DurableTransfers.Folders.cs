// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MouseWithoutBorders.Core;

internal static partial class DurableTransfers
{
    private static DateTime lastMaintenance, lastProgressSave;
    private static TransferJob WireJob(TransferJob j) => new() { Id = j.Id, Name = j.Name, Length = j.Length,
        GroupId = j.GroupId, RelativePath = j.RelativePath, IsDirectory = j.IsDirectory, Skipped = j.Skipped,
        Order = j.Order, RootOrder = j.RootOrder, NeedsSourceScan = j.NeedsSourceScan, Error = j.Skipped || j.NeedsSourceScan ? j.Error ?? "" : "", ModifiedUtc = j.ModifiedUtc, Protocol = 2 };

    internal static void CheckPeer(string peer, bool requireStartOffer = false, CancellationToken token = default)
    {
        var reply = Request(peer, new TransferMessage { Op = "Hello", Version = Application.ProductVersion }, token);
        if (reply.Protocol != 2 || reply.Op != "Ok") throw new InvalidDataException("File transfer is not supported by this PC's version. Update both PCs to a compatible release.");
        ValidateStartSupport(reply, requireStartOffer);
        Logger.Log($"Transfers: {peer} supports protocol 2; app {reply.Version ?? "unknown"}.");
    }

    internal static void ValidateStartSupport(TransferMessage reply, bool required)
    {
        if (required && !reply.StartOfferSupported)
            throw new InvalidDataException("Update MWB on both PCs to start this transfer.");
    }

    private static void EnsureDeclared(TransferJob job, CancellationToken token)
    {
        if (!job.MatchesDevice(SetupController.Current?.Book))
            throw new InvalidDataException("The original PC could not be verified. Cancel this transfer and drag the items again.");
        if (job.Protocol != 2) throw new InvalidDataException("This unfinished transfer belongs to an older release. Cancel it and drag the items again.");
        TransferJob[] jobs; TransferGroup[] groups;
        lock (Sync)
        {
            if (job.Declared) return;
            jobs = journal.Jobs.Where(j => j.Sending && j.Offer == job.Offer && SamePeer(j.Peer, job.Peer)).ToArray();
            if (jobs.Any(j => !j.MatchesDevice(SetupController.Current?.Book)))
                throw new InvalidDataException("The original PC could not be verified. Start a new transfer.");
            if (jobs.Any(j => j.Declaring)) throw new IOException("Waiting for the receiver to confirm the file list.");
            var groupIds = jobs.Select(j => j.GroupId).ToHashSet();
            groups = journal.Groups.Where(g => g.Sending && groupIds.Contains(g.Id)).ToArray();
            foreach (var item in jobs) item.Declaring = true;
        }
        try
        {
            Declare(job.Peer, EncodeDeclaration(job.Offer, jobs, groups), token);
            lock (Sync) { foreach (var item in jobs) item.Declared = true; Save(); }
        }
        catch (Exception error)
        {
            lock (Sync) PauseUnconfirmed(jobs, error);
            throw;
        }
        finally
        {
            lock (Sync) foreach (var item in jobs) item.Declaring = false;
        }
    }

    // Idempotent declarations never re-create forgotten jobs: only a fresh, unconsumed
    // local drop can authorize new identities. Pruning receipts therefore cannot cause duplicates.
    internal static bool AcceptManifest(string peer, TransferMessage message)
    {
        lock (Sync)
        {
            CompactHistory();
            var files = message.Files;
            if (files == null || files.Length == 0 || files.Length > TransferFolders.MaxEntries) throw new InvalidDataException("Invalid file list.");
            var ids = new HashSet<string>(); var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groups = message.Groups ?? Array.Empty<TransferGroup>();
            if (groups.Length > 256 || groups.Any(g => g == null || !TransferJournal.ValidId(g.Id) || !TransferJournal.ValidName(g.Name))
                || groups.Select(g => g.Id).Distinct().Count() != groups.Length) throw new InvalidDataException("Invalid folder list.");
            var receipts = journal.Receipts.ToDictionary(r => r.Id);
            var known = journal.Jobs.ToDictionary(j => j.Id);
            foreach (var f in files)
            {
                if (f == null || !TransferJournal.ValidId(f.Id) || !ids.Add(f.Id) || !TransferJournal.ValidName(f.Name) || f.Length < 0
                    || f.Order < 0 || f.RootOrder < 0 || f.Order > DateTime.MaxValue.Ticks || f.RootOrder > DateTime.MaxValue.Ticks
                    || (f.NeedsSourceScan && (f.IsDirectory || f.Skipped)) || (f.IsDirectory && f.Length != 0) || (f.GroupId == null && (f.RelativePath != null || f.IsDirectory))
                    || (f.GroupId != null && (!TransferJournal.ValidId(f.GroupId) || !TransferFolders.ValidRelative(f.RelativePath))))
                    throw new InvalidDataException("Invalid transfer entry.");
                receipts.TryGetValue(f.Id, out var receipt);
                if (receipt != null && (receipt.Sending || !SamePeer(receipt.Peer, peer) || receipt.Signature != TransferReceipt.Identity(f)))
                    throw new InvalidDataException("Transfer receipt identity mismatch.");
                known.TryGetValue(f.Id, out var existing);
                if (existing != null && (existing.Sending || !SamePeer(existing.Peer, peer) || existing.Name != f.Name || existing.Length != f.Length
                    || existing.GroupId != f.GroupId || existing.RelativePath != f.RelativePath || existing.IsDirectory != f.IsDirectory))
                    throw new InvalidDataException("Transfer identity mismatch.");
                if (f.GroupId != null && !paths.Add(f.GroupId + "/" + f.RelativePath)) throw new InvalidDataException("Duplicate receiving path.");
            }
            int added = files.Count(f => !known.ContainsKey(f.Id) && !receipts.ContainsKey(f.Id));
            if (added == 0) return false;
            if (added != files.Length) throw new InvalidDataException("A new transfer cannot reuse records from another transfer. No receiving items were changed.");
            var drop = journal.Drops.LastOrDefault(d => d.Offer == message.Offer && SamePeer(d.Peer, peer));
            if (!message.Create || drop == null || drop.Accepted)
                throw new InvalidDataException("This transfer record is no longer available. Check received files before dragging again; nothing was overwritten.");
            if (journal.Jobs.Count(j => !j.Terminal) + files.Length > TransferFolders.MaxEntries || journal.Jobs.Count + files.Length > 8192)
                throw new IOException("Transfer list capacity reached. Clear finished entries, or finish/cancel unfinished items first.");
            foreach (var group in groups)
            {
                if (journal.Groups.Any(g => g.Id == group.Id)) throw new InvalidDataException("Folder identity already in use.");
                var members = files.Where(f => f.GroupId == group.Id).ToArray();
                if (members.Length == 0 || !members.Any(f => f.RelativePath == "" && f.IsDirectory && f.Name == group.Name)) throw new InvalidDataException("Missing folder root.");
                var folders = members.Where(m => m.IsDirectory).Select(m => m.RelativePath).ToHashSet(StringComparer.Ordinal);
                foreach (var f in members)
                {
                    if (f.RelativePath == "") continue;
                    if (Path.GetFileName(f.RelativePath) != f.Name || !folders.Contains(Path.GetDirectoryName(f.RelativePath) ?? ""))
                        throw new InvalidDataException("Missing parent folder.");
                }
            }
            if (files.Any(f => f.GroupId != null && !groups.Any(g => g.Id == f.GroupId))) throw new InvalidDataException("Unknown folder group.");
            using var destination = DirectoryLease.Open(drop.Folder);
            var created = new List<TransferGroup>();
            try
            {
                foreach (var description in groups)
                {
                    var group = new TransferGroup { Id = description.Id, Name = description.Name, Peer = peer,
                        Folder = TransferFolders.ReserveRoot(drop.Folder, description.Name) };
                    using var lease = DirectoryLease.Open(group.Folder);
                    group.Directories.Add("", lease.Identity); created.Add(group);
                }
                var newJobs = files.Select(f =>
                {
                    var j = WireJob(f); j.Sending = false; j.Peer = peer; j.Offer = message.Offer; j.Declared = true;
                    j.PeerDevice = SetupController.Current?.Book.Desk.ByName(peer)?.Device ?? Guid.Empty;
                    j.State = j.Skipped ? "Skipped" : j.NeedsSourceScan ? "Error" : "Waiting";
                    if (f.GroupId == null) j.FolderIdentity = destination.Identity;
                    j.Folder = f.GroupId == null ? drop.Folder : Path.GetDirectoryName(f.RelativePath == "" ? created.Single(g => g.Id == f.GroupId).Folder
                        : Path.Combine(created.Single(g => g.Id == f.GroupId).Folder, f.RelativePath));
                    return j;
                }).ToArray();
                journal.Groups.AddRange(created); journal.Jobs.AddRange(newJobs); drop.Accepted = true;
                try { Save(); }
                catch { journal.Groups.RemoveAll(g => created.Contains(g)); journal.Jobs.RemoveAll(j => newJobs.Contains(j)); drop.Accepted = false; throw; }
                Logger.Log($"Transfers: accepted {files.Length} items in {groups.Length} folders from {peer}.");
                return true;
            }
            catch
            {
                foreach (var g in created) { try { TransferFolders.CleanupEmptyDirectories(g); } catch (Exception e) { Logger.Log("Transfers: folder reservation cleanup failed: " + e.Message); } }
                throw;
            }
        }
    }

    private static DirectoryLease PrepareDestination(TransferJob job)
    {
        lock (Sync)
        {
            if (job.GroupId == null)
            {
                var looseLease = DirectoryLease.Open(job.Folder);
                if (job.FolderIdentity != null && looseLease.Identity != job.FolderIdentity)
                { looseLease.Dispose(); throw new IOException("The receiving folder was moved or replaced. Cancel and drag again."); }
                // Old journals have no identity; adopt it before any new writes.
                if (job.FolderIdentity == null) { try { job.FolderIdentity = looseLease.Identity; Save(); } catch { looseLease.Dispose(); throw; } }
                return looseLease;
            }
            var group = journal.Groups.Single(g => g.Id == job.GroupId && !g.Sending && SamePeer(g.Peer, job.Peer));
            string relative = job.IsDirectory ? job.RelativePath : Path.GetDirectoryName(job.RelativePath) ?? "";
            var lease = TransferFolders.EnsureDirectory(group, relative, Save);
            if (job.IsDirectory) job.Destination = job.RelativePath == "" ? group.Folder : Path.Combine(group.Folder, job.RelativePath);
            // EnsureDirectory already checkpointed every new directory identity.
            // A directory job checkpoints Destination with its completion below.
            // File jobs checkpoint the verified parent before accepting any bytes.
            else job.FolderIdentity = lease.Identity;
            return lease;
        }
    }

    internal static long RequiredSpace(IEnumerable<TransferJob> jobs, string volume) => checked((long)jobs
        .Where(j => !j.Sending && !j.IsDirectory && !j.Terminal && !j.Skipped && SamePeer(Path.GetPathRoot(j.Folder), volume))
        .Sum(j => (decimal)Math.Max(0, j.Length - j.Bytes)));

    internal static void CheckSpace(TransferJob job, long? available = null, long immediateBytes = 0)
    {
        if (job.IsDirectory) return;
        string volume = Path.GetPathRoot(job.Folder);
        long free = available ?? new DriveInfo(volume).AvailableFreeSpace;
        long required;
        lock (Sync) required = Math.Max(immediateBytes, RequiredSpace(journal.Jobs.Where(j => j == job || (j.Running && j.State is not ("Paused" or "Error"))), volume));
        if (free < required) throw new IOException($"Not enough space on the receiving drive: {required / 1048576d:0.0} MB needed, {free / 1048576d:0.0} MB available. Free space, then Retry.");
    }

    internal static void CancelVisible() => CaptureCancellation()();

    internal static Action CaptureCancellation()
    {
        lock (Sync)
        {
            var waiting = preparations.Where(p => !p.Finished && !p.Cancelled).ToHashSet();
            var work = Jobs.Where(j => !j.Hidden && !j.Terminal).ToHashSet();
            return () =>
            {
                if (waiting.Count != 0) CancelPreparations(waiting);
                if (work.Count != 0) ChangeMany(Jobs.Where(j => !j.Hidden && work.Contains(j)), "cancel");
            };
        }
    }
    internal static bool LocalCleanupFinished => RecoveryError.Length == 0 && PreparationCleanupFinished && Jobs.Where(j => !j.Hidden).All(j => !j.Declaring && !j.Running && !j.CleanupPending) && !Groups.Any(g => g.CleanupPending);
    internal static bool CanAutoClose
    {
        get
        {
            var jobs = Jobs.Where(j => !j.Hidden).ToArray();
            var prep = Preparations.Where(p => !p.Hidden).ToArray();
            return !Preparing && LocalCleanupFinished && !prep.Any(p => p.Error != "")
                && (jobs.Length > 0 || prep.Any(p => p.Cancelled))
                && jobs.All(j => j.State is "Completed" or "Cancelled");
        }
    }
    internal static TransferGroup[] Groups { get { lock (Sync) return journal?.Groups.ToArray() ?? Array.Empty<TransferGroup>(); } }
    internal static bool IsStopping { get { lock (Sync) return stopping; } }
    internal static void DismissVisible() => HideFinished(dismiss: true);

    // A drop can arrive between copying the display history and checkpointing it.
    // Never dismiss a new batch or an error that was absent from that snapshot.
    internal static bool TryDismissVisible(TransferJob[] finished, Preparation[] notices)
    {
        var known = finished.ToHashSet();
        var seen = notices.ToHashSet();
        lock (Sync)
        {
            if (stopping || (journal != null && journal.Jobs.Any(j => !j.Hidden &&
                    (!known.Contains(j) || !j.Terminal || j.Running || j.CleanupPending))) ||
                preparations.Any(p => !p.Hidden && (!p.Finished || !seen.Contains(p)))) return false;
            if (finished.Length > 0 || notices.Length > 0) DismissVisible();
            return true;
        }
    }

    internal static void RunMaintenanceForTests() => Maintenance();
    private static void Maintenance()
    {
        PreparationMaintenance();
        bool changed = false;
        foreach (var job in Jobs.Where(j => j.CleanupPending && !j.Running && !j.Sending))
        {
            try
            {
                DeletePartial(job);
                lock (Sync) { job.CleanupPending = false; job.Detail = ""; changed = true; }
                TransferEvent(job, "temporary data removed");
            }
            catch (Exception error)
            {
                string detail = "Cleanup pending: " + TransferErrors.Describe(error);
                if (job.Detail != detail) TransferEvent(job, detail);
                job.Detail = detail;
            }
        }
        lock (Sync)
        {
            foreach (var group in journal.Groups.Where(g => !g.Sending).ToArray())
            {
                var items = journal.Jobs.Where(j => j.GroupId == group.Id).ToArray();
                if (items.All(j => j.Terminal && !j.Running && !j.CleanupPending)
                    && (group.CleanupPending || (!group.CleanupDone && items.Any(j => j.State is "Cancelled" or "Skipped"))))
                {
                    try
                    {
                        var completed = items.Where(j => j.IsDirectory && j.State == "Completed")
                            .Select(j => j.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        TransferFolders.CleanupEmptyDirectories(group, completed);
                        group.CleanupPending = false; group.CleanupDone = true; group.CleanupError = ""; changed = true;
                    }
                    catch (Exception error)
                    {
                        group.CleanupPending = true;
                        string message = TransferErrors.Describe(error);
                        if (group.CleanupError != message) { Logger.Log("Transfers: folder cleanup pending: " + error.Message); changed = true; }
                        group.CleanupError = message;
                    }
                }
            }
            int previousJobs = journal.Jobs.Count, previousReceipts = journal.Receipts.Count;
            CompactHistory();
            changed |= previousJobs != journal.Jobs.Count || previousReceipts != journal.Receipts.Count;
            changed |= journal.Groups.RemoveAll(g => !g.CleanupPending && !journal.Jobs.Any(j => j.GroupId == g.Id)) > 0;
            changed |= journal.Drops.RemoveAll(d => DateTime.UtcNow - d.Created > TimeSpan.FromDays(1)) > 0;
            if (changed) Save();
            else if (recoveryError.Length != 0) RecoverStorage(); // Retry metadata only; payloads remain paused.
        }
    }
    private static void SaveProgress() { if (DateTime.UtcNow - lastProgressSave > TimeSpan.FromSeconds(1)) { Save(); lastProgressSave = DateTime.UtcNow; } }
    private static void TransferEvent(TransferJob job, string description) => Logger.Log($"Transfer {job.Id[..8]} ({(job.Sending ? "to" : "from")} {job.Peer}, {job.Name}): {description}");
    internal static string DiagnosticSummary()
    {
        var jobs = Jobs;
        var prep = Preparations.Where(p => !p.Hidden).ToArray();
        return $"Transfer protocol: 2; {prep.Count(p => !p.Finished && !p.Cancelled)} preparing, {jobs.Count(j => j.Running)} active, {jobs.Count(j => !j.Terminal && !j.Running)} unfinished, {jobs.Count(j => j.CleanupPending || j.PendingAction == "cancel")} cleanup/cancellation pending.\r\n"
            + string.Join("\r\n", prep.TakeLast(10).Select(p => $"Preparation {p.Offer} {(p.Sending ? "to" : "from")} {p.Peer}: {p.Stage}; finished={p.Finished}; cancelled={p.Cancelled}; {p.Error}")) + "\r\n"
            + string.Join("\r\n", jobs.Where(j => !j.Hidden).TakeLast(20).Select(j => $"{j.Id[..8]} {j.Peer}: {j.Name} — {j.State}, {j.Bytes}/{j.Length} bytes; pending={j.PendingAction ?? "none"}; {j.Error} {j.Detail}"));
    }
}
