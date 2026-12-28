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
        private readonly Dictionary<Label, (string Prefix, long Until)> clocks = new();
        private int line, gap, left, right, y;
        private int Width => right - left;
        private int Row => line * 2 + 2;
        private bool Full => View.Slots.All(n => n.Length != 0);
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
            control.SetBounds(x, top, Math.Max(1, width), height);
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

        private int ActionWidth(string text) => Measure(text) + 2 * line;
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
                button.TextAlign = ContentAlignment.MiddleLeft;
            }
            else button.UseVisualStyleBackColor = true;
            Place(button, x, top, width, Row);
        }

        private void Clock(string id, string prefix, long until, int x, int top, int width)
        {
            var label = Caption(id, "", x, top, width, line + 4, color: Green, alignment: ContentAlignment.MiddleRight);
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

        private void Rule(string id)
        {
            var divider = Element<Label>(id);
            divider.BackColor = SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(207, 217, 214);
            Place(divider, left, y, Width, 1);
            y += gap;
        }

        private void Hint(string id, string text, int x, int end, Color? color = null, Font font = null)
        {
            var label = Element<SetupHint>(id);
            label.Font = font ?? sheet.Font;
            label.ForeColor = color ?? Muted;
            int width = Math.Max(1, end - x);
            int height = label.SetMessage(text, width, View, previousNames, Draft.Other);
            Place(label, x, y, width, height);
            y += height;
        }

        private void Draw()
        {
            if (rendering || closed || form.Disposing || form.IsDisposed || sheet.Width < 150) return;
            rendering = true;
            sheet.SuspendLayout();
            try
            {
                PublishIntent();
                used.Clear();
                clocks.Clear();
                line = sheet.Font.Height;
                gap = Math.Max(4, line / 2);
                left = line;
                right = sheet.ClientSize.Width - left;
                y = gap;
                sheet.BackColor = footer.BackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 247, 245);
                footer.Height = Row + gap * 2;
                int mid = footer.ClientSize.Width / 2;
                form.buttonOK.SetBounds(mid - gap - 7 * line, gap, 7 * line, Row);
                form.buttonCancel.SetBounds(mid + gap, gap, 7 * line, Row);
                if (form.textBoxEnc.Text != Draft.Key) form.textBoxEnc.Text = Draft.Key;
                if (other.Text.Trim() != Draft.Other) other.Text = Draft.Other;
                Header();
                if (Draft.Leaving) LeavePreview();
                else
                {
                    if (View.Comparison != null) Comparison();
                    else Discovery();
                    Results();
                    if (View.Comparison == null) Manual();
                }
                Desk();
                foreach (Control control in sheet.Controls)
                    if (!used.Contains(control)) control.Visible = false;
                sheet.Height = y + gap;
                TickClocks();
                UpdateApply();
            }
            finally
            {
                sheet.ResumeLayout(true);
                rendering = false;
            }
            // A vertical scrollbar may just have changed the available width.
            if (right != sheet.ClientSize.Width - left && sheet.IsHandleCreated) sheet.BeginInvoke(Draw);
        }

        private void Header()
        {
            const string label = "This computer’s name";
            int timeWidth = Measure("●  Visible for 2:00") + line;
            int span = Math.Min(Math.Max(Measure(label), Measure(View.Name, nameFont)) + gap, Width - timeWidth);
            Caption("localCaption", label, left, y, span, line + 2, color: Muted, alignment: ContentAlignment.MiddleCenter);
            Caption("localName", View.Name, left, y + line + 2, span, nameFont.Height + 3, nameFont, Ink, ContentAlignment.MiddleCenter);
            if (View.VisibleUntil > 0)
                Clock("visibility", "●  Visible for ", View.VisibleUntil, right - timeWidth, y + gap * 2, timeWidth);
            y += line + nameFont.Height + gap + 5;
            Rule("headerRule");
            if (error.Length != 0) Notice("localError", error, true, () => { error = ""; Draw(); });
            else if (!string.IsNullOrEmpty(View.Notice) && View.Comparison == null)
                Notice("setupNotice", View.Notice, View.Warning, () => controller?.Dismiss());
            if (Saving || (View.Busy && View.Comparison == null))
                Hint("busy", Saving ? "Applying changes…" : "Connecting…", left, right, Green);
        }

        private void Notice(string id, string text, bool warning, Action dismiss)
        {
            var label = Element<SetupHint>(id);
            label.BackColor = SystemInformation.HighContrast ? SystemColors.Control :
                warning ? Color.FromArgb(255, 241, 224) : Color.FromArgb(228, 244, 236);
            int top = y;
            Hint(id, text, left, right - Row, warning ? Red : Green);
            Command(id + "Dismiss", "×", dismiss, true, right - Row, top, Row, Ink, true);
            elements[id + "Dismiss"].AccessibleName = "Dismiss message";
            y = Math.Max(y, top + Row) + gap;
        }

        private void LeavePreview()
        {
            string message = !Draft.Multiple ? "You’ve already been removed. Click Apply to reset this PC’s key or Undo to keep it." :
                Draft.ResetKey ? "Click Apply to leave and reset only this PC’s key. You’ll need to pair again to reconnect." :
                "Click Apply to leave this group. You can reconnect with the saved key.";
            if (Draft.Editing) message += " This discards your unsaved edits on this PC.";
            Hint("leavePreview", message, left, right, Red);
            y += gap;
        }

        private void Discovery()
        {
            bool visible = View.VisibleUntil > 0;
            string show = visible ? "Hide this PC" : "Make this PC visible";
            string find = View.Searching ? "Searching…" : View.ShowResults ? "Search again" : "Find PCs";
            int showWidth = ActionWidth("Make this PC visible");
            int findWidth = Math.Max(8 * line, ActionWidth("Search again"));
            void Visibility()
            {
                if (visible) controller?.Hide();
                else { ConcealKey(); controller?.Show(); }
            }
            void Find() { ConcealKey(); controller?.Find(); }
            bool canShow = visible || (Ready && !Full);
            bool canFind = Ready && !View.Searching;
            if (Draft.Multiple)
            {
                Caption("addTitle", "Add a computer", left, y, Width, line + gap, headingFont);
                y += line + gap;
                Hint("addHelp", Full ? "All four slots are in use." :
                    visible ? "Use Find PCs on the new computer." : "Make one PC visible for two minutes and search from the other.", left, right);
                y += gap;
                Command("visibilityAction", show, Visibility, canShow, left, y, showWidth);
                Command("find", find, Find, canFind, left + showWidth + gap, y, findWidth);
                y += Row + gap;
            }
            else
            {
                if (!string.IsNullOrEmpty(View.ReconnectTo) && !View.ShowResults && !visible)
                {
                    int top = y;
                    int room = View.KeyExpired ? 0 : ActionWidth("Reconnect") + gap;
                    Hint("returning", View.KeyExpired ? "Your old key no longer matches. Pair again to reconnect." :
                        $"Use your saved key to reconnect to {View.ReconnectTo}.", left, right - room);
                    if (!View.KeyExpired) Command("reconnect", "Reconnect", () => controller?.Reconnect(), Ready,
                        right - room + gap, top, room - gap, Green);
                    y = Math.Max(y, top + Row) + gap;
                }
                int first = Step(1, visible ? "This PC is visible" : "On the first PC", showWidth,
                    visible ? "Use Find PCs on the other computer." : "Let the other PC find this one for two minutes.");
                Command("visibilityAction", show, Visibility, canShow, right - showWidth, first, showWidth, Green);
                Rule("firstRule");
                int second = Step(2, "On the second PC", showWidth,
                    "Choose the first PC. Confirm matching numbers to transfer the key automatically.");
                Command("find", find, Find, canFind, right - showWidth, second, showWidth);
            }
        }

        private void ConcealKey()
        {
            expanded = false;
            form.checkBoxShowKey.Checked = false;
            Draw();
        }

        private int Step(int number, string title, int actionWidth, string help)
        {
            int top = y;
            int indent = StepNumber(number);
            Caption("stepTitle" + number, title, indent, y, right - indent - actionWidth, line + gap, headingFont);
            y += line + gap;
            Hint("stepHelp" + number, help, indent, right - actionWidth - gap);
            int middle = (top + y - Row) / 2;
            y += gap;
            return middle;
        }

        private int StepNumber(int number)
        {
            var badge = Caption("step" + number, number.ToString(), left, y, line + gap, line + gap, headingFont,
                SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White, ContentAlignment.MiddleCenter);
            badge.BackColor = SystemInformation.HighContrast ? SystemColors.Highlight : Green;
            return left + line + gap * 2;
        }

        private void Comparison()
        {
            var pair = View.Comparison;
            int expiry = ActionWidth("Expires in 2:00");
            Clock("compareTime", "Expires in ", pair.ExpiresAt, right - expiry, y, expiry);
            Hint("compareTitle", $"Pair with {pair.Name}?", left, right - expiry, Ink, headingFont);
            Hint("compareHelp", pair.Confirmed ? $"Waiting for confirmation on {pair.Name}." :
                "Check all six digits on both screens. If any digit differs, reject the request.", left, right);
            y += gap;
            int end = right;
            if (!pair.Confirmed)
            {
                int match = ActionWidth("Numbers match");
                Command("confirm", "Numbers match", () => controller?.Confirm(true),
                    pair.ExpiresAt > Environment.TickCount64, end - match, y, match, Green);
                end -= match + gap;
            }
            int reject = ActionWidth("Cancel");
            Command("reject", pair.Confirmed ? "Cancel" : "Reject", () => controller?.Confirm(false), true, end - reject, y, reject);
            string digits = pair.Digits.Length == 6 ? pair.Digits.Insert(3, " ") : pair.Digits;
            Caption("compareDigits", digits, left, y, end - reject - left, Row + gap, numberFont, Green);
            y += Row + gap;
            Hint("compareDetail", pair.Detail, left, right);
            y += gap;
        }

        private void Results()
        {
            if (!View.ShowResults) return;
            bool comparing = View.Comparison != null;
            bool known = View.AlreadyIncluded.Length > 0;
            if (comparing && View.Results.Length == 0) return;
            Rule("resultsRule");
            string title = comparing ? "Other visible PCs" : View.Searching ? "Looking for visible PCs…" :
                View.Results.Length > 0 ? "Visible computers" : known ? "Already included in your layout" : "No visible PCs found";
            int done = ActionWidth("Done");
            Caption("resultsTitle", title, left, y, Width - done, Row, headingFont);
            if (!comparing) Command("done", "Done", () => controller?.Done(), !View.Busy, right - done, y, done);
            y += Row;
            if (!View.Searching)
                Hint("resultsHelp", comparing ? "Finish pairing to choose another PC." :
                    Full ? "All four slots are in use." : View.Results.Length > 1 ? "Choose one PC at a time. The rest will stay here." :
                    View.Results.Length != 0 ? "Select only a computer you recognize." : "To add a PC, make it visible and search again here.", left, right);
            int action = ActionWidth("Compare numbers"), clock = ActionWidth("Visible for 2:00");
            for (int i = 0; i < View.Results.Length; i++)
            {
                var item = View.Results[i];
                string id = "result" + i;
                Caption(id + "Name", item.Name, left, y, Width - action - clock - line, Row, headingFont);
                Clock(id + "Time", "Visible for ", item.ExpiresAt, right - action - gap - clock, y + gap, clock);
                if (item.OtherGroup) Caption(id + "Group", "Another group", right - action, y, action, Row,
                    color: Red, alignment: ContentAlignment.MiddleCenter);
                else Command(id + "Choose", item.Reconnect ? "Reconnect" : "Compare numbers",
                    () => controller?.Pair(item.Token), Ready && !Full && !View.Searching, right - action, y, action);
                y += Row + gap;
            }
            if (View.Results.Any(item => item.OtherGroup))
                Hint("groupHelp", "A PC can belong to one group at a time. On the PC you want to move, choose Leave group under This computer and click Apply. Make it visible again and search here.", left, right);
            if (known) Hint("included", (View.Results.Length > 0 ? "Already included in your layout  " : "") +
                string.Join(", ", View.AlreadyIncluded), left, right, Green);
            y += gap;
        }

        private void Manual()
        {
            Rule("manualRule");
            string title = Draft.Multiple ? "Shared security key" : "Manual setup";
            Command("manualSetup", (expanded ? "⌄  " : "›  ") + title, ToggleManual,
                !Saving && !View.Busy, left, y, Width, Link, true);
            elements["manualSetup"].AccessibleName = title + (expanded ? ", expanded" : ", collapsed");
            y += Row + gap;
            bool modified = Draft.KeyChanged || Draft.Joining;
            if (!expanded && !modified) return;
            bool canEdit = Draft.CanEdit && !Saving;
            if (expanded)
            {
                Hint("keyHelp", Draft.Locked ? "This key is shared by the computers in your layout." :
                    Draft.Multiple ? "Type your own key or generate one. The current key stays active until you click Apply." :
                    "To join a PC, enter its name and key. To set your own key, leave the name blank.", left, right);
                int label = Measure("Other PC’s name") + line;
                int show = form.checkBoxShowKey.PreferredSize.Width + gap;
                int field = Width - label - show;
                int offset = (Row - other.PreferredHeight) / 2;
                if (!Draft.Multiple)
                {
                    Caption("otherTitle", "Other PC’s name", left, y, label, Row);
                    Place(other, left + label, y + offset, field, other.PreferredHeight);
                    other.ReadOnly = !canEdit;
                    y += Row;
                }
                Caption("keyTitle", "Security key", left, y, label, Row);
                Place(form.textBoxEnc, left + label, y + offset, field, form.textBoxEnc.PreferredHeight);
                form.textBoxEnc.ReadOnly = !canEdit;
                Place(form.checkBoxShowKey, right - show + gap, y + offset, show - gap, Row - offset);
                y += Row + gap;
            }
            int top = y, end = right;
            if (expanded && !Draft.Joining && !Draft.Locked)
            {
                int width = ActionWidth("Generate key");
                Place(form.buttonNewKey, end - width, y, width, Row);
                form.buttonNewKey.Enabled = canEdit;
                end -= width + gap;
            }
            if (modified)
            {
                int width = ActionWidth("Undo");
                Command("undoKey", "Undo", UndoKey, !Saving && !View.Busy, end - width, y, width);
                end -= width + gap;
            }
            string problem = Draft.Problem;
            var targets = Draft.Slots.Where(n => n.Length > 0 && !Draft.Removed.Contains(n));
            string status = Draft.Locked ? $"Read-only while {View.LockedBy} has unsaved changes." :
                problem.Length > 0 ? problem :
                (Draft.Key != Draft.Normalized ? "Spaces will be removed. " : "") +
                (Draft.Joining ? $"Apply will try to join {Draft.Other} with this key." :
                Draft.KeyChanged ? Draft.Advice + "Apply will change the key on " + string.Join(", ", targets) + "." :
                "Case-sensitive · 4–22 characters · Spaces are ignored");
            Hint("keyStatus", status, left, end, problem.Length > 0 ? Red : Draft.Advice.Length > 0 ? ColorForAdvice : Muted);
            y = Math.Max(y, top + Row) + gap;
        }

        private static Color ColorForAdvice => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(125, 81, 16);

        private void Desk()
        {
            Rule("layoutRule");
            bool simple = !Draft.Multiple && !Draft.Leaving && View.Comparison == null;
            int indent = simple ? StepNumber(3) : left;
            form.checkBoxTwoRow.Checked = Draft.TwoRows;
            form.matrixOneRow = !Draft.TwoRows;
            form.checkBoxTwoRow.Enabled = CanMove;
            int width = form.checkBoxTwoRow.PreferredSize.Width;
            Caption("layoutTitle", Draft.Multiple ? "Computer layout" : "Match your desk",
                indent, y, right - indent - width, line + gap, headingFont);
            Place(form.checkBoxTwoRow, right - width, y, width, line + gap);
            y += line + gap;
            if (Draft.Locked && Draft.Multiple && !Draft.Leaving && View.Comparison == null)
            {
                const string action = "Leave anyway & reset key";
                int top = y, room = ActionWidth(action);
                Command("leaveAnyway", action, Leave, !Saving && !View.Busy, right - room, top, room, Red);
                Hint("locked", $"{View.LockedBy} has unsaved changes. Group edits are paused here.", left, right - room - gap);
                y = Math.Max(y, top + Row);
            }
            else
            {
                string help = Draft.Leaving ? "Choose Undo under this computer to cancel." :
                    Draft.Multiple ? "Drag the tiles or select two to swap. Click Apply to update the group." :
                    "Once paired, arrange the tiles and click Apply on either PC.";
                Hint("layoutHelp", help, indent, right);
            }
            y += gap;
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
            int actions = Draft.Multiple || Draft.Leaving ? 2 * surface.Font.Height : 0;
            int fields = form.machines[0].NameEditor.PreferredHeight + surface.Font.Height + 4 + actions;
            int art = Math.Min(Width / 5, line * (Draft.TwoRows ? 5 : 8));
            if (!Draft.TwoRows && !expanded && !View.ShowResults && View.Comparison == null)
                art = Math.Clamp(viewport.ClientSize.Height - y - fields - gap - 2, Math.Min(6 * line, art), art);
            int height = Draft.TwoRows ? 2 * (art + fields) + gap : art + fields;
            surface.TabIndex = used.Count;
            surface.Visible = true;
            used.Add(surface);
            surface.Arrange(new Rectangle(left, y, Width, height));
            y += height;
            if (Draft.Editing && !Draft.Leaving)
            {
                const string undo = "Undo changes";
                int top = y, room = ActionWidth(undo);
                string pending = Draft.Removed.Count != 0 ?
                    "Apply will remove " + string.Join(", ", Draft.Removed) + ". " +
                    (Draft.KeyChanged ? "Removed PCs keep the old key." : "A PC with the shared key can reconnect.") :
                    "Your changes are pending until you click Apply.";
                Hint("pending", pending, left, right - room - gap, ColorForAdvice);
                Command("undoChanges", undo, ResetDraft, !Saving && !View.Busy, right - room, top, room, Link);
                y = Math.Max(y, top + Row);
            }
        }

        private void ResetDraft()
        {
            Draft.Reset(View);
            form.checkBoxShowKey.Checked = false;
            form.matrixSurface.ClearSelection();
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
                int row = Font.Height + 6, space = Math.Max(3, Font.Height / 4);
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
