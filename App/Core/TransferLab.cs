// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using Newtonsoft.Json;
using System.Threading;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Discovery rides the existing input channel. Opening the tester on BOTH
// endpoints grants a short-lived invitation to run one of two fixed plans.
// Only the experiment owns its cancellation token.
internal static class TransferLab
{
    internal const string HelloOp = "TransferSweep2";
    private const int Hello = 0x46540201;
    private static readonly object Gate = new();
    private static readonly List<TransferTrial> Rows = new();
    private static System.Threading.Timer timer;
    private static int nonce, other, echo, total;
    private static long lastSeen;
    private static LiteLink advertised;
    private static TransferAdapter firstA, firstB, endA, endB;
    private static Run active;
    private static bool full, starter, succeeded;
    private static string status = "", lastName = "";

    private sealed record Run(LiteLink Link, int Id, int Local, int Remote, bool Starter, bool Full)
    {
        internal readonly CancellationTokenSource Limit = new(TimeSpan.FromMinutes(24));
        internal readonly TransferPhase[] Plan = TransferPhase.Plan(Full);
    }

    private static int NewId() => System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue);
    private static void ResetPeer()
    {
        advertised = null;
        nonce = NewId();
        other = echo = 0;
    }

    internal static void Attach()
    {
        lock (Gate)
        {
            if (timer != null) return;
            ResetPeer();
            timer = new System.Threading.Timer(Tick, null, 0, 600);
        }
    }

    internal static void Detach()
    {
        lock (Gate)
        {
            timer?.Dispose();
            timer = null;
            ResetPeer();
            Cancel(active, "Test window closed.");
        }
    }

    private static LiteLink Available(out string reason)
    {
        reason = "";
        if (Common.Sk?.Hub.Active is not { Length: 1 } links || !links[0].Alive || !links[0].Lite) return null;
        if (!Clipboard.CanShare || !Clipboard.CanReceive || !Setting.Values.TransferFile)
            reason = "Both PCs need two-way clipboard and file sharing.";
        else if (ClipboardRun.Active || DurableTransfers.Jobs.Any(j => j.Running || j.State == "Transferring"))
            reason = "Waiting for regular transfers or clipboard tests to finish.";
        return reason.Length == 0 ? links[0] : null;
    }

    // No settings, socket writes or UI work on the input reader.
    internal static bool Control(LiteLink link, MOUSEDATA data)
    {
        if (data.dwFlags != Hello) return false;
        lock (Gate)
        {
            if (timer != null && active == null && data.X > 0)
            {
                advertised = link;
                other = data.X;
                echo = data.Y;
                lastSeen = Environment.TickCount64;
            }
        }
        return true;
    }

    private static bool Fresh(LiteLink link) => timer != null && active == null && link != null &&
        advertised != null && link.Peer == advertised.Peer && link.Received == advertised.Received &&
        other > 0 && Environment.TickCount64 - lastSeen <= 3500;

    private static void Tick(object unused)
    {
        try
        {
            var link = Available(out var reason);
            int mine, theirs;
            lock (Gate)
            {
                if (timer == null) return;
                if (active != null)
                {
                    if (active.Link != link || !active.Link.Alive)
                        Cancel(active, reason.Length > 0 ? reason : "The input connection changed.");
                    return;
                }
                if (link == null) return;
                mine = nonce;
                theirs = Fresh(link) ? other : 0;
            }
            link.PostProbe(Hello, mine, theirs);
        }
        catch (Exception)
        {
            lock (Gate) Cancel(active, "The connection is unavailable.");
        }
    }

    internal static TransferView View()
    {
        var link = Available(out var reason);
        lock (Gate)
        {
            bool ready = Fresh(link) && echo == nonce;
            string name = active?.Link.ConnectedName ?? (ready ? link.ConnectedName : total > 0 ? lastName : "");
            string message = active == null && reason.Length > 0 ? reason : status;
            return new(active != null, ready, full, starter, name, message, Rows.Count, total, Rows.ToArray())
                { Succeeded = succeeded, AdapterA = firstA, AdapterB = firstB, EndA = endA, EndB = endB };
        }
    }

    private static Run Claim(LiteLink link, bool initiator, bool runFull, int id)
    {
        active = new(link, id, nonce, other, initiator, runFull);
        starter = initiator;
        full = runFull;
        succeeded = false;
        lastName = link.ConnectedName;
        status = "Connecting the two test windows…";
        total = active.Plan.Length;
        Rows.Clear();
        firstA = firstB = endA = endB = null;
        return active;
    }

    internal static void Start(bool full)
    {
        var link = Available(out _);
        Run run;
        lock (Gate)
        {
            if (!Fresh(link) || echo != nonce) return;
            run = Claim(link, true, full, NewId());
        }
        _ = Task.Run(() => Execute(run, () =>
        {
            using var c = new DurableTransfers.Connection(link.ConnectedName, run.Limit.Token);
            TransferWire.Write(c.Output, new TransferMessage
            {
                Op = HelloOp, Offer = run.Remote, Id = run.Local.ToString(CultureInfo.InvariantCulture),
                Offset = run.Id, Action = run.Full ? "Full" : "Quick",
            });
            var ok = TransferWire.Read(c.Input);
            if (ok.Protocol != 2 || ok.Op != "TestAccepted" || ok.Offset != run.Id)
                throw new InvalidDataException("Peer unavailable");
            using var probes = new TransferProbes(link, run.Id);
            Sweep(run, probes, c.Input, c.Output, c.Local);
        }));
    }

    internal static bool Valid(TransferMessage m, int local, int remote) =>
        local > 0 && remote > 0 && m is { Op: HelloOp, Protocol: 2, Action: "Full" or "Quick",
            Offset: > 0 and < int.MaxValue } && m.Offer == local && m.Id == remote.ToString(CultureInfo.InvariantCulture);

    internal static void Accept(string peer, TransferMessage hello, Stream input, Stream output, FileTransferSession session, EndPoint local = null)
    {
        var link = Available(out _);
        Run run = null;
        lock (Gate)
        {
            if (Fresh(link) && string.Equals(peer, link.ConnectedName, StringComparison.OrdinalIgnoreCase)
                && Valid(hello, nonce, other))
                run = Claim(link, false, hello.Action == "Full", (int)hello.Offset);
        }
        if (run == null)
        {
            TransferWire.Write(output, new TransferMessage { Op = "Denied" });
            return;
        }
        Execute(run, () =>
        {
            using var interrupt = run.Limit.Token.Register(session.Cancel);
            using var probes = new TransferProbes(link, run.Id);
            TransferWire.Write(output, new TransferMessage { Op = "TestAccepted", Offset = run.Id });
            Sweep(run, probes, input, output, local);
        });
    }

    // Exchange only the sanitized description of the actual data socket's NIC.
    // Both snapshots occur outside timed phases, including network enumeration.
    internal static TransferAdapter ExchangeAdapter(Stream input, Stream output, TransferAdapter info, bool ending)
    {
        string op = ending ? "AdapterEnd" : "AdapterStart";
        TransferWire.Write(output, new TransferMessage { Op = op, Action = JsonConvert.SerializeObject(info) });
        var m = TransferWire.Read(input);
        if (m.Protocol != 2 || m.Op != op || m.Action is not { Length: > 0 and <= 1024 })
            throw new InvalidDataException("Invalid adapter response.");
        var result = JsonConvert.DeserializeObject<TransferAdapter>(m.Action, new JsonSerializerSettings
        {
            MaxDepth = 2, TypeNameHandling = TypeNameHandling.None, MissingMemberHandling = MissingMemberHandling.Error,
        });
        if (result?.Valid() != true) throw new InvalidDataException("Unsupported adapter response.");
        return result;
    }

    private static void Sweep(Run run, TransferProbes probes, Stream input, Stream output, EndPoint local)
    {
        var link = run.Link;
        void Inspect(bool ending)
        {
            var own = TransferAdapter.Capture(local);
            var peer = ExchangeAdapter(input, output, own, ending);
            var a = run.Starter ? own : peer;
            var b = run.Starter ? peer : own;
            lock (Gate)
            {
                if (ending) { endA = a; endB = b; }
                else { firstA = a; firstB = b; }
            }
        }
        Inspect(false);
        new TransferSweepStream(input, output, run.Starter, run.Limit.Token,
            probes.Begin, probes.End, probes.Snapshot, () => TransferPacing.Gap(true, link.Rtt, link.Jitter, link.Delay),
            p =>
            {
                if (Available(out _) != link) throw new OperationCanceledException();
                string label = p.Mode == "Fixed" ? $"{p.Target} MiB/s" : p.Mode;
                lock (Gate) if (!run.Limit.IsCancellationRequested)
                    status = $"Stage {p.Step} of {run.Plan.Length} · Pass {p.Pass} · {p.Direction} · {label}";
            },
            row => { lock (Gate) Rows.Add(row); }, probes).Run(run.Plan);
        Inspect(true);
    }

    private static void Execute(Run run, Action action)
    {
        bool finished = false;
        string result = "Complete. Use Copy results on either PC.";
        try { action(); finished = true; }
        catch (InvalidDataException) { result = "Peer declined or test data did not match. Check both builds and retry."; }
        catch (OperationCanceledException) { result = "Test stopped. Check sharing, connection and regular transfers."; }
        catch (Exception e) { result = $"Test interrupted ({e.GetType().Name}). Check both PCs. Partial results kept."; }
        finally
        {
            lock (Gate)
            {
                // The last row arrives before the final adapter exchange can fail or be cancelled.
                bool cancelled = run.Limit.IsCancellationRequested;
                succeeded = finished && !cancelled;
                if (!cancelled) status = result;
                else if (!status.StartsWith("Stopped", StringComparison.Ordinal)) status = "Stopped at the test time limit.";
                active = null;
                ResetPeer();
            }
            run.Limit.Dispose();
        }
    }

    private static void Cancel(Run run, string reason)
    {
        if (run == null || run.Limit.IsCancellationRequested) return;
        status = "Stopped. " + reason + " Partial results kept.";
        _ = run.Limit.CancelAsync();
    }

    internal static void Stop()
    {
        lock (Gate) Cancel(active, "Test cancelled.");
    }

    internal static void NotifyActivity()
    {
        lock (Gate) Cancel(active, "A regular transfer or clipboard test started.");
    }
}
