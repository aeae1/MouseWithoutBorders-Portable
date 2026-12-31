// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Interlocked = System.Threading.Interlocked;

using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

/// <summary>
/// Builds a bounded, human-readable support report without exposing the shared key.
/// </summary>
internal static class DiagnosticLog
{
    private const int RecentLogByteLimit = 96 * 1024;

    internal static string Create(IEnumerable<Control.ControlCollection> optionControls)
    {
        using Process process = Process.GetCurrentProcess();
        var report = new StringBuilder();

        report.AppendLine("MOUSE WITHOUT BORDERS — PORTABLE DIAGNOSTIC REPORT");
        report.AppendLine(new string('=', 64));
        report.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine($"Version: {Application.ProductVersion}");
#if PORTABLE_SINGLE_FILE
        report.AppendLine($"Run mode: {(PortableApplication.IsInstalledCopy ? "Installed" : "Portable")}");
        report.AppendLine($"Executable: {PortableApplication.CurrentExecutablePath}");
        report.AppendLine($"Preferences: {PortableApplication.CurrentSettingsPath}");
#else
        report.AppendLine("Run mode: PowerToys compatibility build");
        report.AppendLine($"Executable: {Application.ExecutablePath}");
#endif
        report.AppendLine($"Operating system: {RuntimeInformation.OSDescription}");
        report.AppendLine($"Process architecture: {RuntimeInformation.ProcessArchitecture}");
        report.AppendLine($".NET runtime: {RuntimeInformation.FrameworkDescription}");
        report.AppendLine($"Process started: {process.StartTime:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine($"Memory: {process.PrivateMemorySize64 / 1024 / 1024:N0} MB private, {process.HandleCount} handles, CPU {process.TotalProcessorTime}");
#if PORTABLE_SINGLE_FILE
        report.AppendLine(PortableClipboardProcess.Resources());
#endif
        report.AppendLine($"Security key: {Encryption.MyKey?.Length ?? 0} characters / checksum {Logger.GetChecksum(Encryption.MyKey ?? string.Empty)}");
        report.AppendLine();
        report.AppendLine("CURRENT CONFIGURATION AND CONNECTIONS");
        report.AppendLine(new string('-', 64));
        // A hidden tab may not have refreshed after a peer edited the group.
        var edges = EdgePreferences.Current;
        string mode = (EasyMouseOption)edges.Activation switch
        {
            EasyMouseOption.Ctrl => "Hold Ctrl",
            EasyMouseOption.Shift => "Hold Shift",
            _ => "Always",
        };
        report.AppendLine($"Screen Edges: {mode}, wrap={edges.Wrap}, block corners={edges.Corners}, " +
            $"resistance={EdgeLab.PresetNames[edges.Level]}, glow={edges.Glow}, color=#{edges.Rgb:X6}");
        if (Common.MainForm is { IsDisposed: false } main)
            report.AppendLine($"Edge glow: {main.GlowStatus}");
        if (DragDrop.LastCaptureMs >= 0) report.AppendLine($"Last Explorer drag probe: {DragDrop.LastCaptureMs} ms");
        report.AppendLine($"Drag preview: {TransferDragVisual.Diagnostics}");
        report.AppendLine("Drag Lab · " + DragLabMetrics.FirstReport());
        report.AppendLine(Helper.GetMiniLog(optionControls));
        report.AppendLine();
        AppendNetwork(report, Common.Sk?.Hub.Active ?? Array.Empty<LiteLink>(), ConnectionActivity.Current.Snapshot(),
            Setting.Values.LiteUdp, Setting.Values.MoveMouseRelatively);
        report.AppendLine();
        ClipboardActivity.Append(report);
        report.AppendLine();
        report.AppendLine(DurableTransfers.DiagnosticSummary());
        report.AppendLine();
        report.AppendLine("RECENT PROGRAM EVENTS");
        report.AppendLine(new string('-', 64));
        report.AppendLine(ReadRecentProgramEvents());

        return RedactSecurityKey(report.ToString());
    }

    // Read the existing per-link counters only when Mini Log is opened or
    // refreshed. No new probes, timers or per-packet logging.
    internal static void AppendNetwork(StringBuilder report, LiteLink[] links, ConnectionActivity.Entry[] events,
        bool automaticUdp, bool relative)
    {
        report.AppendLine("NETWORK DIAGNOSTICS");
        report.AppendLine(new string('-', 64));
        report.AppendLine($"Automatic UDP: {(automaticUdp ? "on" : "off")}    Relative mouse: {(relative ? "on" : "off")}");
        report.AppendLine($"Mouse events since startup: {LinkMetrics.Mouse:N0}    Transfer priority: {(LinkMetrics.FileBusy ? "input" : "normal")}");
        double now = ProbeHistory.Clock;
        long tick = Environment.TickCount64;
        bool connected = false;
        foreach (var link in links)
        {
            if (!link.Alive) continue;
            connected = true;
            var rtt = link.Timing(now);
            var checks = link.UdpChecks(now);
            int delay = link.Delay, peak = Math.Max(delay, link.RecentPeak);
            var quality = !link.Lite || rtt.Matched == 0 ? "Connected" : FrmMatrix.ConnectionQuality(delay, link.Rtt, link.Jitter, peak,
                rtt.Percentile(99), automaticUdp ? checks?.Loss : null, link.RecentFallback);
            var mode = relative ? "TCP (relative mouse)" : automaticUdp && link.UdpReady ? "UDP ready" : "TCP";
            report.AppendLine($"{link.ConnectedName}    {quality}    {mode}    Reconnects {link.Reconnects:N0}");
            report.AppendLine(rtt.Matched == 0 ? "  No TCP round-trip samples in the last minute" :
                $"  TCP round trip {rtt.Samples[^1].Elapsed:N1} ms    Jitter {link.Jitter} ms    {FrmMatrix.Summary(rtt)}");
            report.AppendLine($"  Queue {delay} ms (60 s peak {peak} ms)    {link.Combined:N0} moves combined");
            string loss = !automaticUdp ? "UDP off" : checks?.Loss is double pct
                ? $"Estimated UDP probe loss {pct:N1}% ({checks.Missed}/{checks.Total})"
                : "UDP probe loss unavailable";
            report.AppendLine($"  {loss}    UDP moves {link.UdpSent:N0} sent, {link.UdpReceived:N0} received");
            var peer = link.Received;
            report.AppendLine($"  TCP drag receive    {Interlocked.Read(ref peer.DragCombined):N0} moves combined    Peak delivery (TCP/UDP) {peer.DragDelivery.Read(tick)} ms (60 s)");
            string sent = FrmMatrix.LastMovement(Interlocked.Read(ref peer.LastMotionSent), tick);
            string received = FrmMatrix.LastMovement(Interlocked.Read(ref peer.LastMotionReceived), tick);
            report.AppendLine($"  Last move sent {sent}    Received {received}    TCP fallbacks {link.Fallbacks:N0}");
            report.AppendLine($"  UDP positions {peer.Motion.Skipped:N0} late or superseded    {Interlocked.Read(ref peer.DisabledPositions):N0} disabled    {peer.Motion.Recovered:N0} recovered");
        }
        if (!connected) report.AppendLine("No connected computers.");
        report.AppendLine();
        report.AppendLine("RECENT CONNECTION EVENTS AND ERRORS");
        if (events.Length == 0) report.AppendLine("No connection events this session.");
        foreach (var entry in events)
            report.AppendLine($"{entry.Time:yyyy-MM-dd HH:mm:ss}    {entry.Name}    {entry.Description}");
    }

    private static string ReadRecentProgramEvents()
    {
        string logPath = Path.Combine(Path.GetTempPath(), "MouseWithoutBorders", "Logs", "MouseWithoutBorders.log");
        try
        {
            if (!File.Exists(logPath))
            {
                return "No on-disk program events have been recorded yet.";
            }

            using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, stream.Length - RecentLogByteLimit);
            _ = stream.Seek(start, SeekOrigin.Begin);

            int length = checked((int)(stream.Length - start));
            byte[] buffer = new byte[length];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            string recent = Encoding.UTF8.GetString(buffer, 0, totalRead);
            if (start > 0)
            {
                int firstCompleteLine = recent.IndexOf('\n');
                if (firstCompleteLine >= 0 && firstCompleteLine + 1 < recent.Length)
                {
                    recent = recent[(firstCompleteLine + 1)..];
                }

                recent = "[Older program events omitted.]\r\n" + recent;
            }

            return string.IsNullOrWhiteSpace(recent)
                ? "The current program log is empty."
                : recent.TrimEnd();
        }
        catch (IOException ex)
        {
            return "The current program log could not be read: " + ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return "The current program log could not be read: " + ex.Message;
        }
    }

    private static string RedactSecurityKey(string text)
    {
        if (string.IsNullOrEmpty(Encryption.MyKey))
        {
            return text;
        }

        return text.Replace(
            Encryption.MyKey,
            Logger.GetChecksum(Encryption.MyKey),
            StringComparison.Ordinal);
    }
}
