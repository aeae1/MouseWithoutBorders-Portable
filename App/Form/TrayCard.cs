// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace MouseWithoutBorders;

internal sealed record TrayDesk(string Local, string[] Slots, bool TwoRows, string[] Online);

// A single opaque frame. No controls, timers or connection queries in the painter.
internal static class TrayCard
{
    internal static Bitmap Draw(TrayDesk desk, TransferActivitySnapshot activity, bool dark, int dpi)
    {
        double scale = Math.Clamp(dpi, 72, 768) / 96d;
        int Px(double n) => (int)Math.Round(n * scale, MidpointRounding.AwayFromZero);

        // Keep the bottom block anchored to the tray even if a transfer starts or ends.
        int gap = Px(6), tileHeight = Px(47), margin = Px(15), width = Px(352);
        int deskHeight = Px(38) + tileHeight + Px(13) + (desk.TwoRows ? tileHeight + gap : 0);
        int RowHeight(TransferLine line) => Px(line.Failed ? 32 : 62) + (line.Queued > 0 ? Px(18) : 0);
        int transfersHeight = activity.Lines.Sum(RowHeight) + (activity.More > 0 ? Px(20) : 0);
        if (transfersHeight > 0) transfersHeight += Px(12);
        var frame = new Bitmap(width, deskHeight + transfersHeight, PixelFormat.Format32bppRgb);
        try
        {
            using var g = Graphics.FromImage(frame);
            using var heading = new Font("Segoe UI Semibold", (float)(13.3 * scale), GraphicsUnit.Pixel);
            using var normal = new Font("Segoe UI", (float)(12.5 * scale), GraphicsUnit.Pixel);
            using var small = new Font("Segoe UI", (float)(11.5 * scale), GraphicsUnit.Pixel);
            bool contrast = SystemInformation.HighContrast;
            Color Pick(Color system, int lightRgb, int darkRgb) => contrast ? system :
                Color.FromArgb((dark ? darkRgb : lightRgb) | unchecked((int)0xff000000));
            Color background = Pick(SystemColors.Window, 0xfdfdfd, 0x272a30);
            Color primary = Pick(SystemColors.WindowText, 0x16232b, 0xf7f9fa);
            Color secondary = Pick(SystemColors.WindowText, 0x485867, 0xc5cdcf);
            Color border = Pick(SystemColors.WindowText, 0xd5dadd, 0x50545a);
            Color online = Pick(SystemColors.WindowText, 0x127a49, 0x77e6a8);
            Color offline = Pick(SystemColors.WindowText, 0x56626a, 0xb7bec8);
            Color localFill = Pick(SystemColors.Highlight, 0x006c56, 0x0f745f);
            Color reversed = Pick(SystemColors.HighlightText, 0xffffff, 0xffffff);
            int right = width - margin, inner = right - margin;
            g.Clear(background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // GDI ClearType on a temporary HDC blends with its scratch pixels,
            // leaving colored or black fringes. Blend into the final surface.
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                FormatFlags = StringFormatFlags.NoWrap,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            };
            using var edge = new Pen(border, Math.Max(1, Px(1)));
            g.DrawRectangle(edge, 0, 0, width - 1, frame.Height - 1);

            int Measure(string value, Font font) => (int)Math.Ceiling(g.MeasureString(value, font, 8192, format).Width);
            void Label(string value, Font font, Color color, int x, int y, int w, int h, StringAlignment align = StringAlignment.Near)
            {
                if (w <= 0 || string.IsNullOrEmpty(value)) return;
                using var brush = new SolidBrush(color);
                format.Alignment = align;
                g.DrawString(value, font, brush, new RectangleF(x, y, w, h), format);
            }

            void RoundBox(Rectangle rect, int radius, Color fill, Pen outline = null)
            {
                if (rect.Width < 1 || rect.Height < 1) return;
                int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
                using var path = new GraphicsPath();
                path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                using var brush = new SolidBrush(fill);
                g.FillPath(brush, path);
                if (outline != null) g.DrawPath(outline, path);
            }

            void Transfer(TransferLine line, int y)
            {
                if (line.Failed)
                {
                    using var badge = new SolidBrush(Pick(SystemColors.Highlight, 0xbf1733, 0xdb1637));
                    g.FillEllipse(badge, margin, y + Px(2), Px(16), Px(16));
                    Label("!", heading, reversed, margin, y, Px(16), Px(19), StringAlignment.Center);
                    Label(line.Title, heading, Pick(SystemColors.WindowText, 0xae142e, 0xffadb3),
                        margin + Px(24), y, inner - Px(24), Px(19));
                    return;
                }

                int percent = Math.Clamp(line.Percent, 0, 100);
                bool checking = percent == 100 && line.Status.Length != 0;
                string progress = checking ? line.Status : $"{percent}%";
                int badgeWidth = Math.Min(inner / 2, Measure(progress, heading) + Px(2));
                Label(line.Title, heading, primary, margin, y, inner - badgeWidth - gap, Px(19));
                Label(progress, heading, primary, right - badgeWidth, y, badgeWidth, Px(19), StringAlignment.Far);
                Color fill = line.Muted ? offline : line.Sending ? Pick(SystemColors.WindowText, 0x006bc4, 0x6dccff) : online;
                var track = new Rectangle(margin, y + Px(24), inner, Px(5));
                RoundBox(track, Px(3), Pick(SystemColors.Window, 0xd2dae0, 0x545e68), contrast ? edge : null);
                track.Width = (inner * percent + 50) / 100;
                RoundBox(track, Px(3), fill);
                int baseline = y + Px(33);
                string detail = checking ? "" : line.Status.Length != 0 ? line.Status : line.Eta;
                int detailWidth = detail.Length == 0 ? 0 : Math.Min(inner * 3 / 5, Measure(detail, normal) + Px(2));
                Label(detail, normal, secondary, right - detailWidth, baseline, detailWidth, Px(18), StringAlignment.Far);
                int leftWidth = inner - detailWidth - gap;
                if (line.Status.Length == 0 && line.Speed.Length > 0)
                {
                    int speedWidth = Math.Min(inner / 3, Measure(line.Speed, normal) + Px(2));
                    int x = Math.Min(margin + (inner - speedWidth) / 2, right - detailWidth - gap - speedWidth);
                    Label(line.Speed, normal, secondary, x, baseline, speedWidth, Px(18), StringAlignment.Center);
                    leftWidth = x - margin - gap;
                }
                Label(line.Remaining, normal, secondary, margin, baseline, leftWidth, Px(18));
            }

            int top = Px(12);
            foreach (TransferLine line in activity.Lines)
            {
                Transfer(line, top);
                if (line.Queued > 0)
                    Label($"+ {line.Queued} {(line.Queued == 1 ? "file" : "files")} queued", normal, secondary,
                        margin, top + Px(line.Failed ? 20 : 52), inner, Px(18));
                top += RowHeight(line);
            }
            if (activity.More > 0)
                Label($"+ {activity.More} more in File Transfers", normal, secondary, margin, top, inner, Px(18));
            if (transfersHeight > 0)
                g.DrawLine(edge, margin, transfersHeight, right, transfersHeight);

            var names = new string[4];
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var live = new HashSet<string>(desk.Online, StringComparer.OrdinalIgnoreCase);
            int last = 0, connected = 0;
            for (int i = 0; i < Math.Min(desk.Slots.Length, names.Length); i++)
            {
                string name = desk.Slots[i];
                if (string.IsNullOrWhiteSpace(name) || !known.Add(name)) continue;
                names[i] = name;
                last = i;
                if (!IsLocal(name) && live.Contains(name)) connected++;
            }
            bool IsLocal(string name) => string.Equals(name, desk.Local, StringComparison.OrdinalIgnoreCase);
            if (!known.Contains(desk.Local))
            {
                int index = Array.IndexOf(names, null);
                if (index >= 0)
                {
                    names[index] = desk.Local;
                    last = Math.Max(last, index);
                    known.Add(desk.Local);
                }
            }
            int peers = known.Count - (known.Contains(desk.Local) ? 1 : 0);
            string summary = peers == 0 ? "No other PCs configured" :
                $"{connected} of {peers} {(peers == 1 ? "PC" : "PCs")} connected";
            int summaryWidth = Measure(summary, normal) + Px(2);
            int headerY = transfersHeight + Px(12);
            Label("Mouse Without Borders", heading, primary, margin, headerY, inner - summaryWidth - gap, Px(18));
            Label(summary, normal, secondary, right - summaryWidth, headerY, summaryWidth, Px(18), StringAlignment.Far);

            int cols = desk.TwoRows ? 2 : last + 1;
            using var dashed = new Pen(border, edge.Width) { DashStyle = DashStyle.Dash };
            for (int i = 0; i < (desk.TwoRows ? 4 : cols); i++)
            {
                int col = i % cols;
                int x = margin + col * (inner + gap) / cols;
                int y = transfersHeight + Px(38) + (i / cols) * (tileHeight + gap);
                int w = margin + (col + 1) * (inner + gap) / cols - gap - x;
                var tile = new Rectangle(x, y, w - 1, tileHeight - 1);
                string name = names[i];
                if (name == null)
                {
                    RoundBox(tile, Px(6), background, dashed);
                    continue;
                }
                bool local = IsLocal(name), up = live.Contains(name);
                RoundBox(tile, Px(6), local ? localFill : Pick(SystemColors.Window, 0xf8f9fa, 0x31343a), local ? null : edge);

                // Preserve the suffix for PCs that share a prefix (e.g. DESKTOP-…).
                if (name.Length > 5 && Measure(name, heading) > w - gap)
                {
                    int count = Math.Min(14, name.Length - 4);
                    while (count > 1 && Measure(name[..count] + "…" + name[^3..], heading) > w - gap) count--;
                    name = name[..count] + "…" + name[^3..];
                }
                Label(name, heading, local ? reversed : up ? primary : offline, x + gap / 2, y + Px(4),
                    w - gap, Px(19), StringAlignment.Center);
                string state = local ? "This PC" : up ? "Online" : "Offline";
                Color ink = local ? reversed : up ? online : offline;
                int indent = local ? 0 : Px(11);
                int left = x + (w - Measure(state, small) - indent) / 2;
                if (!local)
                {
                    var dot = new Rectangle(left, y + Px(29), Px(6), Px(6));
                    using var brush = new SolidBrush(ink);
                    using var pen = new Pen(ink, edge.Width);
                    if (up) g.FillEllipse(brush, dot);
                    else g.DrawEllipse(pen, dot);
                }
                Label(state, small, ink, left + indent, y + Px(23), x + w - left - indent, Px(18));
            }
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }
}
