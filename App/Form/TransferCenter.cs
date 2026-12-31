// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

internal sealed partial class TransferCenter : System.Windows.Forms.Form
{
    private static TransferCenter current;
    private readonly FlowLayoutPanel list = new() { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly Dictionary<string, JobRow> rows = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private readonly Stopwatch shown = new();
    private readonly TransferCountdown countdown = new();
    private readonly FlowLayoutPanel footer = new() { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8), FlowDirection = FlowDirection.RightToLeft, WrapContents = true };
    private readonly FlowLayoutPanel historyButtons = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
    private bool positioningHistory;
    private TransferTheme theme;
    private readonly Dictionary<string, bool> folded = new();
    private readonly HashSet<string> expandedGroups = new();
    private (TransferJob Item, long Order, long RootOrder, bool Terminal)[] previousJobs = Array.Empty<(TransferJob, long, long, bool)>();
    private TransferJob[] ordered = Array.Empty<TransferJob>();
    private Dictionary<string, (string Up, string Down)> rootNeighbors = new(), childNeighbors = new();
    private bool refreshNeeded = true;
    private readonly Dictionary<string, GroupRow> groups = new();
    private TransferHistory history = new();
    private readonly Button cancel = new() { Text = "Cancel all", AutoSize = true };
    private readonly Button pause = new() { Text = "Pause all", AutoSize = true };
    private readonly Button clear = new() { Text = "Clear finished", AutoSize = true };
    private readonly Button undo = new() { Name = "undoClear", Text = "Undo clear", AutoSize = true };
    private readonly ClipboardTransfers clipboard = new();
    private readonly Action<string> openFile;
    private bool reviewing;
    private bool confirming;
    private readonly TransferUndo clearHistory = new();
    private bool CanUndoClear => clearHistory.CanUndo;
    private int page;
    private string revealRoot;
    private readonly TransferIconCache icons = new();
    private readonly Stopwatch titleClock = new();
    private readonly Label preparation = new() { Dock = DockStyle.Top, AutoSize = true, UseMnemonic = false, Padding = new Padding(10, 8, 10, 8) };
    private readonly Button previous = new() { Text = "Previous", AutoSize = true };
    private readonly Button next = new() { Text = "Next", AutoSize = true };

    internal TransferCenter(Func<bool> confirmCancellation = null, Func<bool> autoCloseFinished = null, Func<bool> confirmClear = null,
        Action<string> openFile = null)
    {
        this.openFile = openFile ?? TransferFileOpen.Open;
        Text = "File Transfers — Mouse Without Borders";
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(782, 652); MinimumSize = new Size(625, 315); StartPosition = FormStartPosition.CenterScreen;
        StandaloneBranding.Apply(this);
        ApplyTheme();
        HandleCreated += (_, _) => theme.ApplyTitle(this);
        int Fit(int length, int available) => Math.Max(1, Math.Min(length, available));
        Load += (_, _) =>
        {
            var work = Screen.FromControl(this).WorkingArea;
            Size = new Size(Fit(Width, work.Width), Fit(Height, work.Height));
        };
        bool Confirm(Func<bool> ask)
        {
            if (ModalBusy) return false;
            confirming = true;
            try
            {
                PrepareForModal();
                return ask();
            }
            finally { confirming = false; }
        }
        void ConfirmCancel()
        {
            // New work can arrive in the nested dialog loop. Only act on the
            // selection that was present when the question was asked.
            var sessions = clipboard.Entries.Values.Select(e => e.Live).OfType<FileTransferSession>().ToArray();
            var pending = DurableTransfers.CaptureCancellation();
            if (!Confirm(() => TransferPrompts.Cancel(this, confirmCancellation))) return;
            foreach (var session in sessions) session.Cancel();
            pending();
        }
        cancel.Click += (_, _) =>
        {
            TransferAction(ConfirmCancel);
            RefreshRows();
        };
        pause.Click += (_, _) => TransferAction(() => DurableTransfers.ChangeMany(DurableTransfers.Jobs, "pause"));
        clear.Click += (_, _) =>
        {
            TransferAction(() =>
            {
                if (clearHistory.ClearFinished(history, clipboard, () => Confirm(() => TransferPrompts.Clear(this, confirmClear))))
                    HistoryChanged();
            });
        };
        undo.Click += (_, _) => UndoClear();
        historyButtons.Controls.AddRange(new Control[] { clear, undo });
        footer.Controls.AddRange(new Control[] { cancel, pause, next, previous, historyButtons });
        previous.Click += (_, _) => { page = Math.Max(0, page - 1); RefreshRows(true); };
        next.Click += (_, _) => { page++; RefreshRows(true); };
        Controls.Add(list); Controls.Add(preparation); Controls.Add(countdown); Controls.Add(footer);
        InitializeFailureBanner();
        preparation.MaximumSize = new Size(ClientSize.Width, 0);
        SizeChanged += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) { TopMost = false; return; }
            preparation.MaximumSize = new Size(ClientSize.Width, 0);
        };
        list.SizeChanged += (_, _) =>
        {
            foreach (var row in list.Controls.OfType<TransferRow>()) row.Width = RowWidth;
        };
        footer.Layout += (_, _) => PositionClear();
        timer.Tick += (_, _) =>
        {
            if (ModalBusy) return;
            if (ResumePresentation()) return;
            if (TopMost && shown.Elapsed.TotalSeconds > 2) TopMost = false;
            RefreshRows();
            bool clean = DurableTransfers.LocalCleanupFinished && clipboard.Clean;
            bool onlyClipboard = clipboard.HasNew && !DurableTransfers.Preparing &&
                !DurableTransfers.Jobs.Any(j => !j.Hidden) && DurableTransfers.PreparationText.Length == 0;
            bool ready = !reviewing && !HasTransferWarning && clean && clipboard.Successful &&
                (onlyClipboard || DurableTransfers.CanAutoClose);
            if (countdown.ShouldClose(ready && (autoCloseFinished?.Invoke() ?? Setting.Values.AutoCloseTransferWindow), Environment.TickCount64))
                DismissList();
        };
        FormClosing += (_, e) =>
        {
            if (DurableTransfers.IsStopping || e.CloseReason != CloseReason.UserClosing) return;
            // Keep this exact modeless window and its controls. Shutdown and
            // explicit disposal still follow the normal WinForms lifetime.
            e.Cancel = true;
            if (ModalBusy || !Visible) return;
            // X and Alt+F4 dismiss the view, never a transfer. A confirmation
            // that just ended may have queued a presentation before this click.
            deferredPresentation = deferredReview = false;
            background = previousJobs.Select(row => KeyOf(row.Item)).ToHashSet();
            foreach (var p in displayedPreparations)
                background.Add(new(p.Sending, p.Peer?.ToUpperInvariant(), p.Offer, null));
            HideList();
            CheckBackground();
        };
        VisibleChanged += (_, _) =>
        {
            if (!Visible || Disposing) return;
            current = this;
            background = null;
            timer.Interval = 250;
            timer.Start();
        };
        Shown += (_, _) => StartPosition = FormStartPosition.Manual;
        RefreshRows();
    }

    private int RowWidth => Math.Max(100, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - Units(this, 22));

    private void PositionClear()
    {
        if (positioningHistory || !historyButtons.Visible || Disposing || IsDisposed) return;
        positioningHistory = true;
        try
        {
            // In the right-to-left footer, keep Clear and Undo together on the
            // left. If the controls no longer fit, give the pair its own line.
            int available = footer.ClientSize.Width - footer.Padding.Horizontal - historyButtons.PreferredSize.Width;
            int occupied = 0;
            foreach (var item in new[] { cancel, pause, previous, next })
                if (item.Visible) occupied += item.PreferredSize.Width + item.Margin.Horizontal;
            int space = Math.Max(0, available >= occupied ? available - occupied : available);
            if (historyButtons.Margin.Right != space) historyButtons.Margin = new Padding(0, 0, space, 0);
        }
        finally { positioningHistory = false; }
    }

    internal void ApplyTheme(TransferTheme? palette = null)
    {
        theme = palette ?? TransferTheme.Windows();
        BackColor = list.BackColor = theme.Canvas;
        ForeColor = theme.Text;
        footer.BackColor = theme.Surface;
        failureBanner.BackColor = theme.Surface;
        failureText.ForeColor = theme.Error;
        theme.Style(dismissFailure);
        countdown.BackColor = theme.Tint(false);
        countdown.ForeColor = theme.Green;
        foreach (var button in new[] { pause, cancel, previous, next, clear, undo })
        {
            theme.Style(button, button != clear && button != undo);
            button.Padding = new Padding(6, 2, 6, 2);
        }
        undo.ForeColor = theme.Blue;
        theme.ApplyTitle(this);
        refreshNeeded = true;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is 0x001a or 0x0015 && IsHandleCreated && !IsDisposed && !Disposing && footer != null)
            ApplyTheme();
    }

    // A single drop can announce preparation, then its manifest, then its
    // jobs. Remember the batches closed by the user, not every file in them.
    private readonly record struct OfferKey(bool Sending, string Peer, int Offer, string LegacyId);
    private HashSet<OfferKey> background;

    private DurableTransfers.Preparation[] displayedPreparations = Array.Empty<DurableTransfers.Preparation>();
    private static OfferKey KeyOf(TransferJob j) =>
        new(j.Sending, j.Peer?.ToUpperInvariant(), j.Offer, j.Offer == 0 ? j.Id : null);

    private static IEnumerable<OfferKey> VisibleOffers()
    {
        foreach (var p in DurableTransfers.Preparations)
            if (!p.Hidden && (!p.Finished || p.Error.Length != 0))
                yield return new(p.Sending, p.Peer?.ToUpperInvariant(), p.Offer, null);
        foreach (var j in DurableTransfers.Jobs)
            if (!j.Hidden)
                yield return KeyOf(j);
    }

    private void HideList()
    {
        timer.Stop();
        countdown.EndShowing();
        reviewing = TopMost = false;
        titleClock.Reset();
        Hide();
        if (deferredFolders.Count > 0) timer.Start();
    }

    // Keep the receiver's existing exactly-once Explorer behavior, even when
    // the form is hidden. No row layout, title updates or queue network probes.
    private void CheckBackground()
    {
        if (background == null || DurableTransfers.IsStopping) { timer.Stop(); return; }
        clipboard.RefreshProgress(this);
        var jobs = DurableTransfers.Jobs;
        if (DurableTransfers.RecoveryError.Length == 0)
            TransferLocation.NotifyCompleted(jobs, target => TransferExplorer.Received(target, this));

        if (clipboard.Clean && DurableTransfers.RecoveryError.Length != 0)
        {
            if (deferredFolders.Count == 0) timer.Stop();
            return;
        }
        bool unfinished = jobs.Any(j => !j.Hidden && !j.Terminal);
        if (clipboard.Clean && !unfinished && !DurableTransfers.Preparing && DurableTransfers.LocalCleanupFinished)
        {
            // Keep failures visible on review. A queued ShowQueue for a new
            // drop must still present it, even if it finished before this tick.
            if (DurableTransfers.Preparations.Any(p => !p.Hidden && p.Error.Length > 0) ||
                VisibleOffers().Any(key => !background.Contains(key)))
            {
                if (deferredFolders.Count == 0) timer.Stop();
                return;
            }
            DismissList();
            return;
        }
        // Paused work can be resumed remotely. Back off while it waits.
        timer.Interval = !clipboard.Clean || DurableTransfers.Preparing ||
            jobs.Any(j => !j.Hidden && (j.Running || (!j.Terminal && j.State is not ("Paused" or "Error"))))
            ? 500 : 2000;
        timer.Start();
    }

    private void ClearItem(TransferJob item)
    {
        countdown.KeepOpen();
        TransferAction(() =>
        {
            if (clearHistory.ClearItem(item, history, clipboard)) HistoryChanged();
        });
    }

    private void UndoClear()
    {
        if (ModalBusy) return;
        TransferAction(() =>
        {
            if (!clearHistory.Restore(history, clipboard, out revealRoot)) return;
            reviewing = true;
            try
            {
                HistoryChanged();
                if (revealRoot != null)
                {
                    if (rows.TryGetValue(revealRoot, out var row)) list.ScrollControlIntoView(row);
                    else if (groups.TryGetValue(revealRoot, out var group)) list.ScrollControlIntoView(group);
                }
            }
            finally { revealRoot = null; }
        });
    }

    private void HistoryChanged()
    {
        countdown.ResetTimer();
        titleClock.Reset();
        RefreshRows(true);
    }

    private void DismissList()
    {
        var notices = DurableTransfers.Preparations.Where(p => !p.Hidden && p.Finished).ToArray();
        var queue = DurableTransfers.Jobs;
        if (background != null && (notices.Any(p => p.Error.Length > 0) ||
            queue.Any(j => !j.Hidden && !background.Contains(KeyOf(j))))) return;
        if (DurableTransfers.RecoveryError.Length == 0)
            TransferLocation.NotifyCompleted(queue, target => TransferExplorer.Received(target, this));
        var finished = DurableTransfers.OrderedJobs(queue.Where(j =>
            !j.Hidden && j.Terminal && !j.Running && !j.CleanupPending));
        // Capture folder names before dismissal lets maintenance remove the
        // group. Publish the snapshot only after the journal save succeeds.
        var snapshot = new TransferHistory();
        if (finished.Length > 0 || clipboard.HasNew) snapshot.Remember(finished);
        try
        {
            if (!DurableTransfers.TryDismissVisible(finished, notices)) return;
        }
        catch (Exception error)
        {
            // A failed checkpoint must leave every original row reviewable.
            // Do not undo an explicit X or repeatedly retry an automatic close.
            Logger.Log(error);
            if (!Visible)
            {
                if (deferredFolders.Count == 0) timer.Stop();
                return;
            }
            reviewing = true;
            countdown.ResetTimer();
            RefreshRows(true);
            return;
        }
        if (finished.Length > 0 || clipboard.HasNew)
        {
            clipboard.Remember(history.MergeRestored(snapshot));
            history = snapshot;
        }
        else history.EndShowing();
        background = null;
        HideList();
        // Detach completed jobs before maintenance releases the journal entries.
        // Their existing row controls (including expanded folders) stay in place.
        RefreshRows(true);
    }

    // All entry points use this instance on the main UI thread. A user opening
    // it from Settings or the tray is opting out of this showing's countdown.
    private static TransferCenter Present(bool review, FileTransferSession[] added = null)
    {
        if (current == null || current.IsDisposed) current = new TransferCenter();
        var window = current;
        if (review) window.reviewing = true;
        if (added != null) window.clipboard.AddTransfers(added);
        if (window.ModalBusy)
        {
            if (review && ConfirmationActive) ActivateConfirmation();
            else
            {
                window.deferredPresentation = true;
                window.deferredReview |= review;
                window.timer.Start();
            }
            return window;
        }
        // A showing lasts until dismissal, including while minimized. Several
        // notifications may describe one drop (preparation, declaration, jobs).
        // Only a new showing or an explicit Review may take focus or pin it.
        bool opening = !window.Visible;
        if (opening)
        {
            if (!review) window.page = 0;
            window.Show();
        }
        window.countdown.ResetTimer();
        window.titleClock.Reset();
        window.RefreshRows(true);
        if (opening || review) window.Foreground();
        return window;
    }

    internal static TransferCenter Review() => Present(true);
    internal static TransferCenter ShowClipboard(FileTransferSession[] added) => Present(false, added);

    private static void TransferAction(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            Logger.Log(error);
            if (DurableTransfers.RecoveryError.Length != 0) return;
            var owner = InstanceForDialog;
            owner?.PrepareForModal();
            MessageBox.Show(owner, TransferErrors.Describe(error), "Transfer unavailable");
        }
    }
    private void Foreground()
    {
        if (ModalBusy) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        TopMost = true; shown.Restart();
        BringToFront(); Activate(); _ = NativeMethods.SetForegroundWindow(Handle);
    }
    private void RefreshRows(bool force = false)
    {
        RefreshFailureBanner();
        displayedPreparations = DurableTransfers.Preparations;
        string preparing = DurableTransfers.RecoveryError;
        if (preparing.Length == 0)
        {
            preparing = DurableTransfers.PreparationText;
            if (history.PreparationText.Length > 0)
                preparing = preparing.Length > 0 ? preparing + "\n" + history.PreparationText : history.PreparationText;
        }
        clipboard.RefreshProgress(this);
        var queue = DurableTransfers.Jobs;
        if (Visible && DurableTransfers.RecoveryError.Length == 0)
            TransferLocation.NotifyCompleted(queue, target => TransferExplorer.Received(target, this));
        var currentJobs = queue.Where(j => !j.Hidden).Select(j => (j, j.Order, j.RootOrder, j.Terminal)).ToArray();
        bool changed = !previousJobs.SequenceEqual(currentJobs);
        if (changed)
        {
            previousJobs = currentJobs;
            ordered = DurableTransfers.OrderedJobs(previousJobs.Select(p => p.Item));
            rootNeighbors = DurableTransfers.QueueNeighbors(ordered, true, ordered: true);
            childNeighbors = DurableTransfers.QueueNeighbors(ordered, false, ordered: true);
        }
        var live = ordered;
        bool queueActive = DurableTransfers.Preparing || live.Any(j => !j.Terminal);
        bool hasItems = live.Length > 0 || history.Jobs.Length > 0 || clipboard.HasItems;
        cancel.Visible = queueActive || clipboard.Unfinished;
        cancel.Enabled = queueActive || clipboard.CanCancel;
        pause.Visible = live.Any(j => !j.Terminal);
        bool canClear = history.Jobs.Length > 0 || history.PreparationText.Length > 0 || live.Any(j => j.Terminal) ||
            clipboard.HasFinished || DurableTransfers.Preparations.Any(p => !p.Hidden && p.Finished && p.Error.Length > 0);
        bool canUndo = CanUndoClear;
        clear.Visible = canClear;
        undo.Visible = canUndo;
        historyButtons.Visible = canClear || canUndo;
        list.Visible = hasItems;
        if (!hasItems && !queueActive && preparing.Length == 0 && !HasTransferWarning) preparing = "No transfers to show.";
        if (preparation.Text != preparing) preparation.Text = preparing;
        preparation.Visible = preparing.Length != 0;
        if (Visible && live.Length > 0) DurableTransfers.RefreshQueuePeers();
        if (live.Length == 0 || !titleClock.IsRunning || titleClock.ElapsedMilliseconds >= 1000)
        {
            string text = clipboard.Unfinished || (live.Length == 0 && clipboard.HasItems) ? "File Transfers" :
                TitleSummary(live.Length == 0 ? history.Jobs : live, DurableTransfers.Preparing);
            if (Text != text) Text = text;
            titleClock.Restart();
        }
        if (!force && !refreshNeeded && !changed && live.Length == 0 && !clipboard.HasNew && !queueActive)
            return;
        refreshNeeded = false;
        var jobs = history.DisplayOrder(live, clipboard);
        DisplayPage(jobs, queueActive || clipboard.Unfinished);
    }

    private sealed record RootRow(TransferJob[] Jobs, TransferLocation Location, string Key)
    {
        internal TransferJob First => Jobs[0];
    }

    private void DisplayPage(TransferJob[] jobs, bool active)
    {
        var folders = DurableTransfers.Groups.ToDictionary(g => g.Id);
        foreach (var group in history.Groups) folders.TryAdd(group.Key, group.Value);
        var roots = jobs.GroupBy(DurableTransfers.QueueRoot).Select(group =>
        {
            var root = group.FirstOrDefault(j => j.RelativePath == "") ?? group.First();
            var target = clipboard.Entries.TryGetValue(root.Id, out var clip) ? clip.Location :
                TransferLocation.ForJob(root, folders.GetValueOrDefault(group.Key));
            return new RootRow(group.ToArray(), target, group.Key);
        }).GroupBy(r => (r.First.Sending, Peer: r.First.Peer?.ToUpperInvariant()))
            .SelectMany(route => route).ToArray();

        // Clearing the last row on a page moves to the previous page. An
        // undo needs to show the restored entry even if its folder folded.
        if (revealRoot != null)
        {
            int target = Array.FindIndex(roots, root => root.Key == revealRoot);
            if (target >= 0) page = target / 50;
        }
        page = Math.Clamp(page, 0, Math.Max(0, (roots.Length - 1) / 50));
        previous.Visible = next.Visible = roots.Length > 50;
        previous.Enabled = page > 0; next.Enabled = (page + 1) * 50 < roots.Length;
        PositionClear();
        var displayed = roots.Skip(page * 50).Take(50).ToArray();
        var rootKeys = roots.Select(r => r.Key).ToHashSet();
        expandedGroups.RemoveWhere(id => !rootKeys.Contains(id));
        foreach (var id in folded.Keys.Where(id => !rootKeys.Contains(id)).ToArray()) folded.Remove(id);
        var visible = new HashSet<string>();
        var visibleGroups = new HashSet<string>();
        list.SuspendLayout();
        try
        {
            int index = 0;
            foreach (var route in displayed.GroupBy(r => (r.First.Sending, Peer: r.First.Peer?.ToUpperInvariant())))
            {
                var section = route.ToArray();
                int folderCount = section.Select(r => r.Location.Folder).Where(f => f != null).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                int fileCount = section.Sum(r => r.Jobs.Count(j => !j.IsDirectory));
                string counts = (folderCount == 0 ? "" : $"{folderCount} folder{(folderCount == 1 ? "" : "s")}  ·  ") +
                    $"{fileCount} file{(fileCount == 1 ? "" : "s")}";
                for (int start = 0; start < section.Length;)
                {
                    // Do not pull a later CAD entry ahead of an intervening
                    // Exports entry. Arrows always follow the actual queue.
                    int end = start + 1;
                    var first = section[start];
                    while (end < section.Length && string.Equals(first.Location.Folder,
                        section[end].Location.Folder, StringComparison.OrdinalIgnoreCase)) end++;
                    var run = section[start..end];
                    var target = TransferLocation.Shared(run.Select(r => r.Location).ToArray());
                    var items = run.SelectMany(r => r.Jobs).ToArray();
                    bool complete = target.Available && items.All(item => item.State == "Completed"
                        && !item.CleanupPending && !item.Running);
                    if (!complete) folded.Remove(first.Key);
                    else if (revealRoot != null && run.Any(root => root.Key == revealRoot)) folded[first.Key] = false;
                    bool collapsed = complete && folded.GetValueOrDefault(first.Key, active);
                    string summary = "";
                    if (collapsed)
                    {
                        int n = items.Count(j => !j.IsDirectory);
                        summary = n == 0 ? "✓  Completed" :
                            $"✓  {n} file{(n == 1 ? "" : "s")} {(first.First.Sending ? "sent" : "received")}";
                    }
                    void Toggle() { folded[first.Key] = !collapsed; RefreshRows(true); }
                    foreach (var root in run)
                    {
                        TransferRow row;
                        var job = root.First;
                        var adjacent = rootNeighbors.GetValueOrDefault(root.Key);
                        var head = root == first;
                        if (job.GroupId == null)
                        {
                            var file = FileRow(job, list);
                            row = file;
                            visible.Add(job.Id);
                        }
                        else
                        {
                            visibleGroups.Add(root.Key);
                            if (!groups.TryGetValue(root.Key, out var group))
                            {
                                group = new GroupRow(root.Key, icons, () =>
                                {
                                    // Preserve the bounded 100-child view even for many large folders.
                                    if (groups[root.Key].Expanded)
                                    {
                                        expandedGroups.Clear();
                                        foreach (var pair in groups)
                                            if (pair.Key != root.Key) pair.Value.Expanded = false;
                                    }
                                    RefreshRows(true);
                                }) { Width = RowWidth };
                                group.Expanded = expandedGroups.Contains(root.Key);
                                groups.Add(root.Key, group);
                                list.Controls.Add(group);
                            }
                            row = group;
                        }
                        if (list.Controls.GetChildIndex(row) != index) list.Controls.SetChildIndex(row, index);
                        index++;
                        row.Visible = head || !collapsed;
                        row.Header(head && first == section[0] ? counts : null, job, head ? target : default,
                            head && complete ? Toggle : null, head ? summary : "", theme);
                        if (row is JobRow single)
                            single.RefreshStatus(job, adjacent, clipboard.Entries.GetValueOrDefault(job.Id));
                        else
                        {
                            var group = (GroupRow)row;
                            if (group.Expanded) expandedGroups.Add(root.Key); else expandedGroups.Remove(root.Key);
                            // One slice per expanded folder, independent of the number of children.
                            var children = collapsed ? Array.Empty<TransferJob>() : group.VisibleMembers(root.Jobs);
                            group.Items.SuspendLayout();
                            try
                            {
                                for (int i = 0; i < children.Length; i++)
                                {
                                    var child = children[i];
                                    visible.Add(child.Id);
                                    var childRow = FileRow(child, group.Items);
                                    childRow.Header(null, child, default, null, "", theme);
                                    childRow.RefreshStatus(child, childNeighbors.GetValueOrDefault(child.Id));
                                    if (group.Items.Controls.GetChildIndex(childRow) != i) group.Items.Controls.SetChildIndex(childRow, i);
                                }
                                foreach (var child in group.Items.Controls.OfType<JobRow>().Where(r => !visible.Contains(r.JobId)).ToArray())
                                { rows.Remove(child.JobId); child.Dispose(); }
                            }
                            finally { group.Items.ResumeLayout(false); }
                            group.RefreshStatus(root.Jobs, adjacent, folders.GetValueOrDefault(root.Key));
                        }
                    }
                    start = end;
                }
            }
            foreach (var id in groups.Keys.Where(id => !visibleGroups.Contains(id)).ToArray())
            { groups[id].Dispose(); groups.Remove(id); }
            foreach (var id in rows.Keys.Where(id => !visible.Contains(id)).ToArray())
            { rows[id].Dispose(); rows.Remove(id); }
        }
        finally { list.ResumeLayout(); }
    }

    private JobRow FileRow(TransferJob job, FlowLayoutPanel container)
    {
        if (!rows.TryGetValue(job.Id, out var row) || row.IsDisposed)
        {
            row = new JobRow(job, icons) { Width = RowWidth };
            rows[job.Id] = row;
            container.Controls.Add(row);
        }
        return row;
    }

    internal static void ShowCenter()
    {
        var owner = Common.MainForm;
        if (owner == null || owner.IsDisposed || owner.Disposing || !owner.IsHandleCreated) return;
        try { owner.BeginInvoke(new Action(() => { if (!owner.IsDisposed && !owner.Disposing) ShowQueue(); })); }
        catch (InvalidOperationException) when (owner.IsDisposed || owner.Disposing || !owner.IsHandleCreated)
        {
            // Shutdown can destroy the dispatch handle between the check and the post.
        }
    }

    internal static void ShowQueue()
    {
        // The user may already have dismissed the list by the time a delayed
        // preparation or manifest callback reaches the UI thread.
        if (DurableTransfers.IsStopping) return;
        var ignored = current?.background;
        if (!VisibleOffers().Any(key => ignored == null || !ignored.Contains(key))) return;
        Present(false);
    }

    private static int Units(Control control, int value) => (int)Math.Ceiling(value * control.DeviceDpi / 96d);
    private static int ButtonHeight(Control control) => Math.Max(Units(control, 26), control.Font.Height + Units(control, 10));
    private static int ButtonWidth(Button button, string longestText) => TextRenderer.MeasureText(longestText, button.Font).Width + Units(button, 22);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (current == this) current = null;
            timer.Dispose();
            icons.Dispose();
        }
        base.Dispose(disposing);
    }

    internal static string ProgressSummary(TransferJob[] jobs)
    {
        var files = jobs.Where(j => !j.IsDirectory).ToArray();
        decimal total = files.Sum(j => (decimal)j.Length);
        decimal done = files.Sum(j => (decimal)Math.Clamp(j.Bytes, 0, j.Length));
        string text = $"{SizeText(done)} / {SizeText(total)}";
        if (jobs.Length == 0) return text;
        if (jobs.All(j => j.State == "Completed")) return text + " · Completed";
        double speed = files.Where(j => j.Running && j.State == "Transferring" && double.IsFinite(j.Speed) && j.Speed > 0).Sum(j => j.Speed);
        text += $" · {SizeText((decimal)Math.Min(speed, (double)decimal.MaxValue / 2))}/s";
        if (jobs.Any(j => j.State is "Paused" or "Error" or "Skipped" or "Cancelled" || j.PendingAction != null))
            return text + " · ETA unavailable";
        if (total == done) return text + " · Finishing / verifying";
        if (speed <= 0) return text + " · Estimating time…";
        double seconds = (double)(total - done) / speed;
        return text + (seconds >= 3600 ? $" · ETA ~{Math.Ceiling(seconds / 3600):0} hr" : seconds >= 60
            ? $" · ETA ~{Math.Ceiling(seconds / 60):0} min" : $" · ETA ~{Math.Max(1, Math.Ceiling(seconds)):0} sec");
    }

    internal static string TitleSummary(TransferJob[] jobs, bool preparing = false)
    {
        const string name = "File Transfers";
        if (preparing) return name + " — Preparing…";
        if (jobs.Length == 0) return name;
        int issues = jobs.Count(j => j.State is "Error" or "Skipped");
        if (issues > 0) return name + $" — {issues} {(issues == 1 ? "item needs" : "items need")} attention";
        if (jobs.All(j => j.State == "Completed")) return name + " — Completed";
        if (jobs.All(j => j.State == "Cancelled"))
            return name + (jobs.All(j => j.CanceledByPeer) ? " — Canceled on the other PC" : " — Canceled");
        if (jobs.All(j => j.Terminal)) return name + " — Finished · some canceled";
        if (jobs.Where(j => !j.Terminal).All(j => j.State == "Paused")) return name + " — Paused";
        int paused = jobs.Count(j => j.State == "Paused");
        if (paused != 0)
        {
            int active = jobs.Count(j => !j.Terminal && j.State != "Paused" && j.Running);
            int queued = jobs.Count(j => !j.Terminal) - active - paused;
            return name + $"  ·  {active} active  ·  {paused} paused" + (queued == 0 ? "" : $"  ·  {queued} queued");
        }
        decimal total = jobs.Sum(j => (decimal)j.Length), done = jobs.Sum(j => (decimal)Math.Clamp(j.Bytes, 0, j.Length));
        int percent = total == 0 ? 0 : Math.Clamp((int)(done * 100 / total), 0, 99);
        string metrics = ProgressSummary(jobs);
        int divider = metrics.IndexOf(" · ", StringComparison.Ordinal);
        return name + $" — {percent}%" + (divider < 0 ? "" : metrics[divider..]);
    }

    private static string SizeText(decimal bytes) => bytes >= 1024m * 1024 * 1024 ? $"{bytes / (1024m * 1024 * 1024):0.0} GB"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024m * 1024):0.0} MB" : $"{bytes / 1024m:0.0} KB";

}
