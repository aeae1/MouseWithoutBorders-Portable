using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class Rc8SettingsTests
{
    private string folder = null!, path = null!;
    [TestInitialize]
    public void Setup()
    {
        folder = Path.Combine(Path.GetTempPath(), "mwb-rc8-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder); path = Path.Combine(folder, "prefs.json");
    }
    [TestCleanup]
    public void Cleanup() { DurableTransfers.ResetAfterTests(); Directory.Delete(folder, true); }
    private MouseWithoutBorders.Class.Settings Settings(MouseWithoutBordersSettings? document = null)
    {
        document ??= new MouseWithoutBordersSettings(); document.Properties.SecurityKey.Value = "test-key";
        PortableSettingsStore.Write(path, JsonSerializer.Serialize(document, SettingsUtils.SerializerOptions));
        return new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
    }

    [TestMethod]
    public void ImportedSettingsLeaveHomeAloneByDefault()
    {
        var original = new MouseWithoutBordersSettings();
        original.Properties.SecurityKey.Value = "existing-key";
        var doc = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(original, SettingsUtils.SerializerOptions))!.AsObject();
        var options = doc["properties"]!.AsObject();
        options.Remove("EmergencyReturnEnabled");
        options.Remove("LiteUdp");
        PortableSettingsStore.Write(path, doc.ToJsonString());
        var migrated = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
        Assert.IsTrue(migrated.LiteUdp);
        Assert.IsFalse(migrated.EmergencyReturnEnabled);
        migrated.SetEmergencyReturnEnabled(true);
        var next = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
        Assert.IsTrue(next.EmergencyReturnEnabled);
        next.SetEmergencyReturnEnabled(false);
        Assert.IsFalse(PortableSettingsStore.Read(path).Properties.EmergencyReturnEnabled);
    }

    [TestMethod]
    public void AutomaticUdpCanBeDisabledAndSurvivesSettingsRecovery()
    {
        var source = Settings();
        Assert.IsTrue(source.LiteUdp);
        source.SetLiteUdp(false);
        Assert.IsFalse(PortableSettingsStore.Read(path).Properties.LiteUdp);
        File.Copy(path, path + ".bak", true);
        File.Delete(path);
        PortableApplication.SaveInitialSettings(path, PortableApplication.AppModeInstalled);
        var restored = PortableSettingsStore.Read(path);
        Assert.AreEqual("test-key", restored.Properties.SecurityKey.Value);
        Assert.IsFalse(restored.Properties.LiteUdp);
        Assert.AreEqual("Installed", restored.AppMode);
    }

    [TestMethod]
    public void OlderPreferencesKeepChoicesAndGetOnlyTheNewDefaults()
    {
        var old = PortableSettingsStore.Parse("{\"properties\":{\"SecurityKey\":{\"value\":\"test-key\"},\"MachineMatrixString\":[\"PC1\"],\"TransferFile\":false,\"DrawMouseCursor\":false,\"WrapMouse\":true}}");
        Assert.IsFalse(old.Properties.TransferFile); Assert.IsFalse(old.Properties.DrawMouseCursor); Assert.IsTrue(old.Properties.WrapMouse);
        Assert.AreEqual("PC1", old.Properties.MachineMatrixString.Single());
        Assert.AreEqual("", old.Properties.DefaultReceivingFolder); Assert.IsTrue(old.Properties.AutoCloseTransferWindow);
        Assert.IsTrue(old.Properties.OpenReceivedFolder);
        old.Properties.ShowClipboardAndNetworkStatusMessages = true; old.Properties.SameSubnetOnly = true;
        var settings = Settings(old);
        Assert.IsFalse(settings.ShowClipNetStatus); Assert.IsFalse(settings.SameSubNetOnly);
    }

    [TestMethod]
    public void NewPreferencesSurviveReloadInstallAndFailedSave()
    {
        var settings = Settings();
        settings.SetDefaultReceivingFolder(folder); settings.SetAutoCloseTransferWindow(false);
        settings.SetOpenReceivedFolder(false);
        settings.SetBackgroundNotifications(true);
        var reloaded = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
        Assert.AreEqual(folder, reloaded.DefaultReceivingFolder); Assert.IsFalse(reloaded.AutoCloseTransferWindow);
        Assert.IsFalse(reloaded.OpenReceivedFolder);
        Assert.IsTrue(reloaded.ShowClipNetStatus);
        string installed = Path.Combine(folder, "installed.json");
        PortableApplication.SavePreferencesForInstall(path, installed);
        var copy = PortableSettingsStore.Read(installed);
        Assert.AreEqual(folder, copy.Properties.DefaultReceivingFolder); Assert.IsFalse(copy.Properties.AutoCloseTransferWindow);
        Assert.IsFalse(copy.Properties.OpenReceivedFolder);
        Assert.IsTrue(copy.Properties.ShowBackgroundNotifications);
        Assert.AreEqual("test-key", copy.Properties.SecurityKey.Value);
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsException<IOException>(() => settings.SetDefaultReceivingFolder(""));
            Assert.ThrowsException<IOException>(() => settings.SetAutoCloseTransferWindow(true));
            Assert.ThrowsException<IOException>(() => settings.SetOpenReceivedFolder(true));
            Assert.ThrowsException<IOException>(() => settings.SetBackgroundNotifications(false));
        }
        Assert.AreEqual(folder, settings.DefaultReceivingFolder); Assert.IsFalse(settings.AutoCloseTransferWindow);
        Assert.IsFalse(settings.OpenReceivedFolder);
        Assert.IsTrue(settings.ShowClipNetStatus);
        Assert.AreEqual(folder, PortableSettingsStore.Read(path).Properties.DefaultReceivingFolder);
    }

    [TestMethod]
    public void MissingCustomDestinationDoesNotCreateOrRedirectFiles()
    {
        string desktop = Path.Combine(folder, "desktop-default"), custom = Path.Combine(folder, "missing-custom");
        Assert.ThrowsException<IOException>(() => TransferReceivePreferences.PrepareFallback(custom, desktop));
        Assert.IsFalse(Directory.Exists(desktop)); Assert.IsFalse(Directory.Exists(custom));
        Directory.CreateDirectory(custom);
        Assert.AreEqual(custom, TransferReceivePreferences.PrepareFallback(custom, desktop));
        Assert.AreEqual(0, Directory.GetFiles(custom).Length, "Write checks leave no probe files behind.");
        Assert.AreEqual(desktop, TransferReceivePreferences.PrepareFallback("", desktop));
        Assert.IsTrue(Directory.Exists(desktop));
    }

    [TestMethod]
    public void ReceivingFolderRequiresAnExplicitLocalPath()
    {
        foreach (var value in new[] { "relative", @"C:relative", @"\\server\share", @"\\?\C:\folder" })
            Assert.ThrowsException<IOException>(() => TransferReceivePreferences.NormalizeFolder(value));
        Assert.AreEqual(folder, TransferReceivePreferences.NormalizeFolder(folder + "\\"));
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control c in parent.Controls) { yield return c; foreach (var nested in Descendants(c)) yield return nested; }
    }
    private static async Task OnSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
                action(); done.SetResult();
            }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(25));
    }

    [TestMethod]
    public async Task SettingsLayoutPreservesFileChoiceAndFitsLargerText()
    {
        await OnSta(() =>
        {
            var original = Setting.Values;
            string originalName = Common.MachineName;
            try
            {
                Common.MachineName = "LOCAL-PC";
                var document = new MouseWithoutBordersSettings(); document.Properties.TransferFile = false;
                Setting.Values = Settings(document);
                Setting.Values.Username = "settings-test";
                using var settings = new MouseWithoutBorders.FrmMatrix();
                // Run the actual settings Load path without starting the input/network timer in Shown.
                typeof(MouseWithoutBorders.FrmMatrix).GetMethod("OnLoad", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, new object[] { EventArgs.Empty });
                typeof(MouseWithoutBorders.FrmMatrix).GetField("formShown", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, true);
                var tabs = settings.Controls.OfType<TabControl>().Single();
                using var host = new System.Windows.Forms.Form { ClientSize = settings.ClientSize };
                tabs.Dock = DockStyle.Fill;
                host.Controls.Add(tabs); host.Show();
                var other = tabs.TabPages.Cast<TabPage>().Single(t => t.Text == "General");
                tabs.SelectedTab = other;
                Application.DoEvents();
                var controls = Descendants(tabs).ToArray();
                var tips = (ToolTip)typeof(MouseWithoutBorders.FrmMatrix).GetField("toolTip", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
                string RequiredTip(Control control)
                {
                    string? tip = tips.GetToolTip(control);
                    Assert.IsNotNull(tip, $"Missing tooltip for {control.Name}.");
                    return tip;
                }
                Assert.AreEqual(750, tips.InitialDelay);
                Assert.AreEqual(500, tips.ReshowDelay);
                Assert.AreEqual(8000, tips.AutoPopDelay);
                var background = controls.OfType<CheckBox>().Single(c => c.Name == "backgroundNotifications");
                Assert.IsFalse(background.Checked);
                background.Checked = true;
                Assert.IsTrue(PortableSettingsStore.Read(path).Properties.ShowBackgroundNotifications);
                background.Checked = false;
                Assert.IsFalse(Setting.Values.ShowClipNetStatus);
                var automatic = Descendants(other).OfType<CheckBox>().Single(c => c.Name == "automaticUdp");
                var relative = controls.OfType<CheckBox>().Single(c => c.Name == "checkBoxMouseMoveRelatively");
                Assert.AreSame(relative.Parent, automatic.Parent);
                Assert.IsTrue(automatic.Top >= relative.Bottom && automatic.Visible);
                StringAssert.Contains(RequiredTip(automatic), "TCP");
                Assert.IsTrue(automatic.Checked && automatic.Enabled);
                relative.Checked = true;
                Assert.IsFalse(automatic.Enabled);
                Assert.IsTrue(automatic.Checked && Setting.Values.LiteUdp, "Relative movement must preserve the UDP preference.");
                relative.Checked = false;
                Assert.IsTrue(automatic.Enabled && automatic.Checked);
                automatic.Checked = false;
                Assert.IsFalse(Setting.Values.LiteUdp);
                automatic.Checked = true;
                Assert.IsTrue(Setting.Values.LiteUdp);
                Assert.IsFalse(other.VerticalScroll.Visible, "General should fit the original window at the normal font size. "
                    + $"Client: {other.ClientSize}; content: {other.DisplayRectangle}. "
                    + string.Join("; ", Descendants(other).Where(c => c.Visible).Select(c => $"{c.GetType().Name}/{c.Name}: {c.Bounds}")));
                Assert.IsFalse(Descendants(other).Any(c => c.Visible && c.Text.Contains("Default:")), "Defaults belong in tooltips, not visible option rows.");
                Assert.IsTrue(controls.Single(c => c.Name == "defaultLegend").Visible);
                Assert.IsTrue(controls.Single(c => c.Name == "keyboardShortcutsButton").Visible);
                Assert.IsFalse(controls.Single(c => c.Name == "checkBoxEnableKeyboardShortcuts").Visible);
                var twoRows = controls.Single(c => c.Name == "checkBoxTwoRow");
                Assert.AreEqual("Two rows", twoRows.Text);
                Assert.IsFalse(RequiredTip(twoRows).Contains("Default", StringComparison.OrdinalIgnoreCase));
                var mappings = controls.OfType<TextBox>().Single(c => c.Name == "textBoxMachineName2IP");
                Assert.IsFalse(RequiredTip(mappings).Contains("Default:", StringComparison.OrdinalIgnoreCase));
                Assert.IsTrue(RequiredTip(mappings).Contains("OFFICE-PC 192.168.1.20"));
                var mappingsPage = tabs.TabPages.Cast<TabPage>().Single(t => t.Text == "IP Mappings");
                tabs.SelectedTab = mappingsPage; Application.DoEvents();
                Assert.IsTrue(mappings.Visible && mappings.Multiline);
                Assert.IsTrue(mappings.ClientSize.Height >= mappings.Font.Height * 6,
                    "An empty mappings editor must show at least six lines, not collapse to one.");
                mappings.Text = "OFFICE-PC 192.168.1.20\r\nLAPTOP 192.168.1.21\r\nDESKTOP 192.168.1.22";
                Application.DoEvents();
                Assert.AreEqual(3, mappings.Lines.Length);
                Assert.IsTrue(mappings.GetPositionFromCharIndex(mappings.TextLength - 1).Y + mappings.Font.Height <= mappings.ClientSize.Height,
                    "Multiple mapping entries must be visible together.");
                mappings.Clear(); Application.DoEvents();
                Assert.IsTrue(mappings.ClientSize.Height >= mappings.Font.Height * 6, "Clearing entries must not collapse the editor.");
                tabs.SelectedTab = other; Application.DoEvents();
                // Exercise real hide/show layout, not only control construction.
                // The generous bound catches multi-second layout stalls per visit.
                var switchTime = Stopwatch.StartNew();
                for (int visit = 0; visit < 6; visit++)
                {
                    tabs.SelectedIndex = 0; Application.DoEvents();
                    tabs.SelectedTab = other; Application.DoEvents();
                }
                Assert.IsTrue(switchTime.Elapsed < TimeSpan.FromSeconds(3), $"Six tab visits took {switchTime.Elapsed}.");
                var share = controls.OfType<CheckBox>().Single(c => c.Name == "checkBoxShareClipboard");
                var transfer = controls.OfType<CheckBox>().Single(c => c.Name == "checkBoxTransferFile");
                Assert.IsFalse(Setting.Values.TransferFile, "Opening settings must preserve a disabled transfer choice.");
                share.Checked = false; share.Checked = true;
                Assert.IsFalse(transfer.Checked); Assert.IsFalse(Setting.Values.TransferFile);
                transfer.Checked = true; share.Checked = false;
                Assert.IsTrue(Setting.Values.TransferFile); Assert.IsFalse(transfer.Enabled);
                StringAssert.Contains(RequiredTip(transfer), "Drag files and folders");
                Assert.IsTrue(RequiredTip(transfer).Contains("clipboard sharing", StringComparison.OrdinalIgnoreCase));
                Assert.IsTrue(RequiredTip(transfer).Contains("Default: On"));
                // A disabled checkbox's parent must still expose its hover help.
                var hover = new MouseEventArgs(MouseButtons.None, 0, transfer.Left + 5, transfer.Top + 5, 0);
                typeof(Control).GetMethod("OnMouseMove", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(transfer.Parent, new object[] { hover });
                Assert.AreSame(transfer, typeof(MouseWithoutBorders.FrmMatrix).GetField("disabledOptionTipTarget", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings));
                share.Checked = true; Assert.IsTrue(transfer.Enabled); Assert.IsTrue(transfer.Checked);
                foreach (var name in new[] { "checkBoxSameSubNet", "checkBoxClipNetStatus", "checkBoxDisableCAD", "checkBoxHideLogo" })
                    Assert.IsFalse(controls.Single(c => c.Name == name).Visible);
                Assert.IsTrue(tabs.TabPages.Cast<TabPage>().Any(t => t.Text == "Installation"));
                var open = Descendants(other).OfType<CheckBox>().Single(c => c.Name == "openReceivedFolder");
                Assert.IsTrue(open.Visible && open.Enabled && open.Checked);
                var close = controls.OfType<CheckBox>().Single(c => c.Name == "automaticTransferClose");
                Assert.AreEqual("Auto-close File Transfers window", close.Text);
                StringAssert.Contains(RequiredTip(close), "10 seconds");
                close.Checked = false;
                Assert.IsFalse(PortableSettingsStore.Read(path).Properties.AutoCloseTransferWindow);
                transfer.Checked = false;
                foreach (string name in new[] { "automaticTransferClose", "openReceivedFolder", "resetReceivingFolder", "receivingFolderPath" })
                    Assert.IsFalse(controls.Single(c => c.Name == name).Enabled, name);
                transfer.Checked = true;
                Assert.IsTrue(close.Enabled && open.Enabled && open.Checked);
                Assert.IsFalse(close.Checked, "Turning transfers back on must keep auto-close off.");
                close.Checked = true;
                StringAssert.Contains(RequiredTip(open), "Default: On");
                open.Checked = false;
                Assert.IsFalse(PortableSettingsStore.Read(path).Properties.OpenReceivedFolder);
                open.Checked = true;
                Assert.IsTrue(PortableSettingsStore.Read(path).Properties.OpenReceivedFolder);
                var escape = Descendants(other).OfType<CheckBox>().Single(c => c.Name == "emergencyReturn");
                Assert.IsTrue(escape.Visible && escape.Enabled);
                Assert.AreEqual("Return to this PC (Ctrl+Alt+Home)", escape.Text);
                StringAssert.Contains(RequiredTip(escape), "on this keyboard");
                Assert.IsTrue(RequiredTip(escape).Contains("shortcuts", StringComparison.OrdinalIgnoreCase));
                StringAssert.Contains(RequiredTip(escape), "Default: Off");
                Assert.IsFalse(escape.Checked);
                escape.Checked = true;
                Assert.IsTrue(PortableSettingsStore.Read(path).Properties.EmergencyReturnEnabled);
                escape.Checked = false;
                Assert.IsFalse(Setting.Values.EmergencyReturnEnabled);
                Assert.IsFalse(PortableSettingsStore.Read(path).Properties.EmergencyReturnEnabled);
                var network = tabs.TabPages.Cast<TabPage>().Single(t => t.Text == "Network");
                tabs.SelectedTab = network; Application.DoEvents();
                Assert.IsFalse(Descendants(network).Any(c => c is CheckBox or ComboBox));
                var view = network.Controls.OfType<FrmMatrix.NetworkView>().Single();
                view.Display(SamplePeers(), 2.83, SampleEvents());
                var chart = Descendants(network).OfType<FrmMatrix.LatencyPlot>().Single();
                StringAssert.Contains(chart.AccessibleDescription!, "P99");
                StringAssert.Contains(chart.AccessibleDescription!, "LAPTOP");
                Assert.IsTrue(chart.Height >= chart.Font.Height * 5);
                using (var bitmap = new Bitmap(network.Width, network.Height))
                {
                    var preview = Environment.GetEnvironmentVariable("MWB_NETWORK_PREVIEW");
                    network.PerformLayout();
                    network.DrawToBitmap(bitmap, new Rectangle(Point.Empty, network.ClientSize));
                    if (!string.IsNullOrWhiteSpace(preview)) bitmap.Save(preview, System.Drawing.Imaging.ImageFormat.Png);
                }
                host.ClientSize = new Size(900, 760);
                var messageFont = SystemFonts.MessageBoxFont;
                Assert.IsNotNull(messageFont);
                using var bigger = new Font(messageFont.FontFamily, 14);
                host.Font = bigger; tabs.Font = bigger; host.PerformLayout(); Application.DoEvents();
                foreach (var page in tabs.TabPages.Cast<TabPage>().Where(t => t.Text != "Machine Setup"))
                {
                    tabs.SelectedTab = page; host.PerformLayout(); Application.DoEvents();
                    foreach (var c in Descendants(page).Where(c => c.Visible && c.Parent is MouseWithoutBorders.FrmMatrix.SettingsStack))
                    {
                        Assert.IsTrue(c.Right <= c.Parent!.ClientSize.Width + 1, c.Text + " width");
                        if (c is Label or CheckBox) Assert.IsTrue(c.Height >= c.GetPreferredSize(new Size(c.Width, 0)).Height, c.Text + " wrapped height");
                    }
                }
                Setting.Values.SaveSettingsSynchronously(); host.Close();
            }
            finally { Setting.Values = original; Common.MachineName = originalName; }
        });
    }

    private static void CheckOptionsPage(TabPage page, string button)
    {
        Assert.IsFalse(page.VerticalScroll.Visible || page.HorizontalScroll.Visible,
            $"{button} should fit at {page.ClientSize}.");
        var controls = Descendants(page).Where(c => c.Visible && c is Button or CheckBox or ComboBox).ToArray();
        Assert.IsTrue(controls.Any(c => c.Name == button && c.Enabled));
        foreach (var c in controls)
        {
            var bounds = page.RectangleToClient(c.Parent!.RectangleToScreen(c.Bounds));
            Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0 && page.ClientRectangle.Contains(bounds),
                $"{c.Name} clipped at {bounds} in {page.ClientRectangle}.");
            var center = new Point(c.Left + c.Width / 2, c.Top + c.Height / 2);
            Assert.AreSame(c, c.Parent.GetChildAtPoint(center, GetChildAtPointSkip.Invisible),
                $"{c.Name} is covered by another control.");
        }
    }

    [TestMethod]
    public async Task OptionsRetainIndependentHomeKeyEdgeAndShortcutChoices()
    {
        await OnSta(() =>
        {
            var original = Setting.Values;
            string machine = Common.MachineName;
            try
            {
                EdgePreferences.ResetForTests();
                var document = new MouseWithoutBordersSettings();
                document.Properties.DefaultReceivingFolder = folder;
                Setting.Values = Settings(document);
                Common.MachineName = "LOCAL-PC";
                Setting.Values.Username = "options-test";
                using var form = new SettingsWindowWithoutNetworkTimer();
                form.Show();
                var tabs = form.Controls.OfType<TabControl>().Single();
                var page = tabs.TabPages.Cast<TabPage>().Single(t => t.Text == "General");
                tabs.SelectedTab = page;
                Application.DoEvents();
                T Find<T>(string name) where T : Control => Descendants(page).OfType<T>().Single(c => c.Name == name);
                var tips = (ToolTip)typeof(FrmMatrix).GetField("toolTip", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
                void CheckDefaults()
                {
                    foreach (var control in Descendants(page).Where(c => c.Visible && c is CheckBox or ComboBox))
                    {
                        string expected = control is CheckBox box ? (box.Checked ? "On" : "Off") : control.Text;
                        StringAssert.Contains(tips.GetToolTip(control) ?? "", "Default: " + expected, control.Name);
                    }
                }
                CheckDefaults();
                var pathButton = Find<Button>("receivingFolderPath");
                var reset = Find<Button>("resetReceivingFolder");
                Assert.IsTrue(pathButton.Enabled && reset.Enabled);
                StringAssert.Contains(tips.GetToolTip(pathButton) ?? "", "Default: ");
                reset.PerformClick();
                Assert.AreEqual("", PortableSettingsStore.Read(path).Properties.DefaultReceivingFolder);

                Assert.IsFalse(Descendants(page).Any(c => c.Name is "edgeResistance" or "comboBoxEasyMouseOption"
                    or "checkBoxCircle" or "checkBoxBlockMouseAtCorners"));
                var edge = tabs.TabPages["screenEdgesTab"]!;
                T Edge<T>(string name) where T : Control => Descendants(edge).OfType<T>().Single(c => c.Name == name);
                var mode = Edge<ComboBox>("comboBoxEasyMouseOption");
                var wrap = Edge<CheckBox>("checkBoxCircle");
                var corners = Edge<CheckBox>("checkBoxBlockMouseAtCorners");
                var push = Edge<ComboBox>("edgeResistance");
                var full = Find<CheckBox>("stayFullscreen");
                var home = Find<CheckBox>("emergencyReturn");
                tabs.SelectedTab = edge;
                Application.DoEvents();
                CollectionAssert.AreEqual(new[] { "Always", "Hold Ctrl", "Hold Shift" }, mode.Items.Cast<string>().ToArray());
                CollectionAssert.AreEqual(new[] { "None", "Light", "Medium", "Strong" }, push.Items.Cast<string>().ToArray());
                Assert.AreEqual("Always", mode.Text);
                Assert.AreEqual("None", push.Text);
                Assert.IsFalse(wrap.Checked || corners.Checked);
                StringAssert.Contains(tips.GetToolTip(mode) ?? "", "Default: Always");
                StringAssert.Contains(tips.GetToolTip(push) ?? "", "Default: None");
                foreach (var box in new[] { wrap, corners }) StringAssert.Contains(tips.GetToolTip(box) ?? "", "Default: Off");
                int legacyResistance = Setting.Values.EdgeResistance;
                mode.SelectedItem = "Hold Ctrl";
                Assert.AreEqual((int)EasyMouseOption.Ctrl, EdgePreferences.Current.Activation);
                wrap.Checked = true;
                Assert.IsTrue(EdgePreferences.Current.Wrap && !EdgePreferences.Current.Corners);
                corners.Checked = true;
                push.SelectedIndex = 3;
                mode.SelectedItem = "Hold Shift";
                var snapshot = EdgePreferences.Current;
                Assert.AreEqual((int)EasyMouseOption.Shift, snapshot.Activation);
                Assert.AreEqual(3, snapshot.Level);
                Assert.IsTrue(snapshot.Corners && snapshot.Wrap && snapshot.Glow);
                Assert.AreEqual(legacyResistance, Setting.Values.EdgeResistance);

                // A legacy settings reload must not overwrite shared choices
                // or feed refreshes back to peers as brand new local edits.
                typeof(FrmMatrix).GetMethod("LoadSettingsToUI", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
                Assert.IsTrue(wrap.Checked && corners.Checked && push.Enabled);
                Assert.AreEqual("Hold Shift", mode.Text);
                Assert.AreEqual("Strong", push.Text);
                Assert.AreEqual(snapshot, EdgePreferences.Current);
                tabs.SelectedTab = page;
                Application.DoEvents();
                Assert.IsTrue(home.Enabled && full.Enabled && full.Visible);
                full.Checked = false;
                home.Checked = true;
                Assert.IsFalse(Setting.Values.DisableEasyMouseWhenForegroundWindowIsFullscreen);
                Assert.AreEqual(snapshot, EdgePreferences.Current);

                var launch = Find<Button>("keyboardShortcutsButton");
                launch.PerformClick();
                Application.DoEvents();
                CheckDefaults();
                var enabled = Find<CheckBox>("checkBoxEnableKeyboardShortcuts");
                var direct = Find<ComboBox>("directSwitch");
                Assert.IsFalse(Descendants(page).Any(c => c.Name == "comboBoxEasyMouse" || c.Text == "Toggle edge switching"));
                var reconnect = Find<ComboBox>("comboBoxReconnect");
                var broadcast = Find<ComboBox>("comboBoxSwitchToAllPC");
                var hint = Find<Control>("shortcutHint");
                var back = Find<Button>("backToOptions");
                Assert.IsTrue(enabled.Visible && !enabled.Checked && !direct.Enabled && !reconnect.Enabled);
                Assert.IsFalse(broadcast.Items.Contains("Ctrl*3"));
                Assert.IsFalse((tips.GetToolTip(broadcast) ?? "").Contains("three times", StringComparison.OrdinalIgnoreCase));
                enabled.Checked = true;
                Assert.IsTrue(reconnect.Enabled && broadcast.Enabled && direct.Enabled);
                direct.SelectedItem = "F1 to F4";
                Assert.AreEqual((int)VK.F1, Setting.Values.HotKeySwitchMachine);
                direct.SelectedItem = "1, 2, 3, 4";
                Assert.AreEqual((int)'1', Setting.Values.HotKeySwitchMachine);
                reconnect.SelectedItem = "A";
                broadcast.SelectedItem = "A";
                Assert.IsTrue(hint.Visible);
                StringAssert.Contains(hint.Text, "Ctrl+Alt+A");
                broadcast.SelectedItem = "B";
                Assert.IsFalse(hint.Text.Contains("Ctrl+Alt+A"));
                enabled.Checked = false;
                Assert.IsTrue(Setting.Values.EmergencyReturnEnabled);
                Assert.IsFalse(reconnect.Enabled);
                back.PerformClick();
                Application.DoEvents();
                Assert.IsTrue(home.Visible && home.Checked && home.Enabled);
                Assert.AreEqual(snapshot, EdgePreferences.Current);
                launch.PerformClick();
                Application.DoEvents();
                enabled.Checked = true;
                Assert.AreEqual("A", reconnect.Text);
                Assert.AreEqual("B", broadcast.Text);
                back.PerformClick();
                Application.DoEvents();
                Assert.IsFalse(form.Setup.Draft.Dirty, "Local options must not stage a group edit.");

                // The background writer takes an exclusive lock. Wait for it to finish
                // before opening its file, without calling Apply or triggering a save.
                var pending = typeof(MouseWithoutBorders.Class.Settings)
                    .GetField("_pendingDocument", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.IsTrue(SpinWait.SpinUntil(() => pending.GetValue(Setting.Values) == null, TimeSpan.FromSeconds(3)),
                    "Autosave did not finish before the window closed.");
                Assert.IsFalse(Setting.Values.SaveFailed);
                var data = PortableSettingsStore.Read(path).Properties;
                Assert.IsTrue(data.ToggleEasyMouseShortcut.IsEmpty());
                Assert.AreEqual((int)'A', (int)data.ReconnectShortcut.Code);
                Assert.AreEqual((int)'B', (int)data.Switch2AllPCShortcut.Code);
                Assert.IsTrue(data.KeyboardShortcutsEnabled);
                Assert.IsTrue(data.EmergencyReturnEnabled);
                Assert.AreEqual((int)'1', (int)data.HotKeySwitchMachine.Value);
                Assert.IsFalse(data.DisableEasyMouseWhenForegroundWindowIsFullscreen);
                var loaded = new MouseWithoutBorders.Class.Settings(new SettingsUtils(path), false);
                Assert.AreEqual(legacyResistance, loaded.EdgeResistance);
                form.Close();
            }
            finally { EdgePreferences.ResetForTests(); Setting.Values = original; Common.MachineName = machine; }
        });
    }

    private static FrmMatrix.Reading[] SamplePeers()
    {
        var readings = new List<FrmMatrix.Reading>();
        string[] names = ["LAPTOP", "STUDIO", "OFFICE"];
        for (int row = 0; row < names.Length; row++)
        {
            var samples = new ProbeHistory(3200);
            for (int i = 0; i < 120; i++)
            {
                if (row == 2 && i is > 35 and < 42) continue;
                double stamp = 500 * i;
                double ms = 4 + 6 * row + Math.Sin(i * .26 + row) * (1 + row)
                    + (i % (27 + row * 3) == 8 ? 7 + row * 9 : 0);
                samples.Reply(samples.Begin(stamp), stamp + ms, out _);
            }
            readings.Add(new(names[row], row == 2 ? "Variable" : "Good", row == 2 ? "TCP" : "UDP",
                samples.Read(60000), row == 2 ? 16 : row + 1, row == 2 ? null : row * .5));
        }
        return readings.ToArray();
    }

    private static ConnectionActivity.Entry[] SampleEvents() => Enumerable.Range(0, 50).Select(i =>
        new ConnectionActivity.Entry(new DateTime(2026, 1, 1, 9, 41, 5).AddSeconds(-83 * i),
            i % 4 < 2 ? "LAPTOP" : "OFFICE", i % 2 == 0 ? "Connected" : "Disconnected", 1)).ToArray();

    private static void CheckNetworkLayout(TabPage page, FrmMatrix.NetworkView view, int scale)
    {
        var all = SamplePeers();
        var events = SampleEvents();
        var rows = view.Controls.OfType<FrmMatrix.PeerRow>().Where(r => r.Index >= 0).OrderBy(r => r.Index).ToArray();
        Assert.AreEqual(3, rows.Length);
        var bounds = view.Controls.Cast<Control>().Select(c => c.Bounds).ToArray();
        foreach (int count in new[] { 0, 3, 1, 2, 0, 3 })
        {
            var data = all.Select((r, i) => i < count ? r :
                new FrmMatrix.Reading(r.Name, "Offline", null, null, null, null)).ToArray();
            view.Display(data, count == 0 ? 0 : 1134.25, count == 0 ? [] : events);
            view.PerformLayout();
            Assert.IsFalse(page.AutoScroll || page.HorizontalScroll.Visible || page.VerticalScroll.Visible);
            Assert.IsTrue(page.ClientRectangle.Contains(view.Bounds));
            CollectionAssert.AreEqual(bounds, view.Controls.Cast<Control>().Select(c => c.Bounds).ToArray());
            Assert.AreEqual(count, rows.Count(r => r.TabStop));
            foreach (Control c in view.Controls)
            {
                Assert.IsTrue(view.ClientRectangle.Contains(c.Bounds) && c.Height >= c.Font.Height,
                    $"{scale}% {c.Name}: {c.Bounds} outside {view.ClientRectangle} or below font height {c.Font.Height}");
            }
            Assert.AreEqual(0, view.Controls.OfType<ScrollableControl>().Count(c => c.VerticalScroll.Visible || c.HorizontalScroll.Visible));
        }
        rows[1].PerformClick();
        Assert.AreEqual("STUDIO", view.Highlight);
        view.Display(all, 4.5, events);
        Assert.AreEqual("STUDIO", view.Highlight);
        rows[1].PerformClick();
        Assert.IsNull(view.Highlight);
        rows[2].PerformClick();
        view.Display(all[..2], 0, events);
        Assert.IsNull(view.Highlight, "Dropping a selected PC must restore all traces.");
        // A legacy PC stays visibly connected over TCP but has no series to select.
        using var socket = new TcpSk(true, null, SocketStatus.Connected, "STUDIO") { MachineId = 12 };
        var legacy = new LiteLink(null, socket, new PacketWindow(), 0);
        string[] matrix = ["DESKTOP", "LAPTOP", "STUDIO", "OFFICE"];
        var mixed = FrmMatrix.ReadNetwork([legacy], matrix, "DESKTOP", ProbeHistory.Clock);
        CollectionAssert.AreEqual(matrix[1..], mixed.Select(item => item.Name).ToArray());
        Assert.IsTrue(mixed[1].Online && !mixed[1].HasSamples);
        Assert.AreEqual("TCP", mixed[1].Pointer);
        rows[1].PerformClick();
        Assert.AreEqual("STUDIO", view.Highlight);
        view.Display([all[0], mixed[1], mixed[2]], 0, events);
        Assert.IsNull(view.Highlight);
        rows[1].PerformClick();
        Assert.IsNull(view.Highlight);
        var older = (IButtonControl)view.Controls["olderConnections"]!;
        var newer = (IButtonControl)view.Controls["newerConnections"]!;
        for (int i = 0; i < 16; ++i) older.PerformClick();
        Assert.AreEqual("49–50 of 50", view.Controls["eventRange"]!.Text);
        Assert.AreEqual("", view.Controls["event2column1"]!.Text);
        Assert.IsFalse(view.Controls["olderConnections"]!.Enabled);
        for (int i = 0; i < 16; ++i) newer.PerformClick();
        Assert.AreEqual("1–3 of 50", view.Controls["eventRange"]!.Text);
        Assert.IsFalse(view.Controls["newerConnections"]!.Enabled);
    }

    private static void CheckDragLab(TabControl tabs, int scale, Action<TabPage, Control, string> inspect)
    {
        var tab = tabs.TabPages["dragLabTab"]!;
        var page = tab.Controls["dragLab"]!;
        Assert.AreEqual("Drag Lab", tab.AccessibleName);
        Assert.IsTrue(tab.Text is "Drag Lab" or "Lab");
        if (tab.Text == "Lab") Assert.IsTrue(page.Controls.OfType<Label>().Any(l => l.Text.StartsWith("Drag Lab")));
        T Find<T>(string name) where T : Control => (T)page.Controls[name]!;
        var mode = Find<ComboBox>("dragMode");
        var data = Find<NumericUpDown>("dragPayload");
        var delay = Find<NumericUpDown>("dragDelay");
        var dataSlider = Find<TrackBar>("dragPayloadSlider");
        var delaySlider = Find<TrackBar>("dragDelaySlider");
        var history = Find<ListView>("dragHistory");
        var summary = Find<Label>("dragSummary");
        var copy = Find<Button>("copyDrag");
        var copyAll = Find<Button>("copyDrags");
        var clear = Find<Button>("clearDrags");
        var reset = Find<Button>("resetDragTest");
        var before = DragLab.Options;
        try
        {
            DragLabMetrics.Clear();
            tabs.SelectedTab = tab;
            Application.DoEvents();
            var size = tabs.ClientSize;
            reset.PerformClick();
            Assert.AreEqual(DragLabOptions.Default, DragLab.Options);
            Assert.AreEqual(5, mode.Items.Count);
            Assert.AreEqual(4096, dataSlider.Maximum);
            Assert.AreEqual(2000m, delay.Maximum);
            dataSlider.Value = 4096;
            delay.Value = 2000;
            Assert.AreEqual(4096m, data.Value);
            Assert.AreEqual(2000, delaySlider.Value);
            foreach (var test in Enum.GetValues<DragLabMode>())
            {
                mode.SelectedIndex = (int)test;
                Application.DoEvents();
                bool enabled = test is DragLabMode.Original or DragLabMode.Tcp or DragLabMode.Invisible;
                foreach (var control in new Control[] { data, dataSlider, delay, delaySlider })
                    Assert.AreEqual(enabled, control.Enabled, control.Name);
                Assert.AreEqual(new DragLabOptions(test, enabled ? 4096 : 0, enabled ? 2000 : 0), DragLab.Options);
                Assert.AreEqual(size, tabs.ClientSize);
                foreach (Control item in page.Controls)
                {
                    Assert.IsTrue(item.Visible && item.Width > 0 && item.Height > 0 && page.ClientRectangle.Contains(item.Bounds),
                        $"Drag Lab {item.Name} {item.Text} at {scale}% is {item.Bounds} in {page.ClientRectangle}");
                    if (item is Button or TrackBar or ComboBox or NumericUpDown)
                        Assert.IsFalse(string.IsNullOrEmpty(item.AccessibleDescription), item.Name);
                }
            }
            Assert.IsTrue(history.Height >= history.Font.Height * 3, $"Drag history too short at {scale}%.");
            Assert.IsFalse(copy.Enabled || copyAll.Enabled || clear.Enabled);
            tabs.SelectedTab = tabs.TabPages[1];
            // Only synthetic diagnostic samples appear in the settings preview.
            var first = DragLabMetrics.Begin(17, true, (ID)42, DragLab.Options);
            first.Hook();
            first.Sent(true);
            first.End("Cancelled");
            var second = DragLabMetrics.Begin(18, false, (ID)42, DragLabOptions.Default);
            second.Preview();
            second.Metadata();
            second.Arrived(false);
            second.Applied();
            inspect(tab, page, "drag-lab");
            Assert.AreEqual(2, history.Items.Count);
            Assert.IsTrue(copy.Enabled && copyAll.Enabled && clear.Enabled);
            StringAssert.Contains(summary.Text, "Receiver");
            history.Items[1].Selected = true;
            Application.DoEvents();
            StringAssert.Contains(summary.Text, "Source");
            reset.PerformClick();
            Assert.AreEqual(DragLabOptions.Default, DragLab.Options);
            Assert.AreEqual(2, history.Items.Count);
            Assert.AreEqual(0m, data.Value);
            Assert.AreEqual(0m, delay.Value);
            clear.PerformClick();
            Assert.AreEqual(1, history.Items.Count);
            Assert.IsTrue(second.Current);
            Assert.IsFalse(clear.Enabled);
            second.End("Dropped");
            tabs.SelectedTab = tabs.TabPages[1];
            tabs.SelectedTab = tab;
            Application.DoEvents();
            clear.PerformClick();
            Assert.AreEqual(0, history.Items.Count);
            Assert.IsFalse(copy.Enabled || copyAll.Enabled || clear.Enabled);
        }
        finally
        {
            DragLabMetrics.End("Finished");
            DragLabMetrics.Clear();
            DragLab.Options = before;
        }
    }

    private static void CheckScreenEdges(TabControl tabs, int scale, Action<TabPage, Control, string> inspect)
    {
        var page = tabs.TabPages["screenEdgesTab"]!;
        Assert.AreEqual("Screen Edges", page.Text);
        Assert.AreSame(tabs.TabPages[2], page);
        Assert.AreEqual("General", tabs.TabPages[1].Text);
        T Find<T>(string name) where T : Control => Descendants(page).OfType<T>().Single(c => c.Name == name);
        var mode = Find<ComboBox>("comboBoxEasyMouseOption");
        var wrap = Find<CheckBox>("checkBoxCircle");
        var corners = Find<CheckBox>("checkBoxBlockMouseAtCorners");
        var level = Find<ComboBox>("edgeResistance");
        var hint = Find<Label>("edgeResistanceHint");
        var glow = Find<CheckBox>("edgeGlow");
        var selected = Find<Label>("edgeColorName");
        var chip = Find<Panel>("edgeCustomSample");
        var custom = Find<Button>("edgeCustomColor");
        var colors = Enumerable.Range(0, 7).Select(i => Find<Button>("edgeColor" + i)).ToArray();
        int[] rgb = [0x00CDB9, 0x2BA6FF, 0xAA77FF, 0xFF5287, 0xFFA926, 0x99DE24, 0xFFFFFF];
        var size = tabs.ClientSize;
        try
        {
            EdgePreferences.ResetForTests();
            var general = tabs.TabPages[1];
            tabs.SelectedTab = general;
            Application.DoEvents();
            var local = Descendants(general).Single(c => c.Name == "generalStatus");
            var legend = Descendants(general).Single(c => c.Name == "defaultLegend");
            var rule = Descendants(general).Single(c => c.Name == "optionsDivider");
            Assert.AreEqual("These settings are saved on this PC only.", local.Text);
            inspect(page, mode, "screen-edges");
            var group = Find<Label>("edgeStatus");
            Assert.AreEqual("These settings sync with your group.", group.Text);
            Assert.AreEqual(local.Bounds, group.Bounds, "Save messages shifted between tabs.");
            Assert.AreEqual(legend.Bounds, Find<Label>("edgeLegend").Bounds);
            Assert.AreEqual(rule.Bounds, Find<Panel>("edgeDivider").Bounds);
            Assert.IsFalse(Descendants(page).Any(c => c is LinkLabel));
            Assert.AreEqual(mode.Left, level.Left);
            Assert.AreEqual(mode.Width, level.Width);
            Assert.AreEqual(mode.Left, wrap.Left);
            Assert.AreEqual(wrap.Left, corners.Left);
            Assert.AreEqual(corners.Left, glow.Left);
            Assert.AreEqual(level.Left, hint.Left);
            Assert.IsTrue(mode.Bottom <= wrap.Top && wrap.Bottom <= corners.Top && corners.Bottom <= level.Top);
            Assert.IsTrue(level.Bottom <= hint.Top && hint.Bottom <= glow.Top);
            Assert.IsTrue(selected.Bottom <= rule.Top, $"Color readout overlaps footer at {scale}%.");
            Assert.IsTrue(mode.TabIndex < wrap.TabIndex && wrap.TabIndex < corners.TabIndex
                && corners.TabIndex < level.TabIndex && level.TabIndex < glow.TabIndex);
            Assert.AreEqual("Always", mode.Text);
            Assert.AreEqual("None", level.Text);
            StringAssert.Contains(hint.Text, "No extra push is needed.");
            var before = glow.Bounds;
            Assert.IsFalse(glow.Checked || custom.Enabled || colors.Any(c => c.Enabled));
            Assert.IsTrue(glow.Enabled, "A glow can also be used without resistance.");
            StringAssert.Contains(glow.AccessibleDescription ?? "", "Default: Off");
            StringAssert.Contains(selected.Text, "#00CDB9");
            glow.Checked = true;
            Assert.IsTrue(custom.Enabled && EdgePreferences.Current.Glow);
            Assert.AreEqual(0, EdgePreferences.Current.Level);
            glow.Checked = false;
            level.SelectedIndex = 1;
            Assert.IsTrue(glow.Checked && custom.Enabled && colors.All(c => c.Enabled));
            StringAssert.Contains(glow.AccessibleDescription ?? "", "Default: On");
            CheckOptionsPage(page, "edgeCustomColor");
            inspect(page, glow, "screen-edges-light");
            Assert.AreEqual(before, glow.Bounds);
            StringAssert.Contains(hint.Text, "Keep moving the mouse toward the next PC to cross.");
            Assert.IsTrue(TextRenderer.MeasureText(hint.Text, hint.Font, new Size(hint.Width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height <= hint.Height);
            void Navigate(int from, Keys key, int expected)
            {
                var button = colors[from];
                Assert.AreSame(button, colors.Single(c => c.TabStop));
                var command = button.GetType().GetMethod("ProcessCmdKey",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!;
                object[] args = [new Message(), key];
                Assert.IsTrue(command.Invoke(button, args) is true);
                Assert.AreSame(colors[expected], colors.Single(c => c.TabStop));
                Assert.AreEqual(rgb[expected], EdgePreferences.Current.Rgb);
            }
            Navigate(0, Keys.Left, 6);
            Navigate(6, Keys.Right, 0);
            Navigate(0, Keys.Down, 1);
            Navigate(1, Keys.Up, 0);
            Navigate(0, Keys.End, 6);
            Navigate(6, Keys.Home, 0);
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i].PerformClick();
                Assert.AreEqual(rgb[i], EdgePreferences.Current.Rgb);
                StringAssert.Contains(selected.Text, $"#{rgb[i]:X6}");
                Assert.AreSame(colors[i], colors.Single(c => c.AccessibleName!.EndsWith(", selected", StringComparison.Ordinal)));
                Assert.IsFalse(chip.Visible);
            }

            glow.Checked = false;
            level.SelectedIndex = 2;
            Assert.IsFalse(glow.Checked || custom.Enabled, "Changing strength should keep a deliberate override.");
            level.SelectedIndex = 3;
            Assert.AreEqual(3, EdgePreferences.Current.Level);
            Assert.IsFalse(glow.Checked);
            Assert.AreEqual(rgb[^1], EdgePreferences.Current.Rgb);
            glow.Checked = true;
            level.SelectedIndex = 0;
            Assert.IsFalse(glow.Checked);
            Assert.AreEqual(rgb[^1], EdgePreferences.Current.Rgb);

            // Simulate an update made outside the form. The open page should
            // reflect the new snapshot without writing any of it back.
            EdgePreferences.SetActivation((int)EasyMouseOption.Ctrl);
            EdgePreferences.SetWrap(true);
            EdgePreferences.SetCorners(true);
            EdgePreferences.SetLevel(2);
            EdgePreferences.SetColor(0x123456);
            var remote = EdgePreferences.Current;
            var wait = Stopwatch.StartNew();
            while (!chip.Visible && wait.ElapsedMilliseconds < 2000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
            Assert.IsTrue(chip.Visible && glow.Checked, $"No live refresh at {scale}%.");
            Assert.AreEqual("Medium", level.Text);
            Assert.AreEqual("Hold Ctrl", mode.Text);
            Assert.IsTrue(wrap.Checked && corners.Checked);
            Assert.AreEqual(remote, EdgePreferences.Current);
            Assert.AreSame(colors[0], colors.Single(c => c.TabStop));
            Assert.AreEqual(0x123456, chip.BackColor.ToArgb() & 0xFFFFFF);
            StringAssert.Contains(selected.Text, "Custom");
            StringAssert.Contains(selected.Text, "#123456");
            Assert.IsFalse(colors.Any(c => c.AccessibleName!.EndsWith(", selected", StringComparison.Ordinal)));
            inspect(page, custom, "screen-edges-custom");
            tabs.SelectedTab = general;
            Application.DoEvents();
            EdgePreferences.SetActivation((int)EasyMouseOption.Shift);
            EdgePreferences.SetWrap(false);
            var hidden = EdgePreferences.Current;
            tabs.SelectedTab = page;
            Application.DoEvents();
            Assert.AreEqual("Hold Shift", mode.Text);
            Assert.IsFalse(wrap.Checked);
            Assert.IsTrue(corners.Checked);
            Assert.AreEqual(hidden, EdgePreferences.Current);
            Assert.AreEqual(size, tabs.ClientSize);
        }
        finally { EdgePreferences.ResetForTests(); }
    }

    [TestMethod]
    [DataRow(100)]
    [DataRow(125)]
    [DataRow(150)]
    [DataRow(200)]
    public async Task SettingsLinksStayInsideTheirTabsAndReuseTheLogWindow(int scalePercent)
    {
        await OnSta(() =>
        {
            var original = Setting.Values;
            string machine = Common.MachineName;
            try
            {
                Common.MachineName = "DESKTOP";
                var document = new MouseWithoutBordersSettings();
                if (scalePercent == 125) document.Properties.DefaultReceivingFolder = @"C:\Users\Sam\Desktop\MouseWithoutBorders";
                document.Properties.MachineMatrixString = ["DESKTOP", "LAPTOP", "STUDIO", ""];
                Setting.Values = Settings(document);
                Setting.Values.Username = "ui-test";
                using var form = new SettingsWindowWithoutNetworkTimer();
                float scale = scalePercent / 100f;
                form.Scale(new SizeF(scale, scale));
                using var font = new Font(form.Font.FontFamily, form.Font.SizeInPoints * scale);
                form.Font = font;
                form.Show();
                Application.DoEvents();
                var tabs = form.Controls.OfType<TabControl>().Single();
                var other = tabs.TabPages.Cast<TabPage>().Single(t => t.Text == "General");
                var network = tabs.TabPages["networkTab"]!;
                var about = tabs.TabPages["aboutTab"]!;
                Assert.IsFalse(form.Controls.OfType<LinkLabel>().Any(), "No links should overlay the tab strip.");
                var transfers = form.Controls.OfType<Button>().Single(b => b.Name == "showFileTransfers");
                Assert.AreEqual("File Transfers", transfers.Text);
                foreach (TabPage page in tabs.TabPages)
                {
                    tabs.SelectedTab = page;
                    Application.DoEvents();
                    Assert.IsTrue(transfers.Visible && transfers.Enabled && form.ClientRectangle.Contains(transfers.Bounds));
                    Assert.IsTrue(form.GetChildAtPoint(new Point(transfers.Left + 3, transfers.Top + 3)) == transfers);
                    Assert.IsTrue(transfers.Width >= TextRenderer.MeasureText(transfers.Text, transfers.Font).Width + 4);
                    Assert.IsTrue(transfers.Bottom <= tabs.DisplayRectangle.Top,
                        $"Button covers page at {scalePercent}%: {transfers.Bounds} vs {tabs.DisplayRectangle}");
                    for (int i = 0; i < tabs.TabCount; i++)
                        Assert.IsTrue(tabs.GetTabRect(i).Right + 2 <= transfers.Left,
                            $"Tab {i} touches File Transfers at {scalePercent}%: {tabs.GetTabRect(i)} vs {transfers.Bounds}");
                }
                Assert.AreEqual("Installation", tabs.TabPages[tabs.TabCount - 2].Text);
                Assert.AreSame(about, tabs.TabPages[tabs.TabCount - 1]);
                Assert.AreEqual("About", about.Text);
                var mini = Descendants(form).OfType<LinkLabel>().Single(l => l.Name == "linkLabelMiniLog");
                var help = Descendants(form).OfType<LinkLabel>().Single(l => l.Name == "linkLabelHelp");
                var home = Descendants(form).OfType<CheckBox>().Single(l => l.Name == "emergencyReturn");
                Assert.IsFalse(home.Checked);
                Assert.AreEqual("Mini Log", mini.Text);
                Assert.AreEqual("Help / Project page", help.Text.Replace("&", ""));

                void Inspect(TabPage page, Control control, string label)
                {
                    tabs.SelectedTab = page;
                    Application.DoEvents();
                    Assert.IsTrue(page.Contains(control) && control.Visible && control.Enabled, label);
                    var bounds = page.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                    Assert.IsTrue(page.ClientRectangle.Contains(bounds), $"{label} is clipped at {scalePercent}%: {bounds} in {page.ClientRectangle}");
                    for (int i = 0; i < tabs.TabCount; i++)
                    {
                        var tab = tabs.GetTabRect(i);
                        Assert.IsTrue(tab.Left >= 0 && tab.Right <= tabs.ClientSize.Width, $"Tab {i} at {scalePercent}%: {tab} in {tabs.ClientRectangle}");
                    }
                    var output = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
                    if (string.IsNullOrEmpty(output)) return;
                    Directory.CreateDirectory(output);
                    // Only render test fixtures with synthetic names, settings and probe data.
                    using var bitmap = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    // DrawToBitmap paints overlapping siblings in reverse order. Verify
                    // the live hit target before rendering the front button last.
                    var center = new Point(transfers.Left + transfers.Width / 2, transfers.Top + transfers.Height / 2);
                    Assert.AreSame(transfers, form.GetChildAtPoint(center));
                    var origin = form.PointToScreen(transfers.Location);
                    origin.Offset(-form.Left, -form.Top);
                    transfers.DrawToBitmap(bitmap, new Rectangle(origin, transfers.Size));
                    bitmap.Save(Path.Combine(output, $"{label}-{scalePercent}.png"), System.Drawing.Imaging.ImageFormat.Png);
                }

                // Exercise the same controls shown in the setup guide, without
                // connecting to a peer or reading the user's preferences.
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS")))
                {
                    var setup = tabs.TabPages[0];
                    tabs.SelectedTab = setup;
                    Application.DoEvents();
                    var key = Descendants(setup).OfType<TextBox>().Single(t => t.Name == "textBoxEnc");
                    Assert.AreNotEqual('\0', key.PasswordChar);
                    Assert.IsTrue(key.Visible, "The masked key stays visible in the compact layout.");
                    var tiles = Descendants(setup).OfType<FrmMatrix.MatrixSurface>().Single();
                    var remotes = tiles.Order.Where(m => !m.LocalHost).Take(2).ToArray();
                    foreach (var remote in remotes)
                    {
                        remote.SetConnectionStatus(SocketStatus.Connected, SocketStatus.Connected);
                    }
                    tabs.Focus();
                    tiles.Refresh();
                    Inspect(setup, Descendants(setup).Single(c => c.Name == "manualSetup"), "setup");
                    var discover = Descendants(setup).OfType<Button>().Single(b => b.Name == "visibilityAction");
                    StringAssert.Contains(discover.Text, "discoverable");
                    Assert.IsTrue(TextRenderer.MeasureText(discover.Text, discover.Font).Width + 18 <= discover.Width,
                        $"Discovery label is too wide at {scalePercent}%: {discover.Text} in {discover.Width} px");
                    if (scalePercent == 100)
                    {
                        foreach (bool installing in new[] { false, true })
                        {
                            using var welcome = new FirstLaunchForm(@"C:\Users\Sam\AppData\Local\Programs\Mouse Without Borders", installing);
                            // The test runner's EXE has a different associated icon.
                            StandaloneBranding.Apply(welcome);
                            var name = welcome.Controls.OfType<Label>().Single(c => c.Text.StartsWith("This computer:", StringComparison.Ordinal));
                            name.Text = "This computer: " + Common.MachineName;
                            welcome.Show();
                            Application.DoEvents();
                            using var capture = new Bitmap(welcome.Width, welcome.Height);
                            welcome.DrawToBitmap(capture, new Rectangle(Point.Empty, capture.Size));
                            string file = installing ? "portable-install.png" : "welcome.png";
                            capture.Save(Path.Combine(Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS")!, file), System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                }
                CheckScreenEdges(tabs, scalePercent, Inspect);
                CheckDragLab(tabs, scalePercent, Inspect);
                Inspect(other, home, "options");
                Assert.IsFalse(mini.Visible || help.Visible);
                var originalSize = form.ClientSize;
                CheckOptionsPage(other, "keyboardShortcutsButton");
                var launch = Descendants(other).OfType<Button>().Single(c => c.Name == "keyboardShortcutsButton");
                launch.PerformClick();
                Application.DoEvents();
                var back = Descendants(other).OfType<Button>().Single(c => c.Name == "backToOptions");
                Inspect(other, back, "shortcuts");
                CheckOptionsPage(other, "backToOptions");
                Assert.IsFalse(home.Visible || launch.Visible);
                Assert.AreEqual(originalSize, form.ClientSize);
                back.PerformClick();
                Application.DoEvents();
                Assert.IsTrue(home.Visible && launch.Visible && !back.Visible);
                Assert.AreEqual(originalSize, form.ClientSize);
                var mapPage = tabs.TabPages["tabPageAdvancedSettings"]!;
                Assert.IsTrue(mapPage.Text is "IP Mappings" or "IP Map");
                if (mapPage.Text == "IP Map") Assert.AreEqual("IP Mappings", mapPage.AccessibleName);
                var editor = Descendants(mapPage).OfType<TextBox>().Single(b => b.Name == "textBoxMachineName2IP");
                Inspect(mapPage, editor, "ip-mappings");
                Assert.IsFalse(mapPage.AutoScroll || mapPage.VerticalScroll.Visible || mapPage.HorizontalScroll.Visible);
                var panel = (TableLayoutPanel)editor.Parent!;
                foreach (Control item in panel.Controls)
                    Assert.IsTrue(item.Visible && panel.ClientRectangle.Contains(item.Bounds),
                        $"{item.Name} outside IP Mappings at {scalePercent}%: {item.Bounds} in {panel.ClientRectangle}");
                Assert.IsTrue(editor.ClientSize.Height >= editor.Font.Height * 6);
                static bool ShowsBar(TextBox box) => (StackNative.GetWindowLongW(box.Handle, -16) & 0x00200000) != 0;
                Assert.IsFalse(ShowsBar(editor), "An empty editor should have no scrollbar.");
                var editorHandle = editor.Handle;
                var editorBounds = editor.Bounds;
                const string shortList = "LAPTOP 192.168.1.21\r\nSTUDIO 192.168.1.22";
                editor.Text = shortList;
                editor.Select(editor.TextLength, 0);
                Application.DoEvents();
                Assert.IsFalse(ShowsBar(editor), "Two entries should fit.");
                // EM_REPLACESEL with undo enabled simulates a paste without using the system clipboard.
                string extra = string.Concat(Enumerable.Range(1, 36).Select(n => $"\r\nPC{n} 10.1.0.{n}"));
                StackNative.SendMessageW(editor.Handle, 0x00C2, (IntPtr)1, extra);
                Application.DoEvents();
                Assert.IsTrue(ShowsBar(editor), "The overflowing list needs its own scrollbar.");
                Assert.AreEqual(editorBounds, editor.Bounds);
                Assert.AreEqual(editor.TextLength, editor.SelectionStart);
                Assert.IsTrue(editor.CanUndo);
                Inspect(mapPage, editor, "ip-long");
                editor.Undo();
                Application.DoEvents();
                Assert.AreEqual(shortList, editor.Text);
                Assert.IsFalse(ShowsBar(editor), "Undo should hide the scrollbar.");
                Assert.AreEqual(editorHandle, editor.Handle);
                editor.Clear();

                Inspect(about, help, "about");
                Assert.IsFalse(mini.Visible || home.Visible);
                StringAssert.Contains(Descendants(about).Single(c => c.Name == "aboutVersion").Text, Application.ProductVersion);
                Assert.IsTrue(Descendants(about).Single(c => c.Name == "aboutCheckUpdates").Enabled);
                Assert.AreEqual("", Descendants(about).Single(c => c.Name == "aboutUpdateResult").Text);
                Inspect(network, mini, "network");
                Assert.IsFalse(help.Visible || home.Visible);
                var title = Descendants(network).Single(c => c.Name == "networkHeading");
                Assert.IsTrue(title.Right < mini.Left);
                ((IButtonControl)mini).PerformClick();
                Application.DoEvents();
                var log = form.OwnedForms.OfType<MiniLogForm>().Single();
                Assert.IsTrue(log.Visible && !log.Modal && form.Enabled);
                var report = log.Controls.OfType<TextBox>().Single();
                StringAssert.Contains(report.Text, "(0) " + home.Text);
                StringAssert.Contains(report.Text, "Screen Edges: ");
                StringAssert.Contains(report.Text, $"color=#{EdgePreferences.Current.Rgb:X6}");
                tabs.SelectedTab = other;
                Application.DoEvents();
                Assert.IsTrue(log.Visible && home.Enabled);
                home.Checked = true;
                tabs.SelectedTab = network;
                Application.DoEvents();
                ((IButtonControl)mini).PerformClick();
                Application.DoEvents();
                Assert.AreSame(log, form.OwnedForms.OfType<MiniLogForm>().Single());
                StringAssert.Contains(report.Text, "(1) " + home.Text);
                log.Close();
                Assert.IsTrue(form.Visible);
                var view = network.Controls.OfType<FrmMatrix.NetworkView>().Single();
                CheckNetworkLayout(network, view, scalePercent);
                view.Display(SamplePeers(), 2.83, SampleEvents());
                Inspect(network, mini, "connected");
                DurableTransfers.ConfigureForTests(Path.Combine(folder, "review.json"));
                using var session = new FileTransferSession("FromDrop.txt", 1024, true);
                using var viewer = TransferCenter.ShowClipboard(new[] { session });
                Application.DoEvents();
                var handle = viewer.Handle;
                var files = Descendants(viewer).Single(c => c.Name == "transferName");
                var progress = Descendants(viewer).OfType<ProgressBar>().Single();
                bool wasTopMost = form.TopMost;
                transfers.PerformClick(); Application.DoEvents();
                Assert.IsTrue(viewer.Visible && form.Enabled);
                Assert.AreSame(viewer, Application.OpenForms.OfType<TransferCenter>().Single());
                viewer.WindowState = FormWindowState.Minimized;
                transfers.PerformClick(); Application.DoEvents();
                Assert.AreSame(viewer, Application.OpenForms.OfType<TransferCenter>().Single());
                Assert.AreEqual(FormWindowState.Normal, viewer.WindowState);
                session.Report(1024);
                session.Complete(confirmed: true);
                session.Dispose();
                viewer.Close(); Application.DoEvents();
                Assert.IsFalse(viewer.Visible || viewer.IsDisposed);
                Assert.AreEqual(wasTopMost, form.TopMost);
                transfers.PerformClick(); Application.DoEvents();
                Assert.AreSame(viewer, Application.OpenForms.OfType<TransferCenter>().Single());
                Assert.AreEqual(handle, viewer.Handle);
                Assert.AreSame(files, Descendants(viewer).Single(c => c.Name == "transferName"));
                Assert.AreSame(progress, Descendants(viewer).OfType<ProgressBar>().Single());
                Assert.AreEqual(1000, progress.Value);
                Assert.AreEqual("FromDrop.txt", files.Text);
                Assert.IsTrue(viewer.Visible && form.Visible && form.Enabled);
                viewer.Close();
                form.Close();
            }
            finally { Common.MachineName = machine; Setting.Values = original; }
        });
    }

    [TestMethod]
    [DataRow(false, 100, false)]
    [DataRow(true, 100, false)]
    [DataRow(false, 150, false)]
    [DataRow(true, 150, false)]
    [DataRow(false, 150, true)]
    [DataRow(true, 150, true)]
    public async Task MatrixSurfaceDragCommitsCancelsAndRepaintsCleanly(bool twoRows, int scale, bool scaleGeometry)
    {
        await OnSta(() =>
        {
            var original = Setting.Values;
            Point? restoreCursor = null;
            string name = Common.MachineName;
            try
            {
                var document = new MouseWithoutBordersSettings();
                document.Properties.MachineMatrixString = ["LOCAL-PC", "LAPTOP", "STUDIO", ""];
                Setting.Values = Settings(document); Common.MachineName = "LOCAL-PC";
                Setting.Values.Username = "matrix-test";
                using var form = new SettingsWindowWithoutNetworkTimer
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = Screen.PrimaryScreen!.WorkingArea.Location,
                };
                if (scale != 100)
                {
                    if (scaleGeometry) form.Scale(new SizeF(scale / 100f, scale / 100f));
                    form.Font = new Font(form.Font.FontFamily, form.Font.Size * scale / 100f);
                }
                form.Show(); Application.DoEvents();
                ((CheckBox)Descendants(form).Single(c => c.Name == "checkBoxTwoRow")).Checked = twoRows;
                Application.DoEvents();
                var surface = Descendants(form).OfType<MouseWithoutBorders.FrmMatrix.MatrixSurface>().Single();
                var previewDir = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath(), "mwb-ui-previews");
                Directory.CreateDirectory(previewDir);
                using (var preview = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size));
                    if (scale == 100 || scaleGeometry) preview.Save(Path.Combine(previewDir, $"matrix-{(twoRows ? 2 : 1)}-{scale}.png"));
                }
                Assert.IsFalse(surface.CanSelect);
                Assert.IsFalse(surface.TabStop);
                var originalArea = surface.RectangleToScreen(surface.ClientRectangle);
                surface.Controls.OfType<Button>().First(b => b.Visible).Focus();
                Application.DoEvents();
                var viewport = surface.Parent!.Parent!;
                var area = surface.RectangleToScreen(surface.ClientRectangle);
                Assert.AreEqual(originalArea, area);
                Assert.IsTrue(viewport.RectangleToScreen(viewport.ClientRectangle).Contains(area),
                    $"The complete drag surface must be visible: {area} in {viewport.RectangleToScreen(viewport.ClientRectangle)}");
                var initial = surface.Order;
                var slots = surface.Slots;
                int jade = Color.FromArgb(0, 102, 73).ToArgb();
                void CheckLocalBar(int index)
                {
                    var order = surface.Order;
                    var local = order.Single(m => m.LocalHost);
                    Assert.AreSame(order[index], local);
                    var bar = local.NameEditor;
                    Assert.IsTrue(slots[index].Contains(bar.Bounds));
                    Assert.IsTrue(order.Where(m => !m.LocalHost).All(m => m.NameEditor.BackColor.ToArgb() != jade));
                    if (SystemInformation.HighContrast)
                    {
                        Assert.AreEqual(SystemColors.Control.ToArgb(), bar.BackColor.ToArgb());
                        return;
                    }
                    Assert.AreEqual(jade, bar.BackColor.ToArgb());
                    Assert.AreEqual(Color.White.ToArgb(), bar.ForeColor.ToArgb());
                    Assert.AreEqual(BorderStyle.None, bar.BorderStyle);
                    if (TextRenderer.MeasureText(local.MachineName, form.Setup.LocalTileFont).Width <= bar.Width)
                        Assert.IsTrue(bar.Font.Bold);
                }
                CheckLocalBar(0);
                if (!form.Setup.Draft.Editing)
                {
                    form.Setup.TileAction(initial[0]);
                    Assert.IsTrue(form.Setup.Draft.Leaving);
                    Assert.AreNotEqual(jade, initial[0].NameEditor.BackColor.ToArgb());
                    form.Setup.TileAction(initial[0]);
                    Assert.IsFalse(form.Setup.Draft.Leaving);
                    CheckLocalBar(0);
                    CollectionAssert.AreEqual(slots, surface.Slots);
                }
                if (scale == 100 || scaleGeometry)
                {
                    foreach (var machine in initial)
                        Assert.IsTrue(TextRenderer.MeasureText(machine.DisplayStatus, surface.Font).Width <= slots[0].Width,
                            $"Standard status must fit without truncation: {machine.DisplayStatus}; tile {slots[0].Width}");
                }

                Point Center(Rectangle r) => new(r.Left + r.Width / 2, r.Top + r.Height / 3);
                void Mouse(string method, MouseButtons button, Point point) =>
                    typeof(MouseWithoutBorders.FrmMatrix.MatrixSurface).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(surface, new object[] { new MouseEventArgs(button, 1, point.X, point.Y, 0) });
                // Windows can dispatch a real WM_MOUSEMOVE when mouse capture
                // changes. On the disposable desktop, match the physical pointer
                // to the simulated destination so both frames use the same input.
                if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                    Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") == "github-hosted" &&
                    Process.GetCurrentProcess().SessionId == NativeMethods.WTSGetActiveConsoleSessionId())
                {
                    restoreCursor = Cursor.Position;
                    Cursor.Position = surface.PointToScreen(Center(slots[3]));
                    Application.DoEvents();
                }
                Mouse("OnMouseDown", MouseButtons.Left, Center(slots[0]));
                Mouse("OnMouseMove", MouseButtons.Left, Center(slots[3]));
                Application.DoEvents();
                Assert.IsTrue(surface.IsDragging, $"Drag did not start: surface {surface.Bounds}, slots {string.Join("; ", slots)}, names {string.Join("; ", initial.Select(m => m.NameEditor.Bounds))}");
                Assert.AreSame(initial[0], surface.Order[3], "Two-row swaps must not require a timed wait");
                Assert.IsTrue(initial.All(m => !m.NameEditor.Visible && !m.EnabledBox.Visible));
                Assert.IsFalse(surface.Controls.OfType<Button>().Any(b => b.Visible));
                void CaptureFrame(Bitmap frame)
                {
                    // CopyFromScreen reads the composited desktop. Wait for
                    // that frame without invalidating or repainting it here.
                    GdiFlush();
                    DwmFlush();
                    Assert.AreEqual(area, surface.RectangleToScreen(surface.ClientRectangle));
                    using var g = Graphics.FromImage(frame);
                    g.CopyFromScreen(area.Location, Point.Empty, frame.Size);
                }
                using var before = new Bitmap(surface.Width, surface.Height);
                CaptureFrame(before);
                surface.Invalidate(true); surface.Update(); Application.DoEvents();
                using var after = new Bitmap(surface.Width, surface.Height);
                CaptureFrame(after);
                int changed = 0;
                for (int y = 0; y < before.Height; y++) for (int x = 0; x < before.Width; x++)
                    if (before.GetPixel(x, y) != after.GetPixel(x, y)) changed++;
                if (changed >= 100 && Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") == "github-hosted")
                {
                    string prefix = Path.Combine(previewDir, $"drag-{twoRows}-{scale}-{scaleGeometry}");
                    before.Save(prefix + "-before.png");
                    after.Save(prefix + "-after.png");
                }
                Assert.IsTrue(changed < 100, $"{changed} stale pixels remained during dragging");
                Mouse("OnMouseUp", MouseButtons.Left, Center(slots[3]));
                Assert.IsFalse(surface.IsDragging);
                Assert.AreSame(initial[0], surface.Order[3]);
                CheckLocalBar(3);
                Assert.IsTrue(initial.All(m => m.NameEditor.Visible && m.NameEditor.ReadOnly && !m.EnabledBox.Visible));
                var committed = surface.Order;
                Mouse("OnMouseDown", MouseButtons.Left, Center(slots[3]));
                Mouse("OnMouseMove", MouseButtons.Left, Center(slots[0]));
                var escape = new object[] { Message.Create(surface.Handle, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero), Keys.Escape };
                var handler = typeof(MouseWithoutBorders.FrmMatrix).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.IsTrue(handler.Invoke(form, escape) is true);
                CollectionAssert.AreEqual(committed, surface.Order);
                Assert.IsFalse(surface.IsDragging);
                Mouse("OnMouseDown", MouseButtons.Left, Center(slots[3]));
                Mouse("OnMouseMove", MouseButtons.Left, Center(slots[0]));
                Mouse("OnMouseDown", MouseButtons.Right, Center(slots[0]));
                CollectionAssert.AreEqual(committed, surface.Order);
                Mouse("OnMouseDown", MouseButtons.Left, Center(slots[3]));
                Mouse("OnMouseMove", MouseButtons.Left, Center(slots[0]));
                surface.Capture = false; // Alt-tab/capture loss must restore the committed order.
                CollectionAssert.AreEqual(committed, surface.Order);
                Mouse("OnMouseDown", MouseButtons.Left, Center(slots[3]));
                Mouse("OnMouseMove", MouseButtons.Left, Center(slots[0]));
                Mouse("OnMouseUp", MouseButtons.Left, new Point(-20, -20));
                CollectionAssert.AreEqual(committed, surface.Order);
                Assert.IsTrue(initial.All(m => m.NameEditor.Visible && m.NameEditor.ReadOnly && !m.EnabledBox.Visible));
                // Neither a click nor slight hand movement should leave an
                // outline, take focus, or arm a swap with the next click.
                int[] TileEdge(int index)
                {
                    using var image = new Bitmap(surface.Width, surface.Height);
                    surface.DrawToBitmap(image, surface.ClientRectangle);
                    var tile = slots[index];
                    return Enumerable.Range(tile.Left, tile.Width)
                        .SelectMany(x => new[] { image.GetPixel(x, tile.Top).ToArgb(), image.GetPixel(x, tile.Top + 1).ToArgb() })
                        .ToArray();
                }
                foreach (int index in new[] { 1, 0, 1 })
                {
                    var edge = TileEdge(index);
                    var point = Center(slots[index]);
                    Mouse("OnMouseDown", MouseButtons.Left, point);
                    if (index == 0 && SystemInformation.DragSize.Width > 1) point.X--;
                    Mouse("OnMouseMove", MouseButtons.Left, point);
                    Assert.IsFalse(surface.IsDragging);
                    Mouse("OnMouseUp", MouseButtons.Left, point);
                    Assert.IsFalse(surface.IsDragging || surface.Focused || surface.Capture);
                    CollectionAssert.AreEqual(committed, surface.Order);
                    CollectionAssert.AreEqual(edge, TileEdge(index));
                }
                var key = typeof(MouseWithoutBorders.FrmMatrix.MatrixSurface).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
                foreach (Keys input in new[] { Keys.Space, Keys.Right, Keys.Space, Keys.Control | Keys.Left })
                {
                    key.Invoke(surface, new object[] { new KeyEventArgs(input) });
                    CollectionAssert.AreEqual(committed, surface.Order);
                }
                var action = surface.Controls.OfType<Button>().Single(c => c.Name == "tileAction1");
                Assert.AreEqual("Remove", action.Text);
                action.PerformClick();
                Assert.AreEqual("Undo", action.Text);
                Assert.IsTrue(form.Setup.Draft.Removed.Contains(committed[1].MachineName));
                action.PerformClick();
                Assert.AreEqual("Remove", action.Text);
                Assert.AreEqual(0, form.Setup.Draft.Removed.Count);
                CheckLocalBar(3);
                foreach (var control in surface.Controls.Cast<Control>())
                    Assert.IsTrue(surface.ClientRectangle.Contains(control.Bounds), $"Clipped {control.Name}: {control.Bounds}");
            }
            finally
            {
                if (restoreCursor.HasValue) Cursor.Position = restoreCursor.Value;
                Common.MachineName = name;
                Setting.Values = original;
            }
        });
    }

    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    private sealed class SettingsWindowWithoutNetworkTimer : MouseWithoutBorders.FrmMatrix
    {
        internal Action<string> TraceStep = _ => { };
        protected override void OnShown(EventArgs e)
        {
            // Mirror FrmMatrix.OnShown, including the product icon. Calling
            // base.OnShown would also start live network and input polling.
            StandaloneBranding.Apply(this);
            // Omit only the Shown handler's network/input polling timer.
            foreach (var name in new[] { "InitAll", "ConfigurePortableMachineTiles" })
            {
                TraceStep(name);
                typeof(MouseWithoutBorders.FrmMatrix).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(this, null);
            }
            TraceStep("Shown complete");
            typeof(MouseWithoutBorders.FrmMatrix).GetField("formShown", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(this, true);
        }
    }

    [TestMethod]
    [DataRow(100)]
    [DataRow(125)]
    [DataRow(150)]
    [DataRow(200)]
    public async Task OptionsMarkersTrackDefaultsAndPageFitsAfterResizing(int scalePercent)
    {
        void Trace(string step)
        {
            if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string temp)
                File.WriteAllText(Path.Combine(temp, $"mwb-settings-stage-{scalePercent}.txt"), step);
        }
        await OnSta(() =>
        {
            var original = Setting.Values;
            string machineName = Common.MachineName;
            try
            {
                Setting.Values = Settings();
                Common.MachineName = "LOCAL-PC";
                Setting.Values.Username = "layout-test";
                Trace("constructing form");
                using var settings = new SettingsWindowWithoutNetworkTimer();
                settings.TraceStep = Trace;
                float scale = scalePercent / 100f;
                // Exercise scaled geometry and text, including controls built in Load.
                // Physical per-monitor DPI changes remain a real-PC check.
                Trace("scaling form"); settings.Scale(new SizeF(scale, scale));
                using var font = new Font(settings.Font.FontFamily, settings.Font.SizeInPoints * scale);
                settings.Font = font;
                Trace("showing form"); settings.Show(); Trace("pumping first show"); Application.DoEvents();
                var originalSize = settings.ClientSize;
                var tabs = settings.Controls.OfType<TabControl>().Single();
                var other = tabs.TabPages.Cast<TabPage>().Single(t => t.Text == "General");
                var content = Descendants(other).Single(c => c.Name == "optionsMain");
                foreach (var width in new[] { originalSize.Width, originalSize.Width + 240, originalSize.Width * 2 / 3, originalSize.Width })
                {
                    Trace($"resizing to {width}");
                    settings.ClientSize = new Size(width, originalSize.Height);
                    foreach (var page in tabs.TabPages.Cast<TabPage>())
                    {
                        Trace($"visiting {page.Text} at {width}");
                        tabs.SelectedTab = page; Application.DoEvents();
                        tabs.SelectedTab = other; Application.DoEvents();
                        string bounds = $"Scale {scalePercent}; client {other.ClientSize}; display {other.DisplayRectangle}; root {content.Bounds}. "
                            + string.Join("; ", Descendants(other).Where(c => c.Visible).Select(c => $"{c.GetType().Name}/{c.Name}: {c.Bounds}"));
                        Assert.IsTrue(content.Visible, bounds);
                        if (width >= originalSize.Width)
                            CheckOptionsPage(other, "keyboardShortcutsButton");
                        int required = content.Bottom - other.AutoScrollPosition.Y + other.Padding.Bottom;
                        Assert.IsTrue(other.DisplayRectangle.Height <= Math.Max(required, other.ClientSize.Height) + 8,
                            "The scrollbar must not include empty space beyond the content. " + bounds);
                    }
                }
                Trace("rendering default markers");
                var boxes = content.Controls.OfType<CheckBox>().Where(c => c.Visible).ToArray();
                Assert.AreEqual(12, boxes.Length);
                var defaults = boxes.ToDictionary(c => c.Name, c => c.Checked);
                Assert.AreEqual(9, defaults.Values.Count(value => value));
                Assert.IsTrue(defaults["stayFullscreen"]);
                Assert.IsFalse(defaults["emergencyReturn"]);
                var full = boxes.Single(c => c.Name == "stayFullscreen");
                var home = boxes.Single(c => c.Name == "emergencyReturn");
                var hide = boxes.Single(c => c.Name == "checkBoxHideMouse");
                Assert.IsTrue(full.Top < home.Top && home.Top < hide.Top);
                Assert.IsTrue(Math.Abs((home.Top - full.Bottom) - (hide.Top - home.Bottom)) <= 2,
                    "Return to this PC should share the spacing of the other mouse options.");
                using var pixels = new Bitmap(content.Width, content.Height);
                void CheckMarkers()
                {
                    content.DrawToBitmap(pixels, content.ClientRectangle);
                    foreach (var box in boxes)
                    {
                        int x = box.Left - content.Font.Height * 2 / 3;
                        int y = box.Top + box.Height / 2;
                        float Contrast(int offset) => Math.Abs(pixels.GetPixel(x + offset, y).GetBrightness() - content.BackColor.GetBrightness());
                        Assert.IsTrue(Enumerable.Range(0, box.Left - x).Any(dx => Contrast(dx) > .15f),
                            $"Missing default marker for {box.Name} at {scalePercent}%.");
                        Assert.AreEqual(defaults[box.Name], Contrast(0) > .15f,
                            $"Expected a filled center only for default-on options at {scalePercent}%: {box.Name}.");
                        if (!SystemInformation.HighContrast && defaults[box.Name])
                        {
                            var center = pixels.GetPixel(x, y);
                            Assert.IsTrue(Math.Abs(center.R - center.G) <= 3 && Math.Abs(center.G - center.B) <= 3,
                                $"Expected gray for {box.Name}, found {center}.");
                        }
                    }
                }
                CheckMarkers();
                full.Checked = false;
                home.Checked = true;
                CheckMarkers();
                full.Checked = true;
                home.Checked = false;
                CheckMarkers();
                if (scalePercent == 150 && Environment.GetEnvironmentVariable("RUNNER_TEMP") is string runnerTemp)
                {
                    string previews = Path.Combine(runnerTemp, "mwb-ui-previews"); Directory.CreateDirectory(previews);
                    pixels.Save(Path.Combine(previews, "settings-150.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                Trace("closing form"); Setting.Values.SaveSettingsSynchronously(); settings.Close(); Trace("complete");
            }
            finally { Setting.Values = original; Common.MachineName = machineName; }
        });
    }

    [TestMethod]
    public async Task RestoringFinishedQueueDoesNotNotifyExplorerTwice()
    {
        await OnSta(() =>
        {
            var original = Setting.Values;
            try
            {
                var settings = Settings();
                settings.SetOpenReceivedFolder(false);
                Setting.Values = settings;
                var job = new TransferJob { Name = "Plan.txt", Destination = Path.Combine(folder, "Plan.txt"),
                    Folder = folder, State = "Completed", ReceivedHere = true, Peer = "TEST-PC" };
                DurableTransfers.ConfigureForTests(Path.Combine(folder, "received.json"), job);
                using var window = new TransferCenter(autoCloseFinished: () => false);
                window.Show(); Pump(TimeSpan.FromMilliseconds(600));
                Assert.AreEqual(folder, TransferExplorer.LastFolder);
                Assert.IsFalse(job.ReceivedHere);
                window.Close(); DurableTransfers.RunMaintenanceForTests();
                TransferExplorer.ForgetLastFolder();
                Assert.AreSame(window, TransferCenter.Review());
                Pump(TimeSpan.FromMilliseconds(600));
                Assert.IsNull(TransferExplorer.LastFolder);
            }
            finally { Setting.Values = original; TransferExplorer.ForgetLastFolder(); }
        });
    }

    [TestMethod]
    public async Task CompletedWindowStaysOpenUntilAutoCloseIsEnabled()
    {
        await OnSta(() =>
        {
            DurableTransfers.ConfigureForTests(Path.Combine(folder, "jobs.json"), new TransferJob { Name = "done.bin", State = "Completed", Sending = true });
            bool automatic = false;
            using var window = new MouseWithoutBorders.TransferCenter(() => true, () => automatic); window.Show();
            var handle = window.Handle;
            var bar = Descendants(window).OfType<ProgressBar>().Single();
            Pump(TimeSpan.FromSeconds(3)); Assert.IsTrue(window.Visible);
            automatic = true; Pump(TimeSpan.FromSeconds(9)); Assert.IsTrue(window.Visible);
            Pump(TimeSpan.FromSeconds(2)); Assert.IsFalse(window.Visible || window.IsDisposed);
            DurableTransfers.RunMaintenanceForTests();
            var reopened = TransferCenter.Review();
            Application.DoEvents();
            Assert.AreSame(window, reopened);
            Assert.AreEqual(handle, reopened.Handle);
            Assert.IsTrue(reopened.Visible);
            Assert.AreSame(bar, Descendants(reopened).OfType<ProgressBar>().Single());
            Assert.IsTrue(Descendants(reopened).Any(c => c.Text.Contains("done.bin")));
            Assert.IsFalse(reopened.Controls.OfType<TransferCountdown>().Single().Visible);
            reopened.Close();
        });
    }
    private static void Pump(TimeSpan duration)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < duration) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
    }

    // Diagnostic on a hosted Windows desktop. Real modal loop, real top-level
    // windows, test transfers only. Never capture a developer's desktop.
    [TestMethod]
    [DataRow("tray")]
    [DataRow("settings-button")]
    [DataRow("legacy-drop")]
    [DataRow("no-settings")]
    [DataRow("normal-settings")]
    [DataRow("second-transfer")]
    [DataRow("cancel-all")]
    public async Task TransferPromptStaysAboveDisabledWindows(string route)
    {
        if (Environment.GetEnvironmentVariable("MWB_EXPLORER_SMOKE") != "github-hosted" ||
            Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") is not string previews ||
            Environment.GetEnvironmentVariable("RUNNER_TEMP") is not string temp) return;
        await OnSta(() =>
        {
            var original = Setting.Values;
            string machine = Common.MachineName;
            void Note(string text) => File.AppendAllText(Path.Combine(temp, "mwb-settings-stage-stack-" + route + ".txt"), text + Environment.NewLine);
            try
            {
                Common.MachineName = "DESKTOP";
                Setting.Values = Settings();
                Setting.Values.Username = "ui-test";
                Setting.Values.SetOpenReceivedFolder(false);
                using var settings = new SettingsWindowWithoutNetworkTimer();
                bool useSettings = route != "no-settings";
                if (route == "normal-settings") settings.TopMost = false;
                if (useSettings) { settings.Show(); Application.DoEvents(); }
                bool cancelAll = route == "cancel-all";
                var job = new TransferJob { Name = "Demo.txt", Source = @"D:\Docs\Demo.txt", Sending = true,
                    State = cancelAll ? "Paused" : "Completed", Peer = "LAPTOP", Length = 512, Bytes = cancelAll ? 1 : 512 };
                DurableTransfers.ConfigureForTests(Path.Combine(folder, "order.json"), job);
                using var first = new FileTransferSession("Example.txt", 512, true);
                using var next = new FileTransferSession("Another.txt", 256, true);
                if (route == "settings-button")
                    settings.Controls.OfType<Button>().Single(b => b.Name == "showFileTransfers").PerformClick();
                else if (route == "legacy-drop")
                    TransferCenter.ShowClipboard(new[] { first });
                else TransferCenter.Review();
                using var viewer = Application.OpenForms.OfType<TransferCenter>().Single();
                Application.DoEvents();
                if (useSettings)
                    settings.Location = new Point(viewer.Left + (viewer.Width - settings.Width) / 2,
                        viewer.Top + (viewer.Height - settings.Height) / 2);
                Application.DoEvents();
                var action = Descendants(viewer).OfType<Button>().Single(b => b.Text == (cancelAll ? "Cancel all" : "Clear finished"));
                Assert.IsTrue(action.Visible && action.Enabled);
                var clock = Stopwatch.StartNew();
                IntPtr nativeDialog = IntPtr.Zero;
                bool early = false, late = false, final = false, escapeTimedOut = false;
                string? failure = null;
                using var timer = new System.Windows.Forms.Timer { Interval = 50 };
                timer.Tick += (_, _) =>
                {
                    long ms = clock.ElapsedMilliseconds;
                    var dialog = Application.OpenForms.OfType<ClearTransfersDialog>().FirstOrDefault();
                    if (cancelAll && nativeDialog == IntPtr.Zero)
                    {
                        var found = StackNative.GetLastActivePopup(viewer.Handle);
                        if (found != viewer.Handle && StackNative.GetWindow(found, 4) == viewer.Handle) nativeDialog = found;
                    }
                    IntPtr popup = cancelAll ? nativeDialog : dialog?.Handle ?? IntPtr.Zero;
                    if (popup == IntPtr.Zero || popup == viewer.Handle || StackNative.GetWindow(popup, 4) != viewer.Handle)
                    {
                        if (ms > 6000) throw new InvalidOperationException("No owned dialog");
                        return;
                    }
                    void Snapshot(string label)
                    {
                        int Rank(IntPtr h)
                        {
                            int i = 0;
                            while (i < 500 && (h = StackNative.GetWindow(h, 3)) != IntPtr.Zero) i++;
                            return i;
                        }
                        string State(IntPtr h) => $"z={Rank(h)},top={(StackNative.GetWindowLongW(h, -20) & 8) != 0},enabled={StackNative.IsWindowEnabled(h)},fg={StackNative.GetForegroundWindow() == h}";
                        string settingsState = useSettings ? State(settings.Handle) : "absent";
                        Note($"{label} {ms}ms | settings {settingsState} | modal {State(popup)} | transfers {State(viewer.Handle)}");
                        // Inspect the actual desktop. Hit-testing alone skips disabled windows.
                        if (Rank(popup) >= Rank(viewer.Handle) || (useSettings && Rank(popup) >= Rank(settings.Handle)) ||
                            !StackNative.IsWindowEnabled(popup) || StackNative.IsWindowEnabled(viewer.Handle) ||
                            StackNative.GetForegroundWindow() == viewer.Handle)
                            failure = $"Confirmation obscured or disabled in {route} at {label}";
                        var area = viewer.RectangleToScreen(viewer.ClientRectangle);
                        using var shot = new Bitmap(area.Width, area.Height);
                        using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(area.Location, Point.Empty, shot.Size);
                        shot.Save(Path.Combine(previews, "stack-" + route + "-" + label + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    if (!early && ms >= 450) { early = true; Snapshot("early"); }
                    if (!late && ms >= 2700)
                    {
                        late = true;
                        Snapshot("late");
                        if (route == "second-transfer") TransferCenter.ShowClipboard(new[] { next });
                    }
                    if (ms < (route == "second-transfer" ? 3400 : 2900)) return;
                    if (final)
                    {
                        if (ms > 6000)
                        {
                            timer.Stop();
                            escapeTimedOut = true;
                            if (cancelAll) StackNative.PostMessageW(popup, 0x111, (IntPtr)7, IntPtr.Zero);
                            else dialog!.DialogResult = DialogResult.Cancel;
                        }
                        return;
                    }
                    if (route == "second-transfer") Snapshot("again");
                    final = true;
                    if (cancelAll) StackNative.PostMessageW(popup, 0x111, (IntPtr)7, IntPtr.Zero); // IDNO
                    else StackNative.PostMessageW(popup, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
                };
                timer.Start();
                action.PerformClick();
                timer.Stop();
                Application.DoEvents();
                Assert.IsFalse(escapeTimedOut);
                Assert.IsNull(failure, failure);
                Assert.IsTrue(final && early && late);
                Assert.IsTrue(StackNative.IsWindowEnabled(viewer.Handle));
                if (useSettings) Assert.IsTrue(StackNative.IsWindowEnabled(settings.Handle));
                Assert.IsFalse(job.Hidden);
                Assert.AreEqual(cancelAll ? "Paused" : "Completed", job.State);
                Note("Dismissed. Original entry preserved and windows enabled.");
            }
            finally { Setting.Values = original; Common.MachineName = machine; }
        });
    }

    private static class StackNative
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr h, int which);
        [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern IntPtr GetLastActivePopup(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
        internal static extern IntPtr SendMessageW(IntPtr h, int message, IntPtr wp, string text);
        [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern int GetWindowLongW(IntPtr h, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool PostMessageW(IntPtr h, int message, IntPtr wp, IntPtr lp);
    }
}
