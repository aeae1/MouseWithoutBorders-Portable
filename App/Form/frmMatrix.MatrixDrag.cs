// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private MatrixSurface matrixSurface;

    private string RefreshMatrixConnections()
    {
        var client = new SocketStatus[machines.Length];
        var server = new SocketStatus[machines.Length];
        Array.Fill(client, SocketStatus.NA); Array.Fill(server, SocketStatus.NA);
        string mismatched = string.Empty;
        var sockets = Common.Sk;
        if (sockets != null)
        {
            lock (sockets.TcpSocketsLock)
            {
                if (sockets.TcpSockets != null)
                foreach (var socket in sockets.TcpSockets)
                {
                    if (socket.Status == SocketStatus.InvalidKey) mismatched += $"[{socket.MachineName}]";
                    for (int i = 0; i < machines.Length; i++)
                    {
                        if (!machines[i].MachineEnabled || !machines[i].MachineName.Equals(socket.MachineName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (socket.IsClient) { if (socket.Status > client[i]) client[i] = socket.Status; }
                        else if (socket.Status > server[i]) server[i] = socket.Status;
                    }
                }
            }
        }
        bool changed = false;
        for (int i = 0; i < machines.Length; i++)
        {
            changed |= machines[i].StatusClient != client[i] || machines[i].StatusServer != server[i];
            machines[i].SetConnectionStatus(client[i], server[i]);
            // Connection changes used to disable an editable field. The B1
            // labels are read-only even when a peer is disconnected.
            machines[i].NameEditor.Enabled = machines[i].MachineEnabled;
        }
        if (changed) matrixSurface?.Invalidate();
        return mismatched;
    }

    // Keep native controls for keyboard navigation while the surface handles pointer capture.
    internal sealed class MatrixSurface : Control
    {
        private readonly FrmMatrix owner;
        private Machine[] order;
        private Rectangle[] slots = Array.Empty<Rectangle>();
        private Machine held;
        private Point start, offset, pointer;
        private bool dragging, finishing;
        private int focusedSlot;
        private int selected = -1;
        private readonly Dictionary<Machine, Button> actions = new();
        private SetupDraft Draft => owner.Setup.Draft;
        private bool CanMove => owner.Setup.CanMove;
        private bool Pending(Machine machine) => machine.LocalHost ? Draft.Leaving : Draft.Removed.Contains(machine.MachineName);
        internal bool IsDragging => dragging;
        internal Rectangle[] Slots => (Rectangle[])slots.Clone();
        internal Machine[] Order => (Machine[])order.Clone();

        internal MatrixSurface(FrmMatrix owner)
        {
            this.owner = owner;
            order = (Machine[])owner.machines.Clone();
            Name = "computerMatrixSurface";
            AccessibleName = "Computer layout";
            AccessibleDescription = "Drag a monitor or select two to swap. Use arrows and Space to select, or Ctrl + arrow to move. Escape cancels. Click Apply to save.";
            TabStop = true;
            BackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 247, 245);
            Font = owner.groupBoxMachineMatrix.Font;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.Opaque | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            foreach (var machine in order)
            {
                machine.NameEditor.Dock = DockStyle.None;
                Controls.Add(machine.NameEditor);
                machine.NameEditor.ReadOnly = true;
                machine.NameEditor.TabStop = false;
                machine.NameEditor.Font = Font;
                var action = new Button
                {
                    FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                    BackColor = BackColor, UseMnemonic = false, Cursor = Cursors.Hand,
                };
                action.FlatAppearance.BorderSize = 0;
                action.Click += (_, _) => owner.Setup.TileAction(machine);
                actions[machine] = action;
                Controls.Add(action);
                machine.NameEditor.AccessibleName = "Computer name";

                machine.NameEditor.TextChanged += (_, _) => Invalidate();
                machine.EnabledBox.CheckedChanged += (_, _) => Invalidate();
            }
            owner.Deactivate += OwnerDeactivate;
            owner.toolTip.SetToolTip(this, AccessibleDescription);
        }

        private void OwnerDeactivate(object sender, EventArgs e) => FinishDrag(false);

        internal void Arrange(Rectangle bounds)
        {
            if (held != null && Bounds == bounds && CanMove) return;
            FinishDrag(false);
            Bounds = bounds;
            order = (Machine[])owner.machines.Clone();
            int columns = owner.matrixOneRow ? 4 : 2;
            int gap = Math.Max(3, Font.Height / 4);
            int width = Width / columns, height = owner.matrixOneRow ? Height : (Height - gap) / 2;
            int tileWidth = Math.Max(1, width - 2 * gap);
            slots = new Rectangle[order.Length];
            for (int i = 0; i < order.Length; i++)
            {
                slots[i] = new Rectangle(i % columns * width + (width - tileWidth) / 2,
                    i / columns * (height + gap), tileWidth, height);
            }
            if (!CanMove) selected = -1;
            PlaceEditors();
            Invalidate();
        }

        // In two rows the display sits to the left of the name, status and
        // action. Reserve the same vertical space even for an empty slot.
        private int ActionHeight => Math.Max(1, Math.Min(Font.Height + 8,
            slots[0].Height - order[0].NameEditor.PreferredHeight - Font.Height - 2));

        private Rectangle NameBounds(Rectangle tile, Machine machine)
        {
            int field = machine.NameEditor.PreferredHeight;
            int content = field + Font.Height + 2 + ActionHeight;
            int top = owner.matrixOneRow ? tile.Height - content : (tile.Height - content) / 2;
            int inset = owner.matrixOneRow ? 0 : tile.Width / 3;
            return new Rectangle(tile.Left + inset, tile.Top + Math.Max(0, top), tile.Width - inset, field);
        }

        private Rectangle ArtworkBounds(Rectangle tile, Rectangle name) => owner.matrixOneRow
            ? new Rectangle(tile.Left, tile.Top, tile.Width, Math.Max(1, name.Top - tile.Top - 2))
            : new Rectangle(tile.Left, tile.Top, Math.Max(1, name.Left - tile.Left - 4), tile.Height);

        private void PlaceEditors()
        {
            for (int i = 0; i < slots.Length; i++)
            {
                var m = order[i];
                var action = actions[m];
                bool pending = Pending(m);
                var name = NameBounds(slots[i], m);
                m.NameEditor.Bounds = name;
                m.NameEditor.TabIndex = i * 2;
                m.NameEditor.Visible = !dragging;
                m.NameEditor.Enabled = m.MachineEnabled;
                m.NameEditor.BackColor = SystemInformation.HighContrast ? SystemColors.Control :
                    pending ? Color.FromArgb(255, 242, 225) : m.LocalHost ? Color.FromArgb(230, 246, 237) : SystemColors.Control;
                action.Bounds = new Rectangle(name.Left, name.Bottom + Font.Height + 2, name.Width, ActionHeight);
                action.TabIndex = i * 2 + 1;
                action.Name = "tileAction" + i;
                action.Text = pending ? "Undo" : m.LocalHost ? "Leave group" : "Remove";
                action.AccessibleName = action.Text + " " + m.MachineName;
                action.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText :
                    pending ? Color.FromArgb(0, 86, 135) : Color.FromArgb(137, 53, 39);
                action.Enabled = CanMove || (m.LocalHost && Draft.Leaving && !owner.Setup.Saving);
                action.Visible = !dragging && m.MachineEnabled && (Draft.Multiple || Draft.Leaving);
                owner.toolTip.SetToolTip(m.NameEditor, !m.MachineEnabled ? "Empty slot. Use Find PCs to add a computer." :
                    m.LocalHost ? $"{m.MachineName} is this computer." :
                    $"{m.MachineName} belongs to this layout. Use Remove to take it out.");
                owner.toolTip.SetToolTip(action, pending ? "Cancel this pending change before applying." :
                    m.LocalHost ? "Leave this group on Apply. You can reconnect with the saved key." :
                    $"Remove {m.MachineName} on Apply. Check Also change key to prevent reconnection with the old key.");
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // The same opaque buffer owns the entire drag frame, including
            // the areas vacated by the native edit and button windows.
            e.Graphics.Clear(BackColor);
            base.OnPaint(e);
            for (int i = 0; i < slots.Length; i++)
            {
                if (dragging && order[i] == held)
                {
                    using var pen = new Pen(SystemColors.Highlight, 2) { DashStyle = DashStyle.Dash };
                    var target = slots[i]; target.Inflate(-2, -2);
                    e.Graphics.DrawRectangle(pen, target);
                    continue;
                }
                DrawTile(e.Graphics, order[i], slots[i], dragging);
                if (i == selected && !dragging)
                {
                    using var selectedPen = new Pen(SystemColors.Highlight, 2);
                    var outline = slots[i]; outline.Inflate(-1, -1);
                    e.Graphics.DrawRectangle(selectedPen, outline);
                }
            }
            if (dragging)
            {
                var rect = slots[Array.IndexOf(order, held)];
                rect.Location = new Point(pointer.X - offset.X, pointer.Y - offset.Y);
                using var background = new SolidBrush(BackColor);
                e.Graphics.FillRectangle(background, rect);
                DrawTile(e.Graphics, held, rect, true);
            }
            else if (Focused && slots.Length > 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, slots[focusedSlot]);
        }

        private void DrawTile(Graphics g, Machine m, Rectangle tile, bool drawEditors)
        {
            var name = NameBounds(tile, m);
            var artBox = ArtworkBounds(tile, name);
            var artwork = Pending(m) ? Properties.Images.MachineDisabled : m.Artwork;
            if (artwork != null)
            {
                float scale = Math.Min((float)artBox.Width / artwork.Width, (float)artBox.Height / artwork.Height);
                int width = Math.Max(1, (int)(artwork.Width * scale));
                int height = Math.Max(1, (int)(artwork.Height * scale));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(artwork, new Rectangle(artBox.Left + (artBox.Width - width) / 2,
                    artBox.Top + (artBox.Height - height) / 2, width, height));
            }
            string status = !Pending(m) ? m.DisplayStatus :
                !m.LocalHost ? "Pending removal" : Draft.Multiple ? "Leaving group" : "Reset pending";
            TextRenderer.DrawText(g, status, Font,
                new Rectangle(name.Left, name.Bottom + 1, name.Width, Font.Height + 1), SystemInformation.HighContrast ? SystemColors.ControlText : Pending(m) ? Color.SaddleBrown : m.DisplayStatusColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (!drawEditors) return;
            using var brush = new SolidBrush(m.NameEditor.Enabled ? SystemColors.Window : SystemColors.Control);
            g.FillRectangle(brush, name);
            ControlPaint.DrawBorder(g, name, SystemColors.ControlDark, ButtonBorderStyle.Solid);
            TextRenderer.DrawText(g, m.MachineName, m.NameEditor.Font, name,
                m.NameEditor.Enabled ? SystemColors.WindowText : SystemColors.GrayText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        internal bool ClearSelection()
        {
            if (selected < 0) return false;
            selected = -1;
            Invalidate();
            return true;
        }

        private void SelectOrSwap(int slot)
        {
            if (!CanMove) return;
            if (selected < 0) { selected = slot; Invalidate(); return; }
            int from = selected;
            ClearSelection();
            if (from == slot) return;
            (order[from], order[slot]) = (order[slot], order[from]);
            CommitOrder();
            owner.Setup.Reordered();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { ClearSelection(); FinishDrag(false); return; }
            if (!CanMove) return;
            if (e.Button != MouseButtons.Left || held != null) return;
            for (int i = 0; i < slots.Length; i++)
            {
                if (!slots[i].Contains(e.Location)) continue;
                if (owner.matrixOneRow && e.Y >= NameBounds(slots[i], order[i]).Top) continue;
                Focus(); focusedSlot = i; held = order[i]; start = pointer = e.Location;
                offset = new Point(e.X - slots[i].X, e.Y - slots[i].Y);
                Capture = true;
                Invalidate();
                break;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (held == null) return;
            pointer = e.Location;
            var threshold = new Rectangle(start.X - SystemInformation.DragSize.Width / 2,
                start.Y - SystemInformation.DragSize.Height / 2, SystemInformation.DragSize.Width, SystemInformation.DragSize.Height);
            if (!dragging && threshold.Contains(pointer)) return;
            bool firstFrame = !dragging;
            if (firstFrame)
            {
                selected = -1;
                dragging = true;
                owner.toolTip.Hide(this);
                foreach (var machine in order)
                {
                    machine.NameEditor.Visible = false;
                    actions[machine].Visible = false;
                }
            }
            // A target must be entered decisively, avoiding flip-flop at its boundary.
            for (int i = 0; i < slots.Length; i++)
            {
                var target = slots[i]; target.Inflate(-Math.Max(4, target.Width / 8), -Math.Max(4, target.Height / 8));
                if (order[i] != held && target.Contains(pointer))
                {
                    int from = Array.IndexOf(order, held);
                    (order[from], order[i]) = (order[i], order[from]);
                    focusedSlot = i;
                    break;
                }
            }
            Invalidate();
            // Flush the transition from child windows to owner drawing once.
            // Leave subsequent mouse moves coalesced by the message queue.
            if (firstFrame) Update();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || held == null) return;
            bool click = !dragging && slots[focusedSlot].Contains(e.Location);
            FinishDrag(ClientRectangle.Contains(e.Location));
            if (click) SelectOrSwap(focusedSlot);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && !finishing) FinishDrag(false);
        }
        protected override bool IsInputKey(Keys keyData) =>
            (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (held != null && (keyData & Keys.KeyCode) == Keys.Escape) { FinishDrag(false); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (held != null || slots.Length == 0 || !CanMove) return;
            if (e.KeyCode == Keys.Space) { SelectOrSwap(focusedSlot); e.Handled = true; return; }
            int columns = owner.matrixOneRow ? 4 : 2;
            int next = e.KeyCode switch { Keys.Left => focusedSlot % columns > 0 ? focusedSlot - 1 : focusedSlot,
                Keys.Right => focusedSlot % columns < columns - 1 ? focusedSlot + 1 : focusedSlot,
                Keys.Up => focusedSlot - columns, Keys.Down => focusedSlot + columns, _ => focusedSlot };
            if (next < 0 || next >= slots.Length) next = focusedSlot;
            if (e.Control && next != focusedSlot)
            {
                (order[focusedSlot], order[next]) = (order[next], order[focusedSlot]);
                selected = -1; CommitOrder(); owner.Setup.Reordered();
            }
            focusedSlot = next; Invalidate();
            e.Handled = e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down;
        }
        private void CommitOrder()
        {
            Array.Copy(order, owner.machines, order.Length);
        }

        internal void FinishDrag(bool commit)
        {
            if (held == null || finishing) return;
            bool moved = commit && dragging && CanMove;
            finishing = true;
            try
            {
                if (moved) CommitOrder();
                else
                {
                    order = (Machine[])owner.machines.Clone();
                    focusedSlot = Array.IndexOf(order, held);
                }
                held = null; dragging = false; Capture = false;
                PlaceEditors(); Invalidate();
            }
            finally { finishing = false; }
            if (moved) owner.Setup.Reordered();
        }
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) FinishDrag(false);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                FinishDrag(false);
                owner.Deactivate -= OwnerDeactivate;
            }
            base.Dispose(disposing);
        }
    }
}
#endif
