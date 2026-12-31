// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows.Forms;

using global::PowerToys.GPOWrapper;
using Microsoft.PowerToys.Settings.UI.Library;
using Microsoft.PowerToys.Settings.UI.Library.Utilities;

// <summary>
//     Application settings.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
using Microsoft.Win32;
using MouseWithoutBorders.Core;
using Settings.UI.Library.Attributes;

using Lock = System.Threading.Lock;
using SettingsHelper = Microsoft.PowerToys.Settings.UI.Library.Utilities.Helper;

[module: SuppressMessage("Microsoft.Design", "CA1031:DoNotCatchGeneralExceptionTypes", Scope = "member", Target = "MouseWithoutBorders.Properties.Setting.Values.#LoadIntSetting(System.String,System.Int32)", Justification = "Dotnet port with style preservation")]
[module: SuppressMessage("Microsoft.Design", "CA1031:DoNotCatchGeneralExceptionTypes", Scope = "member", Target = "MouseWithoutBorders.Properties.Setting.Values.#SaveSetting(System.String,System.Object)", Justification = "Dotnet port with style preservation")]
[module: SuppressMessage("Microsoft.Design", "CA1031:DoNotCatchGeneralExceptionTypes", Scope = "member", Target = "MouseWithoutBorders.Properties.Setting.Values.#LoadStringSetting(System.String,System.String)", Justification = "Dotnet port with style preservation")]
[module: SuppressMessage("Microsoft.Design", "CA1031:DoNotCatchGeneralExceptionTypes", Scope = "member", Target = "MouseWithoutBorders.Properties.Setting.Values.#SaveSettingQWord(System.String,System.Int64)", Justification = "Dotnet port with style preservation")]

namespace MouseWithoutBorders.Class
{
        internal class Settings
    {
        internal bool Changed;

        private readonly SettingsUtils _settingsUtils;
        private readonly Lock _loadingSettingsLock = new Lock();
        private readonly IFileSystemWatcher _watcher;

        private MouseWithoutBordersProperties _properties;
        private MouseWithoutBordersSettings _settings;

        private string _lastDocument;
        private volatile string _pendingDocument;
        private readonly Lock _writeLock = new();

        // Hook and motion threads must never wait for preferences on a slow
        // removable drive. Replace the entire read-only view after an edit.
        private sealed record InputFlags(bool MatrixOneRow, bool WrapMouse, int EasyMouse,
            bool BlockMouseAtScreenCorners, bool MoveMouseRelatively, bool KeyboardShortcutsEnabled,
            bool DrawMouseCursor, bool DrawMouseEx, bool EmergencyReturnEnabled, bool LiteUdp, bool ShowBackgroundNotifications, int EdgeResistance);
        private volatile InputFlags _input;
        private void PublishInputFlags() => _input = new(_properties.MatrixOneRow, _properties.WrapMouse,
            _properties.EasyMouse.Value, _properties.BlockMouseAtScreenCorners, _properties.MoveMouseRelatively,
            _properties.KeyboardShortcutsEnabled, _properties.DrawMouseCursor, _properties.DrawMouseEx,
            _properties.EmergencyReturnEnabled, _properties.LiteUdp, _properties.ShowBackgroundNotifications,
            _properties.EdgeResistance is 1 or 2 ? _properties.EdgeResistance : 0);

        private bool _writerRunning;
        internal volatile bool SaveFailed;
        private bool _pauseInstantSaving;

        // Compound imported UI operations pause saves until their final commit.
        public bool PauseInstantSaving
        {
            get { lock (_loadingSettingsLock) { return _pauseInstantSaving; } }
            set { lock (_loadingSettingsLock) { _pauseInstantSaving = value; } }
        }

        internal void UpdateSettingsFromJson()
        {
            bool sendMatrix = false;
            bool hideCursor = false;
            bool reopen = false;
            lock (_loadingSettingsLock)
            {
                // A watcher notification for our own write must never roll back a
                // later in-memory edit or overwrite a pending save.
                if (_properties != null && (_pendingDocument != null || _pauseInstantSaving)) return;
                if (_properties == null && !_settingsUtils.SettingsExists("MouseWithoutBorders"))
                    new MouseWithoutBordersSettings().Save(_settingsUtils);
                var settings = _settingsUtils.GetSettingsOrDefault<MouseWithoutBordersSettings>("MouseWithoutBorders");
                string document = JsonSerializer.Serialize(settings, SettingsUtils.SerializerOptions);
                if (_properties != null && document == _lastDocument) return;

                var previous = _properties;
                _settings = settings;
                _properties = settings.Properties;
                // Older releases allowed Off (0). A saved Off must not disable switching.
                if (_properties.EasyMouse.Value is not (2 or 3)) _properties.EasyMouse.Value = (int)EasyMouseOption.Enable;
                // A settings watcher cannot impersonate a committed group change.
                // While running, only the setup controller owns these fields.
                if (previous != null && SetupController.Current != null)
                {
                    _properties.SecurityKey.Value = previous.SecurityKey.Value;
                    _properties.MachineMatrixString = previous.MachineMatrixString;
                    _properties.MatrixOneRow = previous.MatrixOneRow;
                    _properties.PortableSetup = previous.PortableSetup;
                    _properties.ScreenEdges = previous.ScreenEdges;
                    _properties.EasyMouse.Value = previous.EasyMouse.Value;
                    _properties.WrapMouse = previous.WrapMouse;
                    _properties.BlockMouseAtScreenCorners = previous.BlockMouseAtScreenCorners;
                }
                PublishInputFlags();
                _lastDocument = document;
                if (previous != null)
                {
                    sendMatrix = previous.WrapMouse != _properties.WrapMouse
                        || !Enumerable.SequenceEqual(previous.MachineMatrixString, _properties.MachineMatrixString);
                    hideCursor = previous.DrawMouseCursor && !_properties.DrawMouseCursor;
                    reopen = previous.SecurityKey.Value != _properties.SecurityKey.Value;
                }
            }

            // Network/UI callbacks must run outside the settings lock to avoid lock inversion.
            if (hideCursor) CustomCursor.ShowFakeMouseCursor(int.MinValue, int.MinValue);
            if (reopen)
            {
                Encryption.MyKey = MyKey;
                SocketStuff.InvalidKeyFound = false;
                InitAndCleanup.ReopenSocketDueToReadError = true;
                Common.ReopenSockets(true);
            }
            if (sendMatrix)
            {
                MachineStuff.MachineMatrix = null;
                MachineStuff.SendMachineMatrix();
            }
        }

        internal string PortableSetup
        {
            get { lock (_loadingSettingsLock) return _properties.PortableSetup; }
        }

        // The input hook consumes a single lock-free snapshot. Keep the original
        // three settings in step with the versioned document, including rollback.
        private (string Json, int Activation, bool Wrap, bool Corners) EdgeFields
        {
            get => (_properties.ScreenEdges, _properties.EasyMouse.Value, _properties.WrapMouse, _properties.BlockMouseAtScreenCorners);
            set => (_properties.ScreenEdges, _properties.EasyMouse.Value, _properties.WrapMouse, _properties.BlockMouseAtScreenCorners) = value;
        }

        internal EdgeOptions ReadEdges(Guid device)
        {
            lock (_loadingSettingsLock)
            {
                var fields = EdgeFields;
                var edges = EdgeOptions.Load(fields.Json, _properties.EdgeResistance, device, fields.Activation, fields.Wrap, fields.Corners);
                EdgeFields = (fields.Json, edges.Activation, edges.Wrap, edges.Corners);
                PublishInputFlags();
                return edges;
            }
        }

        private void StageEdges(EdgeOptions edges)
        {
            if (!edges.Valid()) throw new ArgumentException("Invalid screen edge preferences.", nameof(edges));
            EdgeFields = (JsonSerializer.Serialize(edges), edges.Activation, edges.Wrap, edges.Corners);
        }

        internal void SaveEdges(EdgeOptions edges)
        {
            lock (_loadingSettingsLock)
            {
                var previous = EdgeFields;
                try
                {
                    StageEdges(edges);
                    SaveSettingsSynchronously();
                }
                catch { EdgeFields = previous; throw; }
                PublishInputFlags();
            }
        }

        internal void SaveSetup(SetupBook book) => SaveSetup(book, null);

        internal void SaveSetup(SetupBook book, EdgeOptions edges)
        {
            string metadata = JsonSerializer.Serialize(book);
            lock (_loadingSettingsLock)
            {
                var before = (_properties.SecurityKey.Value, _properties.MachineMatrixString,
                    _properties.MatrixOneRow, _properties.PortableSetup, EdgeFields);
                _properties.SecurityKey.Value = book.Key;
                _properties.MachineMatrixString = book.Desk.Slots().ToList();
                _properties.MatrixOneRow = !book.Desk.TwoRows;
                _properties.PortableSetup = metadata;
                try
                {
                    if (edges != null) StageEdges(edges);
                    SaveSettingsSynchronously();
                }
                catch
                {
                    (_properties.SecurityKey.Value, _properties.MachineMatrixString,
                        _properties.MatrixOneRow, _properties.PortableSetup, EdgeFields) = before;
                    throw;
                }
                PublishInputFlags();
            }
        }

        internal void SaveKeySynchronously(string key)
        {
            lock (_loadingSettingsLock)
            {
                string previous = _properties.SecurityKey.Value;
                _properties.SecurityKey.Value = key;
                try { SaveSettingsSynchronously(); }
                catch
                {
                    _properties.SecurityKey.Value = previous;
                    throw;
                }
            }
        }

        internal void UpdateAppMode(string appMode)
        {
            lock (_loadingSettingsLock)
            {
                _settings.AppMode = appMode;
                _settings.LiteInstall = false;
                SaveSettingsSynchronously();
            }
        }

        private string SnapshotDocument()
        {
            return JsonSerializer.Serialize(new MouseWithoutBordersSettings
            {
                Name = _settings.Name,
                Version = _settings.Version,
                AppMode = _settings.AppMode,
                LiteInstall = _settings.LiteInstall,
                Properties = _properties,
            }, SettingsUtils.SerializerOptions);
        }

        public void SaveSettings()
        {
            if (Common.RunOnLogonDesktop) return;
            lock (_loadingSettingsLock)
            {
                // Serialize while holding the owner lock: no mutable object crosses
                // to the worker, and one worker coalesces pending writes in order.
                _pendingDocument = SnapshotDocument();
                if (_writerRunning) return;
                _writerRunning = true;
                _ = Task.Run(WritePendingSettings);
            }
        }

        internal void SaveSettingsSynchronously()
        {
            if (Common.RunOnLogonDesktop) return;
            lock (_loadingSettingsLock)
            {
                string document = SnapshotDocument();
                lock (_writeLock)
                {
                    _settingsUtils.SaveSettings(document, "MouseWithoutBorders");
                    _lastDocument = document;
                    SaveFailed = false;
                    _pendingDocument = null;
                }
            }
        }

        private void WritePendingSettings()
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    // Never acquire the settings lock while holding the writer
                    // lock. A synchronous save may supersede a waiting snapshot.
                    while (true)
                    {
                        string document = _pendingDocument;
                        lock (_writeLock)
                        {
                            if (document != null && ReferenceEquals(document, _pendingDocument))
                                _settingsUtils.SaveSettings(document, "MouseWithoutBorders");
                        }
                        lock (_loadingSettingsLock)
                        {
                            if (!ReferenceEquals(document, _pendingDocument)) continue;
                            if (document != null) _lastDocument = document;
                            _pendingDocument = null;
                            SaveFailed = false;
                            _writerRunning = false;
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log("Could not save preferences: " + ex.Message);
                }
                Thread.Sleep(500);
            }
            lock (_loadingSettingsLock)
            {
                _writerRunning = false;
                if (_pendingDocument == null) return;
                SaveFailed = true;
            }
            if (Common.MainForm != null)
            {
                Common.DoSomethingInUIThread(() => Common.ShowToolTip(
                    "Preferences could not be saved. Check that the preferences file and folder are writable, then apply your changes again.",
                    10000, ToolTipIcon.Error));
            }
        }

        internal Settings() : this(SettingsUtils.Default, watchChanges: true) { }

        internal Settings(SettingsUtils settingsUtils, bool watchChanges)
        {
            _settingsUtils = settingsUtils;
            UpdateSettingsFromJson();
            if (watchChanges)
            {
                _watcher = SettingsHelper.GetFileWatcher("MouseWithoutBorders", "settings.json", () =>
                {
                    try { UpdateSettingsFromJson(); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        Logger.Log("Preferences reload rejected; keeping current settings: " + ex.Message);
                    }
                });
            }
        }

        internal string Username { get; set; }

        internal bool IsMyKeyRandom { get; set; }

        internal string MachineMatrixString
        {
            get => string.Join(",", MachineLayout);
            set => MachineLayout = value.Split(',');
        }

        // Keep the JSON array intact, even when a name is pasted from another app.
        internal string[] MachineLayout
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.MachineMatrixString.ToArray();
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    if (value.Length != MachineStuff.MAX_MACHINE || !value.All(MachineStuff.ValidTileName))
                        throw new ArgumentException("Invalid computer layout.", nameof(value));
                    _properties.MachineMatrixString = new List<string>(value);
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal string MachinePoolString
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.MachinePool.Value;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    if (!value.Equals(_properties.MachinePool.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        _properties.MachinePool.Value = value;
                    }
                }
            }
        }

        internal string MyID => Application.ProductName + " Application";

        internal string MyIdEx => Application.ProductName + " Application-Ex";

        internal bool ShareClipboard
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbClipboardSharingEnabledValue() == GpoRuleConfigured.Disabled)
                {
                    return false;
                }

                lock (_loadingSettingsLock)
                {
                    return _properties.ShareClipboard;
                }
            }

            set
            {
                if (ShareClipboardIsGpoConfigured)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.ShareClipboard = value;
                }
            }
        }

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool ShareClipboardIsGpoConfigured => GPOWrapper.GetConfiguredMwbClipboardSharingEnabledValue() == GpoRuleConfigured.Disabled;

        internal bool TransferFile
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbFileTransferEnabledValue() == GpoRuleConfigured.Disabled)
                {
                    return false;
                }

                lock (_loadingSettingsLock)
                {
                    return _properties.TransferFile;
                }
            }

            set
            {
                if (TransferFileIsGpoConfigured)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.TransferFile = value;
                }
            }
        }

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool TransferFileIsGpoConfigured => GPOWrapper.GetConfiguredMwbFileTransferEnabledValue() == GpoRuleConfigured.Disabled;

        internal bool MatrixOneRow
        {
            get => _input.MatrixOneRow;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.MatrixOneRow = value;
                    PublishInputFlags();
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal bool MatrixCircle
        {
            get => _input.WrapMouse;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.WrapMouse = value;
                    PublishInputFlags();
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal int EasyMouse
        {
            get => _input.EasyMouse;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.EasyMouse.Value = value is 2 or 3 ? value : (int)EasyMouseOption.Enable;
                    PublishInputFlags();
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal bool BlockMouseAtCorners
        {
            get => _input.BlockMouseAtScreenCorners;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.BlockMouseAtScreenCorners = value;
                    PublishInputFlags();
                }
            }
        }

        internal bool DisableEasyMouseWhenForegroundWindowIsFullscreen
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.DisableEasyMouseWhenForegroundWindowIsFullscreen;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.DisableEasyMouseWhenForegroundWindowIsFullscreen = value;
                }
            }
        }

        internal HashSet<string> EasyMouseFullscreenSwitchBlockExcludedApps
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.EasyMouseFullscreenSwitchBlockExcludedApps.Value;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.EasyMouseFullscreenSwitchBlockExcludedApps.Value = value;
                }
            }
        }

        internal string Enc(string st, bool dec, DataProtectionScope protectionScope)
        {
            if (st == null || st.Length < 1)
            {
                return string.Empty;
            }

            byte[] ep = Common.GetBytesU(st);
            byte[] rv, st2;

            if (dec)
            {
                st2 = Convert.FromBase64String(st);
                rv = ProtectedData.Unprotect(st2, ep, protectionScope);
                return Common.GetStringU(rv);
            }
            else
            {
                st2 = Common.GetBytesU(st);
                rv = ProtectedData.Protect(st2, ep, protectionScope);
                return Convert.ToBase64String(rv);
            }
        }

        internal string MyKey
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    if (_properties.SecurityKey.Value.Length != 0)
                    {
                        Logger.LogDebug("Security key loaded.");
                        return _properties.SecurityKey.Value;
                    }
                    else
                    {
                        string randomKey = Encryption.CreateDefaultKey();
                        _properties.SecurityKey.Value = randomKey;

                        return randomKey;
                    }
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.SecurityKey.Value = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal int MyKeyDaysToExpire
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return int.MaxValue; // TODO(@yuyoyuppe): do we still need expiration mechanics now?
                }
            }
        }

        // Note(@htcfreek): Settings UI CheckBox is disabled in frmMatrix.cs > FrmMatrix_Load()
        // Note(@htcfreek): If this settings gets implemented in the future we need a Group Policy for it!
        internal bool DisableCAD
        {
            get
            {
                return false;
            }
        }

        // Note(@htcfreek): Settings UI CheckBox is disabled in frmMatrix.cs > FrmMatrix_Load()
        // Note(@htcfreek): If this settings gets implemented in the future we need a Group Policy for it!
        internal bool HideLogonLogo
        {
            get
            {
                return false;
            }
        }

        internal bool HideMouse
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.HideMouseAtScreenEdge;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.HideMouseAtScreenEdge = value;
                }
            }
        }

        internal bool BlockScreenSaver
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbDisallowBlockingScreensaverValue() == GpoRuleConfigured.Enabled)
                {
                    return false;
                }

                lock (_loadingSettingsLock)
                {
                    return _properties.BlockScreenSaverOnOtherMachines;
                }
            }

            set
            {
                if (BlockScreenSaverIsGpoConfigured)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.BlockScreenSaverOnOtherMachines = value;
                }
            }
        }

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool BlockScreenSaverIsGpoConfigured => GPOWrapper.GetConfiguredMwbDisallowBlockingScreensaverValue() == GpoRuleConfigured.Enabled;

        internal bool MoveMouseRelatively
        {
            get => _input.MoveMouseRelatively;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.MoveMouseRelatively = value;
                    PublishInputFlags();
                }
            }
        }

        internal string LastPersonalizeLogonScr
        {
            get
            {
                return string.Empty;
            }
        }

        internal uint DesMachineID
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return (uint)_properties.MachineID.Value;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.MachineID.Value = (int)value;
                }
            }
        }

        internal int LastX
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.LastX.Value;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    Common.LastX = value;
                    _properties.LastX.Value = value;
                }
            }
        }

        internal int LastY
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.LastY.Value;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    Common.LastY = value;
                    _properties.LastY.Value = value;
                }
            }
        }

        internal int PackageID
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.PackageID.Value;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.PackageID.Value = value;
                }
            }
        }

        internal bool FirstRun
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.FirstRun;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.FirstRun = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal int HotKeySwitchMachine
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.HotKeySwitchMachine.Value;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.HotKeySwitchMachine.Value = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal bool KeyboardShortcutsEnabled
        {
            get => _input.KeyboardShortcutsEnabled;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.KeyboardShortcutsEnabled = value;
                    PublishInputFlags();
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal HotkeySettings HotKeySwitch2AllPC
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.Switch2AllPCShortcut;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.Switch2AllPCShortcut = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal HotkeySettings HotKeyToggleEasyMouse
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.ToggleEasyMouseShortcut;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.ToggleEasyMouseShortcut = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal HotkeySettings HotKeyLockMachine
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.LockMachineShortcut;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.LockMachineShortcut = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal HotkeySettings HotKeyReconnect
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.ReconnectShortcut;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.ReconnectShortcut = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal int HotKeyExitMM
        {
            get
            {
                return 0;
            }
        }

        private int switchCount;

        internal int SwitchCount
        {
            get
            {
                return switchCount;
            }

            set
            {
                switchCount = value;
                if (!PauseInstantSaving)
                {
                    SaveSettings();
                }
            }
        }

        internal int DumpObjectsLevel => 6;

        internal int TcpPort => _properties.TCPPort.Value;

        internal bool DrawMouse
        {
            get => _input.DrawMouseCursor;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.DrawMouseCursor = value;
                    PublishInputFlags();
                }
            }
        }

        [CmdConfigureIgnore]
        internal bool DrawMouseEx
        {
            get => _input.DrawMouseEx;

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.DrawMouseEx = value;
                    PublishInputFlags();
                }
            }
        }

        internal string DefaultReceivingFolder
        {
            get { lock (_loadingSettingsLock) return _properties.DefaultReceivingFolder; }
        }

        internal bool AutoCloseTransferWindow
        {
            get { lock (_loadingSettingsLock) return _properties.AutoCloseTransferWindow; }
        }

        internal void SetDefaultReceivingFolder(string folder)
        {
            folder = TransferReceivePreferences.NormalizeFolder(folder);
            lock (_loadingSettingsLock)
            {
                string previous = _properties.DefaultReceivingFolder;
                _properties.DefaultReceivingFolder = folder;
                try { SaveSettingsSynchronously(); }
                catch { _properties.DefaultReceivingFolder = previous; throw; }
            }
        }

        internal bool EmergencyReturnEnabled
        {
            get => _input.EmergencyReturnEnabled;
        }

        internal void SetEmergencyReturnEnabled(bool enabled)
        {
            lock (_loadingSettingsLock)
            {
                bool previous = _properties.EmergencyReturnEnabled;
                _properties.EmergencyReturnEnabled = enabled;
                try { SaveSettingsSynchronously(); }
                catch { _properties.EmergencyReturnEnabled = previous; throw; }
                PublishInputFlags();
            }
        }

        internal int EdgeResistance
        {
            get => _input.EdgeResistance;
            set
            {
                if (value is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(value));
                lock (_loadingSettingsLock)
                {
                    int previous = _properties.EdgeResistance;
                    if (value == previous) return;
                    _properties.EdgeResistance = value;
                    try { SaveSettingsSynchronously(); }
                    catch { _properties.EdgeResistance = previous; throw; }
                    PublishInputFlags();
                }
            }
        }

        internal bool LiteUdp
        {
            get => _input.LiteUdp;
        }

        internal void SetLiteUdp(bool enabled)
        {
            lock (_loadingSettingsLock)
            {
                bool previous = _properties.LiteUdp;
                _properties.LiteUdp = enabled;
                try { SaveSettingsSynchronously(); }
                catch { _properties.LiteUdp = previous; throw; }
                PublishInputFlags();
            }
        }

        internal bool OpenReceivedFolder
        {
            get { lock (_loadingSettingsLock) return _properties.OpenReceivedFolder; }
        }

        internal void SetOpenReceivedFolder(bool enabled)
        {
            lock (_loadingSettingsLock)
            {
                bool previous = _properties.OpenReceivedFolder;
                _properties.OpenReceivedFolder = enabled;
                try { SaveSettingsSynchronously(); }
                catch { _properties.OpenReceivedFolder = previous; throw; }
            }
        }

        internal void SetAutoCloseTransferWindow(bool enabled)
        {
            lock (_loadingSettingsLock)
            {
                bool previous = _properties.AutoCloseTransferWindow;
                _properties.AutoCloseTransferWindow = enabled;
                try { SaveSettingsSynchronously(); }
                catch { _properties.AutoCloseTransferWindow = previous; throw; }
            }
        }

        internal bool ReverseLookup
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbValidateRemoteIpValue() == GpoRuleConfigured.Enabled)
                {
                    return true;
                }
                else if (GPOWrapper.GetConfiguredMwbValidateRemoteIpValue() == GpoRuleConfigured.Disabled)
                {
                    return false;
                }

                lock (_loadingSettingsLock)
                {
                    return _properties.ValidateRemoteMachineIP;
                }
            }

            set
            {
                if (ReverseLookupIsGpoConfigured)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.ValidateRemoteMachineIP = value;
                }
            }
        }

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool ReverseLookupIsGpoConfigured => GPOWrapper.GetConfiguredMwbValidateRemoteIpValue() == GpoRuleConfigured.Enabled || GPOWrapper.GetConfiguredMwbValidateRemoteIpValue() == GpoRuleConfigured.Disabled;

        internal bool SameSubNetOnly
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbSameSubnetOnlyValue() == GpoRuleConfigured.Enabled)
                {
                    return true;
                }
                else if (GPOWrapper.GetConfiguredMwbSameSubnetOnlyValue() == GpoRuleConfigured.Disabled)
                {
                    return false;
                }

                lock (_loadingSettingsLock)
                {
#if PORTABLE_SINGLE_FILE
                    // Removed legacy prefix filter; explicit managed policy above still applies.
                    return false;
#else
                    return _properties.SameSubnetOnly;
#endif
                }
            }

            set
            {
                if (SameSubNetOnlyIsGpoConfigured)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.SameSubnetOnly = value;
                }
            }
        }

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool SameSubNetOnlyIsGpoConfigured => GPOWrapper.GetConfiguredMwbSameSubnetOnlyValue() == GpoRuleConfigured.Enabled || GPOWrapper.GetConfiguredMwbSameSubnetOnlyValue() == GpoRuleConfigured.Disabled;

        internal string Name2IP
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbDisableUserDefinedIpMappingRulesValue() == GpoRuleConfigured.Enabled)
                {
                    return string.Empty;
                }

                lock (_loadingSettingsLock)
                {
                    return _properties.Name2IP.Value;
                }
            }

            set
            {
                if (Name2IpIsGpoConfigured)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.Name2IP.Value = value;
                }
            }
        }

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool Name2IpIsGpoConfigured => GPOWrapper.GetConfiguredMwbDisableUserDefinedIpMappingRulesValue() == GpoRuleConfigured.Enabled;

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal string Name2IpPolicyList => GPOWrapper.GetConfiguredMwbPolicyDefinedIpMappingRules();

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool Name2IpPolicyListIsGpoConfigured => !string.IsNullOrWhiteSpace(Name2IpPolicyList);

        internal bool FirstCtrlShiftS
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    return _properties.FirstCtrlShiftS;
                }
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.FirstCtrlShiftS = value;
                }
            }
        }

        // Was a value read from registry on original Mouse Without Border, but default should be true. We wrongly released it as false, so we're forcing true here.
        // This value wasn't changeable from UI, anyway.
        internal bool StealFocusWhenSwitchingMachine => true;

        private string deviceId;

        internal string DeviceId
        {
            get
            {
                string newGuid = Guid.NewGuid().ToString();

                if (deviceId == null || deviceId.Length != newGuid.Length)
                {
                    string defaultId = newGuid;
                    lock (_loadingSettingsLock)
                    {
                        _properties.DeviceID = defaultId;
                        deviceId = _properties.DeviceID.Value;

                        if (deviceId.Equals(defaultId, StringComparison.OrdinalIgnoreCase))
                        {
                            return _properties.DeviceID.Value;
                        }
                    }
                }

                return deviceId;
            }
        }

        private int? machineId;

        internal int MachineId
        {
            get
            {
                lock (_loadingSettingsLock)
                {
                    machineId ??= (machineId = _properties.MachineID.Value).Value;

                    if (machineId == 0)
                    {
                        var newMachineId = Encryption.Ran.Next();
                        _properties.MachineID.Value = newMachineId;
                        machineId = newMachineId;
                        if (!PauseInstantSaving)
                        {
                            SaveSettings();
                        }
                    }
                }

                return machineId.Value;
            }

            set
            {
                lock (_loadingSettingsLock)
                {
                    _properties.MachineID.Value = value;
                    machineId = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        internal bool OneWayControlMode => false;

        internal bool OneWayClipboardMode => false;

        // Never inherit the obsolete upstream flag. Existing portable copies
        // were silent at the tray even if that flag happened to be set.
        internal bool ShowClipNetStatus => _input?.ShowBackgroundNotifications == true;

        internal void SetBackgroundNotifications(bool enabled)
        {
            lock (_loadingSettingsLock)
            {
                bool previous = _properties.ShowBackgroundNotifications;
                if (previous == enabled) return;
                _properties.ShowBackgroundNotifications = enabled;
                try { SaveSettingsSynchronously(); }
                catch { _properties.ShowBackgroundNotifications = previous; throw; }
                PublishInputFlags();
            }
        }

        internal bool ShowOriginalUI
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbUseOriginalUserInterfaceValue() == GpoRuleConfigured.Disabled)
                {
                    return false;
                }

                lock (_loadingSettingsLock)
                {
                    return _properties.ShowOriginalUI;
                }
            }

            set
            {
                if (GPOWrapper.GetConfiguredMwbUseOriginalUserInterfaceValue() == GpoRuleConfigured.Disabled)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.ShowOriginalUI = value;
                }
            }
        }

        // If starting the service fails, work in not service mode.
        internal bool UseService
        {
            get
            {
                if (GPOWrapper.GetConfiguredMwbAllowServiceModeValue() == GpoRuleConfigured.Disabled)
                {
                    return false;
                }

                lock (_loadingSettingsLock)
                {
                    return _properties.UseService;
                }
            }

            set
            {
                if (AllowServiceModeIsGpoConfigured)
                {
                    return;
                }

                lock (_loadingSettingsLock)
                {
                    _properties.UseService = value;
                    if (!PauseInstantSaving)
                    {
                        SaveSettings();
                    }
                }
            }
        }

        [CmdConfigureIgnore]
        [JsonIgnore]
        internal bool AllowServiceModeIsGpoConfigured => GPOWrapper.GetConfiguredMwbAllowServiceModeValue() == GpoRuleConfigured.Disabled;

        // Note(@htcfreek): Settings UI CheckBox is disabled in frmMatrix.cs > FrmMatrix_Load()
        internal bool SendErrorLogV2
        {
            get
            {
                return false;
            }
        }
    }

    public static class Setting
    {
        internal static Settings Values = new Settings();
    }
}
