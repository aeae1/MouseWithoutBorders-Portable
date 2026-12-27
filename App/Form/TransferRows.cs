// Licensed under the MIT license.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal sealed partial class TransferCenter
{
    // A route and a folder strip are attached only to the first visible row
    // of their runs. Updating the job does not replace its controls or focus.
    private abstract class TransferRow : Panel
    {
        protected TransferTheme Palette;
        private TransferFolderBar folderBar;
        private TransferRoute route;
        protected bool Folded;
        protected readonly ToolTip Tips = new();
        protected readonly TransferMeter Progress = new();
        protected readonly Button Pause = new CommandButton(), Cancel = new CommandButton { Text = "Cancel" };
        private readonly Button openFile = new() { Name = "openTransferFile", Text = "Open", Visible = false };
        private readonly Button clearItem = new() { Name = "clearTransferItem", Text = "Clear", Visible = false };
        private string localPath;
        protected readonly TransferArrowButton Up = new(true), Down = new(false);
        protected readonly PictureBox IconBox = new() { SizeMode = PictureBoxSizeMode.Zoom };
        protected readonly TransferIconCache Icons;
        private (string Up, string Down) adjacent;
        protected TransferJob Item;
        private readonly bool group;
        private string lastHelp;
        protected int U(int value) => Units(this, value);

        protected TransferRow(TransferIconCache icons, bool group = false)
        {
            DoubleBuffered = true;
            this.group = group;
            Icons = icons;
            Margin = new Padding(10, 0, 10, 0);
            Controls.AddRange(new Control[] { IconBox, Progress, Pause, Up, Down, Cancel, openFile, clearItem });
            Up.Click += (_, _) => MoveInQueue(true);
            Down.Click += (_, _) => MoveInQueue(false);
            Tips.SetToolTip(Cancel, group ? "Cancel the unfinished items in this folder" : "Cancel this transfer");
            Tips.SetToolTip(clearItem, group ? "Remove this folder from the list. Keep all files." : "Remove this entry from the list. Keep the file.");
            clearItem.Click += (_, _) =>
            {
                if (showClear && FindForm() is TransferCenter center) center.ClearItem(Item);
            };
            openFile.Click += (_, _) =>
            {
                if (!showOpen || FindForm() is not TransferCenter center) return;
                center.countdown.KeepOpen();
                center.TopMost = false;
                TransferAction(() => center.openFile(localPath));
            };
            DpiChangedAfterParent += (_, _) => Fit();
            FontChanged += (_, _) => Fit();
            SizeChanged += (_, _) => Fit();
        }

        private void MoveInQueue(bool before)
        {
            try { DurableTransfers.MoveQueue(Item, before ? adjacent.Up : adjacent.Down, group, before); }
            catch (Exception e) { Logger.Log(e); MessageBox.Show(this, TransferErrors.Describe(e), "Queue changed"); }
        }

        private bool showPause, showCancel, showUp, showDown, showOpen, showClear;
        protected void Commands((string Up, string Down) neighbors, string action, bool canCancel, bool live,
            bool canClear, string file = null)
        {
            adjacent = neighbors;
            if (action != null && Pause.Text != action)
            {
                Pause.Text = action;
                Tips.SetToolTip(Pause, action);
            }
            Pause.Visible = showPause = !Folded && action != null;
            Cancel.Visible = showCancel = !Folded && canCancel;
            clearItem.Visible = showClear = !Folded && canClear;
            if (localPath != file)
            {
                localPath = TransferFileOpen.Available(file) ? file : null;
                if (localPath != null)
                {
                    var verb = TransferFileOpen.SelectOnly(localPath) ? "Show in Explorer" : Item.Sending ? "Open original" : "Open saved file";
                    Tips.SetToolTip(openFile, verb + Environment.NewLine + localPath);
                    openFile.AccessibleName = verb + " " + Path.GetFileName(localPath);
                }
            }
            openFile.Visible = showOpen = !Folded && localPath != null;
            bool arrows = !Folded && live && (neighbors.Up != null || neighbors.Down != null);
            Up.Visible = showUp = arrows && neighbors.Up != null;
            Down.Visible = showDown = arrows && neighbors.Down != null;
            if (!arrows) return;
            Up.Enabled = Down.Enabled = DurableTransfers.QueueControlsReady(Item, group);
            string help = DurableTransfers.QueueHelp(Item, group);
            if (help == lastHelp) return;
            lastHelp = help;
            Tips.SetToolTip(Up, "Move up. " + help);
            Tips.SetToolTip(Down, "Move down. " + help);
        }

        internal void Header(string routeCounts, TransferJob job, TransferLocation target, Action toggle, string summary, TransferTheme palette)
        {
            if (Palette != palette || !styled)
            {
                Palette = palette;
                styled = true;
                BackColor = palette.Canvas;
                ForeColor = palette.Text;
                foreach (var button in Controls.OfType<Button>())
                    palette.Style(button, button == Pause || button.Text is "Previous 100" or "Next 100");
                openFile.ForeColor = palette.Blue;
                clearItem.ForeColor = palette.Secondary;
            }
            Folded = summary.Length > 0;
            if (routeCounts == null) { route?.Dispose(); route = null; }
            else
            {
                if (route == null) Controls.Add(route = new TransferRoute());
                route.Display(job.Peer ?? "Other PC", job.Sending, routeCounts, palette);
            }
            if (!target.Available) { folderBar?.Dispose(); folderBar = null; }
            else
            {
                if (folderBar == null) Controls.Add(folderBar = new TransferFolderBar());
                folderBar.Display(target, palette, summary, toggle);
            }
        }

        private bool styled;
        private bool fitting;
        protected void Fit()
        {
            if (fitting || IsDisposed || Disposing || Item == null || !styled) return;
            fitting = true;
            try
            {
                int y = 0;
                if (route != null)
                {
                    route.SetBounds(0, y, Width, Math.Max(Font.Height + U(18), U(38)));
                    y = route.Bottom;
                }
                if (folderBar != null)
                {
                    folderBar.SetBounds(0, y + U(4), Width, Math.Max(Font.Height + U(23), U(40)));
                    y = folderBar.Bottom;
                }
                int needed = Folded ? y + U(4) : LayoutBody(y);
                if (Height != needed) Height = needed;
            }
            finally { fitting = false; }
        }

        protected abstract int LayoutBody(int y);

        protected int LayoutCommands(int top, int height)
        {
            int gap = U(4), x = Width;
            void Place(Button button, bool show)
            {
                int width = button == openFile || button == clearItem || (button == Pause && Pause.Text != "Pause")
                    ? ButtonWidth(button, button.Text) : height;
                button.SetBounds(x - width, top, width, height);
                if (show) x -= width + gap;
            }
            Place(clearItem, showClear);
            Place(openFile, showOpen);
            Place(Cancel, showCancel);
            Place(Pause, showPause);
            Place(Down, showDown);
            Place(Up, showUp);
            return x;
        }

        protected void UpdateIcon(string name, bool folder)
        {
            IconBox.Visible = !Folded;
            var image = Icons.Get(name, folder);
            if (IconBox.Image != image) IconBox.Image = image;
        }

        protected void UpdateLabel(Control label, string text)
        {
            if (label.Text == text) return;
            label.Text = text;
            Tips.SetToolTip(label, text);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!Folded)
            {
                using var pen = new Pen(Palette.Border);
                e.Graphics.DrawLine(pen, 0, Height - 1, Width - 1, Height - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Tips.Dispose();
            base.Dispose(disposing);
        }

        // Keep normal keyboard, focus and accessibility behavior for glyphs.
        private sealed class CommandButton : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Text is not ("Pause" or "Cancel")) { base.OnPaint(e); return; }
                var g = e.Graphics;
                bool hot = ClientRectangle.Contains(PointToClient(MousePosition));
                g.Clear(hot ? FlatAppearance.MouseOverBackColor : Parent.BackColor);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float x = Width / 2f, y = Height / 2f, d = Math.Min(Width, Height) * .19f;
                using var stroke = new Pen(ForeColor, Math.Max(1.4f, d / 3));
                if (Text == "Pause")
                {
                    g.DrawLine(stroke, x - d / 2, y - d, x - d / 2, y + d);
                    g.DrawLine(stroke, x + d / 2, y - d, x + d / 2, y + d);
                }
                else
                {
                    g.DrawLine(stroke, x - d, y - d, x + d, y + d);
                    g.DrawLine(stroke, x + d, y - d, x - d, y + d);
                }
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
            }
        }
    }

    private sealed class GroupRow : TransferRow
    {
        private readonly string id;
        private readonly Button expand = new() { AccessibleName = "Expand or collapse folder" };
        private readonly Button title = new() { UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        private readonly Label totals = new() { AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        internal readonly FlowLayoutPanel Items = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        internal bool Expanded;
        private bool paging, finished;
        private int page;
        private readonly Button previous = new() { Text = "Previous 100" };
        private readonly Button next = new() { Text = "Next 100" };

        internal GroupRow(string groupId, TransferIconCache icons, Action changed) : base(icons, group: true)
        {
            id = groupId;
            Controls.AddRange(new Control[] { title, expand, totals, previous, next, Items });
            title.Click += (_, _) => { Expanded = !Expanded; changed(); };
            expand.Click += (_, _) => title.PerformClick();
            IconBox.Click += (_, _) => title.PerformClick();
            previous.Click += (_, _) => { page = Math.Max(0, page - 1); changed(); };
            next.Click += (_, _) => { page++; changed(); };
            Pause.Click += (_, _) => TransferAction(() => DurableTransfers.ChangeMany(Members(), Pause.Text == "Resume" ? "resume" : "pause"));
            Cancel.Click += (_, _) => TransferAction(() => DurableTransfers.ChangeMany(Members(), "cancel"));
        }

        private TransferJob[] Members() => DurableTransfers.Jobs.Where(j => j.GroupId == id && !j.Hidden).ToArray();
        internal TransferJob[] VisibleMembers(TransferJob[] members)
        {
            page = Math.Clamp(page, 0, Math.Max(0, (members.Length - 1) / 100));
            return Expanded ? members.Skip(page * 100).Take(100).ToArray() : Array.Empty<TransferJob>();
        }

        protected override int LayoutBody(int y)
        {
            int gap = U(5), h = ButtonHeight(this), top = y + U(6), image = U(20);
            int right = LayoutCommands(top, h);
            expand.SetBounds(0, top, h, h);
            IconBox.SetBounds(expand.Right, top + (h - image) / 2, image, image);
            title.SetBounds(IconBox.Right + gap, top, Math.Max(20, right - IconBox.Right - 2 * gap), h);
            totals.SetBounds(title.Left + gap, title.Bottom, Math.Max(20, Width - title.Left - gap), Font.Height + U(4));
            y = totals.Bottom + gap;
            Progress.SetBounds(0, y, Width, U(6));
            if (!finished) y += U(11);
            if (paging)
            {
                previous.SetBounds(gap, y, ButtonWidth(previous, previous.Text), h);
                next.SetBounds(previous.Right + gap, y, ButtonWidth(next, next.Text), h);
                y += h + gap;
            }
            int left = U(18), width = Math.Max(20, Width - left), height = 0;
            foreach (Control child in Items.Controls)
            {
                child.Width = Math.Max(20, width - child.Margin.Horizontal);
                height += child.Height + child.Margin.Vertical;
            }
            Items.SetBounds(left, y, width, height);
            if (Expanded && height > 0) Items.PerformLayout();
            return y + (Expanded ? height : 0) + U(4);
        }

        internal void RefreshStatus(TransferJob[] jobs, (string Up, string Down) adjacent, TransferGroup group)
        {
            Item = jobs.FirstOrDefault(j => j.RelativePath == "") ?? jobs[0];
            UpdateIcon(Item.Name, true);
            int complete = jobs.Count(j => j.State == "Completed"), cancelled = jobs.Count(j => j.State == "Cancelled");
            int issues = jobs.Count(j => j.State is "Error" or "Skipped");
            var files = jobs.Where(j => !j.IsDirectory).ToArray();
            string summary = files.Length > 0
                ? $"{files.Count(j => j.State == "Completed")} of {files.Length} {(files.Length == 1 ? "file" : "files")}"
                : $"{complete} of {jobs.Length} folders";
            if (cancelled > 0)
            {
                summary += $" · {cancelled} canceled";
                if (jobs.All(j => j.State != "Cancelled" || j.CanceledByPeer)) summary += " on the other PC";
            }
            if (issues > 0) summary += $" · {issues} need attention";
            string name = group?.Name ?? Item.Name;
            string savedName = Item.Sending || group?.Folder == null ? name : Path.GetFileName(group.Folder);
            UpdateLabel(title, savedName + "  ·  " + summary);
            title.ForeColor = issues > 0 ? Palette.Error : Palette.Text;
            expand.Text = Expanded ? "▼" : "▶";
            title.Visible = expand.Visible = totals.Visible = !Folded;
            string metrics = ProgressSummary(jobs);
            if (name != savedName) metrics += " · Saved as " + savedName + " because " + name + " already exists.";
            if (jobs.Any(j => j.PendingAction == "cancel")) metrics = "Confirming cancellation with other PC…";
            if (group?.CleanupPending == true) metrics = string.IsNullOrEmpty(group.CleanupError) ? "Cleaning up…" : group.CleanupError;
            var failure = jobs.FirstOrDefault(j => j.State is "Error" or "Skipped" && !string.IsNullOrEmpty(j.Error));
            if (failure != null) metrics = failure.Name + " · " + TransferErrors.FromPeer(failure.Error);
            string queueError = Item.Sending ? "" : DurableTransfers.QueueError(Item.Peer);
            if (queueError.StartsWith("Queue move", StringComparison.Ordinal)) metrics += " · " + queueError;
            UpdateLabel(totals, metrics);
            totals.ForeColor = issues > 0 ? Palette.Error : complete == jobs.Length ? Palette.Green : Palette.Secondary;
            decimal total = jobs.Sum(j => (decimal)j.Length), done = jobs.Sum(j => (decimal)j.Bytes);
            int value = total == 0 ? complete * 1000 / jobs.Length : (int)(done * 1000 / total);
            var unfinished = jobs.Where(j => !j.Terminal).ToArray();
            finished = unfinished.Length == 0;
            var action = unfinished.All(j => j.State is "Paused" or "Error") ? "Resume" : "Pause";
            Commands(adjacent, finished ? null : action, !finished, !finished,
                finished && group?.CleanupPending != true && jobs.All(DurableTransfers.CanClearFinished));
            Progress.PaintValue(Math.Clamp(value, 0, complete == jobs.Length ? 1000 : 999), issues > 0 ? Palette.Error : action == "Resume" ? Palette.Amber : Palette.Fill, Palette);
            Progress.Visible = !Folded && !finished;
            Items.Visible = !Folded && Expanded;
            paging = !Folded && Expanded && jobs.Length > 100;
            previous.Visible = next.Visible = paging;
            previous.Enabled = page > 0;
            next.Enabled = (page + 1) * 100 < jobs.Length;
            Fit();
        }
    }

    private sealed class JobRow : TransferRow
    {
        internal string JobId => Item.Id;
        private readonly Label title = new FileLabel { Name = "transferName", UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label status = new() { Name = "transferState", AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label detail = new() { AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
        private ClipboardTransfers.Entry clip;
        private bool compact, meter;

        internal JobRow(TransferJob item, TransferIconCache icons) : base(icons)
        {
            Item = item;
            if (item.GroupId != null) Margin = Padding.Empty;
            Controls.AddRange(new Control[] { title, status, detail });
            Pause.Click += (_, _) => TransferAction(() =>
            {
                if (clip == null) DurableTransfers.Change(Item, Item.State is "Paused" or "Error" ? "resume" : "pause");
            });
            Cancel.Click += (_, _) => TransferAction(() =>
            {
                if (clip == null) DurableTransfers.Change(Item, "cancel");
                else clip.Live?.Cancel();
            });
        }

        protected override int LayoutBody(int y)
        {
            int gap = U(5), line = Font.Height + U(3), icon = U(22), h = ButtonHeight(this);
            int textHeight = compact ? Math.Max(line, h) : line * 2;
            int top = y + U(6), mid = top + textHeight / 2;
            int right = LayoutCommands(mid - h / 2, h);
            IconBox.SetBounds(0, mid - icon / 2, icon, icon);
            int left = IconBox.Right + gap, width = Math.Max(20, right - left - gap);
            // At narrow widths or high text scaling, move the whole status
            // below the buttons instead of clipping the size or check mark.
            int measure = compact ? TextRenderer.MeasureText(status.Text, Font).Width + U(30) : 0;
            bool inline = compact && width >= measure + U(100);
            int statusWidth = inline ? Math.Max(measure, Math.Min(U(210), width - U(100))) : width;
            title.SetBounds(left, top, inline ? width - statusWidth : width, compact ? textHeight : line);
            status.TextAlign = inline ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
            status.SetBounds(inline ? right - statusWidth : left, inline ? top : title.Bottom,
                compact && !inline ? Width - left : statusWidth, inline ? textHeight : line);
            y = top + textHeight;
            if (compact && !inline) y += line;
            if (detail.Text.Length > 0)
            {
                detail.SetBounds(left, y, Math.Max(20, Width - left), line);
                y += line;
            }
            Progress.SetBounds(0, y + U(5), Width, U(6));
            return y + (meter ? U(18) : U(7));
        }

        internal void RefreshStatus(TransferJob job, (string Up, string Down) adjacent, ClipboardTransfers.Entry entry = null)
        {
            Item = job;
            clip = entry;
            string name = string.IsNullOrEmpty(job.RelativePath) ? job.Name : job.RelativePath;
            if (!job.Sending && job.State == "Completed" && job.Destination != null)
                name = Path.Combine(Path.GetDirectoryName(name) ?? "", Path.GetFileName(job.Destination));
            UpdateLabel(title, name);
            UpdateIcon(job.Name, job.IsDirectory);
            bool done = clip?.Finished ?? job.Terminal;
            bool success = clip?.Succeeded ?? job.State == "Completed";
            bool problem = job.State is "Error" or "Skipped" || (done && !success && job.State != "Cancelled");
            string action = clip != null || done ? null :
                job.State == "Error" ? "Retry" : job.State == "Paused" ? "Resume" : "Pause";
            bool settled = clip != null ? done && clip.Live == null : DurableTransfers.CanClearFinished(job);
            string path = settled && !job.IsDirectory && success
                ? clip != null ? clip.Location.Selection : job.Sending ? job.Source : job.Destination : null;
            Commands(adjacent, action, clip?.CanCancel ?? !done, clip == null && !done,
                settled && job.GroupId == null, path);
            string state = job.State switch
            {
                "Preparing" => "Checking source",
                "Transferring" => job.Sending ? "↑  Sending" : "↓  Receiving",
                "Waiting" => "Queued",
                "Cancelled" when clip == null => job.CanceledByPeer ? "Canceled on the other PC" : "Canceled",
                _ => job.State
            };
            int value = job.Length == 0 ? (success ? 1000 : 0)
                : Math.Clamp((int)(job.Bytes / (double)job.Length * 1000), 0, success ? 1000 : 999);
            bool paused = job.State == "Paused";
            compact = done && !problem && state.Length < 28 && !job.CleanupPending && job.PendingAction == null;
            string size = job.IsDirectory ? "Folder" : SizeText(job.Length);
            string text = compact ? size + "    " + (success ? "✓  " : "") + state :
                done || job.IsDirectory ? state : $"{state}   ·   {value / 10}%   ·   {SizeText(job.Bytes)} of {size}";
            if (!done && job.Speed > 0 && double.IsFinite(job.Speed) && job.State is "Transferring" or "Sending" or "Receiving")
            {
                text += $"   ·   {SizeText((long)job.Speed)}/s";
                double seconds = Math.Max(0, job.Length - job.Bytes) / job.Speed;
                if (seconds >= 1 && seconds < 86400) text += seconds >= 60 ? $"   ·   {Math.Ceiling(seconds / 60):0} min left" : $"   ·   {Math.Ceiling(seconds):0} s left";
            }
            if (job.PendingAction != null) text += job.PendingAction == "cancel" ? " · Confirming cancellation…" : " · Updating other PC…";
            UpdateLabel(status, text);
            status.ForeColor = problem ? Palette.Error : paused ? Palette.Amber : success ? Palette.Green : Palette.Secondary;
            // A late Windows socket error is not a reason for a confirmed cancellation.
            // Show any independent cleanup failure until the partial file is gone.
            bool cleanupFailed = job.CleanupPending && job.Detail.StartsWith("Cleanup pending", StringComparison.Ordinal);
            string more = job.CleanupPending ? (cleanupFailed ? job.Detail : "Removing the partial file…") :
                job.State == "Cancelled" ? "" :
                !string.IsNullOrEmpty(job.Error) ? TransferErrors.FromPeer(job.Error) :
                job.PendingAction != null ? job.Detail : "";
            if (more.Length == 0 && !job.Sending && clip == null && !done)
            {
                string queueError = DurableTransfers.QueueError(job.Peer);
                if (queueError.StartsWith("Queue move", StringComparison.Ordinal)) more = queueError;
            }
            UpdateLabel(detail, more);
            detail.ForeColor = job.CleanupPending && !cleanupFailed ? Palette.Secondary : Palette.Error;
            detail.Visible = !Folded && more.Length > 0;
            title.Visible = status.Visible = !Folded;
            meter = !done && !job.IsDirectory;
            Progress.Visible = !Folded && meter;
            Progress.PaintValue(value, problem ? Palette.Error : paused ? Palette.Amber : Palette.Fill, Palette);
            Fit();
        }

        private sealed class FileLabel : Label
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                using var bold = new Font(Font, FontStyle.Bold);
                TextRenderer.DrawText(e.Graphics, Text, bold, ClientRectangle, ForeColor,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            }
        }
    }
}
