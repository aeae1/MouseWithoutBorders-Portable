// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;
using MouseWithoutBorders.Core;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

// Used on the UI thread only. This grace period never delays key releases,
// local control, retries, or the names in the hover text.
internal sealed class TrayConnection
{
    private long? lostAt;
    internal bool Connected { get; private set; }

    internal bool Update(bool anyLive, long now)
    {
        if (anyLive)
        {
            lostAt = null;
            Connected = true;
        }
        else if (Connected)
        {
            lostAt ??= now;
            if (now - lostAt.Value >= 3000) Connected = false;
        }
        return Connected;
    }

    internal static string Describe(string local, IEnumerable<string> layout, IEnumerable<string> live)
    {
        var names = StringComparer.OrdinalIgnoreCase;
        static string Clean(string s) => string.IsNullOrWhiteSpace(s) || s.Any(char.IsControl) ? "" : s.Trim();
        bool Other(string name) => name.Length > 0 && !names.Equals(name, local);
        var online = live.Select(Clean).Where(Other).ToHashSet(names);
        var peers = layout.Select(Clean).Where(Other).Union(online, names).OrderByDescending(online.Contains).ToArray();
        const string title = "Mouse Without Borders";
        if (peers.Length == 0) return title + "\nNo other PCs configured";
        var summary = $"{title}\n{online.Count} of {peers.Length} {(peers.Length == 1 ? "PC" : "PCs")} connected";
        foreach (string peer in peers)
        {
            // Bound each name so a long first entry cannot crowd out the others.
            string label = peer.Length <= 23 ? peer : peer[..(char.IsHighSurrogate(peer[21]) ? 21 : 22)] + "…";
            if (summary.Length + 3 + label.Length > 127) break;
            summary += (online.Contains(peer) ? "\n✓ " : "\n○ ") + label;
        }
        return summary;
    }

    internal static bool DarkTaskbar()
    {
        if (SystemInformation.HighContrast) return SystemColors.Window.GetBrightness() < 0.5;
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 1) is 0;
        }
        catch (Exception) { return false; }
    }

    // 8D Round. Draw both states on the same 16-unit grid. Only the inner
    // stroke changes. Supersampling keeps the sub-pixel green rim at 100% DPI.
    internal static Bitmap Draw(int size, bool connected, bool dark)
    {
        using var large = new Bitmap(size * 4, size * 4, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(large))
        {
            g.ScaleTransform(large.Width / 16f, large.Height / 16f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var green = dark ? Color.FromArgb(53, 223, 114) : Color.FromArgb(11, 171, 67);
            using var outline = new Pen(green, 2.95f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var fill = new Pen(Color.FromArgb(198, 252, 37), 1.95f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var eyes = new SolidBrush(dark ? Color.FromArgb(242, 247, 255) : Color.FromArgb(20, 27, 35));
            void Arrow(Pen pen, bool right)
            {
                float X(float x) => right ? 16 - x : x;
                g.DrawLine(pen, X(1.4f), 8.3f, X(7.25f), 8.3f);
                g.DrawLines(pen, new PointF[] { new(X(3.5f), 4.3f), new(X(7.45f), 8.3f), new(X(3.5f), 12.3f) });
            }
            Arrow(outline, false);
            if (connected) Arrow(fill, false);
            Arrow(outline, true);
            if (connected) Arrow(fill, true);
            g.FillRectangle(eyes, 5.5f, 1.5f, 2, 2);
            g.FillRectangle(eyes, 8.5f, 1.5f, 2, 2);
        }
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var output = Graphics.FromImage(bitmap);
        output.InterpolationMode = InterpolationMode.HighQualityBicubic;
        output.PixelOffsetMode = PixelOffsetMode.Half;
        output.DrawImage(large, new Rectangle(0, 0, size, size));
        return bitmap;
    }

    internal static Icon CreateIcon(int size, bool connected, bool dark)
    {
        using var bitmap = Draw(size, connected, dark);
        IntPtr handle = bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { NativeMethods.DestroyIcon(handle); }
    }
}

internal partial class FrmScreen
{
    private readonly TrayConnection trayConnection = new();
    private LiteLink[] trayLinks;
    private Icon statusIcon;
    private bool trayStyleChanged = true;
    private int trayAlive = -1;

    internal void UpdateNotifyIcon()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { Common.DoSomethingInUIThread(UpdateNotifyIcon); return; }
        RefreshTray(true);
    }

    // The hub replaces its snapshot on attach/detach. Avoid formatting text,
    // accessing registry settings or creating GDI handles on steady-state ticks.
    private void RefreshTray(bool force = false)
    {
        var links = Common.Sk?.Hub.Active ?? Array.Empty<LiteLink>();
        int alive = 0;
        foreach (var link in links) if (link.Alive) alive++;
        bool previous = trayConnection.Connected;
        bool connected = trayConnection.Update(alive != 0, Environment.TickCount64);
        if (trayStyleChanged || previous != connected)
        {
            trayStyleChanged = false;
            try
            {
                Icon replacement = TrayConnection.CreateIcon(SystemInformation.SmallIconSize.Width, connected, TrayConnection.DarkTaskbar());
                var old = statusIcon;
                statusIcon = replacement;
                NotifyIcon.Icon = replacement;
                old?.Dispose();
            }
            catch (Exception error) { Logger.Log(error); }
        }
        if (!force && trayLinks == links && trayAlive == alive) return;
        trayLinks = links;
        trayAlive = alive;
        SetTrayIconText(TrayConnection.Describe(Common.MachineName, MachineStuff.MachineMatrix,
            links.Where(link => link.Alive).Select(link => link.ConnectedName)));
    }
}
