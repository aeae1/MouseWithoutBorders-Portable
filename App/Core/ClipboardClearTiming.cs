// Licensed under the MIT license.
using System;

namespace MouseWithoutBorders.Core;

// Elapsed durations only. Each subtraction uses a single PC's monotonic
// clock. The receiver's two durations are contained in the round trip.
internal static class ClipboardClearTiming
{
    private const int MaxUs = 120_000_000;
    private const int Bits = 27;
    private const int Mask = (1 << Bits) - 1;

    internal static double Elapsed(double start, double end) =>
        start >= 0 && end >= start && double.IsFinite(end) ? end - start : -1;

    // Use the existing test Empty reply. The upper four usable bits hold
    // attempts (one through eight). Zero means no measurement was supplied.
    internal static (int Dispatch, int Attempt) Response(double received, double first, double done, int retries)
    {
        double dispatch = Elapsed(received, first), attempt = Elapsed(first, done);
        if ((uint)retries > 7 || dispatch < 0 || attempt < 0 || dispatch + attempt > MaxUs / 1000) return default;
        return (ClipboardProtocol.Micros(dispatch), ((retries + 1) << Bits) | ClipboardProtocol.Micros(attempt));
    }

    internal static ClipboardTrial Record(ClipboardTrial row, double start, double queued, double sent, double ack,
        int dispatch, int attempt)
    {
        int retries = (attempt >> Bits) - 1;
        int duration = attempt & Mask;
        bool receiver = (uint)dispatch <= MaxUs && (uint)retries <= 7 && duration <= MaxUs - dispatch;
        bool posted = queued >= start && queued <= ack;
        bool transmitted = posted && sent >= queued && sent <= ack;
        return row with
        {
            EmptyMs = Elapsed(start, ack),
            ClearQueuedMs = posted ? queued - start : -1,
            ClearQueueMs = transmitted ? sent - queued : -1,
            ClearRoundTripMs = transmitted ? ack - sent : -1,
            ClearDispatchMs = receiver ? ClipboardMeasurements.Ms(dispatch) : -1,
            ClearAttemptMs = receiver ? ClipboardMeasurements.Ms(duration) : -1,
            ClearRetries = receiver ? retries : -1,
        };
    }

    // Validate sender and receiver groups independently. Three rounded
    // intervals can differ from their rounded sum by up to two microseconds.
    internal static bool Valid(int[] a)
    {
        int empty = a[9], posted = a[42], queue = a[43], dispatch = a[44], attempt = a[45], trip = a[46], retries = a[47];
        if (posted > empty || (queue < 0) != (trip < 0) ||
            (queue >= 0 && (posted < 0 || Math.Abs((long)posted + queue + trip - empty) > 2))) return false;
        if (retries == -1) return dispatch == -1 && attempt == -1;
        return empty >= 0 && (uint)retries <= 7 && dispatch >= 0 && attempt >= 0 && (long)dispatch + attempt <= MaxUs;
    }
}
