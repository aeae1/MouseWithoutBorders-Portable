// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json;

namespace MouseWithoutBorders.Core;

// Runs over one authenticated DurableFiles connection. Only the local plan
// selects a role, mode and size. The receiver never accepts a destination,
// filename or repeat count. All results sent back are counters and timings.
internal sealed class TransferSweepStream(Stream input, Stream output, bool initiator, CancellationToken token,
    Action begin, Action end, Func<int, TransferLatency> snapshot, Func<int> currentGap,
    Action<TransferPhase> progress, Action<TransferTrial> save)
{
    private static double Now => ProbeHistory.Clock;
    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("The two test windows disagreed on a step or its data.");
    }

    private void Put(TransferPhase p, string op, long offset = 0, string stats = null, string hash = null)
    {
        token.ThrowIfCancellationRequested();
        TransferWire.Write(output, new TransferMessage
        {
            Op = op, Offer = p.Step, Offset = offset, Action = stats, Hash = hash,
            Size = op == "Block" ? p.Chunk : 0,
        });
    }

    private TransferMessage Read(TransferPhase p, long offset, string op, string alternative = null)
    {
        token.ThrowIfCancellationRequested();
        var m = TransferWire.Read(input);
        Require(m.Protocol == 2 && m.Offer == p.Step && m.Offset == offset &&
            (m.Op == op || (alternative != null && m.Op == alternative)) &&
            m.Size == (m.Op == "Block" ? p.Chunk : 0));
        return m;
    }

    private static T Stats<T>(TransferMessage m) where T : class
    {
        Require(m.Action is { Length: > 0 and < 8192 });
        return JsonConvert.DeserializeObject<T>(m.Action, new JsonSerializerSettings
        {
            MaxDepth = 4, TypeNameHandling = TypeNameHandling.None, MissingMemberHandling = MissingMemberHandling.Error,
        }) ?? throw new InvalidDataException("Missing timing record.");
    }

    internal void Run(TransferPhase[] plan)
    {
        byte[] buffer = new byte[TransferWire.Chunk];
        RandomNumberGenerator.Fill(buffer);
        TransferLatency idle = null;
        foreach (var phase in plan)
        {
            token.ThrowIfCancellationRequested();
            progress(phase);
            // Both ends synchronize AFTER changing roles or cleaning up the
            // scratch file. Drain the preceding stage before starting probes.
            bool sending = phase.Forward == initiator;
            TransferTrial row;
            if (sending)
            {
                TrialPacer.Pause(300, token);
                Put(phase, "Stage");
                Read(phase, 0, "Ready");
                row = Send(phase, buffer, idle);
            }
            else row = Receive(phase, buffer);
            if (phase.Mode == "Idle") idle = row.Latency;
            save(row);
        }
    }

    private sealed class SinkTime
    {
        public double HashMs, WriteMs, FlushMs;
    }

    private static bool TimeValid(double ms) => double.IsFinite(ms) && ms is >= 0 and <= 1_200_000;

    private TransferTrial Send(TransferPhase p, byte[] buffer, TransferLatency idle)
    {
        var throttle = new TrialPacer();
        var governor = p.Mode == "Adaptive" ? new TrialGovernor(idle) : null;
        long offset = 0, mouse = LinkMetrics.Mouse;
        double wait = 0, send = 0, ack = 0, hashing = 0;
        int gap4 = 0, gap12 = 0, gap30 = 0, gap100 = 0;
        begin();
        double start = Now, check = start + 600;
        try
        {
            if (p.Mode == "Idle") TrialPacer.Pause(p.DurationMs, token);
            while (offset < p.Limit && (offset == 0 || Now - start < p.DurationMs))
            {
                token.ThrowIfCancellationRequested();
                var data = buffer.AsSpan(0, p.Chunk);
                BinaryPrimitives.WriteInt64LittleEndian(data, offset);
                BinaryPrimitives.WriteInt32LittleEndian(data[8..], p.Step);
                double t = Now;
                var digest = Convert.ToHexString(SHA256.HashData(data));
                hashing += Now - t;
                double sentAt = Now, oldWait = wait;
                Put(p, "Block", offset, hash: digest);
                while (!data.IsEmpty)
                {
                    int count = Math.Min(TrialPacer.Slice, data.Length);
                    if (governor != null && Now >= check)
                    {
                        governor.Observe(snapshot(600));
                        check = Now + 600;
                    }
                    t = Now;
                    int gap = p.Mode == "1.2.8" ? currentGap() : 0;
                    switch (gap)
                    {
                        case 4: gap4++; break;
                        case 12: gap12++; break;
                        case 30: gap30++; break;
                        case 100: gap100++; break;
                    }
                    throttle.Wait(p.Mode, governor?.Rate ?? p.Target, count, gap, token);
                    wait += Now - t;
                    output.Write(data[..count]);
                    data = data[count..];
                }
                FileTransferEngine.WritePadding(output, p.Chunk);
                send += Math.Max(0, Now - sentAt - (wait - oldWait));
                t = Now;
                offset += p.Chunk;
                Read(p, offset, "Stored");
                ack += Now - t;
            }
        }
        finally { end(); }
        double seconds = Math.Max(0.000001, (Now - start) / 1000);
        long events = Math.Max(0, LinkMetrics.Mouse - mouse);
        Put(p, "End", offset);
        var disk = Stats<SinkTime>(Read(p, offset, "Totals"));
        Require(TimeValid(disk.HashMs) && TimeValid(disk.WriteMs) && TimeValid(disk.FlushMs));
        TrialPacer.Pause(260, token);
        var row = new TransferTrial
        {
            Step = p.Step, Pass = p.Pass, Direction = p.Direction, Mode = p.Mode, Target = p.Target,
            ChunkKiB = p.Chunk / 1024, Chunks = (int)(offset / p.Chunk), Bytes = offset, Seconds = seconds,
            Rate = offset / (double)TransferPhase.MiB / seconds, Mouse = events,
            WaitMs = wait, SendMs = send, AckMs = ack, HashMs = hashing + disk.HashMs,
            WriteMs = disk.WriteMs, FlushMs = disk.FlushMs, Latency = snapshot(0),
            Cuts = governor?.Cuts ?? 0, Raises = governor?.Raises ?? 0, LowRate = governor?.Low ?? 0,
            HighRate = governor?.High ?? 0, EndRate = governor?.Rate ?? 0,
            Gap4 = gap4, Gap12 = gap12, Gap30 = gap30, Gap100 = gap100,
            Blind = governor?.Blind ?? 0, TcpPressure = governor?.TcpPressure ?? 0,
            QueuePressure = governor?.QueuePressure ?? 0, UdpPressure = governor?.UdpPressure ?? 0,
        };
        Put(p, "Row", offset, JsonConvert.SerializeObject(row));
        Read(p, offset, "Recorded");
        return row;
    }

    // The only disk output. Rewind and reuse the same 4 MiB slot, opened
    // exclusively and with OS deletion on close. No test folder or journal.
    internal static FileStream Scratch() => new(Path.Combine(Path.GetTempPath(), "mwb-" + Guid.NewGuid().ToString("N") + ".tmp"),
        FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);

    private TransferTrial Receive(TransferPhase p, byte[] buffer)
    {
        Read(p, 0, "Stage");
        var totals = new SinkTime();
        long offset = 0;
        using (var scratch = p.Mode == "Disk" ? Scratch() : null)
        {
            Put(p, "Ready");
            while (true)
            {
                var message = Read(p, offset, "Block", "End");
                if (message.Op == "End") break;
                Require(offset + p.Chunk <= p.Limit && message.Hash?.Length == 64);
                var data = buffer.AsSpan(0, p.Chunk);
                input.ReadExactly(data);
                FileTransferEngine.ReadPadding(input, p.Chunk);
                token.ThrowIfCancellationRequested();
                double t = Now;
                Require(BinaryPrimitives.ReadInt64LittleEndian(data) == offset &&
                    BinaryPrimitives.ReadInt32LittleEndian(data[8..]) == p.Step &&
                    Convert.ToHexString(SHA256.HashData(data)) == message.Hash);
                totals.HashMs += Now - t;
                if (scratch != null)
                {
                    t = Now;
                    scratch.Position = 0;
                    scratch.Write(data);
                    totals.WriteMs += Now - t;
                    t = Now;
                    scratch.Flush(true);
                    totals.FlushMs += Now - t;
                }
                offset += p.Chunk;
                Put(p, "Stored", offset);
            }
        }
        Require((offset == 0) == (p.Mode == "Idle"));
        Put(p, "Totals", offset, JsonConvert.SerializeObject(totals));
        var row = Stats<TransferTrial>(Read(p, offset, "Row"));
        Require(Matches(p, row, offset));
        Put(p, "Recorded", offset);
        return row;
    }

    internal static bool Matches(TransferPhase p, TransferTrial row, long offset)
    {
        static bool Counts(int sent, int replies, int missed) => sent is >= 0 and <= 100000 && replies >= 0 &&
            missed >= 0 && (long)replies + missed == sent;
        static bool Reading(double n) => n == -1 || TimeValid(n);
        if (row?.Latency is not { } l || row.Step != p.Step || row.Direction != p.Direction ||
            row.Pass != p.Pass || row.Mode != p.Mode || row.Target != p.Target || row.Bytes != offset ||
            offset < 0 || offset > p.Limit || offset % p.Chunk != 0 || row.Chunks != offset / p.Chunk ||
            row.ChunkKiB != p.Chunk / 1024 || row.Seconds is <= 0 or > 1200 || !double.IsFinite(row.Seconds) ||
            !TimeValid(row.Rate) || Math.Abs(row.Rate - offset / (double)TransferPhase.MiB / row.Seconds) > 0.001)
            return false;
        int windows = p.Mode == "Adaptive" ? 2000 : 0;
        if (row.Gap4 < 0 || row.Gap12 < 0 || row.Gap30 < 0 || row.Gap100 < 0 ||
            (long)row.Gap4 + row.Gap12 + row.Gap30 + row.Gap100 != (p.Mode == "1.2.8" ? offset / TrialPacer.Slice : 0) ||
            row.Blind < 0 || row.Blind > windows || row.TcpPressure < 0 || row.TcpPressure > windows ||
            row.QueuePressure < 0 || row.QueuePressure > windows || row.UdpPressure < 0 || row.UdpPressure > windows) return false;
        return Counts(l.Sent, l.Replies, l.Missed) && Counts(l.UdpSent, l.UdpReplies, l.UdpMissed) &&
            Reading(l.Median) && Reading(l.P95) && Reading(l.P99) && Reading(l.Max) && Reading(l.Jitter) &&
            Reading(l.QueuePeak) && Reading(l.UdpMedian) && Reading(l.UdpP95) && Reading(l.UdpMax) &&
            TimeValid(row.WaitMs) && TimeValid(row.SendMs) && TimeValid(row.AckMs) && TimeValid(row.HashMs) &&
            TimeValid(row.WriteMs) && TimeValid(row.FlushMs) && TimeValid(row.EndRate) && TimeValid(row.LowRate) &&
            TimeValid(row.HighRate) && row.Cuts is >= 0 and <= 10000 && row.Raises is >= 0 and <= 10000 && row.Mouse >= 0;
    }
}
