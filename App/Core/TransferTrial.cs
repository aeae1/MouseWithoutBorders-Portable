// Licensed under the MIT license.
namespace MouseWithoutBorders.Core;

// All durations in ms except Seconds. Round trips use a single local clock.
// A negative timing indicates no usable measurement.
internal sealed record TransferLatency
{
    public int Sent, Replies, Missed, UdpSent, UdpReplies, UdpMissed;
    public double Median = -1, P95 = -1, P99 = -1, Max = -1, Jitter = -1, QueuePeak = -1;
    public double UdpMedian = -1, UdpP95 = -1, UdpMax = -1;
}

internal sealed record TransferTrial
{
    public int Step, Pass, Chunks, ChunkKiB;
    public string Direction, Mode;
    public double Target, Seconds, Rate, WaitMs, SendMs, AckMs, HashMs, WriteMs, FlushMs;
    public double EndRate, LowRate, HighRate;
    public int Cuts, Raises;
    public int Gap4, Gap12, Gap30, Gap100;
    public int Blind, TcpPressure, QueuePressure, UdpPressure;
    public long Bytes, Mouse;
    public TransferLatency Latency = new();
    public bool HighResolution;
    public int Emergency, Switches;
    public double RequestedMs, ActiveMs, ReactMs = -1;
    public long ActiveBytes;
    public TransferLatency Active = new(), Onset = new();
}

internal sealed record TransferView(bool Running, bool CanStart, bool Full, bool Initiator,
    string Partner, string Status, int Done, int Total, TransferTrial[] Rows)
{
    public bool Succeeded;
    public TransferAdapter AdapterA, AdapterB, EndA, EndB;
}
