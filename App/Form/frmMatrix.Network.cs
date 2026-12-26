// Licensed under the MIT license.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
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

    internal sealed record Reading(string Name, string Status, string Pointer, ProbeHistory.Snapshot Timing,
        int? Jitter, double? Loss)
    {
        internal bool Online => Pointer != null;
        internal bool HasSamples => Timing?.Matched > 0;
        internal string[] Cells => [Name, Status, Pointer ?? "—",
            HasSamples ? $"{Timing.Samples[^1].Elapsed:N1} ms" : "—",
            Jitter.HasValue ? $"{Jitter} ms" : "—", Loss.HasValue ? $"{Loss:N1}%" : "—"];
    }

    // The matrix has one local slot and up to three remotes. Give each remote a
    // stable row and pen, even when a PC disconnects or reconnects with a new ID.
    internal static Reading[] ReadNetwork(LiteLink[] links, string[] matrix, string local, double now)
    {
        int Slot(PeerChoice choice)
        {
            int i = Array.FindIndex(matrix, n => choice.Name.Equals(n?.Trim(), StringComparison.OrdinalIgnoreCase));
            return i < 0 ? int.MaxValue : i;
        }
        Reading Read(PeerChoice choice)
        {
            var link = links.FirstOrDefault(l => l.Peer == choice.Peer && l.Alive);
            if (link == null) return new(choice.Name, "Offline", null, null, null, null);
            var timing = link.Timing(now);
            double? loss = Setting.Values.LiteUdp ? link.UdpChecks(now)?.Loss : null;
            bool udp = link.UdpReady && !Setting.Values.MoveMouseRelatively;
            int delay = link.Delay;
            string status = !link.Lite || timing.Matched == 0 ? "Connected" :
                ConnectionQuality(delay, link.Rtt, link.Jitter, Math.Max(delay, link.RecentPeak),
                    timing.Percentile(99), loss, link.RecentFallback);
            return new(choice.Name, status, udp ? "UDP" : "TCP", timing,
                timing.Matched > 1 ? link.Jitter : null, loss);
        }
        return NetworkPeers(links, matrix, local).Take(NetworkView.PeerCount).OrderBy(Slot).Select(Read).ToArray();
    }

    private void AddNetworkTab()
    {
        var tab = new TabPage { Text = "Network", Name = "networkTab", BackColor = tabPageOther.BackColor };
        var view = new NetworkView(linkLabelMiniLog, toolTip) { Dock = DockStyle.Fill };
        tab.Controls.Add(view);
        var clock = new Stopwatch();
        long bytes = 0;
        void RefreshStats()
        {
            var links = Common.Sk?.Hub.Active ?? Array.Empty<LiteLink>();
            long current = LinkMetrics.Bytes;
            double rate = clock.IsRunning ? (current - bytes) / Math.Max(0.001, clock.Elapsed.TotalSeconds) / 1048576 : 0;
            bytes = current;
            clock.Restart();
            view.Display(ReadNetwork(links, MachineStuff.MachineMatrix, Common.MachineName, ProbeHistory.Clock),
                rate, ConnectionActivity.Current.Transitions());
        }
        var timer = new Timer(components) { Interval = 1000 };
        timer.Tick += (_, _) => RefreshStats();
        tab.VisibleChanged += (_, _) =>
        {
            timer.Enabled = tab.Visible;
            clock.Reset();
            if (tab.Visible) RefreshStats();
        };
        tabControlSetting.TabPages.Add(tab);
    }

    // Only bounds and font changes affect geometry. A reading never resizes
    // a row or the page, even when a counter gains a digit or a peer drops.
    internal sealed class NetworkView : Panel
    {
        internal const int PeerCount = 3;
        private const int PageSize = 3;
        private readonly Label heading = Caption("Round trip · last 60 seconds", "networkHeading");
        private readonly Label rate = Caption("", "fileTraffic");
        private readonly Label recent = Caption("Recent connections", "recentConnections");
        private readonly Label range = Caption("", "eventRange");
        private readonly LinkLabel miniLog;
        private readonly LinkLabel newer = new() { Text = "Newer", Name = "newerConnections" };
        private readonly LinkLabel older = new() { Text = "Older", Name = "olderConnections" };
        private readonly PeerRow[] rows = new PeerRow[PeerCount];
        private readonly PeerRow columns = new() { Name = "peerColumns" };
        private readonly Label[,] history = new Label[PageSize, 3];
        private readonly LatencyPlot graph = new() { Name = "latencyHistory", TabStop = false };
        private ConnectionActivity.Entry[] events = [];
        private int offset;
        internal string Highlight { get; private set; }
        private Reading[] readings = [];

        private static Label Caption(string text, string name) => new()
        {
            Name = name, Text = text, AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        internal NetworkView(LinkLabel log, ToolTip tips)
        {
            SuspendLayout();
            DoubleBuffered = true;
            miniLog = log;
            miniLog.AutoSize = false;
            miniLog.TextAlign = older.TextAlign = newer.TextAlign = ContentAlignment.MiddleRight;
            heading.ForeColor = recent.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : Color.DarkGreen;
            rate.TextAlign = range.TextAlign = ContentAlignment.MiddleRight;
            Controls.AddRange([heading, rate, miniLog, graph, columns, recent, range, newer, older]);
            tips.SetToolTip(miniLog, "Open or refresh the diagnostic log, including connection errors and detailed network readings.");
            tips.SetToolTip(graph, "TCP round trips. Lower is better. Gaps mean no timing data. Select a computer below to highlight its line.");
            tips.SetToolTip(rate, "Total file traffic across all connections.");
            tips.SetToolTip(columns, "Ping is the latest TCP round trip. Jitter measures variation. UDP loss estimates unanswered test packets. A dash means no reading.");
            newer.LinkClicked += (_, _) => ShowPage(offset - PageSize);
            older.LinkClicked += (_, _) => ShowPage(offset + PageSize);
            for (int i = 0; i < PeerCount; ++i)
            {
                var row = rows[i] = new PeerRow { Name = "peer" + i, Index = i };
                row.Click += (_, _) => SelectPeer(row.Data);
                Controls.Add(row);
            }
            for (int i = 0; i < PageSize; ++i)
                for (int j = 0; j < 3; ++j)
                {
                    var cell = Caption("", $"event{i}column{j}");
                    cell.BackColor = SystemColors.Window;
                    cell.ForeColor = SystemColors.WindowText;
                    Controls.Add(history[i, j] = cell);
                }
            ResumeLayout(false);
        }

        private void SelectPeer(Reading item)
        {
            if (item?.HasSamples != true) return;
            Highlight = item.Name == Highlight ? null : item.Name;
            UpdateEmphasis();
        }

        private void UpdateEmphasis()
        {
            foreach (var row in rows) row.Emphasize(Highlight);
            graph.UpdateHistory(readings, Highlight);
        }

        internal void Display(Reading[] values, double traffic, ConnectionActivity.Entry[] activity)
        {
            readings = values;
            if (!values.Any(x => x.HasSamples && x.Name == Highlight)) Highlight = null;
            rate.Text = $"Files  {traffic:N2} MiB/s";
            for (int i = 0; i < rows.Length; ++i) rows[i].Bind(values.ElementAtOrDefault(i));
            UpdateEmphasis();
            if (!events.SequenceEqual(activity) || range.Text.Length == 0)
            {
                events = activity;
                ShowPage(offset);
            }
        }

        private void ShowPage(int first)
        {
            offset = Math.Clamp(first, 0, Math.Max(0, (events.Length - 1) / PageSize * PageSize));
            newer.Enabled = offset > 0;
            older.Enabled = offset + PageSize < events.Length;
            range.Text = events.Length == 0 ? "0" : $"{offset + 1}–{Math.Min(events.Length, offset + PageSize)} of {events.Length}";
            for (int i = 0; i < PageSize; ++i)
            {
                var entry = events.ElementAtOrDefault(offset + i);
                history[i, 0].Text = entry?.Time.ToString("HH:mm:ss") ?? "";
                history[i, 1].Text = entry?.Name ?? (i == 0 ? "No connections yet" : "");
                history[i, 2].Text = entry?.Message ?? "";
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (history?[PageSize - 1, 2] == null) return;
            int h = Font.Height;
            int inset = Math.Max(3, h / 2), gap = Math.Max(2, h / 3);
            int w = Math.Max(1, ClientSize.Width - inset * 2);
            int height = Math.Max(1, ClientSize.Height - gap * 2);
            int line = Math.Min(h + h / 3, height / 13);
            int header = line + gap;
            int plotHeight = Math.Max(1, height - header * 2 - (1 + PeerCount + PageSize) * line - gap * 2);
            int right = inset + w;
            int link = Math.Min(w / 5, TextRenderer.MeasureText("Mini Log", Font).Width + gap);
            int y = gap;
            heading.SetBounds(inset, y, w / 2, header);
            rate.SetBounds(inset + w / 2, y, w - w / 2 - link - inset, header);
            miniLog.SetBounds(right - link, y, link, header);
            y += header;
            graph.SetBounds(inset, y, w, plotHeight);
            y += plotHeight + gap;
            columns.SetBounds(inset, y, w, line);
            foreach (var row in rows) row.SetBounds(inset, y += line, w, line);
            y += line + gap;
            recent.SetBounds(inset, y, w / 2, header);
            range.SetBounds(inset + w / 2, y, w - w / 2 - link * 2, header);
            newer.SetBounds(right - link * 2, y, link, header);
            older.SetBounds(right - link, y, link, header);
            y += header;
            int time = w / 4, name = w * 2 / 5;
            for (int i = 0; i < PageSize; ++i, y += line)
            {
                history[i, 0].SetBounds(inset, y, time, line);
                history[i, 1].SetBounds(inset + time, y, name, line);
                history[i, 2].SetBounds(inset + time + name, y, w - time - name, line);
            }
        }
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

}
