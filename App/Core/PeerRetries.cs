// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;

namespace MouseWithoutBorders.Core;

// Retry only a previously authenticated peer after losing its last connection.
// Use the existing desktop timer. Never rebuild the hub or reset healthy peers.
internal sealed class PeerRetries
{
    private readonly Dictionary<string, (long Due, int Attempts)> missing = new(StringComparer.OrdinalIgnoreCase);

    internal void Lost(string name, long now)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (missing) missing.TryAdd(name, (now + 1000 + Random.Shared.Next(500), 0));
    }

    internal void Forget(string name)
    {
        if (name == null) return;
        lock (missing) missing.Remove(name);
    }

    internal string[] Due(long now, Predicate<string> canStart = null)
    {
        string[] due;
        lock (missing)
        {
            if (missing.Count == 0) return Array.Empty<string>();
            due = missing.Where(e => e.Value.Due <= now).Select(e => e.Key).ToArray();
        }

        // Never take the socket lock while holding the retry lock. A peer can
        // reconnect (and even disconnect again) while we check its sockets.
        return Array.FindAll(due, name =>
        {
            if (canStart != null && !canStart(name)) return false;
            lock (missing)
            {
                if (!missing.TryGetValue(name, out var state) || state.Due > now) return false;
                int attempt = state.Attempts + 1;
                if (attempt >= 8) missing.Remove(name);
                else missing[name] = (now + Math.Min(60000, 1000 << attempt) + Random.Shared.Next(500), attempt);
                return true;
            }
        });
    }
}
