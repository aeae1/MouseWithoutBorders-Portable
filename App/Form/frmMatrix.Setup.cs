// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && Setup != null && tabControlSetting.SelectedTab == tabPageMain &&
            Setup.Escape()) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // The same controls survive refreshes, so typing a key, navigating with Tab
    // and dragging a monitor do not lose focus when a status or timer changes.
    internal sealed partial class SetupPage
    {
        private readonly FrmMatrix form;
        private SetupController controller;
        private readonly Panel footer = new() { Dock = DockStyle.Bottom, TabIndex = 1 };
        private readonly Panel viewport = new() { Dock = DockStyle.Fill, AutoScroll = true, TabIndex = 0 };
        private readonly Panel sheet = new() { Dock = DockStyle.Top, Name = "machineSetup" };
        private readonly TextBox other = new() { Name = "setupPeer", AccessibleName = "Other PC’s name", PlaceholderText = "Optional" };
        private SetupView View => Draft.View;
        internal SetupDraft Draft { get; }
        internal bool CanMove => !Saving && Draft.CanEdit && Draft.Multiple;
        internal bool Saving { get; private set; }
        private bool rendering, expanded, advertisedEdit, advertisedLeave, closed;
        private string error = "";
        private readonly Font headingFont, nameFont, numberFont;
        private string[] previousNames = [];

        internal SetupPage(FrmMatrix owner)
        {
            form = owner;
            var font = form.Font;
            headingFont = new Font(font.FontFamily, font.SizeInPoints * 1.07f, FontStyle.Bold);
            nameFont = new Font(font.FontFamily, font.SizeInPoints * 1.7f, FontStyle.Bold);
            numberFont = new Font(font.FontFamily, font.SizeInPoints * 1.9f, FontStyle.Bold);
            // OnLoad also runs in the desktop layout tests. It must not start
            // discovery, edit a peer, open a listener or touch live sockets.
            var slots = new string[4];
            Array.Fill(slots, "");
            var saved = Setting.Values.MachineLayout;
            Array.Copy(saved, slots, Math.Min(slots.Length, saved.Length));
            string name = Common.MachineName ?? Environment.MachineName;
            if (!slots.Contains(name, SetupDraft.Names))
                slots[Math.Max(0, Array.IndexOf(slots, ""))] = name;
            Draft = new SetupDraft(new SetupView(name, Setting.Values.MyKey, slots,
                !Setting.Values.MatrixOneRow, [], 0, false, false, [], [], null, "", "", false, false, "", false, 0, []));
        }

        internal void Initialize()
        {
            var tab = form.tabPageMain;
            tab.SuspendLayout();
            tab.Controls.Add(viewport);
            tab.Controls.Add(footer);
            viewport.Controls.Add(sheet);
            footer.Controls.AddRange([form.buttonOK, form.buttonCancel]);
            sheet.Controls.AddRange([form.checkBoxTwoRow, form.matrixSurface, other, form.textBoxEnc, form.checkBoxShowKey, form.buttonNewKey]);
            form.textBoxEnc.MaxLength = 0; // A long paste must be rejected, never silently shortened.
            form.textBoxEnc.ResetFont();
            form.textBoxEnc.AccessibleName = "Security key";
            form.buttonNewKey.Text = "Generate key";
            form.toolTip.SetToolTip(form.buttonNewKey, "Put a new random key in the field. Click Apply to save it.");
            form.toolTip.SetToolTip(form.buttonOK, "Save the pending settings on this page.");
            form.toolTip.SetToolTip(form.textBoxEnc, "Use the same key on each PC. Spaces are ignored.");
            form.textBoxEnc.TextChanged += FieldChanged;
            other.TextChanged += FieldChanged;
            form.checkBoxTwoRow.CheckedChanged += (_, _) =>
            {
                if (rendering || !CanMove) return;
                Draft.TwoRows = form.checkBoxTwoRow.Checked;
                Draw();
                RevealLayout();
            };
            form.tabControlSetting.SelectedIndexChanged += (_, _) =>
            {
                if (form.tabControlSetting.SelectedTab != form.tabPageMain) form.checkBoxShowKey.Checked = false;
            };
            form.textBoxMachineName2IP.TextChanged += (_, _) => { if (!closed && !rendering) UpdateApply(); };
            sheet.SizeChanged += (_, _) => { if (!rendering && !closed) Draw(); };
            footer.SizeChanged += (_, _) => { if (!rendering && !closed) Draw(); };
            form.Disposed += (_, _) =>
            {
                Close();
                headingFont.Dispose();
                nameFont.Dispose();
                numberFont.Dispose();
            };
            // Reserve enough width for status text and the four original monitors.
            // Only the body scrolls on a short screen. Apply and Close stay put.
            var area = Screen.FromControl(form).WorkingArea;
            int line = form.Font.Height;
            int width = Math.Max(form.ClientSize.Width, Math.Min(area.Width - 24, line * 47));
            int height = Math.Max(form.ClientSize.Height, Math.Min(area.Height - 64, line * 35));
            form.ClientSize = new Size(width, height);
            tab.ResumeLayout(true);
            Draw();
        }

        // The surface is nested in the sheet, and the viewport also has to
        // leave room for the fixed footer. Scroll only as far as necessary.
        internal void RevealLayout()
        {
            var matrix = form.matrixSurface;
            int first = Math.Max(0, matrix.Bottom - viewport.ClientSize.Height);
            int last = Math.Max(first, matrix.Top);
            int current = -viewport.AutoScrollPosition.Y;
            int desired = Math.Clamp(current, first, last);
            if (desired != current) viewport.AutoScrollPosition = new Point(0, desired);
        }

        internal void Start()
        {
            controller = SetupController.Current;
            if (controller == null) return;
            Draft.Reset(controller.Snapshot());
            Draw();
        }

        internal void Close()
        {
            if (closed) return;
            closed = true;
            controller?.Close();
        }

        internal void Poll()
        {
            if (closed || rendering || Saving || controller == null) return;
            Refresh(controller.Snapshot());
        }

        internal void Refresh(SetupView next)
        {
            var before = View;
            bool different = before.Revision != next.Revision || before.Key != next.Key || before.Name != next.Name ||
                before.TwoRows != next.TwoRows || !before.Slots.SequenceEqual(next.Slots) ||
                before.VisibleUntil != next.VisibleUntil || before.Searching != next.Searching ||
                before.ShowResults != next.ShowResults || before.Comparison != next.Comparison ||
                before.Busy != next.Busy || before.LockedBy != next.LockedBy || before.Notice != next.Notice ||
                before.Warning != next.Warning || before.ReconnectTo != next.ReconnectTo ||
                before.KeyExpired != next.KeyExpired || !before.AlreadyIncluded.SequenceEqual(next.AlreadyIncluded) ||
                !before.Results.SequenceEqual(next.Results) || !before.Leaving.SequenceEqual(next.Leaving);
            if (!different) { TickClocks(); return; }
            if (next.Comparison != null && before.Comparison == null)
            {
                expanded = false;
                form.checkBoxShowKey.Checked = false;
                form.tabControlSetting.SelectedTab = form.tabPageMain;
                viewport.AutoScrollPosition = Point.Empty;
            }
            if (!before.Slots.SequenceEqual(next.Slots) || before.Key != next.Key)
            {
                previousNames = before.Slots;
                form.matrixSurface.FinishDrag(false);
                form.matrixSurface.ClearSelection();
                form.checkBoxShowKey.Checked = false;
                if (!Draft.Dirty) expanded = false;
            }
            Draft.Refresh(next);
            Draw();
            if (next.Notice != before.Notice && next.Notice.Length > 0 && !Draft.Editing)
                viewport.AutoScrollPosition = Point.Empty;
        }

        internal void Reordered()
        {
            Draft.Slots = form.machines.Select(m => m.MachineName).ToArray();
            Draw();
        }

        internal void TileAction(Machine machine)
        {
            if (Saving || (!Draft.Leaving && !CanMove)) return;
            if (machine.LocalHost) Leave();
            else if (!Draft.Leaving && !string.IsNullOrEmpty(machine.MachineName))
            {
                if (!Draft.Removed.Add(machine.MachineName)) Draft.Removed.Remove(machine.MachineName);
                Draw();
            }
        }

        private void Leave()
        {
            if (!Draft.Leaving && Draft.Editing && !Draft.Locked)
            {
                error = "Apply or undo your changes before leaving the group.";
                Draw();
                return;
            }
            Draft.ToggleLeave();
            error = "";
            expanded = false;
            form.checkBoxShowKey.Checked = false;
            if (Draft.Leaving)
            {
                controller?.Done();
                controller?.Hide();
                viewport.AutoScrollPosition = Point.Empty;
            }
            Draw();
        }

        private void FieldChanged(object sender, EventArgs args)
        {
            if (rendering || closed || Saving || !Draft.CanEdit) return;
            error = "";
            Draft.Key = form.textBoxEnc.Text;
            Draft.Other = Draft.Multiple ? "" : other.Text.Trim();
            Draw();
        }

        internal void Generate()
        {
            if (!Draft.CanEdit || Saving || Draft.Joining) return;
            form.textBoxEnc.Text = Encryption.CreateRandomKey();
            form.textBoxEnc.Focus();
            form.textBoxEnc.SelectAll();
        }

        private void UndoKey()
        {
            Draft.UndoKey();
            form.checkBoxShowKey.Checked = false;
            error = "";
            Draw();
        }

        private void ToggleManual()
        {
            expanded = !expanded;
            form.checkBoxShowKey.Checked = false;
            if (expanded)
            {
                controller?.Hide();
                controller?.Done();
            }
            Poll();
            Draw();
            if (expanded) (Draft.Multiple ? form.textBoxEnc : other).Focus();
        }

        internal bool Escape()
        {
            if (Saving) return true;
            if (View.Comparison != null) controller?.Confirm(false);
            else if (Draft.Leaving) Leave();
            else if (form.matrixSurface.ClearSelection()) return true;
            else if (Draft.KeyChanged || Draft.Joining) UndoKey();
            else if (expanded) ToggleManual();
            else if (View.ShowResults) controller?.Done();
            else if (Draft.Editing) ResetDraft();
            else return false;
            Poll();
            return true;
        }

        private void UpdateApply()
        {
            bool mappings = form.textBoxMachineName2IP.Enabled && Setting.Values.Name2IP != form.textBoxMachineName2IP.Text;
            form.buttonOK.Enabled = !Saving && (Draft.CanApply || (!Draft.Dirty && !View.Busy && View.Comparison == null && mappings));
            form.buttonCancel.Enabled = !Saving;
        }

        internal async Task ApplyAsync()
        {
            if (Saving || closed) return;
            if (controller == null || !Draft.CanApply) { UpdateApply(); return; }
            Saving = true;
            error = "";
            Draw();
            try
            {
                if (await controller.ApplyAsync(Draft.Edit(), View.Revision) && !closed)
                {
                    previousNames = View.Slots;
                    Draft.Reset(controller.Snapshot());
                    form.checkBoxShowKey.Checked = false;
                    expanded = false;
                    viewport.AutoScrollPosition = Point.Empty;
                }
            }
            catch (Exception)
            {
                error = "Couldn’t apply the changes. Check the connection and try again.";
            }
            finally
            {
                Saving = false;
                if (!closed)
                {
                    Poll();
                    Draw();
                }
            }
        }

        private void PublishIntent()
        {
            if (controller == null || Saving || closed) return;
            bool editing = Draft.Editing && !Draft.Leaving;
            if (advertisedEdit != editing)
            {
                if (editing) controller.Hide();
                controller.Editing(editing);
                advertisedEdit = editing;
            }
            if (advertisedLeave != Draft.Leaving)
            {
                controller.Leaving(Draft.Leaving);
                advertisedLeave = Draft.Leaving;
            }
        }
    }
}
#endif
