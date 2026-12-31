// Licensed under the MIT license.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;

namespace MouseWithoutBorders.Core;

internal enum EdgeMode { Original, Distance, Twin, Light, Firm, Heavy, DoubleTap, Wall, Sky, None }

internal sealed record EdgeProfile(EdgeMode Mode, int Pixels, int DurationMs, int ResetMs)
{
    internal static EdgeProfile Default(EdgeMode mode) => mode switch
    {
        EdgeMode.None => new(mode, 0, 0, 0),
        EdgeMode.Original => new(mode, 0, 0, 180),
        EdgeMode.Distance => new(mode, 100, 0, 180),
        EdgeMode.Twin => new(mode, 120, 150, 300),
        EdgeMode.Light => new(mode, 700, 10, 50),
        EdgeMode.Firm => new(mode, 1300, 10, 50),
        EdgeMode.Heavy => new(mode, 2000, 10, 50),
        EdgeMode.DoubleTap => new(mode, 12, 300, 0),
        EdgeMode.Wall => new(mode, 80, 1000, 150),
        EdgeMode.Sky => new(mode, 80, 180, 300),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
}

internal readonly record struct EdgeReading(long Id, EdgeMode Mode, string Side, string Path, string Reason,
    bool Active, bool Allowed, int Distance, int Goal, int DurationMs, int ResetMs, int ElapsedMs, int Reports, int Progress);

// The input thread reads immutable snapshots. Persistence and group
// synchronization stay outside the mouse hook and the pressure engine.
internal static class EdgeLab
{
    private const int Capacity = 32;
    private static readonly object Gate = new();
    private readonly record struct Slot(EdgeReading Value, long Deadline, int Epoch);
    private static readonly Slot[] History = new Slot[Capacity];
    // Use the same epoch as 1.4.9's TickCount64 while keeping finer timing
    // for short pushes. Gesture state never spans a profile change.
    private static readonly long Origin = Environment.TickCount64;
    private static readonly long Start = Stopwatch.GetTimestamp();
    internal static readonly string[] PresetNames = ["None", "Light", "Medium", "Strong"];
    private static readonly EdgeMode[] Modes = [EdgeMode.None, EdgeMode.Light, EdgeMode.Firm, EdgeMode.Heavy];
    private static readonly EdgeProfile[] Presets = Array.ConvertAll(Modes, EdgeProfile.Default);
    internal static readonly EdgeProfile Startup = Presets[0];
    private static volatile EdgeProfile current = Startup;
    private static long serial;
    private static int epoch;

    internal static long Now => Origin + Stopwatch.GetElapsedTime(Start).Ticks / TimeSpan.TicksPerMillisecond;
    internal static int Epoch => Volatile.Read(ref epoch);
    internal static long NextId() => Interlocked.Increment(ref serial);

    internal static int SelectedPreset => Array.IndexOf(Modes, Current.Mode);

    internal static void ApplySettings(int level, bool glow, int rgb)
    {
        if ((uint)level >= Presets.Length) throw new ArgumentOutOfRangeException(nameof(level));
        if ((uint)rgb > 0xFFFFFF) throw new ArgumentOutOfRangeException(nameof(rgb));

        lock (Gate)
        {
            // A color change or a replay from a reconnect must never discard a push.
            if (current != Presets[level]) Current = Presets[level];
            var color = Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            var look = EdgeLook.Current;
            if (look.Color != color || look.Enabled != glow)
                EdgeLook.Current = EdgeLook.Default with { Color = color, Enabled = glow };
        }
    }

    internal static EdgeProfile Current
    {
        get => current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (Gate)
            {
                // Preserve older timeouts in the history when resistance changes.
                long now = Now;
                foreach (ref Slot slot in History.AsSpan())
                {
                    if (slot.Value.Active && slot.Epoch == epoch && now > slot.Deadline)
                        slot = slot with { Value = slot.Value with { Active = false, Reason = "Timed out" } };
                }
                current = value;
                Interlocked.Increment(ref epoch);
            }
        }
    }

    internal static void Clear()
    {
        lock (Gate)
        {
            Array.Clear(History);
            Interlocked.Increment(ref epoch);
        }
    }

    // One preallocated slot per attempt, updated in place. Never format text,
    // invoke the UI, perform I/O or hold the gate during UI processing.
    internal static void Publish(in EdgeReading reading, long deadline, int revision)
    {
        lock (Gate)
        {
            if (revision != epoch) return;
            ref Slot slot = ref History[(int)(reading.Id % Capacity)];
            if (slot.Value.Id <= reading.Id) slot = new Slot(reading, deadline, revision);
        }
    }

    internal static EdgeReading[] Read() => Read(Now);
    internal static EdgeReading[] Read(long now)
    {
        var snapshot = new Slot[Capacity];
        int version;
        lock (Gate)
        {
            History.CopyTo(snapshot, 0);
            version = epoch;
        }
        Array.Sort(snapshot, static (a, b) => b.Value.Id.CompareTo(a.Value.Id));
        int count = 0;
        while (count < Capacity && snapshot[count].Value.Id != 0) count++;
        var result = new EdgeReading[count];
        for (int i = 0; i < count; i++)
        {
            var (value, deadline, revision) = snapshot[i];
            if (value.Active && (revision != version || now > deadline))
                value = value with { Active = false, Reason = revision != version ? "Settings changed" : "Timed out" };
            result[i] = value;
        }
        return result;
    }
}
