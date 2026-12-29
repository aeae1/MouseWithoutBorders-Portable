// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// This draft belongs to one settings window. Nothing here changes the runtime
// key or matrix. Only Apply passes a validated edit to the group controller.
internal sealed class SetupDraft
{
    internal static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    internal SetupView View { get; private set; }
    internal string[] Slots { get; set; }
    internal bool TwoRows { get; set; }
    internal HashSet<string> Removed { get; } = new(Names);
    internal string Other { get; set; } = "";
    private string key, pausedKey;
    private bool autoRotation, requireChange;

    internal string Key
    {
        get => key;
        set
        {
            if (key == value) return;
            key = value;
            pausedKey = null;
            autoRotation = false;
        }
    }

    internal bool Rotate => Removed.Count > 0 && (requireChange || KeyChanged);

    internal void ToggleRemoval(string name)
    {
        if (!CanEdit || string.IsNullOrEmpty(name) || Names.Equals(name, View.Name) || !Slots.Contains(name, Names)) return;
        if (Removed.Add(name)) return;
        Removed.Remove(name);
        if (Removed.Count != 0) return;
        // Cancel a generated replacement only when the user undoes the last
        // removal. A separate manual edit still belongs to the user.
        if (autoRotation) UndoKey();
        requireChange = false;
        pausedKey = null;
    }

    internal void SetRotation(bool enabled)
    {
        if (!CanEdit || Removed.Count == 0 || Rotate == enabled) return;
        if (!enabled)
        {
            var manual = autoRotation || Normalized == View.Key ? null : Key;
            UndoKey();
            pausedKey = manual;
            return;
        }

        requireChange = true;
        autoRotation = pausedKey == null;
        if (autoRotation)
        {
            do { key = Encryption.CreateRandomKey(); } while (key == View.Key);
        }
        else key = pausedKey;
        pausedKey = null;
    }

    internal bool Leaving { get; private set; }
    internal bool ResetKey { get; private set; }
    internal bool Multiple => View.Slots.Count(n => n.Length != 0) > 1;
    internal bool Locked => !string.IsNullOrEmpty(View.LockedBy);
    internal string Normalized => Regex.Replace(Key, @"\s+", "");
    internal bool Joining => Other.Length != 0;
    internal bool KeyChanged => Key != View.Key && (Key.Length > 22 || Key.Any(char.IsControl) || Normalized != View.Key);
    internal bool Editing => Joining || KeyChanged || Removed.Count != 0 || !Slots.SequenceEqual(View.Slots, Names) || TwoRows != View.TwoRows;
    internal bool Dirty => Editing || Leaving;
    internal bool CanEdit => !View.Busy && View.Comparison == null && !Locked && !Leaving;
    internal bool CanApply => !View.Busy && View.Comparison == null &&
        (Leaving || (!Locked && Editing && Problem.Length == 0));

    internal SetupDraft(SetupView initial) => Reset(initial);

    internal void Reset(SetupView snapshot)
    {
        View = snapshot;
        Slots = (string[])snapshot.Slots.Clone();
        TwoRows = snapshot.TwoRows;
        Removed.Clear();
        Leaving = ResetKey = false;
        UndoKey();
    }

    internal void UndoKey()
    {
        Other = "";
        key = View.Key;
        autoRotation = requireChange = false;
        pausedKey = null;
    }

    internal void ToggleLeave()
    {
        if (Leaving)
        {
            Leaving = ResetKey = false;
            return;
        }

        if (Multiple && !View.Busy && View.Comparison == null && (!Editing || Locked))
        {
            Leaving = true;
            ResetKey = Locked;
        }
    }

    // A departure elsewhere can arrive between clicks. Remove the departed
    // name from BOTH the saved order and the draft. Keep other pending edits.
    internal void Refresh(SetupView next)
    {
        var before = View;
        if (!Dirty)
        {
            bool keepText = Key != before.Key && before.Key == next.Key;
            string text = Key;
            Reset(next);
            if (keepText) Key = text;
            return;
        }

        if (!Slots.SequenceEqual(before.Slots, Names))
        {
            for (int i = 0; i < Slots.Length; i++)
                if (!next.Slots.Contains(Slots[i], Names)) Slots[i] = "";
            foreach (var added in next.Slots.Where(n => n.Length != 0 && !Slots.Contains(n, Names)))
            {
                int index = Array.IndexOf(Slots, "");
                if (index >= 0) Slots[index] = added;
            }
        }
        else Slots = (string[])next.Slots.Clone();

        // A peer leaving on its own does not cancel a requested rotation.
        if (Removed.RemoveWhere(n => !next.Slots.Contains(n, Names)) > 0)
        {
            autoRotation = false;
            if (Removed.Count == 0)
            {
                requireChange = false;
                pausedKey = null;
            }
        }
        if (TwoRows == before.TwoRows) TwoRows = next.TwoRows;
        if (!KeyChanged && !Joining) Key = next.Key;
        View = next;
        // A remote removal wins. The local reset still requires an explicit
        // Apply or Undo and must never put this PC back in the old layout.
        if (!Multiple && Leaving && !ResetKey) Leaving = false;
        if (Multiple) Other = "";
    }

    internal string Problem
    {
        get
        {
            if (Leaving) return "";
            if (Rotate && Normalized == View.Key) return "Enter a different key or uncheck Also change key.";
            if (Joining)
            {
                if (Names.Equals(Other, View.Name)) return "Enter a different PC’s name.";
                if (!SetupDesk.ValidName(Other))
                    return "Use a Windows name of up to 32 letters, digits, dashes, underscores or dots.";
            }
            if (Joining || KeyChanged)
            {
                if (Key.Length > 22) return "Use at most 22 characters.";
                if (Normalized.Length < Encryption.MinimumKeyLength) return "Enter at least 4 characters, excluding spaces.";
                if (Key.Any(char.IsControl) || !SetupDesk.ValidKey(Normalized)) return "Remove control characters from the key.";
                var leaving = View.Leaving.Where(n => Slots.Contains(n, Names) && !Removed.Contains(n)).ToArray();
                if (leaving.Length > 0) return "To change the key now, choose Remove under " + string.Join(", ", leaving) + ".";
            }
            return "";
        }
    }

    internal string Advice
    {
        get
        {
            if (!KeyChanged || Joining || Problem.Length != 0) return "";
            string value = Normalized.ToLowerInvariant();
            const string runs = "012345678901234567890123456789abcdefghijklmnopqrstuvwxyz qwertyuiopasdfghjklzxcvbnm";
            if (value.Distinct().Count() < 4 || runs.Contains(value, StringComparison.Ordinal) ||
                runs.Contains(new string(value.Reverse().ToArray()), StringComparison.Ordinal) ||
                Regex.IsMatch(value, @"^(.{1,11})\1+$|^(p[a@4]ss(w[o0]rd|code)|welcome|qwerty|letmein|admin|abc123|changeme|iloveyou|secret|test|monkey|keyboard|default)[\d!@#$%*._-]*$"))
                return "Easy to guess. Try a less predictable key. ";
            return value.Length < 12 ? "Short key. Try 12 or more characters. " : "";
        }
    }

    internal SetupEdit Edit() => Leaving
        ? new SetupEdit(View.Slots, View.TwoRows, Leave: true, ResetKey: ResetKey)
        : new SetupEdit(Slots.Select(n => Removed.Contains(n) ? "" : n).ToArray(), TwoRows,
            KeyChanged || Joining ? Normalized : null, Joining ? Other : null);
}
#endif
