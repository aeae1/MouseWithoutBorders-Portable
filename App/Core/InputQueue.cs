// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Threading;

namespace MouseWithoutBorders.Core;

// One consumer per authenticated connection. Never wait for a slow writer
// in an input callback. A full reliable queue fails the session closed.
internal sealed class InputQueue
{
    internal readonly record struct Entry(DATA Packet, long Queued, byte[] Inline = null, bool Reset = false, bool Release = false, long LabQueued = 0);
    private readonly Entry[] entries;
    private int first, count;
    private bool stopped;
    private long combined;

    internal InputQueue(int capacity = 512) => entries = new Entry[capacity];
    internal long Combined => Interlocked.Read(ref combined);
    internal long Age { get { lock (entries) return count == 0 ? 0 : Environment.TickCount64 - entries[first].Queued; } }
    internal static bool Move(DATA p) => p.Type == PackageType.Mouse && p.Md.dwFlags == WM.WM_MOUSEMOVE;
    internal static bool Absolute(MOUSEDATA m) => m.X is >= 0 and <= 65535 && m.Y is >= 0 and <= 65535;

    internal static bool Merge(DATA previous, DATA next)
    {
        if (!Move(previous) || !Move(next) || previous.Des != next.Des || previous.Src != next.Src) return false;
        if (Absolute(previous.Md) && Absolute(next.Md)) return true;
        // The sign is outside the offset in MWB's relative coordinate encoding.
        int bias = Event.MOVE_MOUSE_RELATIVE;
        static bool Sum(int a, int b, int bias, out int result)
        {
            result = 0;
            if (Math.Abs((long)a) < bias || Math.Abs((long)b) < bias) return false;
            long delta = ((long)a - Math.Sign(a) * bias) + ((long)b - Math.Sign(b) * bias);
            if (Math.Abs(delta) > 4096) return false;
            result = (int)delta + (delta < 0 ? -bias : bias);
            return true;
        }

        if (!Sum(previous.Md.X, next.Md.X, bias, out var x) || !Sum(previous.Md.Y, next.Md.Y, bias, out var y)) return false;
        next.Md.X = x;
        next.Md.Y = y;
        return true;
    }

    // A normal switch must drain earlier keys and buttons first. Use a
    // nonmergeable marker that the priority reset can still discard. This
    // local marker is never transmitted as a packet.
    internal bool QueueReleases() => Push(new DATA { Type = PackageType.HideMouse }, null, true);

    internal bool Push(DATA snapshot, byte[] inline = null) => Push(snapshot, inline, false);

    // Diagnostic traffic is best effort. Never fill the reliable queue with
    // pings or allow a dropped ping to disconnect a user.
    internal bool Probe(DATA packet) => Push(packet, null, false, true);

    private bool Push(DATA snapshot, byte[] inline, bool release, bool probe = false)
    {
        lock (entries)
        {
            if (stopped || (probe && count >= Math.Min(8, entries.Length / 4))) return false;
            int index = (first + count) % entries.Length;
            long now = Environment.TickCount64;
            if (count > 0 && inline != null)
            {
                int tail = (index + entries.Length - 1) % entries.Length;
                if (entries[tail].Inline != null)
                {
                    entries[tail] = new(snapshot, now, inline);
                    return true;
                }
            }
            if (count > 0 && Move(snapshot))
            {
                int tail = (index + entries.Length - 1) % entries.Length;
                if (Merge(entries[tail].Packet, snapshot))
                {
                    entries[tail] = new(snapshot, entries[tail].Queued, LabQueued: entries[tail].LabQueued);
                    DragLab.For(snapshot.Des)?.Combined();
                    Interlocked.Increment(ref combined);
                    return true;
                }
            }
            if (count == entries.Length) return false;
            entries[index] = new(snapshot, now, inline, Release: release,
                LabQueued: Move(snapshot) && DragLab.For(snapshot.Des) != null ? DragLabMetrics.Now : 0);
            count++;
            if (count == 1) Monitor.Pulse(entries);
            return true;
        }
    }

    private Entry? reset;

    // Reserve a priority slot independent of the bounded queue. Compact in
    // logical order so wraparound cannot overwrite an unread control frame.
    internal void CancelInput(DATA cancel)
    {
        lock (entries)
        {
            if (stopped) return;
            int kept = 0;
            for (int i = 0; i < count; ++i)
            {
                Entry item = entries[(first + i) % entries.Length];
                if (LiteLink.Barrier(item.Packet.Type) && item.Packet.Type != PackageType.ByeBye) continue;
                entries[(first + kept++) % entries.Length] = item;
            }
            for (int i = kept; i < count; ++i) entries[(first + i) % entries.Length] = default;
            count = kept;
            reset = new Entry(cancel?.Snapshot() ?? reset?.Packet, Environment.TickCount64, Reset: true);
            Monitor.Pulse(entries);
        }
    }

    internal bool Take(int wait, out Entry entry)
    {
        lock (entries)
        {
            if (!stopped && reset == null && count == 0 && wait > 0) Monitor.Wait(entries, wait);
            entry = default;
            if (!stopped && reset.HasValue)
            {
                entry = reset.Value;
                reset = null;
                return true;
            }
            if (stopped || count == 0) return false;
            entry = entries[first];
            entries[first] = default;
            first = (first + 1) % entries.Length;
            count--;
            return true;
        }
    }

    internal void Stop()
    {
        lock (entries)
        {
            stopped = true;
            reset = null;
            Array.Clear(entries);
            count = 0;
            Monitor.PulseAll(entries);
        }
    }
}

// A peer's duplicate window spans both directions of its TCP connection.
// Keep older control packets within the window, but never rewind input.
internal sealed class PacketWindow
{
    // Each side can select a different primary socket for the same peer.
    internal TransferProbes TransferSampler;
    internal readonly ClipboardClock Copies = new();
    // 1.1.1 can deliver a down event first on one connection and its up
    // first on the other. Deduplication and held state must have the same scope.
    internal readonly HeldInput Held = new();
    // Each PC can select a different primary socket for this peer.
    internal long UdpSent, UdpReceived;
    internal readonly MotionOrder Motion = new();
    internal EdgePush RelativePush;
    internal readonly PeerEdgeKeys EdgeKeys = new();
    internal readonly QueuePeaks DragDelivery = new();
    internal long DragCombined;
    internal MOUSEDATA? LastDragPosition;
    private readonly DATA[] acceptedDrag = new DATA[TcpDragReader.MaxBatch];

    // Called under Gate. Deliver the first move after a press normally.
    internal bool CanCombineDrag(object stream) =>
        LastDragPosition.HasValue && Held.OwnedBy(stream) && Held.LeftOnly && !Drag.Capturing;

    // Record every sequence number in the shared duplicate window, including
    // positions superseded in this burst. A duplicate must never replace a
    // usable position, even if it is the last frame in the batch.
    internal ReadOnlySpan<DATA> AcceptDrag(DATA first, ReadOnlySpan<DATA> following)
    {
        int count = 0;
        if (Accept(first.Id, true)) acceptedDrag[count++] = first;
        foreach (var move in following)
        {
            if (Accept(move.Id, true)) acceptedDrag[count++] = move;
        }
        int kept = TcpDragReader.KeepPath(LastDragPosition ?? first.Md, acceptedDrag.AsSpan(0, count));
        if (kept < count) Interlocked.Add(ref DragCombined, count - kept);
        return acceptedDrag.AsSpan(0, kept);
    }

    // Positive stamps are UDP, negative stamps are TCP, zero means no movement yet.
    internal long LastMotionSent, LastMotionReceived, DisabledPositions;
    internal readonly object Gate = new();
    internal readonly RemoteDrag Drag;
    internal PacketWindow() => Drag = new RemoteDrag(Gate);
    private readonly HashSet<int> seen = new();
    private int newest;
    private int? lastInput;
    internal bool Accept(int id, bool ordered)
    {
        lock (seen)
        {
            int distance = unchecked(id - newest);
            if (seen.Count > 0 && distance <= -4096) return false;
            if (ordered && lastInput.HasValue && unchecked(id - lastInput.Value) <= 0) return false;
            if (!seen.Add(id)) return false;
            if (seen.Count == 1 || distance > 0) newest = id;
            if (ordered) lastInput = id;
            if (seen.Count >= 4608) seen.RemoveWhere(n => unchecked(n - newest) <= -4096);
            return true;
        }
    }
}
