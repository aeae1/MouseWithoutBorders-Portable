// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Windows.Forms;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    internal sealed partial class SetupPage
    {
        // Never copy the key field's contents into help or accessibility text.
        private void SetTips()
        {
            void Tip(Control c, string text)
            {
                if (form.toolTip.GetToolTip(c) == text && c.AccessibleDescription == text) return;
                form.toolTip.SetToolTip(c, text);
                c.AccessibleDescription = text;
            }

            string wait = Saving ? "Wait for Apply to finish." :
                View.Comparison != null ? "Finish or cancel the connection request first." :
                View.Busy ? "Wait for this connection to finish." :
                Draft.Leaving ? "Apply or undo your decision to leave first." :
                Draft.Locked ? $"Apply or undo the changes on {View.LockedBy} first. You can still leave this group." :
                Draft.Editing ? "Apply or undo the pending changes here first." : "";
            string readOnly = View.VisibleUntil > 0 ? "Choose Hide this PC before changing the key or name." : wait;
            Tip(other, other.ReadOnly ? readOnly :
                "Enter the other PC’s Windows name and its current key, then click Apply. Leave the name blank to set a key on this PC.");
            Tip(form.textBoxEnc, form.textBoxEnc.ReadOnly ? readOnly : Draft.Joining ?
                "Use the key already saved on the other PC, including capital letters. Spaces are ignored." : Draft.Rotate ?
                "Only the remaining PCs will get this key. You can type a different one before clicking Apply." :
                "Use 4 to 22 characters. Uppercase and lowercase differ. Anyone with this key can connect, even outside your layout.");
            Tip(form.checkBoxShowKey, "Show or mask the key in this window. Keep it private when sharing your screen.");
            Tip(form.buttonNewKey, form.buttonNewKey.Enabled ?
                "Generate 12 random uppercase letters, lowercase letters and digits. The current key stays active until Apply." :
                Draft.Joining ? "Clear the other PC’s name to generate a key here." : readOnly);
            Tip(form.checkBoxTwoRow, CanMove ?
                "Switch between four PCs across and two rows of two. Apply once to update the whole group." :
                wait.Length > 0 ? wait : "Add another PC before arranging the layout.");
            Tip(changeKey, Draft.Rotate ?
                "Apply replaces the key on the PCs you keep. Uncheck to keep the current key instead." :
                "Generate a new key for the remaining PCs. After Apply, the old key will no longer work with them.");
            Tip(form.buttonOK, form.buttonOK.Enabled ? Draft.Leaving ?
                (Draft.ResetKey ? "Leave and replace this PC’s key. Other PCs keep their keys." : "Leave this group and keep the saved key.") :
                Draft.Joining ? "Connect to the named PC with its saved key." :
                Draft.Rotate ? "Remove the selected PCs and update the key only on the PCs you keep." :
                Draft.Removed.Count > 0 ? "Remove the selected PCs. Anyone with the key can reconnect." :
                "Save the pending changes. Group changes are shared with the remaining PCs." :
                Draft.Problem.Length > 0 ? Draft.Problem : wait.Length > 0 ? wait : "There are no pending changes to save.");
            Tip(form.buttonCancel, "Close settings and discard unapplied changes. Existing connections stay active.");

            foreach (var (id, c) in elements)
            {
                if (!used.Contains(c)) continue;
                string help = id switch
                {
                    "localCaption" or "localName" => $"This PC’s Windows name is {View.Name}. Use this name on another PC for manual setup.",
                    "visibility" => "When the timer ends, this PC stops appearing in new searches. Existing connections stay active.",
                    "visibilityAction" when View.VisibleUntil > 0 => "End visibility now. PCs already connected stay connected.",
                    "visibilityAction" when Full => "All four slots are taken. Remove a PC and click Apply to free a slot.",
                    "visibilityAction" => "Let nearby PCs on this network find this PC for two minutes. Check the six digits before accepting a new connection.",
                    "find" when View.Searching => "Looking for PCs made visible on this network.",
                    "find" => "Make the other PC visible, then search here. You only need to search from one PC.",
                    "manualSetup" => "Use the saved key for manual setup, or use Find PCs to connect by checking six digits.",
                    "undoKey" => "Restore the saved key and clear the manual connection request. Keep pending layout changes and removals.",
                    "done" => "Close these results and return to the key settings.",
                    "previousResults" => "Show the previous visible PCs without starting a new search.",
                    "nextResults" => "Show more visible PCs from this search.",
                    "reconnect" => "Use the saved key to return to the previous group if a slot is available.",
                    "confirm" => "Confirm only if you requested this connection and all six digits match on both PCs.",
                    "reject" => "Cancel this connection without sharing a key. Other visible computers stay in the results.",
                    "compareDigits" or "compareTime" => "Compare all six digits on both PCs before the timer runs out. Reject if any digit differs.",
                    "leaveAnyway" => "Leave even while another PC is editing. Apply gives this PC a fresh key. Other PCs keep theirs.",
                    "undoLeave" => "Cancel the pending leave or local key reset.",
                    "undoChanges" => "Discard the pending layout, removal and key changes on this PC.",
                    "layoutTitle" or "layoutHelp" => "Drag tiles or select two to swap. You can also use Ctrl and the arrow keys to move a selected tile.",
                    _ when id.EndsWith("Choose", StringComparison.Ordinal) => c.Text == "Reconnect" ?
                        "Rejoin the original group using the saved key." :
                        "Check the six digits on both screens. Both PCs must confirm before they share a key.",
                    _ when id.EndsWith("Dismiss", StringComparison.Ordinal) || c.Text == "×" => "Dismiss this message without changing your settings.",
                    _ when id.EndsWith("Group", StringComparison.Ordinal) => "On that PC, choose Leave group and click Apply. Make it visible again and search here.",
                    _ when id.EndsWith("Time", StringComparison.Ordinal) => "This PC is available for pairing until the timer runs out.",
                    _ => c.Text,
                };
                if (!c.Enabled && c is Button && wait.Length > 0) help = wait;
                if (help.Length > 0) Tip(c, help);
            }
        }
    }
}
#endif
