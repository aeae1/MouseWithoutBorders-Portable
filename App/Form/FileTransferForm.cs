// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// Preserve the clipboard callers' UI-thread entry point. Clipboard transfers
// share the transfer center's lifetime, commands and countdown.
internal static class FileTransferForm
{
    internal static void ShowTransfer(FileTransferSession session) => ShowTransfers(new[] { session });

    internal static void ShowTransfers(FileTransferSession[] added)
    {
        var owner = Common.MainForm;
        if (added.Length == 0 || owner == null || owner.IsDisposed || !owner.IsHandleCreated) return;
        try
        {
            owner.BeginInvoke(new Action(() =>
            {
                if (owner.IsDisposed) return;
                try { TransferCenter.ShowClipboard(added); }
                catch (Exception error)
                {
                    foreach (var item in added) item.Cancel();
                    Logger.Log(error);
                    Common.ShowToolTip("The transfer window could not be opened; the transfer was cancelled.", 5000, ToolTipIcon.Error);
                }
            }));
        }
        catch (InvalidOperationException) { }
    }
}

// Present clipboard transfers through the same row controls as queued jobs.
// These local snapshots are never journaled, sent or passed to queue commands.
internal sealed class ClipboardTransfers
{
    internal sealed class Entry
    {
        internal readonly TransferJob Row = new();
        internal TransferLocation Location;
        internal FileTransferSession Live;
        internal bool Finished, Succeeded, CanCancel, Linked;
        internal bool CanCopy => Row.State == "Saved · Copy again" && Location.Selection != null;

        internal Entry(FileTransferSession session)
        {
            Live = session;
            Row.Sending = session.Sending;
            Row.Peer = session.Peer ?? "Other PC";
            Row.Length = session.Length;
            Refresh();
        }

        internal void Refresh()
        {
            if (Live == null) return;
            bool clean = Live.CleanupCompleted.IsCompleted;
            var snapshot = Live.Snapshot;
            Location = Live.Location;
            Row.Name = Live.DisplayName;
            Row.State = snapshot.Status;
            Row.Speed = snapshot.Seconds > 0 ? snapshot.Bytes / snapshot.Seconds : 0;
            Row.Bytes = snapshot.Bytes;
            Finished = snapshot.Finished;
            // Legacy multi-file offers share a socket and cancel together.
            CanCancel = !Linked && snapshot.CanCancel;
            Succeeded = snapshot.Succeeded;
            if (clean) Live = null;
        }

        internal void CopyAgain()
        {
            if (!CanCopy) return;
            if (!Core.Clipboard.CopySavedFile(Location.Selection))
                throw new InvalidOperationException("The file could not be copied to the clipboard. Open the folder to check that it is still available.");
            Live?.MarkAsCopied();
            Succeeded = true;
            Row.State = "Ready to paste";
        }
    }

    internal readonly Dictionary<string, Entry> Entries = new();
    private readonly HashSet<string> retained = new();
    private readonly List<FileTransferSession[]> batches = new();
    internal bool HasItems => Entries.Count > 0;
    internal bool HasNew => Entries.Count > retained.Count;
    internal bool HasFinished => Entries.Values.Any(s => s.Live == null);
    internal bool Unfinished => Entries.Values.Any(s => !s.Finished);
    internal bool CanCancel => Entries.Values.Any(s => s.Live?.Snapshot.CanCancel == true);
    internal bool Clean => batches.Count == 0;
    internal bool Successful => Clean && Entries.Values.All(s => retained.Contains(s.Row.Id) || s.Succeeded);

    internal void AddTransfers(FileTransferSession[] added)
    {
        foreach (var item in added)
        {
            var entry = new Entry(item) { Linked = added.Length > 1 };
            Entries.Add(entry.Row.Id, entry);
        }
        batches.Add(added);
    }

    internal void CancelAll()
    {
        foreach (var item in Entries.Values) item.Live?.Cancel();
    }

    internal bool ClearFinishedItem(string id)
    {
        if (!Entries.TryGetValue(id, out var entry) || entry.Live != null || !entry.Finished) return false;
        retained.Remove(id);
        return Entries.Remove(id);
    }

    // Once cleanup has finished an entry is already a detached display
    // snapshot. Returning it to the retained set cannot restart a batch,
    // reopen Explorer or republish a staged file to the clipboard.
    internal void Restore(Entry entry)
    {
        if (entry.Finished && entry.Live == null && Entries.TryAdd(entry.Row.Id, entry))
            retained.Add(entry.Row.Id);
    }

    internal void ClearFinished()
    {
        foreach (var id in Entries.Where(p => p.Value.Live == null).Select(p => p.Key).ToArray()) Entries.Remove(id);
        retained.Clear();
    }

    internal void Remember(IReadOnlySet<string> keep = null)
    {
        foreach (var id in retained)
            if (keep?.Contains(id) != true) Entries.Remove(id);
        retained.Clear();
        retained.UnionWith(Entries.Keys);
    }

    internal void RefreshProgress(Control owner)
    {
        foreach (var batch in batches.Where(b => b.All(s => s.CleanupCompleted.IsCompleted)).ToArray())
        {
            batches.Remove(batch);
            if (batch.All(s => s.Snapshot.Succeeded && !s.Sending))
                foreach (var group in batch.GroupBy(s => s.Location.Folder, StringComparer.OrdinalIgnoreCase))
                    TransferExplorer.Received(TransferLocation.Shared(group.Select(s => s.Location).ToArray()), owner);
        }
        foreach (var item in Entries.Values) item.Refresh();
    }
}
