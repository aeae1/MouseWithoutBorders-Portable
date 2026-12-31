// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

// All previews use the desktop renderer, but never send movement or change
// resistance. Only the appearance controls write to the process-wide EdgeLook.
internal sealed class EdgeEffectsWindow : System.Windows.Forms.Form
{
    private static readonly (string Name, Color Tint)[] Colors =
    [
        ("Jade", Color.FromArgb(0, 205, 185)), ("Sky", Color.FromArgb(43, 166, 255)),
        ("Violet", Color.FromArgb(170, 119, 255)), ("Rose", Color.FromArgb(255, 82, 135)),
        ("Amber", Color.FromArgb(255, 169, 38)), ("Lime", Color.FromArgb(153, 222, 36)),
        ("White", Color.White),
    ];
    private static readonly (string Name, string Unit, int Min, int Max, string Tip)[] Ranges =
    [
        ("Length", "px", 60, 480, "How far the animation extends along the edge."),
        ("Depth", "px", 12, 120, "How far the animation reaches into your screen."),
        ("Opacity", "%", 10, 100, "Higher values make the animation easier to see."),
        ("Speed", "%", 0, 200, "Animation speed. At zero, the effect still tracks your push."),
        ("Fade", "ms", 50, 1000, "How long the effect takes to fade away."),
        ("Approach", "px", 0, 500, "Start glowing this far from an edge you can cross. Zero turns off the early glow. Only pushing at the edge counts toward a switch."),
    ];

    private static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 118, 91);
    private static Color Secondary => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(74, 94, 89);
    private static Color Rule => SystemInformation.HighContrast ? SystemColors.ControlDark : Color.FromArgb(212, 222, 218);
    private static Color Ink => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(22, 43, 39);
    private readonly Panel body = new() { Name = "effectsBody" };
    private readonly ToolTip tips = new() { AutoPopDelay = 11000 };
    private readonly Timer timer = new() { Interval = 15 };
    private int nextGroup;
    private readonly Sample preview;
    private readonly Swatch[] styles = new Swatch[Enum.GetValues<EdgeStyle>().Length];
    private readonly Swatch[] palette = new Swatch[Colors.Length];
    private readonly Label[] captions = new Label[Ranges.Length], units = new Label[Ranges.Length];
    private readonly TrackBar[] sliders = new TrackBar[Ranges.Length];
    private readonly NumericUpDown[] numbers = new NumericUpDown[Ranges.Length];
    private readonly CheckBox auto, enabled, pulse, exit, arrival;
    private readonly Label previewLabel, pressureLabel, styleLabel, colorLabel, tuningLabel, eventLabel, info, footer;
    private readonly ComboBox side, background;
    private enum Backdrop { Dark, Matching, White, Gray, Busy }
    private readonly TrackBar pressure;
    private readonly Button custom, reset, copy, close;
    private Font heading, display;
    private bool syncing, arranging, ticking;
    private long start = EdgeLab.Now, messageUntil;
    private float phase, sampleAlpha = 1;
    private bool arriving;
    private const string Session = "Applies on this PC until MWB exits.";
    // Reserve the first third of the scrubber for travel toward the edge.
    // Contact is always zero and the rest still represents true pressure.
    private const int Lead = 50;

    private sealed class Sample : Panel
    {
        public Sample() { DoubleBuffered = ResizeRedraw = true; AccessibleRole = AccessibleRole.Graphic; }
    }

    private sealed class Swatch : Button
    {
        internal Action<Graphics> Draw;
        internal bool Selected;
        internal Swatch()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            DoubleBuffered = ResizeRedraw = true;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            Draw?.Invoke(g);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1));
        }
    }

    internal EdgeEffectsWindow()
    {
        SuspendLayout();
        body.SuspendLayout();
        Name = "edgeEffectsWindow";
        Text = "Edge animations · Mouse Without Borders";
        AutoScaleMode = AutoScaleMode.None;
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScroll = true;
        DoubleBuffered = true;
        BackColor = SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 249, 247);
        ForeColor = Ink;
        StandaloneBranding.Apply(this);
        Controls.Add(body);
        body.Paint += Dividers;

        previewLabel = Caption("Preview", true);
        side = Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Preview edge" },
            "Side", "Preview any edge. This does not change the computer layout.");
        side.Items.AddRange(["Left", "Right", "Top", "Bottom"]);
        side.SelectedIndex = 0;
        side.SelectedIndexChanged += (_, _) => RefreshArt();
        background = Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Preview background" },
            "Background", "Compare contrast across all swatches. Match effect color uses the exact selected color. These samples never capture your screen.");
        background.Items.AddRange(["Dark background", "Match effect color", "White background", "Gray background", "Busy pattern"]);
        background.SelectedIndex = (int)Backdrop.Dark;
        background.SelectedIndexChanged += (_, _) => RefreshArt();
        preview = Add(new Sample { AccessibleName = "Simulated edge approach and pressure" }, "Preview",
            "The preview shows distance until contact, then progress toward a switch. It never moves your pointer.");
        preview.Paint += DrawSample;
        pressureLabel = Caption("");
        pressure = Add(new TrackBar { Minimum = 0, Maximum = 100, Value = 56, AutoSize = false,
            TickStyle = TickStyle.None, AccessibleName = "Preview approach and push" },
            "Pressure", "Drag from left to right to approach, touch the edge and push to 100%. Dragging pauses Auto.");
        pressure.ValueChanged += (_, _) =>
        {
            if (ticking || syncing) return;
            auto.Checked = false;
            RefreshArt();
        };
        auto = Check("Auto", "Auto", "Loop a slow approach and push so you can see each stage of a crossing.", () =>
        {
            start = EdgeLab.Now;
            arriving = false;
            sampleAlpha = 1;
            RefreshArt();
        });
        styleLabel = Caption("Animation", true);
        foreach (var style in Enum.GetValues<EdgeStyle>())
        {
            string tip = style switch
            {
                EdgeStyle.Mist => "Soft color, light and shadow centered on the pointer. This is the default.",
                EdgeStyle.Haze => "A broad, diffuse glow with no shadow. Best on darker backgrounds.",
                EdgeStyle.Frost => "A concentrated white center with stronger contrast on light backgrounds.",
                EdgeStyle.Plume => "A narrow glow that reaches farther into the screen as you push.",
                EdgeStyle.Silk => "A thin, soft glow that spreads along the edge.",
                EdgeStyle.Eclipse => "A luminous crescent against a dark disc.",
                EdgeStyle.Orbit => "A hollow white ring with a black outline for contrast on light and dark screens.",
                EdgeStyle.Pearl => "A small glossy dot with a soft halo.",
                EdgeStyle.Comet => "A bright head with a tapering trail of dots.",
                EdgeStyle.Prism => "A diamond split into light and dark halves.",
                EdgeStyle.Veil => "Wisps of light and shade along the edge.",
                EdgeStyle.Beacon => "Three contrasting dots spread apart as you push.",
                _ => style.ToString(),
            };
            var tile = Add(new Swatch { Text = style.ToString(), AccessibleName = style.ToString() },
                "Style" + style, tip);
            styles[(int)style] = tile;
            tile.Draw = g => DrawTile(g, tile, style);
            tile.Click += (_, _) => Change(EdgeLook.Current with { Style = style });
        }

        enabled = Check("Show effects on this PC", "Enabled",
            "Turn desktop feedback on or off. The preview stays available. Default is on.",
            () => Change(EdgeLook.Current with { Enabled = enabled.Checked }));
        colorLabel = Caption("Color", true);
        for (int i = 0; i < palette.Length; i++)
        {
            var (name, tint) = Colors[i];
            var chip = Add(new Swatch { AccessibleName = name }, "Color" + i, name + "  ·  " + Hex(tint));
            palette[i] = chip;
            chip.Draw = g => DrawChip(g, chip, tint);
            chip.Click += (_, _) => Change(EdgeLook.Current with { Color = tint });
        }
        custom = ActionButton("Custom…", "Custom", "Choose any color for the effect.", () =>
        {
            using var picker = new ColorDialog { FullOpen = true, Color = EdgeLook.Current.Color };
            if (picker.ShowDialog(this) == DialogResult.OK) Change(EdgeLook.Current with { Color = picker.Color });
        });
        tuningLabel = Caption("Size and timing", true);
        var baseline = Values(EdgeLook.Default);
        for (int i = 0; i < Ranges.Length; i++)
        {
            var row = Ranges[i];
            int slot = i;
            string help = $"{row.Tip} Default is {baseline[i]} {row.Unit}.";
            captions[i] = Caption(row.Name);
            units[i] = Caption(row.Unit);
            Tip(captions[i], help);
            Tip(units[i], help);
            sliders[i] = Add(new TrackBar { Minimum = row.Min, Maximum = row.Max, AutoSize = false,
                TickStyle = TickStyle.None, LargeChange = Math.Max(1, (row.Max - row.Min) / 12),
                AccessibleName = row.Name }, row.Name, help);
            numbers[i] = Add(new NumericUpDown { Minimum = row.Min, Maximum = row.Max,
                TextAlign = HorizontalAlignment.Right, AccessibleName = row.Name + " in " + row.Unit }, row.Name + "Value", help);
            sliders[i].ValueChanged += (_, _) => Tune(slot, sliders[slot].Value);
            numbers[i].ValueChanged += (_, _) => Tune(slot, (int)numbers[slot].Value);
        }
        eventLabel = Caption("While switching", true);
        pulse = Check("Accent stronger pushes", "Pulse",
            "Respond to how hard you push. Progress still follows your resistance setting. Default is on.",
            () => Change(EdgeLook.Current with { Pulse = pulse.Checked }));
        exit = Check("Flash on exit", "Exit", "Finish the push with a brief effect when crossing. Default is off.",
            () => Change(EdgeLook.Current with { ShowExit = exit.Checked }));
        arrival = Check("Show on arrival", "Arrival", "Highlight the entry edge when the pointer reaches this PC. Default is on.",
            () => Change(EdgeLook.Current with { ShowArrival = arrival.Checked }));
        info = Caption("");
        info.ForeColor = Secondary;
        footer = Caption(Session);
        footer.ForeColor = Secondary;
        reset = ActionButton("Reset", "Reset", "Restore all animation defaults. Resistance stays the same.", () => Change(EdgeLook.Default));
        copy = ActionButton("Copy settings", "Copy",
            "Copy the animation settings as text. Clipboard sharing may send this to paired PCs.", CopySettings);
        close = ActionButton("Close", "Close", "Keep the current settings until MWB exits.", Close);
        CancelButton = close;
        timer.Tick += (_, _) => Advance();
        VisibleChanged += (_, _) => UpdateClock();
        Resize += (_, _) => UpdateClock();
        UpdateFonts();
        ClientSize = new Size(U(864), U(610));
        MinimumSize = new Size(530, 384);
        Change(EdgeLook.Current);
        body.ResumeLayout(false);
        ResumeLayout(true);
    }

    private T Add<T>(T item, string suffix, string help = null) where T : Control
    {
        item.Name = "effects" + suffix;
        item.TabIndex = body.Controls.Count;
        body.Controls.Add(item);
        if (help != null) Tip(item, help);
        return item;
    }

    private void Tip(Control c, string help)
    {
        c.AccessibleDescription = help;
        tips.SetToolTip(c, help);
    }

    private Label Caption(string text, bool title = false) =>
        Add(new Label { Text = text, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false, AutoEllipsis = true, Tag = title, ForeColor = title ? Accent : Ink }, "Label" + body.Controls.Count);

    private Button ActionButton(string text, string suffix, string help, Action run)
    {
        var button = Add(new Button { Text = text, UseVisualStyleBackColor = true }, suffix, help);
        button.Click += (_, _) => run();
        return button;
    }

    private CheckBox Check(string text, string suffix, string help, Action change)
    {
        var box = Add(new CheckBox { Text = text, AutoSize = false }, suffix, help);
        box.CheckedChanged += (_, _) => { if (!syncing) change(); };
        return box;
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    private static int[] Values(EdgeLook look) => [look.Length, look.Depth, look.Opacity, look.Speed, look.Fade, look.Approach];

    private void Tune(int slot, int value)
    {
        if (syncing) return;
        var look = EdgeLook.Current;
        Change(slot switch
        {
            0 => look with { Length = value },
            1 => look with { Depth = value },
            2 => look with { Opacity = value },
            3 => look with { Speed = value },
            4 => look with { Fade = value },
            _ => look with { Approach = value },
        });
    }

    private void Change(EdgeLook look)
    {
        syncing = true;
        try
        {
            EdgeLook.Current = look;
            enabled.Checked = look.Enabled;
            pulse.Checked = look.Pulse;
            exit.Checked = look.ShowExit;
            arrival.Checked = look.ShowArrival;
            pressure.Minimum = look.Approach > 0 ? -Lead : 0;
            pressureLabel.Text = look.Approach > 0 ? "Approach → Push" : "Pressure";
            info.Text = look.Approach > 0 ? "The glow stays on near the edge. Push to 100% to cross." :
                "Early glow is off. Raise Approach to see it before contact.";
            int[] values = Values(look);
            for (int i = 0; i < values.Length; i++)
            {
                sliders[i].Value = values[i];
                numbers[i].Value = values[i];
            }
            foreach (var tile in styles)
            {
                tile.Selected = tile == styles[(int)look.Style];
                tile.AccessibleName = tile.Text + (tile.Selected ? ", selected" : "");
            }
            for (int i = 0; i < palette.Length; i++)
            {
                palette[i].Selected = look.Color.ToArgb() == Colors[i].Tint.ToArgb();
                palette[i].AccessibleName = Colors[i].Name + (palette[i].Selected ? ", selected" : "");
                palette[i].Invalidate();
            }
            colorLabel.Text = "Color   " + Hex(look.Color);
            styleLabel.Text = "Animation   ·   " + look.Style;
            messageUntil = 0;
            footer.Text = Session;
        }
        finally { syncing = false; }
        RefreshArt();
        UpdateClock();
    }

    private void CopySettings()
    {
        var l = EdgeLook.Current;
        try
        {
            System.Windows.Forms.Clipboard.SetText($"MWB Edge Lab · {l.Style} {Hex(l.Color)} · enabled {l.Enabled}\r\n" +
                $"Length {l.Length} px · Depth {l.Depth} px · Opacity {l.Opacity}% · Speed {l.Speed}% · Fade {l.Fade} ms\r\n" +
                $"Approach {l.Approach} px · Push accent {l.Pulse} · Exit {l.ShowExit} · Arrival {l.ShowArrival}");
            footer.Text = "Animation settings copied.";
        }
        catch (System.Runtime.InteropServices.ExternalException) { footer.Text = "Clipboard busy. Try again."; }
        messageUntil = EdgeLab.Now + 3000;
        UpdateClock();
    }

    private void UpdateClock()
    {
        if (close == null || IsDisposed || Disposing) return;
        timer.Enabled = Visible && WindowState != FormWindowState.Minimized &&
            (auto.Checked || EdgeLook.Current.Speed != 0 || messageUntil != 0);
    }

    private void Advance()
    {
        long now = EdgeLab.Now;
        if (messageUntil != 0 && now >= messageUntil)
        {
            messageUntil = 0;
            footer.Text = Session;
            UpdateClock();
        }
        var l = EdgeLook.Current;
        if (l.Speed == 0 && !auto.Checked) return;
        long elapsed = Math.Max(0, now - start);
        phase = elapsed * l.Speed % 100000 / 100000f;
        if (auto.Checked)
        {
            // A slowed-down demonstration, independent of the live input path.
            var frame = PreviewAt(l, elapsed);
            bool restart = frame.Value < pressure.Value || (frame.Value >= 0 && pressure.Value < 0);
            arriving = frame.Arriving;
            sampleAlpha = frame.Alpha;
            ticking = true;
            try { pressure.Value = frame.Value; }
            finally { ticking = false; }
            if (restart) { RefreshArt(); return; }
        }
        // Keep the main preview at full cadence. Stagger secondary
        // swatches so they do not compete with each other and the live edge.
        // An explicit edit still repaints the entire gallery immediately.
        preview.Invalidate();
        const int groups = 4;
        for (int i = nextGroup; i < styles.Length; i += groups) styles[i].Invalidate();
        nextGroup = (nextGroup + 1) % groups;
    }

    internal static (int Value, bool Arriving, float Alpha) PreviewAt(EdgeLook look, long elapsed)
    {
        const int push = 2400, step = push / 100;
        int approach = look.Approach > 0 ? Lead * step : 0;
        int exit = look.ShowExit ? look.Fade : 0;
        int duration = approach + push + exit + (look.ShowArrival ? look.Fade : 0);
        int position = (int)(elapsed % duration);
        int after = position - approach - push;
        if (after < 0) return (position / step - approach / step, false, 1f);
        return (100, after >= exit, 1f - after % look.Fade / (float)look.Fade);
    }

    private void RefreshArt()
    {
        if (close == null) return;
        preview.Invalidate();
        foreach (var tile in styles) tile.Invalidate();
        UpdateClock();
    }

    private static void DrawChip(Graphics g, Swatch chip, Color c)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float d = Math.Max(8, Math.Min(chip.Width, chip.Height) - 4);
        float x = (chip.Width - d) / 2, y = (chip.Height - d) / 2;
        using var fill = new SolidBrush(c);
        using var ring = new Pen(chip.Selected ? Accent : Rule, chip.Selected ? Math.Max(2, d / 12) : 1);
        g.FillEllipse(fill, x + 3, y + 3, d - 6, d - 6);
        g.DrawEllipse(ring, x, y, d, d);
        if (!chip.Selected) return;
        using var mark = new Pen(ReadableInk(c), Math.Max(1.5f, d / 13));
        g.DrawLines(mark, new PointF[] { new(x + d * .31f, y + d * .51f), new(x + d * .45f, y + d * .65f), new(x + d * .70f, y + d * .35f) });
    }

    private static void Center(Graphics g, string text, Font font, Color ink, Rectangle bounds)
    {
        TextRenderer.DrawText(g, text, font, bounds, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private void DrawTile(Graphics g, Swatch tile, EdgeStyle style)
    {
        int b = U(3), w = tile.Width, h = tile.Height, caption = Font.Height + U(6);
        var area = new Rectangle(b, b, w - 2 * b, h - caption - b);
        if (area.Width < 5 || area.Height < 5) return;
        using var border = new SolidBrush(tile.Selected ? Accent : Rule);
        using var bg = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Control : Color.White);
        g.FillRectangle(border, tile.ClientRectangle);
        if (!tile.Selected) g.FillRectangle(bg, 1, 1, w - 2, h - 2);
        PaintBackgroundSample(g, area, false);
        var look = EdgeLook.Current with { Style = style };
        float scale = Math.Min((area.Width - 2) / (float)look.Length, (area.Height - 2) / (float)look.Depth);
        var state = g.Save();
        g.SetClip(area);
        // During approach the main preview shows the early glow. Keep all
        // styles recognizable in the gallery even before contact.
        EdgeEffectArt.Draw(g, new PointF(w / 2f, area.Bottom - 1), "Bottom", look,
            pressure.Value < 0 ? .65f : pressure.Value * .01f, Intensity, phase, 1, scale);
        g.Restore(state);
        Center(g, tile.Text, tile.Selected ? heading : Font,
            tile.Selected ? SystemColors.HighlightText : Ink, new Rectangle(1, area.Bottom, w - 2, caption));
    }

    private float Intensity => .5f + .5f * MathF.Sin(phase * MathF.Tau);

    // Match the chosen color exactly, including custom colors. Only the
    // default dark preview uses a gradient or grid.
    private Color PaintBackgroundSample(Graphics g, Rectangle area, bool main)
    {
        var choice = (Backdrop)background.SelectedIndex;
        if (choice == Backdrop.Busy)
        {
            using var pattern = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(48, 62, 74), Color.FromArgb(218, 225, 230));
            g.FillRectangle(pattern, area);
            return Color.White;
        }
        if (choice == Backdrop.Dark && main)
        {
            using var gradient = new LinearGradientBrush(area, Color.FromArgb(17, 30, 44), Color.FromArgb(24, 49, 57), 22f);
            g.FillRectangle(gradient, area);
            using var lines = new Pen(Color.FromArgb(10, Color.White));
            int interval = U(28);
            for (int x = area.Width / 2 % interval; x < area.Width; x += interval) g.DrawLine(lines, x, 0, x, area.Height);
            for (int y = area.Height / 2 % interval; y < area.Height; y += interval) g.DrawLine(lines, 0, y, area.Width, y);
            return Color.FromArgb(237, 250, 254);
        }

        var color = choice switch
        {
            Backdrop.Matching => EdgeLook.Current.Color,
            Backdrop.White => Color.White,
            Backdrop.Gray => Color.Gray,
            _ => Color.FromArgb(19, 35, 47),
        };
        using var solid = new SolidBrush(color);
        g.FillRectangle(solid, area);
        return main ? ReadableInk(color) : Color.Empty;
    }

    // Black and white give the same contrast ratio at this luminance.
    internal static Color ReadableInk(Color c)
    {
        static double Linear(byte value)
        {
            double x = value / 255d;
            return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4);
        }
        double luminance = .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        return luminance > .17913 ? Color.Black : Color.White;
    }

    private void DrawSample(object sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        var bounds = preview.ClientRectangle;
        int w = bounds.Width, h = bounds.Height;
        if (w < 8 || h < 8 || display == null) return;
        Color ink = PaintBackgroundSample(g, bounds, true);

        string edge = (string)side.SelectedItem ?? "Left";
        if (arriving) edge = EdgeCue.Opposite(edge);
        PointF anchor = edge switch
        {
            "Left" => new(0, h * .5f), "Right" => new(w - 1, h * .5f),
            "Top" => new(w * .5f, 0), _ => new(w * .5f, h - 1),
        };
        var look = EdgeLook.Current;
        bool vertical = edge is "Left" or "Right";
        // Fit the longest effects without cutting off their progress markers.
        float scale = Math.Min(Font.Height / 16f, ((vertical ? h : w) - 4f) / look.Length);
        scale = Math.Min(scale, (vertical ? w : h) / 250f);
        bool approaching = pressure.Value < 0;
        if (approaching)
            EdgeEffectArt.DrawApproach(g, anchor, edge, look, 1f + pressure.Value / (float)Lead, phase, sampleAlpha, scale);
        else
        {
            float fill = arriving ? sampleAlpha : pressure.Value * .01f;
            EdgeEffectArt.Draw(g, anchor, edge, look, fill, fill == 0 ? 0 : Intensity, phase, sampleAlpha, scale);
        }

        int center = h / 2;
        if (!vertical) center += (int)((edge == "Top" ? 1 : -1) * h * .14f);
        string stage = arriving ? "Arrival" : pressure.Value == 100 ? "Ready to cross" : "Push " + edge.ToLowerInvariant();
        string reading = $"{pressure.Value}%";
        if (approaching)
        {
            int distance = Math.Max(1, (int)Math.Round(-pressure.Value * look.Approach / (float)Lead));
            reading = $"{distance} px";
            stage = $"To the {edge.ToLowerInvariant()} edge";
        }
        if ((Backdrop)background.SelectedIndex == Backdrop.Busy)
        {
            int pad = U(5), height = display.Height + Font.Height + 2 * pad;
            int width = Math.Max(TextRenderer.MeasureText(reading, display).Width, TextRenderer.MeasureText(stage, heading).Width) + 2 * pad;
            using var badge = new SolidBrush(Color.FromArgb(223, 17, 30, 44));
            g.FillRectangle(badge, (w - width) / 2, center - height / 2, width, height);
        }
        Center(g, reading, display, ink, new Rectangle(0, center - display.Height / 2 - Font.Height / 2, w, display.Height));
        Center(g, stage, heading, ink, new Rectangle(0, center + display.Height / 2 - Font.Height / 2, w, Font.Height + 2));
    }

    private int U(int n) => (int)Math.Round(n * Math.Max(1f, Font.Height / 16f));
    private void UpdateFonts()
    {
        var prior = heading;
        heading = new Font(Font, FontStyle.Bold);
        foreach (Control c in body.Controls)
            if (c.Tag is true || c == enabled) c.Font = heading;
        prior?.Dispose();
        display?.Dispose();
        display = new Font(Font.FontFamily, U(38), FontStyle.Bold, GraphicsUnit.Pixel);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        if (close == null) return;
        UpdateFonts();
        PerformLayout();
    }

    private void Dividers(object sender, PaintEventArgs e)
    {
        using var pen = new Pen(Rule);
        int separator = (preview.Right + colorLabel.Left) / 2;
        int y = close.Top - U(10);
        e.Graphics.DrawLine(pen, separator, previewLabel.Top, separator, y - U(10));
        e.Graphics.DrawLine(pen, preview.Left, y, close.Right, y);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (arranging) return;
        arranging = true;
        try
        {
            base.OnLayout(e);
            if (close == null || IsDisposed || Disposing) return;
            int w = Math.Max(U(680), ClientSize.Width), h = Math.Max(U(484), ClientSize.Height);
            body.Size = new Size(w, h);
            body.SuspendLayout();
            try { Arrange(w, h); }
            finally { body.ResumeLayout(false); }
            body.Invalidate();
        }
        finally { arranging = false; }
    }

    private void Arrange(int w, int h)
    {
        int m = U(17), gap = U(8), row = U(28);
        int left = m, right = w - m;
        int col2 = w * 59 / 100 + m, first = col2 - left - 2 * m, second = right - col2;
        int y = h - row - U(14);
        close.SetBounds(right - U(76), y, U(76), row);
        reset.SetBounds(close.Left - gap - U(76), y, U(76), row);
        copy.SetBounds(reset.Left - gap - U(118), y, U(118), row);
        footer.SetBounds(m, y, copy.Left - m - gap, row);
        int bottom = y - U(22);

        y = U(12);
        int edgeWidth = U(90), backWidth = U(160);
        background.SetBounds(left + first - backWidth, y + (row - background.PreferredHeight) / 2, backWidth, background.PreferredHeight);
        side.SetBounds(background.Left - gap - edgeWidth, y + (row - side.PreferredHeight) / 2, edgeWidth, side.PreferredHeight);
        previewLabel.SetBounds(left, y, side.Left - gap - left, row);
        enabled.SetBounds(col2, y, second, row);

        y += row + gap;
        int available = bottom - y;
        int hero = Math.Clamp(available - U(302), available * 33 / 100, available * 42 / 100);
        preview.SetBounds(left, y, first, hero);
        int next = y + hero + gap;
        pressureLabel.SetBounds(left, next, U(119), row);
        auto.SetBounds(left + first - U(65), next, U(65), row);
        pressure.SetBounds(pressureLabel.Right, next, auto.Left - gap - pressureLabel.Right, row);
        styleLabel.SetBounds(left, next + row + gap, first, row);

        next = styleLabel.Bottom + U(3);
        int rows = (styles.Length + 3) / 4;
        int tileH = (bottom - next - (rows - 1) * gap) / rows;
        for (int i = 0; i < styles.Length; i++)
        {
            int a = left + (first + gap) * (i % 4) / 4, b = left + (first + gap) * (i % 4 + 1) / 4;
            styles[i].SetBounds(a, next + i / 4 * (tileH + gap), b - a - gap, tileH);
        }

        custom.SetBounds(right - U(92), y, U(92), row);
        colorLabel.SetBounds(col2, y, second - custom.Width - gap, row);
        int swatch = U(32);
        y += row + U(3);
        for (int i = 0; i < palette.Length; i++)
        {
            int x = col2 + (second - swatch) * i / (palette.Length - 1);
            palette[i].SetBounds(x, y, swatch, swatch);
        }
        y += swatch + gap;
        tuningLabel.SetBounds(col2, y, second, row);
        y += row;
        int last = bottom - U(38);
        int toggleH = Math.Max(U(23), Math.Min(U(31), available / 15));
        int eventY = last - toggleH * 3 - row;
        int step = (eventY - y) / Ranges.Length;
        int label = Math.Max(U(73), TextRenderer.MeasureText("Approach", Font).Width + U(3));
        int unit = Math.Max(U(33), TextRenderer.MeasureText("ms", Font).Width + U(5));
        int num = U(66);
        for (int i = 0; i < Ranges.Length; i++)
        {
            int top = y + i * step;
            int nh = numbers[i].PreferredHeight;
            int rh = Math.Min(step, row);
            captions[i].SetBounds(col2, top, label, step);
            sliders[i].SetBounds(col2 + label, top + (step - rh) / 2, second - label - unit - num - gap, rh);
            numbers[i].SetBounds(right - unit - num, top + (step - nh) / 2, num, nh);
            units[i].SetBounds(right - unit + U(3), top, unit - U(3), step);
        }
        eventLabel.SetBounds(col2, eventY, second, row);
        pulse.SetBounds(col2, eventLabel.Bottom, second, toggleH);
        exit.SetBounds(col2, pulse.Bottom, second, toggleH);
        arrival.SetBounds(col2, exit.Bottom, second, toggleH);
        info.SetBounds(col2, last, second, bottom - last);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            tips.Dispose();
            heading?.Dispose();
            display?.Dispose();
        }
        base.Dispose(disposing);
    }
}
#endif
