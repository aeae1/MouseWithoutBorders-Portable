// Licensed under the MIT license.
using System;
using System.Collections.Generic;

namespace MouseWithoutBorders.Core;

// UI thread only. Bound both the rate and memory use when several routes retry.
internal sealed class NotificationGate
{
    private readonly Queue<(string Text, long At)> recent = new();
    private long? last;
    internal bool Allow(bool enabled, string text, long now)
    {
        if (!enabled || string.IsNullOrWhiteSpace(text) || (last.HasValue && now - last.Value < 5000))
            return false;
        while (recent.TryPeek(out var old) && now - old.At >= 60000) recent.Dequeue();
        foreach (var shown in recent)
            if (string.Equals(shown.Text, text, StringComparison.Ordinal)) return false;
        recent.Enqueue((text, now));
        last = now;
        return true;
    }
}
