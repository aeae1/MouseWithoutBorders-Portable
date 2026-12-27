// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace MouseWithoutBorders.Core;

internal static partial class DurableTransfers
{
    // The caller has checked the receiver's saved prefix and positioned the source.
    // Each write consumes the buffer synchronously. Only end offsets stay in flight.
    // A retry negotiates a fresh window and rechecks the receiver's actual file.
    internal static bool SendChunks(TransferJob job, Stream source, Stream output, Stream input,
        long offset, bool pipeline, CancellationToken token, Action policy = null)
    {
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (policy == null) CheckPolicy(true);
            else policy();
        }

        int window = pipeline ? 2 : 1;
        var pending = new Queue<long>(window);
        long sent = offset, startedAt = offset;
        var clock = Stopwatch.StartNew();
        using var pacing = new TransferPacing.FileSender(job.Peer);
        using var payload = new TransferBuffer(job.Length - offset);
        while (sent < job.Length || pending.Count != 0)
        {
            while (pending.Count < window && sent < job.Length)
            {
                Check();
                int size = (int)Math.Min(payload.Capacity, job.Length - sent);
                var bytes = payload.Bytes.AsSpan(0, size);
                source.ReadExactly(bytes);
                string digest = Convert.ToHexString(SHA256.HashData(bytes));
                token.ThrowIfCancellationRequested();
                TransferWire.Write(output, new TransferMessage
                {
                    Op = "Chunk", Id = job.Id, Offset = sent, Size = size, Hash = digest,
                });
                pacing.Write(output, bytes, token);
                FileTransferEngine.WritePadding(output, size);
                sent += size;
                pending.Enqueue(sent);
            }

            Check();
            var reply = ReadReply(input);
            token.ThrowIfCancellationRequested();
            // Completion is valid at Begin (lost receipt) or after Finish, never here.
            if (reply.State == "Completed" || reply.Protocol != 2)
                throw new InvalidDataException("The other PC sent an unexpected reply before the file was complete. Retry the transfer.");
            if (HandleState(job, reply)) return false;
            RequireOk(reply);
            long confirmed = pending.Dequeue();
            if (reply.Offset != confirmed)
                throw new InvalidDataException("The PCs disagree about how much was saved. Retry to check the saved copy.");
            lock (Sync)
            {
                token.ThrowIfCancellationRequested();
                if (job.Terminal || job.State == "Paused") return false;
                job.Bytes = confirmed;
                job.Updated = DateTime.UtcNow;
                SaveProgress();
            }
            double elapsed = clock.Elapsed.TotalSeconds;
            if (elapsed >= 0.5)
            {
                double speed = (confirmed - startedAt) / elapsed;
                job.Speed = job.Speed == 0 ? speed : job.Speed * 0.65 + speed * 0.35;
                clock.Restart();
                startedAt = confirmed;
            }
        }
        return true;
    }
}
