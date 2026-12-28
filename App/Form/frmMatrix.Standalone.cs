// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#if PORTABLE_SINGLE_FILE

using System;
using System.Drawing;
using System.Windows.Forms;

using Microsoft.PowerToys.Settings.UI.Library;

using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders;

internal partial class FrmMatrix
{
    private CheckBox checkBoxEnableKeyboardShortcuts;
    private CheckBox checkBoxMouseEdgeSwitching;
    internal SetupPage Setup { get; private set; }

    protected override void OnLoad(EventArgs e)
    {
        // Keep Settings in the normal window order even when a transfer opens from the tray.
        TopMost = false;
        base.OnLoad(e);

        ConfigurePortableOtherOptions();
        ConfigurePortableShortcutControls();
        LayoutPortableSettingsPages();
        AddNetworkTab();
        AddPortableSettingsTab();
        AddAboutTab();
        AddFileTransfersButton();
        InitAll();
        ConfigurePortableMachineTiles();
    }

    private void AddFileTransfersButton()
    {
        var tabs = tabControlSetting;
        var transfers = new Button
        {
            Name = "showFileTransfers", Text = "File Transfers", UseVisualStyleBackColor = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Right, TabIndex = tabs.TabIndex + 1,
        };
        toolTip.SetToolTip(transfers, "Show or restore the transfer window.");
        transfers.Click += (_, _) => TransferCenter.Review();

        // Reserve space on the right using the actual native tab rectangles.
        // A fixed pixel offset would overlap Installation or About at larger fonts.
        bool arranging = false;
        void Arrange()
        {
            if (arranging || tabs.TabCount == 0 || !tabs.IsHandleCreated || tabs.Parent != this || WindowState == FormWindowState.Minimized) return;
            arranging = true;
            try
            {
                int gap = Math.Max(4, Font.Height / 3);
                var text = TextRenderer.MeasureText(transfers.Text, transfers.Font);
                int width = text.Width + gap * 3;
                int edge = tabs.GetTabRect(tabs.TabCount - 1).Right;
                int needed = edge + gap * 2 + width;
                if (ClientSize.Width < needed) ClientSize = new Size(needed, ClientSize.Height);
                int height = Math.Max(text.Height + 4, tabs.DisplayRectangle.Top - 2);
                transfers.SetBounds(ClientSize.Width - gap - width, 0, width, height);
            }
            finally { arranging = false; }
        }
        tabs.Padding = new Point(4, 3);
        Controls.Add(transfers);
        transfers.BringToFront();
        tabs.SizeChanged += (_, _) => Arrange();
        tabs.FontChanged += (_, _) => Arrange();
        tabs.HandleCreated += (_, _) => Arrange();
        DpiChanged += (_, _) => Arrange();
        Shown += (_, _) => Arrange();
        Arrange();
    }

    private void ConfigurePortableMachineTiles()
    {
        if (Setup != null) return;

        foreach (Machine machine in machines) machine.ConfigurePortableArtwork();
        AllowDrop = false;
        DoubleBuffered = true;
        checkBoxTwoRow.CheckedChanged -= CheckBoxTwoRow_CheckedChanged;
        groupBoxKeySetup.Visible = groupBoxMachineMatrix.Visible = false;
        matrixSurface = new MatrixSurface(this);
        Setup = new SetupPage(this);
        Setup.Initialize();
        RefreshMatrixConnections();
    }

    private void ConfigurePortableOtherOptions()
    {
        // Remove unsupported settings. The settings layout supplies hover help
        // through enabled parents when an option is temporarily disabled.
        checkBoxDisableCAD.Visible = checkBoxHideLogo.Visible = false;
        checkBoxSameSubNet.Visible = checkBoxClipNetStatus.Visible = false;
        int mouseEdgeSwitchingTop = checkBoxClipNetStatus.Top;
        int activationTop = checkBoxSendLog.Top;

        checkBoxVKMap.Visible = false;
        checkBoxClipNetStatus.Top = checkBoxVKMap.Top;

        checkBoxShareClipboard.CheckedChanged += CheckBoxShareClipboard_PortableTextChanged;
        UpdatePortableTransferFileText();

        EasyMouseOption easyMouseOption = (EasyMouseOption)Setting.Values.EasyMouse;
        checkBoxMouseEdgeSwitching = new CheckBox
        {
            AutoSize = true,
            Checked = easyMouseOption != EasyMouseOption.Disable,
            Font = groupBoxOtherOptions.Font,
            Location = new Point(checkBoxVKMap.Left, mouseEdgeSwitchingTop),
            Name = "checkBoxMouseEdgeSwitching",
            TabIndex = checkBoxClipNetStatus.TabIndex + 1,
            Text = "Switch computers at screen edge",
            UseVisualStyleBackColor = true,
        };
        toolTip.SetToolTip(checkBoxMouseEdgeSwitching, "Move the pointer through a configured screen edge to switch computers.");
        checkBoxMouseEdgeSwitching.CheckedChanged += CheckBoxMouseEdgeSwitching_CheckedChanged;
        groupBoxOtherOptions.Controls.Add(checkBoxMouseEdgeSwitching);

        int activationRight = comboBoxEasyMouseOption.Right;
        comboBoxEasyMouseOption.TextChanged -= ComboBoxEasyMouseOption_TextChanged;
        comboBoxEasyMouseOption.Items.Clear();
        comboBoxEasyMouseOption.Items.AddRange(new object[] { "Always", "Hold Ctrl", "Hold Shift" });
        comboBoxEasyMouseOption.DropDownStyle = ComboBoxStyle.DropDownList;
        comboBoxEasyMouseOption.Width = Math.Max(
            comboBoxEasyMouseOption.Width,
            TextRenderer.MeasureText("Hold Shift", comboBoxEasyMouseOption.Font).Width + SystemInformation.VerticalScrollBarWidth + 10);
        comboBoxEasyMouseOption.Left = activationRight - comboBoxEasyMouseOption.Width;
        comboBoxEasyMouseOption.Text = PortableEasyMouseActivationText(easyMouseOption);
        comboBoxEasyMouseOption.Enabled = checkBoxMouseEdgeSwitching.Checked;
        comboBoxEasyMouseOption.TabIndex = checkBoxTransferFile.TabIndex + 1;
        comboBoxEasyMouseOption.Top = activationTop;
        comboBoxEasyMouseOption.TextChanged += ComboBoxEasyMouseActivation_TextChanged;
        groupBoxOtherOptions.Controls.Add(comboBoxEasyMouseOption);

        labelEasyMouse.Text = "Activation:";
        labelEasyMouse.Left = checkBoxVKMap.Left;
        labelEasyMouse.Top = activationTop + ((comboBoxEasyMouseOption.Height - labelEasyMouse.Height) / 2);
        groupBoxOtherOptions.Controls.Add(labelEasyMouse);
    }

    private static string PortableEasyMouseActivationText(EasyMouseOption option)
    {
        return option switch
        {
            EasyMouseOption.Ctrl => "Hold Ctrl",
            EasyMouseOption.Shift => "Hold Shift",
            _ => "Always",
        };
    }

    private void CheckBoxMouseEdgeSwitching_CheckedChanged(object sender, EventArgs e)
    {
        comboBoxEasyMouseOption.Enabled = checkBoxMouseEdgeSwitching.Checked;
        Setting.Values.EasyMouse = checkBoxMouseEdgeSwitching.Checked
            ? (int)PortableEasyMouseOption(comboBoxEasyMouseOption.Text)
            : (int)EasyMouseOption.Disable;
    }

    private void ComboBoxEasyMouseActivation_TextChanged(object sender, EventArgs e)
    {
        if (checkBoxMouseEdgeSwitching.Checked)
        {
            Setting.Values.EasyMouse = (int)PortableEasyMouseOption(comboBoxEasyMouseOption.Text);
        }
    }

    private static EasyMouseOption PortableEasyMouseOption(string selection)
    {
        return selection switch
        {
            "Hold Ctrl" => EasyMouseOption.Ctrl,
            "Hold Shift" => EasyMouseOption.Shift,
            _ => EasyMouseOption.Enable,
        };
    }

    private void RefreshPortableEasyMouseControls()
    {
        if (checkBoxMouseEdgeSwitching == null)
        {
            return;
        }

        EasyMouseOption option = (EasyMouseOption)Setting.Values.EasyMouse;
        string activation = PortableEasyMouseActivationText(option);
        if (!string.Equals(comboBoxEasyMouseOption.Text, activation, StringComparison.Ordinal))
        {
            comboBoxEasyMouseOption.Text = activation;
        }

        bool enabled = option != EasyMouseOption.Disable;
        if (checkBoxMouseEdgeSwitching.Checked != enabled)
        {
            checkBoxMouseEdgeSwitching.Checked = enabled;
        }
    }

    private void CheckBoxShareClipboard_PortableTextChanged(object sender, EventArgs e)
    {
        UpdatePortableTransferFileText();
    }

    private void UpdatePortableTransferFileText()
    {
        checkBoxTransferFile.Text = "Allow file transfers" + (Setting.Values.TransferFileIsGpoConfigured ? " [Managed]" : "");
        toolTip.SetToolTip(checkBoxShareClipboard,
            "Share copied text and images between PCs. Files and folders stay local until you drag them to another PC.");
        toolTip.SetToolTip(checkBoxTransferFile,
            "Drag files and folders between PCs. Requires Share Clipboard to be enabled.\n\nDefault: On.");
    }

    private void ConfigurePortableShortcutControls()
    {
        // These legacy rows have no active backing behavior in the current MWB engine.
        // Hiding them is clearer than showing disabled controls left over from PowerToys.
        labelShowSettings.Visible = comboBoxShowSettings.Visible = false;
        labelExitMM.Visible = comboBoxExitMM.Visible = false;
        labelScreenCapture.Visible = comboBoxScreenCapture.Visible = false;

        comboBoxSwitchToAllPC.Items.Remove("Ctrl*3");
        ConfigurePortableNoneChoice(comboBoxLockMachine);
        ConfigurePortableNoneChoice(comboBoxReconnect);
        ConfigurePortableNoneChoice(comboBoxSwitchToAllPC);
        ConfigurePortableNoneChoice(comboBoxEasyMouse);
        radioButtonDisable.Text = "&None";

        checkBoxEnableKeyboardShortcuts = new CheckBox
        {
            AutoSize = true,
            Checked = Setting.Values.KeyboardShortcutsEnabled,
            Font = groupBoxShortcuts.Font,
            Location = new Point(labelSwitchBetweenMachine.Left, labelSwitchBetweenMachine.Top),
            Name = "checkBoxEnableKeyboardShortcuts",
            TabIndex = radioButtonF1.TabIndex - 1,
            UseVisualStyleBackColor = true,
        };
        toolTip.SetToolTip(checkBoxEnableKeyboardShortcuts, "Master switch for every keyboard shortcut listed below. Assignments are preserved while off.");
        checkBoxEnableKeyboardShortcuts.CheckedChanged += CheckBoxEnableKeyboardShortcuts_CheckedChanged;
        groupBoxShortcuts.Controls.Add(checkBoxEnableKeyboardShortcuts);

        groupBoxShortcuts.SizeChanged += GroupBoxShortcuts_SizeChanged;
        LayoutPortableShortcutControls();

        comboBoxLockMachine.Text = PortableHotkeyText(Setting.Values.HotKeyLockMachine);
        comboBoxReconnect.Text = PortableHotkeyText(Setting.Values.HotKeyReconnect);
        comboBoxSwitchToAllPC.Text = PortableHotkeyText(Setting.Values.HotKeySwitch2AllPC);
        comboBoxEasyMouse.Text = PortableHotkeyText(Setting.Values.HotKeyToggleEasyMouse);
        UpdatePortableShortcutControlState();
    }

    private static void ConfigurePortableNoneChoice(ComboBox comboBox)
    {
        comboBox.Items.Remove("Disable");
        if (!comboBox.Items.Contains("None"))
        {
            comboBox.Items.Add("None");
        }
    }

    private void CheckBoxEnableKeyboardShortcuts_CheckedChanged(object sender, EventArgs e)
    {
        Setting.Values.KeyboardShortcutsEnabled = checkBoxEnableKeyboardShortcuts.Checked;
        UpdatePortableShortcutControlState();
    }

    private void UpdatePortableShortcutControlState()
    {
        bool enabled = checkBoxEnableKeyboardShortcuts.Checked;
        checkBoxEnableKeyboardShortcuts.Text = "Enable keyboard shortcuts";

        foreach (Control control in new Control[]
        {
            labelSwitchBetweenMachine,
            radioButtonF1,
            radioButtonNum,
            radioButtonDisable,
            labelLockMachine,
            comboBoxLockMachine,
            labelSwitch2AllPCMode,
            comboBoxSwitchToAllPC,
            labelReconnect,
            comboBoxReconnect,
            LabelToggleEasyMouse,
            comboBoxEasyMouse,
        })
        {
            control.Enabled = enabled;
        }
    }

    private void GroupBoxShortcuts_SizeChanged(object sender, EventArgs e)
    {
        LayoutPortableShortcutControls();
    }

    private void LayoutPortableShortcutControls()
    {
        // The shortcut group grows with the Settings window. Keep the master switch
        // and three assignment rows centered and evenly separated.
        int groupHeight = groupBoxShortcuts.ClientSize.Height;
        int rowGap = Math.Clamp((groupHeight - 48) / 3, 24, 58);
        int contentHeight = rowGap * 3;
        int firstRowCenter = Math.Max(14, (groupHeight - contentHeight) / 2);

        if (firstRowCenter + contentHeight > groupHeight - 14)
        {
            firstRowCenter = Math.Max(14, groupHeight - 14 - contentHeight);
        }

        CenterControlsVertically(
            firstRowCenter,
            checkBoxEnableKeyboardShortcuts);
        CenterControlsVertically(
            firstRowCenter + rowGap,
            labelSwitchBetweenMachine,
            radioButtonF1,
            radioButtonNum,
            radioButtonDisable);
        CenterControlsVertically(
            firstRowCenter + (rowGap * 2),
            labelLockMachine,
            comboBoxLockMachine,
            labelSwitch2AllPCMode,
            comboBoxSwitchToAllPC);
        CenterControlsVertically(
            firstRowCenter + (rowGap * 3),
            labelReconnect,
            comboBoxReconnect,
            LabelToggleEasyMouse,
            comboBoxEasyMouse);
    }

    private static void CenterControlsVertically(int centerY, params Control[] controls)
    {
        foreach (Control control in controls)
        {
            control.Top = centerY - (control.Height / 2);
        }
    }

    private static string PortableHotkeyText(HotkeySettings hotkey)
    {
        return hotkey == null || hotkey.IsEmpty() || hotkey.Code < 'A' || hotkey.Code > 'Z'
            ? "None"
            : ((char)hotkey.Code).ToString();
    }

    private static HotkeySettings PortableCtrlAltHotkey(string selection)
    {
        if (string.IsNullOrWhiteSpace(selection)
            || selection.Contains("Disable", StringComparison.OrdinalIgnoreCase)
            || selection.Contains("None", StringComparison.OrdinalIgnoreCase))
        {
            return new HotkeySettings();
        }

        char key = char.ToUpperInvariant(selection[0]);
        return key is >= 'A' and <= 'Z'
            ? new HotkeySettings(false, true, true, false, key)
            : new HotkeySettings();
    }

    private void InstallPortableCopyButton_Click(object sender, EventArgs e)
    {
        if (!PortableApplication.PromptToInstallCurrentPortableCopy(this))
        {
            Hide();
            Common.MainForm?.Quit(cleanup: true, isFormClosing: false);
        }
    }
}

#endif
