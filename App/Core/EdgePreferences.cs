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

    // Resolve duplicate versions deterministically, including a restored
    // preferences file with the same author and time but a different value.
    internal bool Wins<T>(EdgeVersion prior, T incoming, T current) where T : IComparable<T> =>
        CompareTo(prior) > 0 || (this == prior && incoming.CompareTo(current) > 0);
}

internal sealed record EdgeOptions([property: JsonRequired] int Level, [property: JsonRequired] bool Glow,
    [property: JsonRequired] int Rgb,
    EdgeVersion ResistanceEdit = default, EdgeVersion GlowEdit = default, EdgeVersion ColorEdit = default,
    int Activation = 1, bool Wrap = false, bool Corners = false,
    EdgeVersion ActivationEdit = default, EdgeVersion WrapEdit = default, EdgeVersion CornersEdit = default)
{
    internal static readonly EdgeOptions Default = new(0, false, 0x00CDB9);

    internal bool Valid() => Level is >= 0 and <= 3 && Rgb is >= 0 and <= 0xffffff &&
        Activation is >= 1 and <= 3 && ResistanceEdit.Valid() && GlowEdit.Valid() && ColorEdit.Valid() &&
        ActivationEdit.Valid() && WrapEdit.Valid() && CornersEdit.Valid();

    // A local clock correction must not make an existing file unreadable.
    // Quarantine implausibly future-dated updates on the wire instead.
    internal bool Acceptable()
    {
        long latest = DateTime.UtcNow.AddDays(1).Ticks;
        return Valid() && ResistanceEdit.UtcTicks <= latest && GlowEdit.UtcTicks <= latest && ColorEdit.UtcTicks <= latest &&
            ActivationEdit.UtcTicks <= latest && WrapEdit.UtcTicks <= latest && CornersEdit.UtcTicks <= latest;
    }

    internal static EdgeOptions Load(string json, int legacy, Guid device,
        int activation = 1, bool wrap = false, bool corners = false)
    {
        // Legacy Off is now Always. Preserve Ctrl and Shift. Untimed non-default
        // choices outrank a fresh install, but never supersede a real edit.
        int mode = activation is 2 or 3 ? activation : 1;
        if (!string.IsNullOrEmpty(json))
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                var saved = root.Deserialize<EdgeOptions>();
                if (saved != null && saved.Valid())
                {
                    // Only 1.5.0 saved the first three fields separately.
                    // Explicit Always/off choices on newer builds beat stale
                    // copies in the compatibility settings, even at version 0.
                    bool hasMode = root.TryGetProperty(nameof(Activation), out _);
                    bool hasWrap = root.TryGetProperty(nameof(Wrap), out _);
                    bool hasCorners = root.TryGetProperty(nameof(Corners), out _);
                    if (hasMode && hasWrap && hasCorners) return saved;
                    if (!hasMode && !hasWrap && !hasCorners)
                        return saved.Edit(device, 1, activation: mode, wrap: wrap, corners: corners);
                }
            }
            catch (JsonException) { }
        }
        int level = legacy switch { 1 => 1, 2 => 3, _ => 0 };
        return Default.Edit(device, 1, level, activation: mode, wrap: wrap, corners: corners);
    }

    internal EdgeOptions Edit(Guid author, long now, int? level = null, bool? glow = null, int? rgb = null,
        int? activation = null, bool? wrap = null, bool? corners = null)
    {
        if (level is < 0 or > 3 || rgb is < 0 or > 0xffffff || activation is < 1 or > 3 || author == Guid.Empty ||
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
        if (activation.HasValue && activation != Activation)
            next = next with { Activation = activation.Value, ActivationEdit = ActivationEdit.Next(now, author) };
        if (wrap.HasValue && wrap != Wrap)
            next = next with { Wrap = wrap.Value, WrapEdit = WrapEdit.Next(now, author) };
        if (corners.HasValue && corners != Corners)
            next = next with { Corners = corners.Value, CornersEdit = CornersEdit.Next(now, author) };
        if (!next.Valid()) throw new InvalidDataException("Invalid screen edge settings.");
        return next;
    }

    // A change to any field never re-stamps the other five.
    internal EdgeOptions Merge(EdgeOptions other)
    {
        if (other == null || !other.Valid()) throw new InvalidDataException("Invalid screen edge settings.");
        if (this == other) return this;
        var next = this;
        if (other.ResistanceEdit.Wins(ResistanceEdit, other.Level, Level))
            next = next with { Level = other.Level, ResistanceEdit = other.ResistanceEdit };
        if (other.GlowEdit.Wins(GlowEdit, other.Glow, Glow))
            next = next with { Glow = other.Glow, GlowEdit = other.GlowEdit };
        if (other.ColorEdit.Wins(ColorEdit, other.Rgb, Rgb))
            next = next with { Rgb = other.Rgb, ColorEdit = other.ColorEdit };
        if (other.ActivationEdit.Wins(ActivationEdit, other.Activation, Activation))
            next = next with { Activation = other.Activation, ActivationEdit = other.ActivationEdit };
        if (other.WrapEdit.Wins(WrapEdit, other.Wrap, Wrap))
            next = next with { Wrap = other.Wrap, WrapEdit = other.WrapEdit };
        if (other.CornersEdit.Wins(CornersEdit, other.Corners, Corners))
            next = next with { Corners = other.Corners, CornersEdit = other.CornersEdit };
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
    internal static void SetActivation(int value) => Change(activation: value);
    internal static void SetWrap(bool value) => Change(wrap: value);
    internal static void SetCorners(bool value) => Change(corners: value);
    internal static void ResetForTests() => preview = EdgeOptions.Default;

    private static void Change(int? level = null, bool? glow = null, int? rgb = null,
        int? activation = null, bool? wrap = null, bool? corners = null)
    {
        if (SetupController.Current is { } controller)
            controller.EditEdges(level, glow, rgb, activation: activation, wrap: wrap, corners: corners);
        else preview = preview.Edit(PreviewDevice, DateTime.UtcNow.Ticks, level, glow, rgb, activation, wrap, corners);
    }
}
