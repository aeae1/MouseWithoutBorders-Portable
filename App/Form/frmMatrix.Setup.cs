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
        if (keyData == Keys.Escape && shortcutsPage?.Visible == true && !shortcutChoices.Any(c => c.DroppedDown))
        {
            ShowShortcutPage(false);
            return true;
        }
        // The drag surface never takes focus. Escape cancels capture before
        // the page can undo an earlier edit or close the dialog.
        if ((keyData & Keys.KeyCode) == Keys.Escape && matrixSurface?.FinishDrag(false) == true) return true;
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
        private readonly Panel viewport = new() { Dock = DockStyle.Fill, AutoScroll = false, TabIndex = 0 };
        private readonly Panel sheet = new() { Dock = DockStyle.Fill, Name = "machineSetup" };
        private readonly TextBox other = new() { Name = "setupPeer", AccessibleName = "Other PC’s name", PlaceholderText = "Optional" };
        private readonly CheckBox changeKey = new() { Name = "changeKey", Text = "Also change key", AutoSize = false };
        private SetupView View => Draft.View;
        internal SetupDraft Draft { get; }
        internal bool CanMove => !Saving && Draft.CanEdit && Draft.Multiple;
        internal bool Saving { get; private set; }
        private bool rendering, advertisedEdit, advertisedLeave, closed;
        private string error = "";
        private readonly Font setupFont, headingFont, nameFont, numberFont;
        internal Font LocalTileFont { get; }
        private string[] previousNames = [];

        internal SetupPage(FrmMatrix owner)
        {
            form = owner;
            // Match the original DPI-scaled dialog. Avoid resizing the window
            // as connection, search and editing states change.
            var font = setupFont = new Font("Segoe UI", 9f);
            sheet.Font = footer.Font = font;
            LocalTileFont = new Font(font, FontStyle.Bold);
            headingFont = new Font(font.FontFamily, font.SizeInPoints * 1.04f, FontStyle.Bold);
            nameFont = new Font(font.FontFamily, font.SizeInPoints * 1.3f, FontStyle.Bold);
            numberFont = new Font(font.FontFamily, font.SizeInPoints * 1.6f, FontStyle.Bold);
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
            sheet.Controls.AddRange([form.checkBoxTwoRow, form.matrixSurface, other, form.textBoxEnc, form.checkBoxShowKey, form.buttonNewKey, changeKey]);
            foreach (Control c in new Control[] { form.buttonOK, form.buttonCancel, form.checkBoxTwoRow, form.buttonNewKey,
                form.checkBoxShowKey, form.matrixSurface }) c.ResetFont();
            foreach (var machine in form.machines) machine.NameEditor.ResetFont();
            changeKey.CheckedChanged += (_, _) =>
            {
                if (rendering || Saving || closed || !Draft.CanEdit) return;
                Draft.SetRotation(changeKey.Checked);
                error = "";
                form.checkBoxShowKey.Checked = false;
                Draw();
            };
            form.textBoxEnc.MaxLength = 0; // A long paste must be rejected, never silently shortened.
            form.textBoxEnc.ResetFont();
            form.textBoxEnc.AccessibleName = "Security key";
            form.buttonNewKey.Text = "Generate key";
            form.textBoxEnc.TextChanged += FieldChanged;
            other.TextChanged += FieldChanged;
            form.checkBoxTwoRow.CheckedChanged += (_, _) =>
            {
                if (rendering || !CanMove) return;
                Draft.TwoRows = form.checkBoxTwoRow.Checked;
                Draw();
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
                LocalTileFont.Dispose();
                setupFont.Dispose();
                headingFont.Dispose();
                nameFont.Dispose();
                numberFont.Dispose();
            };
            form.RegisterDisabledOptionTips(sheet);
            form.RegisterDisabledOptionTips(footer);
            tab.ResumeLayout(true);
            Draw();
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
                before.TwoRows != next.TwoRows || before.HasPaired != next.HasPaired || !before.Slots.SequenceEqual(next.Slots) ||
                before.VisibleUntil != next.VisibleUntil || before.Searching != next.Searching ||
                before.ShowResults != next.ShowResults || before.Comparison != next.Comparison ||
                before.Busy != next.Busy || before.LockedBy != next.LockedBy || before.Notice != next.Notice ||
                before.Warning != next.Warning || before.ReconnectTo != next.ReconnectTo ||
                before.KeyExpired != next.KeyExpired || !before.AlreadyIncluded.SequenceEqual(next.AlreadyIncluded) ||
                !before.Results.SequenceEqual(next.Results) || !before.Leaving.SequenceEqual(next.Leaving);
            if (!different) { TickClocks(); return; }
            if (next.Comparison != null && before.Comparison == null)
            {
                form.checkBoxShowKey.Checked = false;
                form.tabControlSetting.SelectedTab = form.tabPageMain;
            }
            if (!before.Slots.SequenceEqual(next.Slots) || before.Key != next.Key)
            {
                previousNames = before.Slots;
                form.matrixSurface.FinishDrag(false);
                form.checkBoxShowKey.Checked = false;
            }
            Draft.Refresh(next);
            Draw();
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
                Draft.ToggleRemoval(machine.MachineName);
                error = "";
                form.checkBoxShowKey.Checked = false;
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
            form.checkBoxShowKey.Checked = false;
            if (Draft.Leaving)
            {
                controller?.Done();
                controller?.Hide();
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
            if (!Draft.CanEdit || Saving || Draft.Joining || View.VisibleUntil > 0) return;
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

        internal bool Escape()
        {
            if (Saving) return true;
            if (View.Comparison != null) controller?.Confirm(false);
            else if (Draft.Leaving) Leave();
            else if (View.ShowResults) controller?.Done();
            else if (Draft.Removed.Count > 0) ResetDraft();
            else if (Draft.KeyChanged || Draft.Joining) UndoKey();
            else if (Draft.Editing) ResetDraft();
            else if (View.VisibleUntil > 0) controller?.Hide();
            else if (View.Notice.Length > 0) controller?.Dismiss();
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
                if (editing)
                {
                    controller.Hide();
                    controller.Done();
                    controller.Dismiss();
                }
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
