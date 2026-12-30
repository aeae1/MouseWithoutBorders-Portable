// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
#if PORTABLE_SINGLE_FILE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private FolderButton receivingFolderPath;
    private CheckBox installationStartup;
    private bool refreshingInstallation;

    // Keep options directly in each section. Nested, autosizing tables for every
    // option multiply preferred-size passes when a hidden tab becomes visible.
    internal sealed class SettingsStack : Panel
    {
        private bool updatingWidths, arranging;
        private int constrainedWidth = -1;
        private readonly bool sideBySide;
        private readonly int rowMargin;
        internal SettingsStack(bool sideBySide = false, bool compact = false)
        {
            this.sideBySide = sideBySide;
            rowMargin = compact ? 0 : 1;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Dock = DockStyle.Top; Margin = new Padding(0); Padding = new Padding(2);
        }
        internal void Add(Control control)
        {
            control.Dock = DockStyle.None; control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            control.Margin = new Padding(3, rowMargin, 3, rowMargin);
            Controls.Add(control);
        }
        private int ColumnWidth(int width) => Math.Max(1, (width - Padding.Horizontal) /
            (sideBySide ? Math.Max(1, Controls.Count) : 1));
        private int ChildWidth(Control child, int width) => Math.Max(40, ColumnWidth(width) - child.Margin.Horizontal);
        private int Measure(Control child, int width) => child.AutoSize ? child.GetPreferredSize(
            new Size(ChildWidth(child, width), 0)).Height : child.Height;
        public override Size GetPreferredSize(Size proposedSize)
        {
            int width = proposedSize.Width > 0 && proposedSize.Width < int.MaxValue ? proposedSize.Width : Width;
            int height = 0;
            foreach (Control child in Controls)
            {
                int rowHeight = Measure(child, width) + child.Margin.Vertical;
                height = sideBySide ? Math.Max(height, rowHeight) : height + rowHeight;
            }
            return new Size(width, height + Padding.Vertical);
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging) return;
            arranging = true;
            try
            {
                int y = Padding.Top, x = Padding.Left, bottom = Padding.Top;
                foreach (Control child in Controls)
                {
                    // Resolve wrapping at the new width before measuring height.
                    // SetBounds can relayout a nested section; using its old height
                    // afterwards leaves empty rows and an inflated scroll range.
                    child.Width = ChildWidth(child, ClientSize.Width);
                    int height = Measure(child, ClientSize.Width);
                    child.SetBounds(x + child.Margin.Left, y + child.Margin.Top,
                        ChildWidth(child, ClientSize.Width), height);
                    bottom = Math.Max(bottom, child.Bottom + child.Margin.Bottom);
                    if (sideBySide) x += ColumnWidth(ClientSize.Width);
                    else y = bottom;
                }
                int needed = bottom + Padding.Bottom;
                if (Height != needed) Height = needed;
            }
            finally { arranging = false; }
        }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateChildWidths();
        }
        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            UpdateChildWidths(force: true);
        }
        private void UpdateChildWidths(bool force = false)
        {
            // Changing height alone must not invalidate every child's measurement.
            if (updatingWidths || (!force && constrainedWidth == ClientSize.Width)) return;
            updatingWidths = true; constrainedWidth = ClientSize.Width;
            SuspendLayout();
            try
            {
                foreach (Control child in Controls)
                    if (child is Label or CheckBox or FlowLayoutPanel)
                    {
                        var maximum = new Size(ChildWidth(child, ClientSize.Width), 0);
                        if (child.MaximumSize != maximum) child.MaximumSize = maximum;
                    }
            }
            finally { ResumeLayout(true); updatingWidths = false; }
        }
    }

    private static Label Explanation(string text) => new() { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, UseMnemonic = false };
    private static SettingsStack Section(string title, bool compact = false)
    {
        var stack = new SettingsStack(compact: compact);
        stack.Add(new Label { Text = title, AutoSize = true, ForeColor = Color.DarkGreen, UseMnemonic = false });
        return stack;
    }
    private void SetOptionTip(Control option, string defaults, string explanation)
    {
        string text = explanation ?? toolTip.GetToolTip(option);
        if (defaults != null) text = (string.IsNullOrWhiteSpace(text) ? "" : text + "\n\n") + "Default: " + defaults + ".";
        toolTip.SetToolTip(option, text);
    }
    private void AddOption(SettingsStack parent, CheckBox option, string defaults, string explanation = null)
    {
        option.AutoSize = true; option.ResetFont();
        SetOptionTip(option, defaults, explanation);
        parent.Add(option);
    }
    private static Button SettingsButton(string text, EventHandler click = null)
    {
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 4) };
        if (click != null) button.Click += click;
        return button;
    }
    private static FlowLayoutPanel Actions(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0) };
        foreach (var control in controls)
        {
            control.Dock = DockStyle.None; control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            control.Margin = new Padding(3, 1, 8, 1); flow.Controls.Add(control);
        }
        return flow;
    }
    private void HostStack(TabPage tab, Control content)
    {
        tab.AutoScroll = true; tab.Padding = new Padding(4);
        tab.Controls.Add(content); content.Dock = DockStyle.Top;
        RegisterDisabledOptionTips(content);
    }

    private CheckBox backgroundNotifications;
    private Control disabledOptionTipTarget;
    private ToolTip disabledOptionTip;
    private System.Windows.Forms.Timer disabledTipTimer;

    private void HideDisabledTip()
    {
        disabledTipTimer?.Stop();
        if (disabledOptionTipTarget?.Parent is { IsDisposed: false } host)
            disabledOptionTip?.Hide(host);
        disabledOptionTipTarget = null;
    }

    private void ShowDisabledTip(object sender, EventArgs e)
    {
        disabledTipTimer.Stop();
        var child = disabledOptionTipTarget;
        if (child is not { IsDisposed: false, Enabled: false, Visible: true, Parent: { } host } ||
            !ContainsFocus || Control.MouseButtons != MouseButtons.None ||
            host.GetChildAtPoint(host.PointToClient(Control.MousePosition), GetChildAtPointSkip.Invisible) != child)
        {
            HideDisabledTip();
            return;
        }
        disabledOptionTip ??= new ToolTip(components);
        disabledOptionTip.Show(toolTip.GetToolTip(child), host, child.Left, child.Bottom + 4, toolTip.AutoPopDelay);
    }

    private void RegisterDisabledOptionTips(Control host)
    {
        // Disabled controls receive no hover events. Wait on their enabled
        // parent, then check the hit target again after the delay.
        if (disabledTipTimer == null)
        {
            disabledTipTimer = new System.Windows.Forms.Timer(components);
            disabledTipTimer.Tick += ShowDisabledTip;
            tabControlSetting.SelectedIndexChanged += (_, _) => HideDisabledTip();
        }
        host.MouseMove += (_, e) =>
        {
            var child = host.GetChildAtPoint(e.Location, GetChildAtPointSkip.Invisible);
            if (child == disabledOptionTipTarget && child?.Enabled == false) return;
            bool reshow = disabledOptionTipTarget != null;
            HideDisabledTip();
            if (child?.Enabled != false || string.IsNullOrEmpty(toolTip.GetToolTip(child))) return;
            disabledOptionTipTarget = child;
            disabledTipTimer.Interval = reshow ? toolTip.ReshowDelay : toolTip.InitialDelay;
            disabledTipTimer.Start();
        };
        host.MouseLeave += (_, _) =>
        {
            if (disabledOptionTipTarget?.Parent == host) HideDisabledTip();
        };
        foreach (Control child in host.Controls)
            if (child.HasChildren) RegisterDisabledOptionTips(child);
    }

    private string ReceivingFolderText() => string.IsNullOrEmpty(Setting.Values.DefaultReceivingFolder)
        ? TransferReceivePreferences.DesktopFolder : Setting.Values.DefaultReceivingFolder;
    private void ChooseReceivingFolder(object sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose the default receiving folder on this PC", UseDescriptionForTitle = true, SelectedPath = ReceivingFolderText() };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string folder = TransferReceivePreferences.NormalizeFolder(dialog.SelectedPath);
            TransferReceivePreferences.ValidateWritable(folder);
            Setting.Values.SetDefaultReceivingFolder(folder); RefreshFolderButton();
        }
        catch (Exception error) { SettingsError(error); }
    }
    private void ResetReceivingFolder(object sender, EventArgs e)
    {
        try { Setting.Values.SetDefaultReceivingFolder(""); RefreshFolderButton(); }
        catch (Exception error) { SettingsError(error); }
    }
    private void SettingsError(Exception error)
    {
        Logger.Log("Settings: " + error.Message);
        MessageBox.Show(this, error.Message, "Could not change setting", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void AddPortableSettingsTab()
    {
        var tab = new TabPage { Text = "Installation", Name = "installationTab", BackColor = tabPageOther.BackColor };
        var content = Section(PortableApplication.IsInstalledCopy ? "Installed for your Windows account" : "Running as a portable copy");
        content.Add(Explanation(PortableApplication.IsInstalledCopy
            ? "Choose whether MWB starts when you sign in, or uninstall this copy."
            : "Run MWB from this folder, or install it for your Windows account and keep your current settings."));
        content.Add(new Label { Text = "Application location", AutoSize = true });
        content.Add(Explanation(PortableApplication.CurrentExecutablePath));
        content.Add(new Label { Text = "Preferences", AutoSize = true });
        content.Add(Explanation(PortableApplication.CurrentSettingsPath));
        content.Add(SettingsButton("Open folder", (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(PortableApplication.CurrentExecutablePath)) { UseShellExecute = true }); }
            catch (Exception error) { SettingsError(error); }
        }));
        if (PortableApplication.IsInstalledCopy)
        {
            installationStartup = new CheckBox { Text = "Start with Windows", Name = "installationStartup" };
            AddOption(content, installationStartup, null, "Start this installed copy when you sign in to Windows.");
            installationStartup.CheckedChanged += (_, _) =>
            {
                if (refreshingInstallation) return;
                try { PortableApplication.SetStartWithWindows(installationStartup.Checked); }
                catch (Exception error) { RefreshInstallationStartup(); SettingsError(error); }
            };
            RefreshInstallationStartup();
            tab.Enter += (_, _) => RefreshInstallationStartup();
            content.Add(SettingsButton("Uninstall…", UninstallInstalledCopy));
        }
        else content.Add(SettingsButton("Install for me…", InstallPortableCopyButton_Click));
        content.Add(Explanation("Your settings are saved beside MouseWithoutBorders.exe. The app does not install a Windows service, and updates are downloaded manually."));
        HostStack(tab, content); tabControlSetting.TabPages.Add(tab);
    }
    private void RefreshInstallationStartup()
    {
        refreshingInstallation = true;
        try { installationStartup.Checked = PortableApplication.IsStartWithWindowsEnabled(); }
        catch (Exception error) { SettingsError(error); }
        finally { refreshingInstallation = false; }
    }
    private void UninstallInstalledCopy(object sender, EventArgs e)
    {
        if (MessageBox.Show(this, "Uninstall this copy of Mouse Without Borders?", "Uninstall Mouse Without Borders",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var choice = MessageBox.Show(this, "Delete MouseWithoutBorders.prefs.json too?\n\nChoose No to keep your computer layout, security key, and preferences for a later reinstall.",
            "Delete preferences?", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (choice == DialogResult.Cancel) return;
        try
        {
            if (!SaveIpMappings()) return;
            Common.MainForm?.Quit(cleanup: true, isFormClosing: false,
                afterPreflight: () => PortableApplication.BeginUninstall(choice == DialogResult.Yes));
        }
        catch (Exception error) { SettingsError(error); }
    }

    private IEnumerable<Control.ControlCollection> PortableDiagnosticControls()
    {
        // About can follow Installation. Collect settings by page identity, independent of tab order.
        foreach (TabPage tab in tabControlSetting.TabPages)
        {
            if (tab == tabPageOther || tab == tabPageAdvancedSettings || tab.Name is "networkTab" or "installationTab")
                foreach (var collection in VisibleCollections(tab)) yield return collection;
        }
    }
    private static IEnumerable<Control.ControlCollection> VisibleCollections(Control parent)
    {
        yield return parent.Controls;
        foreach (Control child in parent.Controls)
            if (child is not GroupBox && child.HasChildren)
                foreach (var collection in VisibleCollections(child)) yield return collection;
    }
}
#endif
