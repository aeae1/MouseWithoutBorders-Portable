// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;

namespace MouseWithoutBorders.Core;

// A short, process-local history survives a reconnect or closing Settings.
// Keep only PC names and fixed descriptions, never raw packets or exceptions.
internal sealed class ConnectionActivity
{
    internal static readonly ConnectionActivity Current = new();
    internal const int Capacity = 50;
    internal const string Connected = "Connected";
    internal const string Disconnected = "Disconnected";
    internal const string KeyMismatch = "Security keys do not match";
    private readonly List<Entry> recent = new(Capacity);
    // Share immutable entries with Mini Log. A burst of retries must never
    // evict a connection or disconnection from the Network tab.
    private readonly List<Entry> transitions = new(Capacity);

    internal sealed record Entry(DateTime Time, string Name, string Message, int Count)
    {
        internal string Description => Count == 1 ? Message : $"{Message} (×{Count:N0})";
    }

    internal Entry[] Snapshot()
    {
        lock (recent) return recent.ToArray();
    }

    internal Entry[] Transitions()
    {
        lock (recent) return transitions.ToArray();
    }

    // The hub publishes one route per PC. A standby becoming primary should
    // never look like losing and reconnecting the same PC. Do not recheck the
    // old link's Alive property here, it can already have been stopped.
    internal void RoutesChanged(LiteLink[] before, LiteLink[] after, bool closing)
    {
        foreach (var old in before)
            if (!after.Any(l => l.Peer == old.Peer))
                Record(old.ConnectedName, closing ? Disconnected : "Connection lost", transition: Disconnected);
        foreach (var link in after)
            if (!before.Any(l => l.Peer == link.Peer))
                Record(link.ConnectedName, Connected, transition: Connected);
    }

    internal bool Failure(LiteLink[] active, string name, string message)
    {
        // A slow parallel address lookup or connect may finish after a
        // different address (or the incoming direction) has already worked.
        if (active.Any(l => l.Alive &&
            (string.Equals(l.ConnectedName, name, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))) return false;
        Record(name, message);
        return true;
    }

    internal void Record(string name, string message) => Record(name, message, transition: null);

    private void Record(string name, string message, string transition)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name == "$*NotUsed*$" || name.Any(char.IsControl)) return;
        lock (recent)
        {
            // Interleaved retries by different PCs should still coalesce.
            // A change of state for this PC always starts a new entry.
            int index = recent.FindIndex(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            int count = 1;
            if (transition == null && index >= 0 && recent[index].Message == message)
            {
                count += recent[index].Count;
                recent.RemoveAt(index);
            }
            if (recent.Count == Capacity) recent.RemoveAt(Capacity - 1);
            var entry = new Entry(DateTime.Now, name, message, count);
            recent.Insert(0, entry);
            if (transition == null) return;
            if (transitions.Count == Capacity) transitions.RemoveAt(Capacity - 1);
            transitions.Insert(0, transition == message ? entry : entry with { Message = transition });
        }
    }
}
