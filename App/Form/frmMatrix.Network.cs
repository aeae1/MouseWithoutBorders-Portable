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
    private void AddNetworkTab()
    {
        var tab = new TabPage { Text = "Network", Name = "liteNetwork", BackColor = tabPageOther.BackColor };
        var content = Section("Live connections");
        var rates = new Label { Name = "liteActivity", AutoSize = true, UseMnemonic = false };
        var peers = new Label { Name = "litePeers", AutoSize = true, UseMnemonic = false };
        content.Add(rates);
        content.Add(peers);
        content.Add(Explanation("Round trip measures the time to reach a Lite PC and get a reply. Jitter shows how much that time varies. Queue time measures the local wait before sending."));
        var option = new CheckBox { Name = "liteUdp", Text = "Use UDP for absolute pointer movement when available", Checked = Setting.Values.LiteUdp };
        AddOption(content, option, "Off", "Enable this on both Lite PCs. MWB automatically uses TCP if UDP is unavailable.");
        content.Add(Explanation("Turn this on at both ends. Dragging, clicks, typing and relative motion stay on TCP. Older PCs automatically use TCP."));
        option.CheckedChanged += (_, _) =>
        {
            if (option.Checked == Setting.Values.LiteUdp) return;
            try { Setting.Values.SetLiteUdp(option.Checked); }
            catch (Exception error) { option.Checked = Setting.Values.LiteUdp; SettingsError(error); }
        };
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
            peers.Text = links.Length == 0 ? "Waiting for a paired computer." : string.Join("\r\n\r\n", links.Select(DescribeLink));
        }
        var timer = new Timer(components) { Interval = 1000 };
        timer.Tick += (_, _) => RefreshStats();
        tab.VisibleChanged += (_, _) =>
        {
            timer.Enabled = tab.Visible;
            if (tab.Visible) RefreshStats();
        };
        RefreshStats();
        HostStack(tab, content);
        tabControlSetting.TabPages.Add(tab);
    }

    private static string DescribeLink(LiteLink link)
    {
        string status = !link.Alive ? "Reconnecting" : !link.Lite ? "Connected, peer timing unavailable"
            : link.Delay > 70 || link.Rtt > 150 ? "Slow" : link.Rtt > 50 || link.Jitter > 15 ? "Variable" : "Good";
        string timing = link.Lite ? $"    {link.Rtt} ms round trip    {link.Jitter} ms jitter" : "";
        string mode = link.UdpReady ? $"UDP ready ({link.UdpSent:N0} sent, {link.UdpReceived:N0} received)" : "TCP";
        return $"{link.Name}    {status}    {mode}{timing}\r\n" +
            $"Queue {link.Delay} ms    {link.Combined:N0} moves combined    {link.Reconnects:N0} reconnects";
    }
}
