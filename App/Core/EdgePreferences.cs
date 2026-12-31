// Licensed under the MIT license.
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MouseWithoutBorders.Core;

// One ordered version per setting. Only an actual local edit creates a
// timestamp. A forwarded edit keeps its original version, even after restart.
internal readonly record struct EdgeVersion(long UtcTicks, Guid Author) : IComparable<EdgeVersion>
{
    internal bool Valid() => this == default ||
        (UtcTicks > 0 && UtcTicks < DateTime.MaxValue.Ticks && Author != Guid.Empty);

    public int CompareTo(EdgeVersion other)
    {
        int order = UtcTicks.CompareTo(other.UtcTicks);
        return order != 0 ? order : Author.CompareTo(other.Author);
    }

    internal EdgeVersion Next(long now, Guid author) => new(Math.Max(now, UtcTicks + 1), author);
}

internal sealed record EdgeOptions([property: JsonRequired] int Level, [property: JsonRequired] bool Glow,
    [property: JsonRequired] int Rgb,
    EdgeVersion ResistanceEdit = default, EdgeVersion GlowEdit = default, EdgeVersion ColorEdit = default)
{
    internal static readonly EdgeOptions Default = new(0, false, 0x00CDB9);

    internal bool Valid() => Level is >= 0 and <= 3 && Rgb is >= 0 and <= 0xffffff &&
        ResistanceEdit.Valid() && GlowEdit.Valid() && ColorEdit.Valid();

    // A local clock correction must not make an existing file unreadable.
    // Quarantine implausibly future-dated updates on the wire instead.
    internal bool Acceptable()
    {
        long latest = DateTime.UtcNow.AddDays(1).Ticks;
        return Valid() && ResistanceEdit.UtcTicks <= latest && GlowEdit.UtcTicks <= latest && ColorEdit.UtcTicks <= latest;
    }

    internal static EdgeOptions Load(string json, int legacy, Guid device)
    {
        if (!string.IsNullOrEmpty(json))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<EdgeOptions>(json);
                if (saved != null && saved.Valid()) return saved;
            }
            catch (JsonException) { }
        }
        // 1.4.9 has no edit times. Give a saved non-default choice priority
        // over a fresh install, but never over a real 1.5.0 edit.
        return legacy is 1 or 2 ? Default.Edit(device, 1, legacy == 1 ? 1 : 3) : Default;
    }

    internal EdgeOptions Edit(Guid author, long now, int? level = null, bool? glow = null, int? rgb = null)
    {
        if (level is < 0 or > 3 || rgb is < 0 or > 0xffffff || author == Guid.Empty ||
            now < 1 || now >= DateTime.MaxValue.Ticks) throw new ArgumentOutOfRangeException();
        var next = this;
        if (level.HasValue && level.Value != Level)
        {
            next = next with { Level = level.Value, ResistanceEdit = ResistanceEdit.Next(now, author) };
            // Moving between strengths respects a manual glow override.
            if ((Level == 0) != (level == 0)) glow ??= level != 0;
        }
        if (glow.HasValue && glow != Glow)
            next = next with { Glow = glow.Value, GlowEdit = GlowEdit.Next(now, author) };
        if (rgb.HasValue && rgb != Rgb)
            next = next with { Rgb = rgb.Value, ColorEdit = ColorEdit.Next(now, author) };
        if (!next.Valid()) throw new InvalidDataException("Invalid screen edge settings.");
        return next;
    }

    // Take a maximum independently per field. The value tie-break also
    // converges if a restored copy has a duplicate version with different data.
    internal EdgeOptions Merge(EdgeOptions other)
    {
        if (other == null || !other.Valid()) throw new InvalidDataException("Invalid screen edge settings.");
        if (this == other) return this;
        var next = this;
        if (other.ResistanceEdit.CompareTo(ResistanceEdit) > 0 ||
            (other.ResistanceEdit == ResistanceEdit && other.Level > Level))
            next = next with { Level = other.Level, ResistanceEdit = other.ResistanceEdit };
        if (other.GlowEdit.CompareTo(GlowEdit) > 0 || (other.GlowEdit == GlowEdit && other.Glow && !Glow))
            next = next with { Glow = other.Glow, GlowEdit = other.GlowEdit };
        if (other.ColorEdit.CompareTo(ColorEdit) > 0 || (other.ColorEdit == ColorEdit && other.Rgb > Rgb))
            next = next with { Rgb = other.Rgb, ColorEdit = other.ColorEdit };
        return next;
    }
}

// The app owns the group controller. Isolated form previews have no host
// and never open sockets or write preferences.
internal static class EdgePreferences
{
    private static EdgeOptions preview = EdgeOptions.Default;
    private static readonly Guid PreviewDevice = Guid.NewGuid();
    internal static EdgeOptions Current => SetupController.Current?.Edges ?? preview;
    internal static void SetLevel(int value) => Change(level: value);
    internal static void SetGlow(bool value) => Change(glow: value);
    internal static void SetColor(int value) => Change(rgb: value);
    internal static void ResetForTests() => preview = EdgeOptions.Default;

    private static void Change(int? level = null, bool? glow = null, int? rgb = null)
    {
        if (SetupController.Current is { } controller) controller.EditEdges(level, glow, rgb);
        else preview = preview.Edit(PreviewDevice, DateTime.UtcNow.Ticks, level, glow, rgb);
    }
}
