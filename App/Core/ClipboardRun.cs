// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Forms;
using Step = MouseWithoutBorders.Core.ClipboardBattery.Step;
using Timer = System.Windows.Forms.Timer;

namespace MouseWithoutBorders.Core;

// No listeners or new ports. Both testers must be open, with exactly one
// peer, sharing enabled, and the same recipe version on both endpoints.
// Hi packets use the existing authenticated input connection. The input
// reader only dispatches to the form, never waits on clipboard work.
internal static class ClipboardRun
{
    // The timing record includes the observed helper path and prior size.
    // Do not pair with an interim build that exchanges fewer result words.
    internal const int Hello = 0x43540880, Request = Hello + 1, Accept = Hello + 2,
        Config = Hello + 3, Go = Hello + 4, Cue = Hello + 5, Armed = Hello + 6,
        Verified = Hello + 7, Ack = Hello + 8, Stop = Hello + 9, Final = Hello + 10, Skip = Hello + 11,
        Row = Hello + 16, Simulation = Row + ClipboardMeasurements.Count / 2, Last = Simulation + 47;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);
    private static int ImageObjectCount()
    {
        using var process = Process.GetCurrentProcess();
        uint count = GetGuiResources(process.Handle, 0);
        return count is > 0 and <= 65535 ? (int)count : -1;
    }

    private static volatile Control window;
    private static Timer clock;
    private static int nonce, partnerNonce;
    private static LiteLink partner;
    private static double seen, sent;
    private static Session session;
    // The helper can read this on an IPC thread. Only the current, locally
    // authorized synthetic sequence may opt into the two-call comparison.
    private static volatile bool splitCapture;
    internal static bool SplitCapture => splitCapture;
    internal static string Role { get; private set; } = "";
    internal static string StopDetail { get; private set; } = "";
    private sealed record Checkpoint(int Seed, int Kind, int Next, bool Starter, ID Peer, int OtherNonce,
        ClipboardAutosave Log);
    private static Checkpoint checkpoint;
    internal static bool CanResume => !Active && Connected && checkpoint is { Starter: true } saved &&
        saved.Peer == partner.Peer && saved.OtherNonce == partnerNonce;

    internal static void Resume()
    {
        if (!CanResume) return;
        var saved = checkpoint;
        var plan = ClipboardPlan.Decode(saved.Kind, 0, 0);
        if (plan?.Checkpointed == true)
            Launch(new Session(Random.Shared.Next(1, int.MaxValue), partner, plan, saved));
    }

    private enum Stage { Pairing, Arm, Generate, Capture, Send, Receive, Verify, Results, Confirm, Simulate, Backup, Acknowledged }
    private static string StopText(int step, int code, int stage) =>
        stage == (int)Stage.Acknowledged && code == ClipboardIssue.Changed
            ? $"Step {Math.Clamp(step, 0, ClipboardTrial.Capacity)} · Peer wrote the sample. Sender clipboard changed before verification."
            : $"Step {Math.Clamp(step, 0, ClipboardTrial.Capacity)} · {(Stage)Math.Clamp(stage, 0, (int)Stage.Acknowledged)} · " +
        (ClipboardIssue.Label(code) is { Length: > 0 } label ? label : "Stopped");
    internal static bool Active => session != null;
    internal static int Progress { get; private set; }
    internal static int Maximum { get; private set; }
    internal static string Status { get; private set; } = "";
    internal static string Partner => Connected ? partner.ConnectedName : null;
    private static bool Connected => partnerNonce > 0 && ProbeHistory.Clock - seen < 12000 &&
        partner is { AcceptsCopies: true } && partner == OnlyPeer();

    private static LiteLink OnlyPeer()
    {
        if (!Clipboard.CanShare || !Clipboard.CanReceive) return null;
        var peers = Clipboard.Targets();
        return peers.Length == 1 && peers[0].AcceptsCopies ? peers[0] : null;
    }

    internal static void Attach(Control owner)
    {
        if (window == owner) return;
        if (window != null) Detach(window);
        window = owner;
        nonce = Random.Shared.Next(1, int.MaxValue);
        sent = -10000;
        Clear();
        clock = new Timer { Interval = 300 };
        clock.Tick += (_, _) => Tick();
        clock.Start();
        Tick();
    }

    private static void Tick()
    {
        double now = ProbeHistory.Clock;
        var peer = OnlyPeer();
        if (session != null && (peer != session.Link || !Connected))
            session.Interrupt("Stopped because the test connection changed.", issue: ClipboardIssue.Connection);
        if (peer != null && now - sent >= 1000)
        {
            sent = now;
            ClipboardProtocol.Post(peer, Hello, nonce);
        }
    }

    internal static void Detach(Control owner)
    {
        if (window != owner || window == null) return;
        Cancel();
        if (partner != null) ClipboardProtocol.Post(partner, Hello, 0);
        window = null;
        partner = null;
        nonce = partnerNonce = 0;
        clock?.Dispose();
        clock = null;
    }

    internal static void Clear()
    {
        if (Active) return;
        ClipboardTrial.Clear();
        checkpoint = null;
        Role = StopDetail = Status = "";
        Progress = Maximum = 0;
    }

    internal static void Start(Step[] custom = null)
    {
        if (Active || !Connected || window == null) return;
        try
        {
            var plan = ClipboardPlan.Create(custom);
            Launch(new Session(Random.Shared.Next(1, int.MaxValue), partner, plan));
        }
        catch (ArgumentException) { Status = "Invalid test settings. Select another sample."; }
    }

    private static async void Launch(Session run)
    {
        if (Active) return;
        session = run;
        TransferLab.NotifyActivity();
        StopDetail = "";
        Status = "Confirming test settings on both PCs…";
        try { await run.Execute(); }
        catch (Exception ex)
        {
            int code = ex switch
            {
                TimeoutException => ClipboardIssue.Timeout,
                OutOfMemoryException => ClipboardIssue.Memory,
                System.Runtime.InteropServices.ExternalException => ClipboardIssue.Busy,
                _ => ClipboardIssue.Protocol,
            };
            run.Interrupt(ClipboardIssue.Label(code), issue: code);
            if (window != null) Status = $"{StopDetail}. Completed {Progress} of {Maximum}. Partial results can be copied.";
        }
        finally
        {
            splitCapture = false;
            await run.FinalSave();
            run.Dispose();
            if (session == run) session = null;
        }
    }

    internal static void Cancel() => session?.Interrupt("Canceled.", issue: ClipboardIssue.Cancel);
    internal static ClipboardTrial Describe(ClipboardTrial t) =>
        session is { Sending: true } s && t.Token == s.Sample.Token ? s.Label(t) : t;

    internal static void Emptied(LiteLink link, int token, uint sequence)
    {
        if (token != 0 && session is { } s && s.Link.Peer == link.Peer) s.Sequence = sequence;
    }

    internal static void Written(LiteLink link, ClipboardSample sample, uint sequence, int retries)
    {
        if (session is not { } s || link.Peer != s.Link.Peer || s.Sending || !s.Receiving) return;
        s.Sequence = sequence;
        if (sample == s.Sample)
        {
            s.WriteRetries = retries;
            s.Delivery?.TrySetResult(sequence);
        }
    }

    internal static bool Control(LiteLink link, MOUSEDATA data)
    {
        if (data.dwFlags is < Hello or > Last) return false;
        var target = window;
        if (target == null || !link.AcceptsCopies) return true;
        try
        {
            target.BeginInvoke((Action)(() =>
            {
                if (target != window || !link.AcceptsCopies) return;
                Handle(link, data);
            }));
        }
        catch (InvalidOperationException) { } // Window closed during delivery.
        return true;
    }

    private static void Handle(LiteLink link, MOUSEDATA data)
    {
        if (data.dwFlags == Hello)
        {
            var sole = OnlyPeer();
            if (sole == null || sole.Peer != link.Peer) return;
            if (session != null && data.X != partnerNonce) session.Interrupt("The other tester closed or restarted.", issue: ClipboardIssue.Connection);
            bool reply = data.X > 0 && data.X != partnerNonce;
            partner = sole;
            partnerNonce = data.X;
            seen = ProbeHistory.Clock;
            if (reply) ClipboardProtocol.Post(sole, Hello, nonce);
            return;
        }
        if (data.dwFlags == Request)
        {
            if (data.X <= 0 || data.Y != nonce || data.WheelDelta != partnerNonce ||
                !Connected || partner.Peer != link.Peer || Active)
            {
                ClipboardProtocol.Post(link, Stop, data.X);
                return;
            }
            Launch(new Session(data.X, partner, null));
            return;
        }
        var run = session;
        if (run == null || run.Id != data.X || run.Link.Peer != link.Peer) return;
        if (data.dwFlags == Stop) run.RemoteStop(data);
        else if (data.dwFlags == Skip) run.SkipIncoming(data);
        else if (!run.Messages.Writer.TryWrite(data)) run.Interrupt("Test control queue overflow.");
    }

    private sealed class Session(int id, LiteLink link, ClipboardPlan recipe, Checkpoint prior = null) : IDisposable
    {
        internal readonly int Id = id;
        internal readonly LiteLink Link = link;
        internal readonly Channel<MOUSEDATA> Messages = Channel.CreateBounded<MOUSEDATA>(64);
        private readonly bool initiator = recipe != null;
        private readonly CancellationTokenSource cancellation = new();
        private CancellationToken Token => cancellation.Token;
        private ClipboardPlan plan = recipe;
        internal string Reason;
        internal uint Sequence = Clipboard.GetClipboardSequenceNumber();
        internal bool Sending, Receiving;
        internal int WriteRetries;
        internal TaskCompletionSource<uint> Delivery;
        internal ClipboardSample Sample;
        private int index;
        private int precursor;
        private Step Step => plan.At(index);
        private string Direction => plan.Reverse(index) ? "B to A" : "A to B";
        private int seed = id, startAt, failures, consecutive, skipped;
        private int previousVerifiedSize = -1;
        private ClipboardAutosave backup;
        private Task<bool> checkpointWrite;
        private Stage stage = Stage.Pairing;
        private int Key => ClipboardPlan.RowId(seed, index);
        private int CurrentStep => plan == null ? 0 : Math.Min(index + 1, plan.Total);
        private double replaceElapsed = -1;
        private string priorState = "";

        public void Dispose()
        {
            cancellation.Cancel();
            cancellation.Dispose();
            Messages.Writer.TryComplete();
        }

        internal void RemoteStop(MOUSEDATA data)
        {
            if (Reason != null) return;
            int code = data.WheelDelta >> 8;
            StopDetail = "Peer " + StopText(data.Y, code, data.WheelDelta & 255);
            Interrupt("Peer stopped", false, code);
        }

        internal void SkipIncoming(MOUSEDATA data)
        {
            if (data.Y != index || !Receiving || !ClipboardIssue.Recoverable(data.WheelDelta) ||
                Delivery == null || Delivery.Task.IsCompleted)
            {
                Interrupt("Unsafe skip");
                return;
            }
            skipped = data.WheelDelta;
            Clipboard.StopIncomingTest(Link.Peer);
            Delivery.TrySetResult(0);
        }

        internal void Interrupt(string reason, bool notify = true, int issue = ClipboardIssue.Protocol)
        {
            if (Reason != null) return;
            Reason = reason;
            if (notify)
            {
                StopDetail = StopText(CurrentStep, issue, (int)stage);
                ClipboardProtocol.Post(Link, Stop, Id, CurrentStep, (issue << 8) | (int)stage);
            }
            if (Sending)
            {
                ClipboardTrial.Cancel(Sample.Token);
                if (precursor != 0) ClipboardTrial.Cancel(precursor);
            }
            Clipboard.StopIncomingTest(Link.Peer);
            cancellation.Cancel();
        }

        internal ClipboardTrial Label(ClipboardTrial t) => t with
        {
            Token = Key, SampleId = Sample.Token, Row = index + 1, Phase = Step.Phase,
            Group = Step.Group, Repeat = Step.Repeat, Direction = Direction, Mode = Step.Mode,
            PriorCharacters = Step.Phase == "Clear timing" ? previousVerifiedSize : -1,
            SplitCapture = Step.SplitCapture,
            Compression = Step.Compression, ReplaceAfterMs = Step.ReplaceMs,
            FirstRoute = Step.ReplaceMs >= 0 ? Step.Route : "", ReplacedState = priorState,
            ReplacementMs = replaceElapsed, Ping = Link.Rtt, Jitter = Link.Jitter, QueueMs = Link.Delay,
            GdiCount = Sending && Step.Phase == "Image stress" ? ImageObjectCount() : -1,
            InputActive = LinkMetrics.Busy, MemoryMiB = (int)(Environment.WorkingSet >> 20),
        };

        private void Check()
        {
            Token.ThrowIfCancellationRequested();
            if (Sequence == 0 || Sequence != Clipboard.GetClipboardSequenceNumber())
                Interrupt("Clipboard changed. Your newer copy was left in place.", issue: ClipboardIssue.Changed);
            else if (!Connected || Link != partner) Interrupt("Connection changed.", issue: ClipboardIssue.Connection);
            Token.ThrowIfCancellationRequested();
        }

        private void Send(int kind, int y = 0, int z = 0)
        {
            Token.ThrowIfCancellationRequested();
            if (!ClipboardProtocol.Post(Link, kind, Id, y, z))
                throw new InvalidOperationException("Test peer disconnected.");
        }

        private async Task<MOUSEDATA> Next(int kind, int? y = null, int timeout = 15)
        {
            var m = await Messages.Reader.ReadAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(timeout), Token);
            if (m.dwFlags != kind || m.X != Id || (y.HasValue && m.Y != y.Value))
                throw new InvalidOperationException("Unexpected test response.");
            return m;
        }

        private async Task Handshake()
        {
            if (initiator)
            {
                Send(Request, partnerNonce, nonce);
                await Next(Accept, nonce);
                if (prior == null)
                    Send(Config, plan.Kind << 24 | plan.Options, plan.Size);
                else
                {
                    seed = prior.Seed;
                    startAt = prior.Next;
                    Send(Config, (plan.Kind | 64) << 24 | startAt, seed);
                }
                var go = await Next(Go, plan.Transfers);
                if (prior != null)
                {
                    if (go.WheelDelta < 0 || go.WheelDelta > startAt || startAt - go.WheelDelta > 1)
                        throw new InvalidOperationException("Checkpoints differ.");
                    startAt = go.WheelDelta;
                }
            }
            else
            {
                Send(Accept, partnerNonce);
                var config = await Next(Config);
                int kind = config.Y >> 24, options = config.Y & 0xFFFFFF;
                if ((kind & 64) != 0)
                {
                    var saved = checkpoint;
                    // A fresh session ID protects against stale control messages.
                    // Keep the sample seed and replay at most the disputed step.
                    if (saved == null || saved.Starter || saved.Peer != Link.Peer ||
                        saved.OtherNonce != partnerNonce || saved.Kind != (kind & ~64) ||
                        saved.Seed != config.WheelDelta || Math.Abs(options - saved.Next) > 1)
                        throw new InvalidOperationException("Checkpoint unavailable.");
                    seed = saved.Seed;
                    startAt = Math.Min(saved.Next, options);
                    plan = ClipboardPlan.Decode(saved.Kind, 0, 0);
                }
                else
                    plan = ClipboardPlan.Decode(kind, options, config.WheelDelta);
                if (plan == null) throw new InvalidOperationException("Invalid recipe.");
                Send(Go, plan.Transfers, startAt);
            }
        }

        private void SavePosition()
        {
            if (plan.Checkpointed)
                checkpoint = new(seed, plan.Kind, Math.Min(Progress, plan.Transfers), initiator, Link.Peer, partnerNonce, backup);
        }

        internal async Task FinalSave()
        {
            if (backup == null || !ClipboardTrial.Open) return;
            bool ok;
            try
            {
                stage = Stage.Backup;
                ok = await backup.SaveAsync(ClipboardTrial.Snapshot()).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException)
            {
                if (window != null) Status += " CSV still saving. Copy results is available.";
                return;
            }
            catch (Exception) { ok = false; }
            if (window != null) Status += ok ? " CSV saved in Clipboard-tests." : " Auto-save failed. Use Copy results.";
        }

        internal async Task Execute()
        {
            Check();
            await Handshake();
            Check();
            Role = initiator ? "A" : "B";
            if (seed != Id || prior != null)
            {
                ClipboardTrial.TrimAfter(startAt);
                failures = ClipboardTrial.Snapshot().Count(t => t.Validation == "Failed");
                backup = checkpoint?.Log;
            }
            else if (plan.Kind != ClipboardPlan.Custom) ClipboardTrial.Clear();
            if (plan.Kind is ClipboardPlan.Endure or ClipboardPlan.All) backup ??= new ClipboardAutosave();
            checkpoint = null;
            Progress = startAt;
            Maximum = plan.Total;
            SavePosition();
            double start = ProbeHistory.Clock;
            for (index = startAt; index < plan.Transfers; index++)
            {
                Check();
                stage = Stage.Arm;
                skipped = 0;
                Sample = new(ClipboardPlan.SampleId(seed, Step.Group), Step.Characters, Step.Pattern, Step.Unicode);
                precursor = Step.ReplaceMs < 0 ? 0 : ClipboardPlan.SampleId(seed, 10000 + Step.Group);
                priorState = "";
                replaceElapsed = -1;
                Sending = initiator != plan.Reverse(index);
                Status = $"{Direction}   ·   {Step.Phase}   ·   {ClipboardBattery.Patterns[Step.Pattern]}   ·   {Step.Characters:N0}   ·   Repeat {Step.Repeat}   ·   {(ProbeHistory.Clock - start) / 1000:N0} s";
                if (Sending)
                {
                    splitCapture = Step.SplitCapture;
                    try { await SendSample(); }
                    finally { splitCapture = false; }
                }
                else await ReceiveSample();
                // Only a verified transfer establishes the next comparison's
                // prior size. A skipped copy may have left either PC empty.
                previousVerifiedSize = skipped == 0 ? Sample.Characters : -1;
                Sending = Receiving = false;
                Progress = index + 1;
                if (skipped > 0) { failures++; consecutive++; } else consecutive = 0;
                SavePosition();
                if (consecutive >= 3)
                {
                    Interrupt("Too many failures", issue: ClipboardIssue.Repeated);
                    Token.ThrowIfCancellationRequested();
                }
                // Keep slow removable media out of the peer's response timeout.
                // Coalesce intermediate saves while an earlier snapshot is on disk.
                if (backup != null && Progress % 500 == 0 && Progress < plan.Transfers &&
                    checkpointWrite is not { IsCompleted: false })
                    checkpointWrite = backup.SaveAsync(ClipboardTrial.Snapshot());
            }
            if (plan.Simulations)
            {
                stage = Stage.Simulate;
                Status = "Simulating delayed, interrupted and overlapping copies locally on both PCs…";
                var results = await Task.Run(() =>
                {
                    var list = new List<ClipboardStress.Result>();
                    ClipboardStress.Run(list.Add, Token);
                    return list;
                }, Token);
                Check();
                int simulationFailures = 0;
                void Store(ClipboardStress.Result result, bool fromA)
                {
                    if (!result.Passed) simulationFailures++;
                    ClipboardTrial.Store(new ClipboardTrial(ClipboardPlan.RowId(seed, Progress), result.Bytes,
                        7, 0, result.Route, result.Passed ? "Passed" : "Failed", -1)
                    {
                        Direction = fromA ? "PC A" : "PC B", Phase = result.Scenario, Mode = "", Row = Progress + 1,
                        Validation = result.Outcome, SimulationMs = result.ElapsedMs, Compression = "",
                    });
                    Progress++;
                }
                for (int i = 0; i < results.Count; i++)
                {
                    var packet = ClipboardStress.Pack(results[i]);
                    Send(Simulation + i, packet.Count, packet.Duration);
                }
                for (int i = 0; i < results.Count; i++)
                {
                    var packet = await Next(Simulation + i, timeout: 60);
                    var remote = ClipboardStress.Unpack(i, packet.Y, packet.WheelDelta);
                    Store(initiator ? results[i] : remote, true);
                    Store(initiator ? remote : results[i], false);
                }
                Send(Final, failures + simulationFailures);
                await Next(Final, failures + simulationFailures, 60);
                Status = $"{plan.Transfers - failures} of {plan.Transfers} transfers verified. {results.Count} simulations per PC, {simulationFailures} failed. Copy results or export CSV.";
            }
            else Status = $"{Progress - failures} of {Maximum} verified. Copy results or export CSV.";
            checkpoint = null;
        }

        private async Task SendSample()
        {
            Send(Cue, index, Sample.Token);
            await Next(Armed, index);
            stage = Stage.Generate;
            if (Sample.Pattern >= 3)
            {
                using var image = await Task.Run(() => ClipboardPicture.Generate(Sample), Token);
                Check();
                Sequence = Clipboard.CopyTestImage(image, Sample, Sequence, Link.ConnectedName, Step.Route);
            }
            else
            {
                string text = await Task.Run(Sample.Generate, Token);
                if (precursor > 0) await StartRapidCopy();
                Check();
                Sequence = Clipboard.CopyTestText(text, Sample, Sequence, Link.ConnectedName,
                    precursor > 0 ? "Inline" : Step.Route, Step.Compression, Step.Mode);
            }
            Check();
            stage = Stage.Capture;
            double start = ProbeHistory.Clock;
            ClipboardTrial trial;
            while (true)
            {
                // A write acknowledgement can arrive during the poll delay.
                // Keep the stop's stage accurate even if the sender changed.
                trial = ClipboardTrial.Find(Key);
                if (trial is { Milliseconds: >= 0 }) stage = Stage.Acknowledged;
                Check();
                if (trial == null) throw new InvalidOperationException("Missing result.");
                stage = trial.Milliseconds >= 0 ? Stage.Acknowledged :
                    trial.PackedBytes <= 0 ? Stage.Capture : Stage.Send;
                if (!trial.Pending && trial.Milliseconds >= 0 && trial.SendMs >= 0) break;
                bool expired = ProbeHistory.Clock - start > (trial.PackedBytes == 0 ? 30000 : 61000);
                if ((!trial.Pending && trial.Milliseconds < 0) || expired)
                {
                    if (trial.Milliseconds >= 0) throw new TimeoutException();
                    int issue = trial.FailureCode != 0 ? trial.FailureCode :
                        trial.PackedBytes == 0 ? ClipboardIssue.Helper : ClipboardIssue.Receipt;
                    ClipboardTrial.Cancel(Sample.Token);
                    Check();
                    trial = trial.FailedResult(issue);
                    if (Array.IndexOf(ClipboardBattery.Routes, trial.Route) < 0)
                        trial = trial with { Route = Step.Route };
                    ClipboardTrial.Store(trial);
                    if (!ClipboardIssue.Recoverable(issue))
                    {
                        Interrupt("Unrecoverable copy failure", issue: issue);
                        Token.ThrowIfCancellationRequested();
                    }
                    // Resolve only a clearly missing copy. Never replay a
                    // transfer or continue if either clipboard has changed.
                    skipped = issue;
                    Send(Skip, index, issue);
                    await SendResult(trial);
                    return;
                }
                await Task.Delay(15, Token);
            }
            stage = Stage.Acknowledged;
            var verification = await Next(Verified, timeout: 30);
            Check();
            trial = ClipboardMeasurements.ApplyReceipt(trial, index, verification.Y, verification.WheelDelta);
            ClipboardTrial.Store(trial);
            await SendResult(trial);
            if (trial.FailureCode != 0) StopReadback(trial.FailureCode);
        }

        // A failed readback is terminal. First exchange and acknowledge the
        // same failed measurement on both PCs so Stop cannot outrun the row.
        private void StopReadback(int issue)
        {
            stage = Stage.Verify;
            StopDetail = StopText(CurrentStep, issue, (int)stage);
            Interrupt("Readback failed.", notify: false, issue: issue);
            Token.ThrowIfCancellationRequested();
        }

        private async Task SendResult(ClipboardTrial trial)
        {
            stage = Stage.Results;
            var data = ClipboardMeasurements.Pack(trial);
            for (int j = 0; j < data.Length; j += 2) Send(Row + j / 2, data[j], data[j + 1]);
            stage = Stage.Confirm;
            await Next(Ack, index);
        }

        private async Task StartRapidCopy()
        {
            var first = new ClipboardSample(precursor, 1_000_000, 1);
            string generated = await Task.Run(first.Generate, Token);
            Check();
            double start = ProbeHistory.Clock;
            Sequence = Clipboard.CopyTestText(generated, first, Sequence, Link.ConnectedName, Step.Route);
            // The Burst phase may supersede its precursor even before the
            // helper has captured it. Rapid copy deliberately waits for Empty.
            while (Step.Phase != "Burst")
            {
                Check();
                var old = ClipboardTrial.Find(precursor);
                if (old?.EmptyMs >= 0) break;
                if (old == null || !old.Pending || ProbeHistory.Clock - start > 12000) throw new TimeoutException();
                await Task.Delay(4, Token);
            }
            if (Step.ReplaceMs > 0) await Task.Delay(Step.ReplaceMs, Token);
            Check();
            var previous = ClipboardTrial.Find(precursor);
            priorState = previous?.Milliseconds >= 0 ? "Already ready" :
                previous?.EmptyMs >= 0 ? "In flight" : "Before empty";
            replaceElapsed = ProbeHistory.Clock - start;
            ClipboardTrial.Remove(precursor);
        }

        private async Task ReceiveSample()
        {
            var cue = await Next(Cue, index, 30);
            if (cue.WheelDelta != Sample.Token) throw new InvalidOperationException("Different test versions.");
            Check();
            WriteRetries = 0;
            Delivery = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Receiving = true;
            stage = Stage.Receive;
            Clipboard.ArmIncomingTest(Link.Peer, Sample, precursor, Sequence, Step.Phase == "Burst");
            Send(Armed, index);
            var written = await Delivery.Task.WaitAsync(TimeSpan.FromSeconds(90), Token);
            Receiving = false;
            Check();
            int issue = skipped, reads = 0, verifyUs = -1;
            if (skipped == 0)
            {
                stage = Stage.Verify;
                if (written != Sequence)
                {
                    Interrupt("A newer selection won.", issue: ClipboardIssue.Changed);
                    Token.ThrowIfCancellationRequested();
                }
                double start = ProbeHistory.Clock;
                (issue, reads) = await ClipboardVerification.ReadAsync(Sample, written, Token, window.Handle);
                double verifyElapsed = ProbeHistory.Clock - start;
                if (precursor != 0 && issue == 0)
                {
                    // Check the actual contents again after the superseded
                    // payload has had time to arrive, without writing anything.
                    await Task.Delay(150, Token);
                    Check();
                    start = ProbeHistory.Clock;
                    var late = await ClipboardVerification.ReadAsync(Sample, written, Token, window.Handle);
                    verifyElapsed += ProbeHistory.Clock - start;
                    issue = late.Issue;
                    reads += late.Retries;
                }
                verifyUs = ClipboardProtocol.Micros(verifyElapsed);
                if (issue == ClipboardIssue.Changed)
                {
                    Interrupt("Clipboard changed during readback.", issue: issue);
                    Token.ThrowIfCancellationRequested();
                }
                if (issue == ClipboardIssue.Marker) issue = ClipboardIssue.WrongReadId;
                Check();
                Send(Verified, ClipboardMeasurements.Receipt(index, WriteRetries, reads, issue), verifyUs);
            }
            stage = Stage.Results;
            var data = new int[ClipboardMeasurements.Count];
            for (int j = 0; j < data.Length; j += 2)
            {
                var packet = await Next(Row + j / 2);
                data[j] = packet.Y;
                data[j + 1] = packet.WheelDelta;
            }
            Check();
            var blank = Label(new ClipboardTrial(Key, Sample.Characters, Sample.Pattern, 0, "", "", -1));
            var result = ClipboardMeasurements.Unpack(blank, data, issue);
            if (skipped == 0 && (result.WriteRetries != WriteRetries || result.VerifyRetries != reads ||
                ClipboardMeasurements.Time(result.VerifyMs) != verifyUs))
                throw new InvalidOperationException("Readback data changed in transit.");
            ClipboardTrial.Store(result);
            stage = Stage.Confirm;
            Send(Ack, index);
            Delivery = null;
            if (ClipboardIssue.VerificationFailure(issue)) StopReadback(issue);
        }
    }
}
