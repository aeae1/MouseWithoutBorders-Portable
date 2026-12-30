// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    internal sealed partial class SetupPage
    {
        private static Color Ink => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(24, 44, 39);
        private static Color Green => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(10, 102, 76);
        private static Color Red => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(147, 52, 35);
        private static Color Muted => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(71, 86, 82);
        private static Color Link => SystemInformation.HighContrast ? SystemColors.HotTrack : Color.FromArgb(0, 87, 135);
        private readonly Dictionary<string, Control> elements = new();
        private readonly HashSet<Control> used = new();
        private readonly HashSet<Control> groupResults = new();
        private readonly Dictionary<Label, (string Prefix, long Until)> clocks = new();
        private int line, gap, left, right;
        private int Width => right - left;
        private int Row => Math.Max(form.textBoxEnc.PreferredHeight + 1, line + gap * 2);
        private bool Full => View.Slots.All(n => n.Length != 0);
        private bool CanMerge => View.Slots.Count(n => n.Length != 0) == 2;
        private bool Ready => !Saving && Draft.CanEdit && !Draft.Dirty;
        private int Measure(string text, Font font = null) => TextRenderer.MeasureText(text, font ?? sheet.Font).Width;

        private T Element<T>(string id) where T : Control, new()
        {
            if (elements.TryGetValue(id, out var present)) return (T)present;
            var element = new T { Name = id, Visible = false };
            elements.Add(id, element);
            sheet.Controls.Add(element);
            if (element is Label label) label.UseMnemonic = false;
            if (element is Button button)
            {
                button.UseMnemonic = false;
                button.Click += (_, _) =>
                {
                    if (button.Tag is Action handler) handler();
                    Poll();
                };
            }
            return element;
        }

        private void Place(Control control, int x, int top, int width, int height)
        {
            control.TabIndex = used.Count;
            used.Add(control);
            control.SetBounds(x, top, Math.Max(1, width), Math.Max(1, height));
            control.Visible = true;
        }

        private Label Caption(string id, string text, int x, int top, int width, int height,
            Font font = null, Color? color = null, ContentAlignment alignment = ContentAlignment.MiddleLeft)
        {
            var label = Element<Label>(id);
            label.Text = text;
            label.Font = font ?? sheet.Font;
            label.ForeColor = color ?? Ink;
            label.TextAlign = alignment;
            label.AutoEllipsis = true;
            Place(label, x, top, width, height);
            return label;
        }

        private int ActionWidth(string text) => Measure(text) + 3 * gap;
        private void Command(string id, string text, Action handler, bool enabled,
            int x, int top, int width, Color? color = null, bool flat = false)
        {
            var button = Element<Button>(id);
            button.Text = text;
            button.Tag = handler;
            button.Enabled = enabled;
            button.ForeColor = color ?? SystemColors.ControlText;
            if (flat)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderSize = 0;
                button.TextAlign = ContentAlignment.MiddleCenter;
            }
            else button.UseVisualStyleBackColor = true;
            Place(button, x, top, width, Row);
        }

        private void Clock(string id, string prefix, long until, int x, int top, int width, bool center = false)
        {
            var label = Caption(id, "", x, top, width, line + 3, color: Green,
                alignment: center ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleRight);
            clocks.Add(label, (prefix, until));
        }

        private void TickClocks()
        {
            foreach (var (label, clock) in clocks)
            {
                long seconds = Math.Max(0, (clock.Until - Environment.TickCount64 + 999) / 1000);
                label.Text = $"{clock.Prefix}{seconds / 60}:{seconds % 60:00}";
            }
        }

        // The two top panes, matrix and notice each keep the same space in
        // every state. Discovery and confirmation take the key pane's place.
        private Rectangle identity, work, notice;
        private int resultPage;
        private bool paintAttached;
        private Color identityColor, workColor, noticeColor, accent;

        private void PaintPanes(object sender, PaintEventArgs e)
        {
            using var face = new SolidBrush(identityColor);
            using var card = new SolidBrush(workColor);
            using var banner = new SolidBrush(noticeColor);
            using var stripe = new SolidBrush(accent);
            var g = e.Graphics;
            g.FillRectangle(face, identity);
            g.FillRectangle(card, work);
            g.FillRectangle(banner, notice);
            g.FillRectangle(stripe, notice.Left, notice.Top, Math.Max(2, gap / 2), notice.Height);
            var rule = SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(206, 215, 211);
            ControlPaint.DrawBorder(g, identity, rule, ButtonBorderStyle.Solid);
            ControlPaint.DrawBorder(g, work, rule, ButtonBorderStyle.Solid);
        }

        private void Hint(string id, string text, Rectangle box, Color? color = null, Font font = null)
        {
            var label = Element<SetupHint>(id);
            label.Font = font ?? sheet.Font;
            label.ForeColor = color ?? Muted;
            int height = label.SetMessage(text, Math.Max(1, box.Width), View, previousNames, Draft.Other);
            Place(label, box.X, box.Y + Math.Max(0, (box.Height - height) / 2), box.Width, Math.Min(box.Height, height));
            label.AccessibleDescription = text;
            form.toolTip.SetToolTip(label, text);
        }

        private void Draw()
        {
            if (rendering || closed || form.Disposing || form.IsDisposed || sheet.Width < 150 || sheet.Height < 100) return;
            rendering = true;
            sheet.SuspendLayout();
            try
            {
                PublishIntent();
                used.Clear();
                groupResults.Clear();
                clocks.Clear();
                line = sheet.Font.Height;
                gap = Math.Max(3, line / 3);
                left = gap * 2;
                right = sheet.ClientSize.Width - left;
                sheet.BackColor = footer.BackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 247, 245);
                footer.Height = Row + gap * 2;
                int mid = footer.ClientSize.Width / 2;
                form.buttonOK.SetBounds(mid - gap * 2 - 5 * line, gap, 5 * line, Row);
                form.buttonCancel.SetBounds(mid + gap * 2, gap, 5 * line, Row);
                if (form.textBoxEnc.Text != Draft.Key) form.textBoxEnc.Text = Draft.Key;
                if (other.Text.Trim() != Draft.Other) other.Text = Draft.Other;

                if (!paintAttached) { sheet.Paint += PaintPanes; paintAttached = true; }
                int height = sheet.ClientSize.Height;
                int panelHeight = height * 42 / 100 - gap;
                // Native buttons reserve space around the glyphs beyond the
                // measured text. Keep the split fixed when the countdown starts.
                int discoverWidth = Measure(DiscoverAction) + Math.Max(20, gap * 4);
                int split = left + Math.Clamp(discoverWidth + 2 * gap, Width * 30 / 100, Width * 34 / 100);
                identity = new Rectangle(left, gap, split - left + 1, panelHeight);
                work = new Rectangle(split, gap, right - split, panelHeight);
                int messageHeight = (line + 3) * 2;
                notice = new Rectangle(left, height - messageHeight, Width, messageHeight);
                identityColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(239, 244, 242);
                workColor = SystemColors.Window;
                Discovery(discoverWidth);
                if (View.Comparison != null) Comparison();
                else if (View.ShowResults && !Draft.Leaving) Results();
                else Manual();
                Desk();
                MessageBar();
                foreach (Control control in sheet.Controls)
                    if (!used.Contains(control)) control.Visible = false;
                foreach (var control in used)
                {
                    if (control is Label || control is CheckBox || control is Button { FlatStyle: FlatStyle.Flat })
                        control.BackColor = control.Top >= notice.Top ? noticeColor :
                            control.Top >= work.Bottom ? sheet.BackColor : control.Left < work.Left ? identityColor : workColor;
                }
                TickClocks();
                UpdateApply();
                SetTips();
                sheet.Invalidate();
            }
            finally
            {
                sheet.ResumeLayout(true);
                rendering = false;
            }
        }

        private const string DiscoverAction = "Make this PC discoverable";

        private void Discovery(int discoverWidth)
        {
            bool visible = View.VisibleUntil > 0;
            string find = View.Searching ? "Searching…" : View.ShowResults ? "Search again" : "Find PCs";
            void Visibility()
            {
                if (visible) controller?.Hide();
                else { form.checkBoxShowKey.Checked = false; controller?.Show(); }
            }
            void Find()
            {
                resultPage = 0;
                controller?.Hide();
                form.checkBoxShowKey.Checked = false;
                controller?.Find();
            }
            // Reserve the same space for both states so the buttons never jump.
            int inset = Math.Clamp((identity.Width - discoverWidth) / 2, gap, 2 * gap);
            int x = identity.Left + inset, span = identity.Width - 2 * inset;
            string show = visible ? "Hide this PC" : span >= discoverWidth ? DiscoverAction : "Make discoverable";
            int buttons = identity.Bottom - gap * 2 - Row * 2;
            int timer = buttons - line - gap;
            int title = identity.Top + Math.Max(1, (timer - identity.Top - line - nameFont.Height) / 2);
            Caption("localCaption", "This computer’s name", identity.Left + gap, title, identity.Width - 2 * gap, line + 1,
                color: Muted, alignment: ContentAlignment.MiddleCenter);
            Caption("localName", View.Name, identity.Left + gap, title + line + 1, identity.Width - 2 * gap, nameFont.Height + 1,
                nameFont, Ink, ContentAlignment.MiddleCenter);
            if (visible) Clock("visibility", "● Discoverable for ", View.VisibleUntil, x, timer, span, true);
            Command("visibilityAction", show, Visibility, visible || (Ready && !Full), x, buttons, span);
            Command("find", find, Find, Ready && !View.Searching, x, buttons + Row + gap, span);
        }

        private void Manual()
        {
            bool modified = Draft.KeyChanged || Draft.Joining;
            bool canEdit = Draft.CanEdit && !Saving && View.VisibleUntil == 0;
            int x = work.Left + gap * 2, end = work.Right - gap * 2;
            int span = end - x;
            int top = work.Top + (Draft.Multiple ? gap * 2 : gap);
            int keyY = work.Top + work.Height * (Draft.Multiple ? 44 : 51) / 100;
            Caption("manualSetup", Draft.Multiple ? "Shared security key" : "Manual setup", x, top, span, headingFont.Height + 1, headingFont);
            top += headingFont.Height + 1;
            string help = View.VisibleUntil > 0 ? "Hide this PC to edit its key." :
                !canEdit ? "The key is read-only during setup." :
                Draft.Multiple ? "Type or generate a key. Click Apply to save it for the group." :
                "Use the other PC’s name and key to join an open slot.";
            int label = Measure("Other PC") + gap;
            int fieldY = Draft.Multiple ? keyY : keyY - Row - gap / 2;
            Caption("keyHelp", help, x, top, span, fieldY - top, color: Muted);
            if (!Draft.Multiple)
            {
                Caption("otherTitle", "Other PC", x, fieldY, label, Row);
                Place(other, x + label, fieldY + (Row - other.PreferredHeight) / 2, span - label, other.PreferredHeight);
                other.ReadOnly = !canEdit;
                Caption("keyTitle", "Key", x, keyY, label, Row);
            }
            int field = Draft.Multiple ? x : x + label;
            int generate = end - ActionWidth("Generate key");
            int showWidth = form.checkBoxShowKey.PreferredSize.Width;
            int show = generate - gap - showWidth;
            int keyHeight = form.textBoxEnc.PreferredHeight;
            Place(form.textBoxEnc, field, keyY + (Row - keyHeight) / 2, show - gap - field, keyHeight);
            form.textBoxEnc.ReadOnly = !canEdit;
            int showHeight = form.checkBoxShowKey.PreferredSize.Height;
            Place(form.checkBoxShowKey, show, keyY + (Row - showHeight) / 2, showWidth, showHeight);
            Place(form.buttonNewKey, generate, keyY, end - generate, Row);
            form.buttonNewKey.Enabled = canEdit && !Draft.Joining;

            int statusY = keyY + Row;
            if (modified)
            {
                int width = ActionWidth("Undo");
                Command("undoKey", "Undo", UndoKey, !Saving && !View.Busy, end - width,
                    statusY + Math.Max(0, (work.Bottom - statusY - Row) / 2), width, Link, true);
                end -= width + gap;
            }
            string problem = Draft.Problem;
            string status = problem.Length > 0 ? problem : Draft.Advice.Length > 0 ? Draft.Advice :
                Draft.Joining ? $"Apply to join {Draft.Other} with this key." :
                Draft.KeyChanged ? "The current key stays active until you click Apply." :
                "Case-sensitive · 4–22 characters · Spaces are ignored";
            Hint("keyStatus", status, new Rectangle(x, statusY, end - x, work.Bottom - statusY - 1),
                problem.Length > 0 ? Red : Draft.Advice.Length > 0 ? ColorForAdvice : Muted);
        }

        private void Comparison()
        {
            var pair = View.Comparison;
            int x = work.Left + 2 * gap, end = work.Right - 2 * gap;
            int top = work.Top + gap;
            int expiry = Measure("Expires in 2:00") + gap;
            Clock("compareTime", "Expires in ", pair.ExpiresAt, end - expiry, top, expiry);
            Hint("compareTitle", $"Pair with {pair.Name}?", new Rectangle(x, top, end - expiry - x, line + gap), Ink, headingFont);
            top += line + gap * 2;
            int rowEnd = end;
            if (!pair.Confirmed)
            {
                int match = ActionWidth("Numbers match");
                Command("confirm", "Numbers match", () => controller?.Confirm(true),
                    pair.ExpiresAt > Environment.TickCount64, rowEnd - match, top, match, Green);
                rowEnd -= match + gap;
            }
            int reject = ActionWidth("Cancel");
            Command("reject", pair.Confirmed ? "Cancel" : "Reject", () => controller?.Confirm(false), true, rowEnd - reject, top, reject);
            string digits = pair.Digits.Length == 6 ? pair.Digits.Insert(3, " ") : pair.Digits;
            Caption("compareDigits", digits, x, top - gap / 2, rowEnd - reject - x, Row + gap, numberFont, Green);
            top += Row + gap;
            int bottom = work.Bottom - gap;
            var siblings = View.Results.Where(r => !SetupDraft.Names.Equals(r.Name, pair.Name)).ToArray();
            if (siblings.Length > 0)
            {
                bottom -= line + gap;
                int label = Measure("Also discoverable") + gap;
                Caption("otherResults", "Also discoverable", x, bottom, label, line + gap, color: Muted);
                int count = Math.Min(3, siblings.Length);
                int width = (end - x - label) / count;
                for (int i = 0; i < count; i++)
                    Caption("result" + i + "Name", siblings[i].Name, x + label + i * width, bottom, width, line + gap, color: Green);
            }
            Hint("compareDetail", pair.Detail, new Rectangle(x, top, end - x, bottom - top));
        }

        private void Results()
        {
            int x = work.Left + gap * 2, end = work.Right - gap * 2;
            int top = work.Top + gap;
            bool known = View.AlreadyIncluded.Length > 0;
            string title = View.Searching ? "Searching…" : View.Results.Length > 0 ? "Discoverable PCs" :
                known ? "Already included in your layout" : "No PCs found";
            int done = ActionWidth("Done");
            Command("done", "Done", () => controller?.Done(), !View.Busy, end - done, top, done);
            int limit = end - done - gap;
            const int perPage = 3;
            int pages = Math.Max(1, (View.Results.Length + perPage - 1) / perPage);
            resultPage = Math.Clamp(resultPage, 0, pages - 1);
            if (pages > 1)
            {
                int nav = Row;
                int counter = Measure($"{pages}/{pages}") + gap;
                Command("nextResults", "›", () => { resultPage++; Draw(); }, resultPage + 1 < pages, limit - nav, top, nav);
                elements["nextResults"].AccessibleName = "Next results";
                limit -= nav;
                Caption("resultPage", $"{resultPage + 1}/{pages}", limit - counter, top, counter, Row, alignment: ContentAlignment.MiddleCenter);
                limit -= counter;
                Command("previousResults", "‹", () => { resultPage--; Draw(); }, resultPage > 0, limit - nav, top, nav);
                elements["previousResults"].AccessibleName = "Previous results";
                limit -= nav + gap;
            }
            int titleWidth = Math.Min(limit - x, Measure(title, headingFont) + gap);
            Caption("resultsTitle", title, x, top, titleWidth, Row, headingFont);
            if (known)
            {
                bool ownRow = View.Results.Length == 0;
                int start = ownRow ? x : x + titleWidth;
                Hint("included", (ownRow ? "" : "In layout ") + string.Join(", ", View.AlreadyIncluded),
                    new Rectangle(start, ownRow ? top + Row : top, limit - start, Row), Green);
            }
            top += Row + gap;
            if (View.Results.Length == 0)
            {
                if (!View.Searching)
                {
                    if (known) top += Row;
                    Hint("resultsHelp", Full ? "All four slots are in use." : "Make the other PC discoverable, then click Search again.",
                        new Rectangle(x, top, end - x, work.Bottom - top - gap));
                }
                return;
            }
            int pitch = (work.Bottom - top - gap) / perPage;
            int action = Math.Max(ActionWidth("Reconnect"), Measure("4-PC limit") + gap);
            int clock = Measure("Discoverable for 2:00") + gap;
            int index = resultPage * perPage;
            for (int i = 0; i < perPage && i + index < View.Results.Length; i++)
            {
                var item = View.Results[index + i];
                string id = "result" + i;
                int nameEnd = end - action - clock - gap * 2;
                if (item.OtherGroup && CanMerge)
                {
                    // Distinguish a whole-group connection from pairing a single discoverable PC.
                    int tag = Measure("Group") + gap;
                    nameEnd -= tag;
                    groupResults.Add(Caption(id + "Group", "Group", nameEnd, top, tag, Row, color: Muted));
                }
                Caption(id + "Name", item.Name, x, top, nameEnd - x, Row, headingFont);
                Clock(id + "Time", "Discoverable for ", item.ExpiresAt, end - action - gap - clock, top + (Row - line - 4) / 2, clock);
                if (item.OtherGroup && !CanMerge)
                    groupResults.Add(Caption(id + "Group", "4-PC limit", end - action, top, action, Row,
                        color: Red, alignment: ContentAlignment.MiddleCenter));
                else
                {
                    Command(id + "Choose", item.Reconnect && !item.OtherGroup ? "Reconnect" : "Connect",
                        () => controller?.Pair(item.Token), Ready && !Full && !View.Searching, end - action, top, action, Green);
                    if (item.OtherGroup) groupResults.Add(elements[id + "Choose"]);
                }
                top += pitch;
            }
        }

        private static Color ColorForAdvice => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(125, 81, 16);

        private void MessageBar()
        {
            int x = notice.Left + gap * 2, end = notice.Right - gap;
            int top = notice.Top + (notice.Height - Row) / 2;
            void ActionButton(string id, string text, Action action, bool danger = false)
            {
                // Buttons display a literal ampersand, including in the emergency exit.
                int width = text == "×" ? Row : ActionWidth(text.Replace("&", "&&")) + gap;
                Command(id, text, action, !Saving, end - width, top, width, danger ? Red : Green, !danger);
                if (text == "×") elements[id].AccessibleName = "Dismiss message";
                end -= width + gap;
            }
            void Message(string id, string text, bool warn = false, bool success = false)
            {
                noticeColor = SystemInformation.HighContrast ? SystemColors.Control : warn ? Color.FromArgb(255, 241, 224) :
                    success ? Color.FromArgb(228, 244, 236) : Color.FromArgb(230, 243, 249);
                accent = warn ? ColorForAdvice : success ? Green : Link;
                Hint(id, text, new Rectangle(x, notice.Top, end - x, notice.Height), warn ? ColorForAdvice : success ? Green : Ink);
            }
            if (Saving || (View.Busy && View.Comparison == null))
                Message("busy", Saving ? "Applying changes…" : "Connecting…");
            else if (View.Comparison != null)
            {
                var pair = View.Comparison;
                Message("compareHelp", pair.Confirmed ? $"Waiting for confirmation on {pair.Name}." :
                    "Check all six digits on both PCs. Reject if any differ or you didn’t request access.", true);
            }
            else if (error.Length > 0)
            {
                ActionButton("localErrorDismiss", "×", () => { error = ""; Draw(); });
                Message("localError", error, true);
            }
            else if (Draft.Leaving)
            {
                ActionButton("undoLeave", "Undo", Leave);
                Message("leavePreview", !Draft.Multiple ? "You were removed. Apply to reset this PC’s key, or Undo to keep it." :
                    Draft.ResetKey ? "Apply to leave and reset only this PC’s key. Pair again to reconnect." :
                    "Apply to leave the group. You can reconnect with the saved key.", true);
            }
            else if (Draft.Locked && Draft.Multiple)
            {
                ActionButton("leaveAnyway", "Leave anyway & reset key", Leave, true);
                Message("locked", $"{View.LockedBy} has unsaved changes. Group edits are paused here.", true);
            }
            else if (View.Warning && !string.IsNullOrEmpty(View.Notice) && Draft.Removed.Count == 0)
            {
                ActionButton("setupNoticeDismiss", "×", () => controller?.Dismiss());
                Message("setupNotice", View.Notice, true);
            }
            else if (Draft.Editing)
            {
                ActionButton("undoChanges", "Undo changes", ResetDraft);
                if (Draft.Removed.Count > 0)
                {
                    int width = Math.Max(changeKey.PreferredSize.Width, Measure(changeKey.Text) + 2 * line);
                    changeKey.Checked = Draft.Rotate;
                    changeKey.Enabled = Draft.CanEdit && !Saving;
                    Place(changeKey, end - width, top, width, Row);
                    end -= width + gap;
                    string names = string.Join(", ", Draft.Removed);
                    if (Measure(names) > (end - x) / 2) names = Draft.Removed.Count + (Draft.Removed.Count == 1 ? " PC" : " PCs");
                    string extra = !Draft.Rotate ? "The key lets them rejoin an open slot." :
                        Draft.Problem.Length > 0 ? "Check the key field." : "The old key will stop working.";
                    Message("pending", View.Warning && View.Notice.Length > 0 ?
                        View.Notice : $"Apply to remove {names}. {extra}", true);
                }
                else Message("pending", Draft.Joining ? "Use the exact Windows name and shared key from the other PC." :
                    Draft.KeyChanged ? "Click Apply to save the new key." : "Click Apply to update the layout on all connected PCs.");
            }
            else if (!string.IsNullOrEmpty(View.Notice))
            {
                ActionButton("setupNoticeDismiss", "×", () => controller?.Dismiss());
                Message("setupNotice", View.Notice, false, true);
            }
            else if (View.VisibleUntil > 0)
                Message("visibleHelp", $"On the other PC, click Find PCs. Choose {View.Name} and click Connect.", false, true);
            else if (View.ShowResults && groupResults.Count > 0)
                Message("groupHelp", CanMerge ? "Two groups of two can join with the same saved key. Click Connect to combine both layouts." :
                    Full ? "4-PC limit. Remove one here first. On the PC you want to move, choose Leave group and click Apply." :
                    "4-PC limit. On that PC, choose Leave group, click Apply, then make it discoverable.", !CanMerge);
            else if (View.ShowResults)
                Message("searchHelp", Full ? "To add another PC, remove one from the layout and click Apply first." :
                    View.Results.Length > 0 ? "Choose one computer at a time. Other discoverable PCs stay in the results." :
                    "Only discoverable PCs on this network appear here.");
            else if (!Draft.Multiple && !string.IsNullOrEmpty(View.ReconnectTo))
            {
                if (!View.KeyExpired) ActionButton("reconnect", "Reconnect", () => controller?.Reconnect());
                Message("returning", View.KeyExpired ? "Your saved key no longer matches. Pair again or enter the new key." :
                    $"Use your saved key to reconnect to {View.ReconnectTo}.", View.KeyExpired);
            }
            else if (!Draft.Multiple && !View.HasPaired)
                Message("addHelp", "Make one PC discoverable for two minutes. Click Find PCs on the other PC.");
            else
            {
                // Keep room for future feedback without moving the tiles or footer.
                noticeColor = accent = sheet.BackColor;
            }
        }

        private void Desk()
        {
            form.checkBoxTwoRow.Checked = Draft.TwoRows;
            form.matrixOneRow = !Draft.TwoRows;
            form.checkBoxTwoRow.Enabled = CanMove;
            int width = form.checkBoxTwoRow.PreferredSize.Width;
            int top = work.Bottom;
            int titleWidth = Measure("Computer layout", headingFont) + gap * 2;
            Caption("layoutTitle", "Computer layout", left, top, titleWidth, Row, headingFont);
            Caption("layoutHelp", Draft.Multiple ? "Drag tiles to match your desk." : "Paired PCs appear here automatically.",
                left + titleWidth, top, Width - titleWidth - width - gap, Row, color: Muted);
            Place(form.checkBoxTwoRow, right - width, top + (Row - form.checkBoxTwoRow.PreferredSize.Height) / 2,
                width, form.checkBoxTwoRow.PreferredSize.Height);
            top += Row;
            for (int i = 0; i < form.machines.Length; i++)
            {
                var machine = form.machines[i];
                string name = Draft.Slots[i];
                bool local = SetupDraft.Names.Equals(name, View.Name);
                if (machine.MachineName == name && machine.LocalHost == local && machine.MachineEnabled == (name.Length != 0))
                    continue;
                machine.MachineName = name;
                machine.MachineEnabled = name.Length != 0;
                machine.LocalHost = local;
                machine.NameEditor.Enabled = name.Length != 0;
                machine.SetConnectionStatus(SocketStatus.NA, SocketStatus.NA);
            }
            var surface = form.matrixSurface;
            surface.TabIndex = used.Count;
            surface.Visible = true;
            used.Add(surface);
            surface.Arrange(new Rectangle(left, top, Width, Math.Max(1, notice.Top - top)));
        }

        private void ResetDraft()
        {
            Draft.Reset(View);
            form.checkBoxShowKey.Checked = false;
            error = "";
            Draw();
        }

        // A single accessible label owns the whole sentence. Paint only actual
        // computer names as chips, preserving punctuation and word wrapping.
        private sealed class SetupHint : Label
        {
            private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            private readonly List<(string Text, Rectangle Bounds, bool Name)> words = new();

            private int WordWidth(string text) => TextRenderer.MeasureText(text, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;

            internal int SetMessage(string message, int width, SetupView view, string[] previousNames, string target)
            {
                var names = new HashSet<string>(view.Slots, StringComparer.Ordinal);
                names.UnionWith(previousNames);
                if (SetupDesk.ValidName(target)) names.Add(target);
                names.UnionWith(view.AlreadyIncluded);
                names.UnionWith(view.Results.Select(r => r.Name));
                if (view.Comparison != null) names.Add(view.Comparison.Name);
                names.Add(view.LockedBy);
                names.Add(view.ReconnectTo);
                names.Remove("");
                Text = message;
                words.Clear();
                int row = Font.Height + 3, space = Math.Max(3, Font.Height / 4);
                int x = 0, top = 0;
                foreach (string word in message.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var clean = word.TrimEnd('.', ',', '?', '!');
                    bool name = names.Contains(clean);
                    string text = name ? clean : word;
                    int span = WordWidth(text) + (name ? 2 * space : 0);
                    int tail = name && clean.Length < word.Length ? WordWidth(word[clean.Length..]) : 0;
                    if (x > 0 && x + span + tail > width) { x = 0; top += row; }
                    span = Math.Max(1, Math.Min(span, width - tail));
                    words.Add((text, new Rectangle(x, top, span, row), name));
                    x += span;
                    if (tail > 0)
                    {
                        words.Add((word[clean.Length..], new Rectangle(x, top, tail, row), false));
                        x += tail;
                    }
                    x += space;
                }
                Invalidate();
                return top + row;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                using var border = new Pen(SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(154, 184, 175));
                foreach (var (text, box, name) in words)
                {
                    if (name)
                    {
                        e.Graphics.FillRectangle(SystemBrushes.Window, box);
                        e.Graphics.DrawRectangle(border, box.Left, box.Top + 1, box.Width - 1, box.Height - 3);
                    }
                    // GDI reserves the ellipsis width even for a measured word
                    // when a tight layout is painted into a bitmap. Wrap here
                    // once and clip only at the outer edge of the sentence.
                    var bounds = name ? box : new Rectangle(box.X, box.Y, ClientSize.Width - box.X, box.Height);
                    TextRenderer.DrawText(e.Graphics, text, Font, bounds,
                        name ? SystemColors.WindowText : ForeColor, name ? Flags | TextFormatFlags.HorizontalCenter : Flags);
                }
            }
        }
    }
}
#endif
