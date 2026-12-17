// Licensed under the MIT license.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    internal sealed record PeerChoice(ID Peer, string Name)
    {
        public override string ToString() => Name;
    }

    private void AddNetworkTab()
    {
        var tab = new TabPage { Text = "Network", Name = "networkTab", BackColor = tabPageOther.BackColor };
        var content = Section("Live connections");
        var rates = new Label { Name = "networkActivity", AutoSize = true, UseMnemonic = false };
        var selector = new ComboBox { Name = "networkPeer", DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Computer to inspect", Width = 170 };
        var state = new Label { Name = "connectionStatus", AutoSize = true, UseMnemonic = false, Padding = new Padding(0, 4, 0, 0) };
        var details = new Label { Name = "networkDetails", AutoSize = true, UseMnemonic = false };
        var plot = new LatencyPlot { Name = "latencyHistory", AutoSize = true, TabStop = false };
        var percentiles = new Label { AutoSize = true, Name = "latencySummary", UseMnemonic = false };
        var loss = new Label { AutoSize = true, Name = "udpLoss", UseMnemonic = false };
        content.Add(rates);
        content.Add(Actions(selector, state));
        content.Add(details);
        content.Add(plot);
        content.Add(percentiles);
        content.Add(loss);
        toolTip.SetToolTip(plot, "TCP round trips over the last 60 seconds. Gaps indicate missing samples. Lower is better.");
        toolTip.SetToolTip(percentiles, "P95 is the time within which 95% of measured replies arrived. Small samples can make P99 equal to the maximum.");
        toolTip.SetToolTip(loss, "Estimated from unanswered UDP round trips after 750 ms. Congestion, filtering and late replies count as misses. Pending probes are excluded.");
        var option = new CheckBox { Name = "automaticUdp", Text = "Automatically use UDP for absolute pointer movement", Checked = Setting.Values.LiteUdp };
        AddOption(content, option, "On", "Both PCs must support it. Turn off to force TCP.");
        content.Add(Explanation("Clicks, dragging, typing, scrolling and relative motion use TCP. If UDP stops responding, the pointer also switches to TCP."));
        var escape = new CheckBox
        {
            Name = "emergencyReturn", Text = "Emergency return to this PC  (Ctrl+Alt+Home)",
            Checked = Setting.Values.EmergencyReturnEnabled,
        };
        AddOption(content, escape, "Off", "When enabled on the controlling PC, this works during remote control even if other keyboard shortcuts are disabled.");
        escape.CheckedChanged += (_, _) =>
        {
            if (escape.Checked == Setting.Values.EmergencyReturnEnabled) return;
            try { Setting.Values.SetEmergencyReturnEnabled(escape.Checked); }
            catch (Exception error) { escape.Checked = Setting.Values.EmergencyReturnEnabled; SettingsError(error); }
        };

        bool updating = false;
        void DisplayPeer()
        {
            if (updating) return;
            var choice = selector.SelectedItem as PeerChoice;
            var link = Common.Sk?.Hub.Active.FirstOrDefault(l => l.Peer == choice?.Peer && l.Alive);
            if (link == null)
            {
                state.Text = "Waiting for a paired computer";
                details.Text = percentiles.Text = loss.Text = "";
                plot.UpdateHistory(null, "Round-trip history will appear when a compatible PC connects.");
                return;
            }
            double now = ProbeHistory.Clock;
            var rtt = link.Timing(now);
            bool ready = link.UdpReady;
            string mode = ready ? (Setting.Values.MoveMouseRelatively ? "TCP (relative mouse)" : "UDP ready") : "TCP";
            string status = !link.Lite ? "Connected" : link.Delay > 70 || link.Rtt > 150 ? "Slow"
                : link.Rtt > 50 || link.Jitter > 15 ? "Variable" : "Good";
            state.Text = status + "    " + mode + (rtt.Matched == 0 ? "" :
                $"    {rtt.Samples[^1].Elapsed:N1} ms round trip    {link.Jitter} ms jitter");
            details.Text = $"Queue {link.Delay} ms     {link.Combined:N0} moves combined     {link.Reconnects:N0} reconnects";
            plot.UpdateHistory(rtt, "This PC has not reported timing data. Portable 1.1.1 uses TCP.");
            percentiles.Text = rtt.Matched == 0 ? "No round-trip samples yet" : Summary(rtt);
            var checks = link.UdpChecks(now);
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
            rates.Text = $"{(newMouse - mouse) / seconds:N0} mouse events/s     {(newBytes - bytes) / seconds / 1048576:N2} MiB/s file traffic     " +
                (LinkMetrics.Busy ? "Input priority" : "Normal transfer speed");
            clock.Restart(); mouse = newMouse; bytes = newBytes;
            var choices = links.Where(l => l.Alive).Select(l => new PeerChoice(l.Peer, l.Name)).ToArray();
            if (!selector.Items.Cast<PeerChoice>().SequenceEqual(choices))
            {
                var previous = (selector.SelectedItem as PeerChoice)?.Peer;
                updating = true;
                try
                {
                    selector.Items.Clear();
                    selector.Items.AddRange(choices);
                    if (choices.Length != 0) selector.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Peer == previous));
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
            new(Math.Max(80, proposedSize.Width), Font.Height * 8);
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
