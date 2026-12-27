// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Forms;
using WindowsClipboard = System.Windows.Forms.Clipboard;
using Step = MouseWithoutBorders.Core.ClipboardBattery.Step;
using Timer = System.Windows.Forms.Timer;

namespace MouseWithoutBorders.Core;

// No listeners or new ports. Both testers must be open, with exactly one
// peer, sharing enabled, and the same recipe version on both endpoints.
// Hi packets use the existing authenticated input connection. The input
// reader only dispatches to the form, never waits on clipboard work.
internal static class ClipboardRun
{
    internal const int Hello = 0x43540300, Request = Hello + 1, Accept = Hello + 2,
        Config = Hello + 3, Go = Hello + 4, Cue = Hello + 5, Armed = Hello + 6,
        Verified = Hello + 7, Ack = Hello + 8, Stop = Hello + 9, Final = Hello + 10,
        Row = Hello + 16, Last = Row + ClipboardMeasurements.Count / 2 - 1;

    private static volatile Control window;
    private static Timer clock;
    private static int nonce, partnerNonce;
    private static LiteLink partner;
    private static double seen, sent;
    private static Session session;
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
            session.Interrupt("Stopped because the test connection changed.");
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
        Status = "";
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
        Status = "Confirming test settings on both PCs…";
        try { await run.Execute(); }
        catch (Exception ex)
        {
            string reason = run.Reason ?? (ex is TimeoutException ? "Timed out waiting for the other PC." :
                ex is OutOfMemoryException ? "Insufficient memory." : "Test stopped (" + ex.GetType().Name + ").");
            run.Interrupt(reason);
            if (window != null) Status = $"{reason} Completed {Progress} of {Maximum}. Partial results can be exported.";
        }
        finally
        {
            run.Dispose();
            if (session == run) session = null;
        }
    }

    internal static void Cancel() => session?.Interrupt("Canceled.");
    internal static ClipboardTrial Describe(ClipboardTrial t) =>
        session is { Sending: true } s && t.Token == s.Sample.Token ? s.Label(t) : t;

    // Called on the receiving STA immediately before the exclusive clipboard
    // operation. An unrelated local selection must never be consumed by the test.
    internal static bool MayEmpty(LiteLink link, int token, uint sequence)
    {
        if (token == 0) return true;
        if (session == null) return window == null || partnerNonce == 0;
        return session.Allows(link, token, sequence);
    }

    internal static void Emptied(LiteLink link, int token, uint sequence)
    {
        if (token != 0 && session is { } s && s.Link.Peer == link.Peer) s.Sequence = sequence;
    }

    internal static void Written(LiteLink link, ClipboardSample sample, uint sequence)
    {
        if (session is not { } s || link.Peer != s.Link.Peer || s.Sending || !s.Receiving) return;
        s.Sequence = sequence;
        if (sample == s.Sample) s.Delivery?.TrySetResult(sequence);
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
            if (session != null && data.X != partnerNonce) session.Interrupt("The other tester closed or restarted.");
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
        if (data.dwFlags == Stop) run.Interrupt("The other PC stopped the test.", false);
        else if (!run.Messages.Writer.TryWrite(data)) run.Interrupt("Test control queue overflow.");
    }

    private sealed class Session(int id, LiteLink link, ClipboardPlan recipe) : IDisposable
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
        internal TaskCompletionSource<uint> Delivery;
        internal ClipboardSample Sample;
        private int index;
        private int precursor;
        private bool replaced;
        private Step Step => plan.At(index);
        private string Direction => plan.Reverse(index) ? "B to A" : "A to B";
        private int Key => ClipboardPlan.RowId(Id, index);
        private double replaceElapsed = -1;
        private string priorState = "";

        public void Dispose()
        {
            cancellation.Cancel();
            cancellation.Dispose();
            Messages.Writer.TryComplete();
        }

        internal void Interrupt(string reason, bool notify = true)
        {
            if (Reason != null) return;
            Reason = reason;
            if (notify) ClipboardProtocol.Post(Link, Stop, Id);
            if (Sending)
            {
                ClipboardTrial.Cancel(Sample.Token);
                if (precursor != 0) ClipboardTrial.Cancel(precursor);
            }
            Clipboard.StopIncomingTest(Link.Peer);
            cancellation.Cancel();
        }

        internal bool Allows(LiteLink source, int token, uint before)
        {
            if (Reason != null || !Receiving || Link.Peer != source.Peer || before != Sequence) return false;
            if (token == Sample.Token) { replaced = true; return true; }
            return !replaced && token == precursor && precursor != 0;
        }

        internal ClipboardTrial Label(ClipboardTrial t) => t with
        {
            Token = Key, SampleId = Sample.Token, Row = index + 1, Phase = Step.Phase,
            Group = Step.Group, Repeat = Step.Repeat, Direction = Direction, Mode = Step.Mode,
            Compression = Step.Compression, ReplaceAfterMs = Step.ReplaceMs,
            FirstRoute = Step.ReplaceMs >= 0 ? Step.Route : "", ReplacedState = priorState,
            ReplacementMs = replaceElapsed, Ping = Link.Rtt, Jitter = Link.Jitter, QueueMs = Link.Delay,
            InputActive = LinkMetrics.Busy,
        };

        private void Check()
        {
            Token.ThrowIfCancellationRequested();
            if (Sequence == 0 || Sequence != Clipboard.GetClipboardSequenceNumber())
                Interrupt("Clipboard changed. Your newer copy was left in place.");
            else if (!Connected || Link != partner) Interrupt("Connection changed.");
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
                Send(Config, plan.Kind << 24 | plan.Options, plan.Size);
                await Next(Go, plan.Transfers);
            }
            else
            {
                Send(Accept, partnerNonce);
                var config = await Next(Config);
                plan = ClipboardPlan.Decode(config.Y >> 24, config.Y & 0xFFFFFF, config.WheelDelta)
                    ?? throw new InvalidOperationException("Invalid recipe.");
                Send(Go, plan.Transfers);
            }
        }

        internal async Task Execute()
        {
            Check();
            await Handshake();
            Check();
            if (plan.Kind != ClipboardPlan.Custom) ClipboardTrial.Clear();
            Progress = 0;
            Maximum = plan.Total;
            double start = ProbeHistory.Clock;
            for (index = 0; index < plan.Transfers; index++)
            {
                Check();
                Sample = new(ClipboardPlan.SampleId(Id, Step.Group), Step.Characters, Step.Pattern);
                precursor = Step.ReplaceMs < 0 ? 0 : ClipboardPlan.SampleId(Id, 10000 + Step.Group);
                replaced = false;
                priorState = "";
                replaceElapsed = -1;
                Sending = initiator != plan.Reverse(index);
                Status = $"{Direction}   ·   {Step.Phase}   ·   {ClipboardBattery.Patterns[Step.Pattern]}   ·   {Step.Characters:N0}   ·   Repeat {Step.Repeat}   ·   {(ProbeHistory.Clock - start) / 1000:N0} s";
                if (Sending) await SendSample();
                else await ReceiveSample();
                Sending = Receiving = false;
                Progress = index + 1;
            }
            if (plan.Both)
            {
                Status = "Running local simulations of slow reads and interrupted transfers…";
                var results = await Task.Run(() =>
                {
                    var list = new List<ClipboardStress.Result>();
                    ClipboardStress.Run(list.Add, Token);
                    return list;
                }, Token);
                foreach (var result in results)
                {
                    Token.ThrowIfCancellationRequested();
                    ClipboardTrial.Store(new ClipboardTrial(ClipboardPlan.RowId(Id, Progress), result.Bytes,
                        7, 0, result.Route, result.Passed ? "Passed" : "Failed", -1)
                    {
                        Direction = "Local", Phase = result.Scenario, Mode = "", Row = Progress + 1,
                        Validation = result.Outcome, SimulationMs = result.ElapsedMs, Compression = "",
                    });
                    Progress++;
                }
                Send(Final, results.Count(r => !r.Passed));
                var other = await Next(Final, timeout: 60);
                int failures = results.Count(r => !r.Passed) + other.Y;
                Status = $"{plan.Transfers} transfers verified both ways. {results.Count} simulations per PC, {failures} failures. Export CSV on this PC.";
            }
            else Status = $"{Progress} of {Maximum} verified. Export CSV on this PC.";
        }

        private async Task SendSample()
        {
            Send(Cue, index, Sample.Token);
            await Next(Armed, index);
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
            double start = ProbeHistory.Clock;
            ClipboardTrial trial;
            while (true)
            {
                Check();
                trial = ClipboardTrial.Find(Key);
                if (trial == null || (!trial.Pending && trial.Milliseconds < 0))
                {
                    Interrupt($"Stopped at step {index + 1}. {trial?.Status ?? "Result unavailable"}.");
                    Token.ThrowIfCancellationRequested();
                }
                if (!trial.Pending && trial.SendMs >= 0) break;
                if (ProbeHistory.Clock - start > 61000) throw new TimeoutException();
                await Task.Delay(15, Token);
            }
            var verification = await Next(Verified, index, 30);
            Check();
            if (verification.WheelDelta < 0)
            {
                ClipboardTrial.Store(trial with { Validation = "Failed", Status = "Content mismatch" });
                Interrupt($"Verification failed at step {index + 1}.");
                Token.ThrowIfCancellationRequested();
            }
            trial = trial with { VerifyMs = ClipboardMeasurements.Ms(verification.WheelDelta),
                Validation = "Verified", Status = "Received" };
            ClipboardTrial.Store(trial);
            var data = ClipboardMeasurements.Pack(trial);
            for (int j = 0; j < data.Length; j += 2) Send(Row + j / 2, data[j], data[j + 1]);
            await Next(Ack, index);
        }

        private async Task StartRapidCopy()
        {
            var first = new ClipboardSample(precursor, 1_000_000, 1);
            string generated = await Task.Run(first.Generate, Token);
            Check();
            double start = ProbeHistory.Clock;
            Sequence = Clipboard.CopyTestText(generated, first, Sequence, Link.ConnectedName, Step.Route);
            while (true)
            {
                Check();
                var old = ClipboardTrial.Find(precursor);
                if (old?.EmptyMs >= 0) break;
                if (old == null || !old.Pending || ProbeHistory.Clock - start > 12000) throw new TimeoutException();
                await Task.Delay(4, Token);
            }
            if (Step.ReplaceMs > 0) await Task.Delay(Step.ReplaceMs, Token);
            Check();
            priorState = ClipboardTrial.Find(precursor)?.Milliseconds >= 0 ? "Already ready" : "In flight";
            replaceElapsed = ProbeHistory.Clock - start;
            ClipboardTrial.Remove(precursor);
        }

        private async Task ReceiveSample()
        {
            var cue = await Next(Cue, index, 30);
            if (cue.WheelDelta != Sample.Token) throw new InvalidOperationException("Different test versions.");
            Check();
            Delivery = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Receiving = true;
            Send(Armed, index);
            var written = await Delivery.Task.WaitAsync(TimeSpan.FromSeconds(90), Token);
            Receiving = false;
            Check();
            double start = ProbeHistory.Clock;
            bool verified = written == Sequence && await Verify();
            int verifyUs = ClipboardProtocol.Micros(ProbeHistory.Clock - start);
            if (precursor != 0) await Task.Delay(150, Token);
            Check();
            Send(Verified, index, verified ? verifyUs : -1);
            if (!verified) throw new InvalidOperationException("Test sample mismatch.");
            var data = new int[ClipboardMeasurements.Count];
            for (int j = 0; j < data.Length; j += 2)
            {
                var packet = await Next(Row + j / 2);
                data[j] = packet.Y;
                data[j + 1] = packet.WheelDelta;
            }
            Check();
            var blank = Label(new ClipboardTrial(Key, Sample.Characters, Sample.Pattern, 0, "", "", -1));
            ClipboardTrial.Store(ClipboardMeasurements.Unpack(blank, data));
            Send(Ack, index);
            Delivery = null;
        }

        // Read back only the just-committed test selection. Verification runs
        // after READY, so it is not charged to the measured paste-ready time.
        private async Task<bool> Verify()
        {
            if (Sample.Pattern < 3)
            {
                string text = WindowsClipboard.GetText(TextDataFormat.UnicodeText);
                if (!ClipboardSample.TryParse(text, out var parsed) || parsed != Sample) return false;
                return await Task.Run(() => string.Equals(Sample.Generate(), text, StringComparison.Ordinal), Token);
            }
            using var image = WindowsClipboard.GetImage() as Bitmap;
            return image != null && await Task.Run(() => ClipboardPicture.Matches(image, Sample), Token);
        }
    }
}
