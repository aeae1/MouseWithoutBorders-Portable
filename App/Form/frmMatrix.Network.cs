// Licensed under the MIT license.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Interlocked = System.Threading.Interlocked;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    internal sealed record PeerChoice(ID Peer, string Name)
    {
        public override string ToString() => Peer == ID.NONE ? Name + " (offline)" : Name;
    }

    internal static PeerChoice[] NetworkPeers(LiteLink[] links, string[] layout, string local) =>
        links.Where(l => l.Alive).Select(l => new PeerChoice(l.Peer, l.ConnectedName))
            .Concat(layout.Select(name => new PeerChoice(ID.NONE, name?.Trim())))
            .Where(c => !string.IsNullOrWhiteSpace(c.Name) && !c.Name.Equals(local, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    private void AddNetworkTab()
    {
        var tab = new TabPage { Text = "Network", Name = "networkTab", BackColor = tabPageOther.BackColor };
        var content = new SettingsStack(compact: true);
        var header = new TableLayoutPanel { AutoSize = true, RowCount = 1, ColumnCount = 2 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(new Label { Name = "networkHeading", Text = "Computer connections",
            AutoSize = true, ForeColor = Color.DarkGreen, Margin = Padding.Empty }, 0, 0);
        linkLabelMiniLog.Margin = Padding.Empty;
        toolTip.SetToolTip(linkLabelMiniLog, "Open or refresh the diagnostic log in a separate window.");
        header.Controls.Add(linkLabelMiniLog, 1, 0);
        content.Add(header);
        var rates = new Label { Name = "networkActivity", AutoSize = true, UseMnemonic = false };
        var selector = new ComboBox { Name = "networkPeer", DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Computer to inspect", Width = 170 };
        var state = new Label { Name = "connectionStatus", AutoSize = true, UseMnemonic = false, Padding = new Padding(0, 4, 0, 0) };
        var details = new Label { Name = "networkDetails", AutoSize = true, UseMnemonic = false };
        var plot = new LatencyPlot { Name = "latencyHistory", AutoSize = true, TabStop = false };
        var percentiles = new Label { AutoSize = true, Name = "latencySummary", UseMnemonic = false };
        var loss = new Label { AutoSize = true, Name = "udpLoss", UseMnemonic = false };
        var motion = new Label { AutoSize = true, Name = "motionDetails", UseMnemonic = false };
        content.Add(rates);
        content.Add(Actions(selector, state));
        content.Add(details);
        content.Add(plot);
        content.Add(percentiles);
        content.Add(loss);
        content.Add(motion);
        toolTip.SetToolTip(details, "Queue peak covers the last minute. Reconnects count new sessions with this PC since startup.");
        toolTip.SetToolTip(motion, "Most recent movement in each direction. TCP also sends periodic position updates. Fallbacks count lost UDP readiness on this connection. Skipped positions arrived out of order, too late or after UDP was disabled.");
        toolTip.SetToolTip(plot, "TCP round trips over the last 60 seconds. Gaps indicate missing samples. Lower is better.");
        toolTip.SetToolTip(percentiles, "P95 is the time within which 95% of measured replies arrived. Small samples can make P99 equal to the maximum.");
        toolTip.SetToolTip(loss, "Estimated from unanswered UDP round trips after 750 ms. Congestion, filtering and late replies count as misses. Pending probes are excluded.");
        var option = new CheckBox { Name = "automaticUdp", Text = "Automatically use UDP for absolute pointer movement", Checked = Setting.Values.LiteUdp };
        AddOption(content, option, "On", "Falls back to TCP if either PC lacks support or UDP stops responding. Turn off to force TCP.");
        content.Add(Explanation("Clicks, drags, typing, scrolling and relative motion always use TCP."));
        content.Add(new Label { Text = "Recent connection activity", AutoSize = true, ForeColor = Color.DarkGreen, Padding = new Padding(0, 5, 0, 0) });
        var activity = new ListView
        {
            Name = "recentConnections", AccessibleName = "Recent connection activity, newest first",
            View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            FullRowSelect = true, MultiSelect = false, Height = Font.Height * 6,
        };
        activity.Columns.Add("Time");
        activity.Columns.Add("Computer");
        activity.Columns.Add("Event");
        void SizeColumns()
        {
            int width = activity.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            if (width < 100) return;
            int time = Math.Min(width / 4, activity.Font.Height * 5);
            int name = Math.Min(width / 3, activity.Font.Height * 10);
            activity.Columns[0].Width = time;
            activity.Columns[1].Width = name;
            activity.Columns[2].Width = width - time - name;
        }
        activity.SizeChanged += (_, _) => SizeColumns();
        activity.FontChanged += (_, _) => { activity.Height = activity.Font.Height * 6; SizeColumns(); };
        content.Add(activity);
        toolTip.SetToolTip(activity, "Latest 50 events across all PCs since startup. Repeated failures on the same PC are combined.");
        var recent = Array.Empty<ConnectionActivity.Entry>();
        void RefreshActivity()
        {
            var entries = ConnectionActivity.Current.Snapshot();
            if (recent.SequenceEqual(entries)) return;
            recent = entries;
            activity.BeginUpdate();
            try
            {
                activity.Items.Clear();
                foreach (var entry in recent)
                    activity.Items.Add(new ListViewItem(new[] { entry.Time.ToString("HH:mm:ss"), entry.Name, entry.Description }));
            }
            finally { activity.EndUpdate(); }
        }
        bool updating = false;
        void DisplayPeer()
        {
            if (updating) return;
            var choice = selector.SelectedItem as PeerChoice;
            var link = Common.Sk?.Hub.Active.FirstOrDefault(l => l.Peer == choice?.Peer && l.Alive);
            if (link == null)
            {
                state.Text = choice == null ? "Waiting for a paired computer" : "Offline";
                var last = recent.FirstOrDefault(e => e.Name.Equals(choice?.Name, StringComparison.OrdinalIgnoreCase));
                details.Text = last == null || last.Message == ConnectionActivity.Connected ? "" :
                    $"Last event at {last.Time:HH:mm:ss}    {last.Description}";
                percentiles.Text = loss.Text = motion.Text = "";
                plot.UpdateHistory(null, "Round-trip history will appear when a compatible PC connects.");
                return;
            }
            double now = ProbeHistory.Clock;
            var rtt = link.Timing(now);
            bool ready = link.UdpReady;
            string mode = ready ? (Setting.Values.MoveMouseRelatively ? "TCP (relative mouse)" : "UDP ready") : "TCP";
            var checks = link.UdpChecks(now);
            int peak = Math.Max(link.Delay, link.RecentPeak);
            string status = !link.Lite ? "Connected" : ConnectionQuality(link.Delay, link.Rtt, link.Jitter, peak,
                rtt.Percentile(99), checks?.Loss, link.RecentFallback);
            state.Text = status + "    " + mode + (rtt.Matched == 0 ? "" :
                $"    {rtt.Samples[^1].Elapsed:N1} ms round trip    {link.Jitter} ms jitter");
            details.Text = $"Queue {link.Delay} ms  (peak {peak} ms)     {link.Combined:N0} moves combined     Reconnects {link.Reconnects:N0}";
            plot.UpdateHistory(rtt, "This PC has not reported timing data. Portable 1.1.1 uses TCP.");
            percentiles.Text = rtt.Matched == 0 ? "No round-trip samples yet" : Summary(rtt);
            var peer = link.Received;
            long tick = Environment.TickCount64;
            string sent = LastMovement(Interlocked.Read(ref peer.LastMotionSent), tick);
            string received = LastMovement(Interlocked.Read(ref peer.LastMotionReceived), tick);
            long disabled = Interlocked.Read(ref peer.DisabledPositions);
            motion.Text = $"Last move sent  {sent}     Received  {received}     TCP fallbacks {link.Fallbacks:N0}";
            if (peer.Motion.Skipped + disabled + peer.Motion.Recovered > 0)
                motion.Text += $"\nUDP positions   {peer.Motion.Skipped:N0} late or superseded   {disabled:N0} disabled   {peer.Motion.Recovered:N0} recovered";
            string note = !Setting.Values.LiteUdp ? "UDP off" : checks?.Loss is double pct
                ? $"Estimated UDP probe loss {pct:N1}%  ({checks.Missed}/{checks.Total})"
                : "UDP probe loss unavailable";
            loss.Text = $"{note}     UDP moves  {link.UdpSent:N0} sent, {link.UdpReceived:N0} received";
        }
        option.CheckedChanged += (_, _) =>
        {
            if (option.Checked == Setting.Values.LiteUdp) return;
            try { Setting.Values.SetLiteUdp(option.Checked); DisplayPeer(); }
            catch (Exception error) { option.Checked = Setting.Values.LiteUdp; SettingsError(error); }
        };
        selector.SelectedIndexChanged += (_, _) => DisplayPeer();
        var clock = Stopwatch.StartNew();
        long mouse = LinkMetrics.Mouse, bytes = LinkMetrics.Bytes;
        void RefreshStats()
        {
            var links = Common.Sk?.Hub.Active ?? Array.Empty<LiteLink>();
            long newMouse = LinkMetrics.Mouse, newBytes = LinkMetrics.Bytes;
            double seconds = Math.Max(0.001, clock.Elapsed.TotalSeconds);
            rates.Text = $"All PCs    {(newMouse - mouse) / seconds:N0} mouse events/s     {(newBytes - bytes) / seconds / 1048576:N2} MiB/s file traffic     " +
                (LinkMetrics.Busy ? "Input priority" : "Normal transfer speed");
            clock.Restart(); mouse = newMouse; bytes = newBytes;
            RefreshActivity();
            var choices = NetworkPeers(links, MachineStuff.MachineMatrix, Common.MachineName);
            if (!selector.Items.Cast<PeerChoice>().SequenceEqual(choices))
            {
                // The same PC can be unavailable or have a new ID after a reconnect.
                var previous = (selector.SelectedItem as PeerChoice)?.Name;
                updating = true;
                try
                {
                    selector.Items.Clear();
                    selector.Items.AddRange(choices);
                    selector.DropDownWidth = Math.Max(selector.Width, selector.Font.Height * 14);
                    if (choices.Length != 0)
                        selector.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Name.Equals(previous, StringComparison.OrdinalIgnoreCase)));
                }
                finally { updating = false; }
            }
            selector.Enabled = choices.Length > 0;
            DisplayPeer();
        }
        var timer = new Timer(components) { Interval = 1000 };
        timer.Tick += (_, _) => RefreshStats();
        tab.VisibleChanged += (_, _) =>
        {
            timer.Enabled = tab.Visible;
            if (tab.Visible) { clock.Restart(); mouse = LinkMetrics.Mouse; bytes = LinkMetrics.Bytes; RefreshStats(); }
        };
        RefreshStats();
        HostStack(tab, content);
        tabControlSetting.TabPages.Add(tab);
    }

    internal static string LastMovement(long stamp, long now)
    {
        if (stamp == 0) return "none";
        long elapsed = Math.Max(0, now - Math.Abs(stamp));
        string age = elapsed < 1000 ? "now" : elapsed < 60000 ? $"{elapsed / 1000} s ago" : $"{elapsed / 60000} min ago";
        return (stamp > 0 ? "UDP " : "TCP ") + age;
    }

    internal static string ConnectionQuality(int delay, int rtt, int jitter, int peak, double? p99, double? loss, bool fallback) =>
        delay > 70 || rtt > 150 ? "Slow"
        : rtt > 50 || jitter > 15 || peak > 70 || p99 is > 100 || loss is >= 5 || fallback ? "Variable" : "Good";

    internal static string Summary(ProbeHistory.Snapshot rtt) =>
        $"Median {rtt.Percentile(50):N1} ms     P95 {rtt.Percentile(95):N1} ms     P99 {rtt.Percentile(99):N1} ms     {rtt.Matched} replies";

    internal sealed class LatencyPlot : Control
    {
        private ProbeHistory.Snapshot data;
        private string empty = "";
        internal LatencyPlot()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = SystemColors.Window;
            AccessibleName = "TCP round-trip latency, last minute";
            AccessibleRole = AccessibleRole.Graphic;
        }
        public override Size GetPreferredSize(Size proposedSize) =>
            new(Math.Max(80, proposedSize.Width), Font.Height * 7);
        internal void UpdateHistory(ProbeHistory.Snapshot snapshot, string message)
        {
            data = snapshot;
            empty = message;
            AccessibleDescription = data?.Matched > 0 ? Summary(data) : empty;
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            int h = Font.Height;
            if (data == null || data.Matched == 0 || Width < h * 10)
            {
                TextRenderer.DrawText(g, empty, Font, ClientRectangle, SystemColors.WindowText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            int left = h * 4, right = Width - h, top = h, bottom = Height - 2 * h;
            if (bottom <= top) return;
            double peak = data.Samples.Max(p => p.Elapsed);
            double unit = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, peak))));
            double ceiling = Math.Max(5, Math.Ceiling(peak / unit) * unit);
            using var grid = new Pen(SystemColors.ControlLight, 1);
            using var pen = new Pen(SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 113, 70), Math.Max(1.5f, h / 8f));
            using var dot = new SolidBrush(pen.Color);
            for (int i = 0; i < 3; i++)
            {
                int y = top + (bottom - top) * i / 2;
                g.DrawLine(grid, left, y, right, y);
                TextRenderer.DrawText(g, $"{ceiling * (2 - i) / 2:0.#} ms", Font, new Rectangle(0, y - h, left, 2*h),
                    SystemColors.WindowText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
            var flags = TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(g, "60 s ago", Font, new Rectangle(left, bottom, right - left, 2*h), SystemColors.WindowText, flags);
            TextRenderer.DrawText(g, "Now", Font, new Rectangle(left, bottom, right - left, 2*h), SystemColors.WindowText, flags | TextFormatFlags.Right);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF? previous = null;
            double stamp = 0;
            foreach (var point in data.Samples)
            {
                float x = right - (float)((data.Time - point.Sent) / ProbeHistory.Window * (right - left));
                float y = bottom - (float)(point.Elapsed / ceiling * (bottom - top));
                var current = new PointF(x, y);
                if (previous.HasValue && point.Sent - stamp <= 800) g.DrawLine(pen, previous.Value, current);
                else g.FillEllipse(dot, x - pen.Width, y - pen.Width, 2 * pen.Width, 2 * pen.Width);
                previous = current;
                stamp = point.Sent;
            }
        }
    }
}
