# Mouse Without Borders portable development guide

This file is the working map for modification of the `main` product branch. A few imported source filenames and the `STANDALONE` build symbol remain internal compatibility identifiers; public documentation and release titles call the product **Portable**.

## Current stable baseline

[Portable 1.3.0](RELEASE_1.3.0.md) keeps protocol 2. Enable the two-chunk send window only when the receiver advertises `PipelineSupported` in its initial reply. Verify each receipt in order before advancing the sender’s progress. Drain the window before sending Finish. On reconnect, check the receiver’s saved prefix again. Only an explicit cancellation command or receipt establishes who canceled.

Test a large drag with and without shared input, pause and resume, cancel from each end and check cleanup after a file lock. The [transfer tests](RELEASE_1.2.9.md#transfer-tests) use separate benchmark strategies. Use an actual file to exercise the production pipeline.

[Portable 1.2.8](RELEASE_1.2.8.md) adds early text clearing and ordered copies on compatible links. Keep the file-format check ahead of the text announcement. Recheck the Windows sequence while holding the clipboard before clearing or writing. A late payload must never replace a newer selection. Text up to 64 KiB compressed uses the inline route by default. Larger text uses a separate reusable connection. Keep older-peer routing and PNG limits separate.

Use **Network → Mini Log → Test clipboard…** on two PCs and start on one. The generated samples use one-use permissions. Also exercise ordinary copies in both directions, including formatted text, over-limit text, a second copy during transfer and a reconnect. The Clear timing test reports elapsed times on each machine and includes the return trip in the clear confirmation. Check both Mini Log actions at the minimum window size with text scaling independent of display scaling.

Drag a window by its title bar, reverse direction and release. When the receiver falls behind, `TcpDragReader` reduces queued absolute left-drag moves within a bounded batch. Preserve direction changes, the final position and ordering at button, keyboard and routing boundaries.

[Portable 1.2.7](RELEASE_1.2.7.md) fits **IP Mappings** to the available space in Settings. Keep the example visible and the longer help in a tooltip. The editor should fill the remaining height without making the tab scroll.

Check the empty editor, a few mappings and a list longer than the editor at 100%, 125%, 150% and 200% scaling. Scroll to the last entry, then shorten the list and confirm the scrollbar disappears. Reopen Settings to verify saved entries. Where policy supplies a separate list, check that it stays readable and read-only.

The [Network tab](RELEASE_1.2.6.md#reading-the-network-tab) shows the last minute of TCP round trips for up to three remote PCs on one graph. It reads each link’s existing `ProbeHistory` against the same local clock. Keep the refresh timer active only while the tab is visible. Layout depends on window bounds and font size so a new reading cannot push controls off the page.

Exercise the graph with multiple PCs and check that clicking a connected row toggles its highlight. Try a disconnect, a reconnect and a name lookup failure. Only the first two belong in **Recent connections**. Verify the failure appears in **Mini Log**. Check **Other Options** at 100%, 125%, 150% and 200% scale and confirm that toggling automatic UDP still saves `LiteUdp`.

The [1.2.5 clipboard behavior](RELEASE_1.2.5.md) remains in place. Files and folders cross PCs through drag and drop. The helper checks for a Windows file selection before reading text or bitmap previews. For local-only formats it sends just the clipboard sequence number to invalidate any delayed copy. The helper still passes explicit OLE drags through its drag handlers.

Large clipboard data and legacy single-file drops share a socket. Only text and image headers are valid for an ordinary clipboard request. Preserve the original action across the handshake, including the reverse push path. Ignore older file-list announcements and reject a file header on the ordinary clipboard path before creating a transfer. Keep the existing drag protocol and durable recovery journal intact.

On two PCs, copy files and folders, switch screens both ways, and check that local paste still works and no new file or transfer appears. Test text, screenshots and large images, then drag a file and a folder in each direction. Check both settings for opening Explorer, minimize and reopen File Transfers, and repeat after lock, sleep and reconnect. Compare the live tray hover list with the brief delay before the icon changes color on final disconnect.

The single Windows x64 EXE includes the .NET 10 desktop runtime. The [transfer guide](FILE_TRANSFERS.md) explains folder groups, undo history and recovery. Windows CI checks host and clipboard helper startup, helper recovery, OLE file capture at a screen edge and encrypted frame exchange over loopback. Packet fixtures check the byte layout independently of the reader. The transfer tests cover queued motion, clipboard batches, resume headers and memory use when checking file prefixes. Use two Windows desktops for physical input, sleep/wake and actual Explorer drop tests.

## Branch convention

- `main`: portable extraction plus intentional MWB behavior changes.
- New experiments can use short-lived branches from `main` when a change is invasive.

Review Microsoft changes directly from `microsoft/PowerToys` and port applicable MWB updates deliberately. Do not merge the full upstream PowerToys tree into `main`.

## AI-assisted commit attribution

Changes made through the connected ChatGPT coding workflow should include:

`Assisted-by: ChatGPT (GPT-5.6 Sol)`

See `AI_ASSISTANCE.md` for why GitHub still records the authenticated account (`aeae1`) as the actual author/committer.

## Compatibility guardrails

Unless a change is explicitly intentional, preserve these behaviors:

1. MWB network protocol and packet structures.
2. Clipboard text/image sharing.
3. Local Explorer copy/paste and cross-PC drag-and-drop transfers.
4. Machine matrix behavior and connection discovery.
5. Normal-desktop operation without an installed Windows service.
6. Named IPC/event strings used by current PowerToys MWB.
7. Current PowerToys settings shape where practical inside the portable prefs file.

Old Garage standalone `2.2.1.0327` protocol compatibility is **not** assumed. Use the same modern fork/current PowerToys-compatible generation on every connected machine unless old-version interoperability is explicitly tested.

## Upstream maintenance

Use `UPSTREAM_SYNC.md` as the durable upstream audit record. Do not merge PowerToys `main` wholesale into the product branch. Review new upstream commits touching Microsoft's `src/modules/MouseWithoutBorders`, classify each change against the deliberate portable divergences, port the applicable pieces into this repository's `App` tree, and rerun the Windows build and physical compatibility tests.

The current audited upstream marker is Microsoft PowerToys commit `103d376c0a987cf350d4594bb3f8d71282fddfd6`, reviewed September 3, 2026.

## Intentional fork behavior

### Shared key UX

The fork intentionally differs from upstream:

- manually chosen keys are allowed;
- minimum manual key length: 4 characters;
- generated key length: 12 characters;
- generated alphabet: `abcdefghjkmnpqrstuvwxyz23456789`;
- each generated character is independently selected with `RandomNumberGenerator`;
- no forced lowercase/uppercase/digit/symbol position pattern;
- short manually chosen keys are allowed but the UI warns they are easier to guess.

The underlying modern MWB AES/PBKDF2 implementation remains intact.

## High-value code map

### Input

- `App/Class/InputHook.cs` — low-level keyboard/mouse capture.
- `App/Class/InputSimulation.cs` — remote input injection.
- `App/Core/Common.cs` — hotkey matching and shared runtime helpers.

### Network / protocol

- `App/Class/SocketStuff.cs` — main MWB networking and transport behavior.
- `App/Class/TcpServer.cs` — inbound TCP listener.
- `App/Class/MachinePool.cs` — peer state.
- `App/Core/Encryption.cs` — key validation/generation and stream encryption.
- `App/Form/frmMatrix.Network.cs` reads per-PC timing snapshots and displays connection history. `App/Form/frmMatrix.LatencyPlot.cs` draws the graph and computer rows.
- `App/Core/ConnectionActivity.cs` tracks the last 50 connections and disconnections separately from diagnostic events. Repeated errors cannot displace those 50 entries.
- `App/Core/DiagnosticLog.cs` collects errors and detailed network readings when the user opens or refreshes Mini Log.

### Clipboard / file transfer

- `App/Core/Clipboard.cs` — clipboard serialization/transport.
- `App/Core/DragDrop.cs` and `DragDrop.Cancellation.cs` — cross-screen drag offers and right-click cancellation.
- `App/Core/DurableTransfers*.cs`, `TransferWire.cs`, `TransferFolders.cs`, and `TransferJournal.cs` — authenticated jobs, queueing, safe destinations, progress and recovery.
- `App/Form/TransferCenter.cs` — shared transfer window and controls.
- `App/Form/TransferDragVisual.cs`, `DragPreviewRendering.cs`, and `TransferArtwork.cs` — alpha drag previews, Windows type icons and queue artwork.
- `App/Class/IClipboardHelper.cs` — helper IPC contract.

Treat these files as compatibility-sensitive.

### UI / machine layout

- `App/Form/frmMatrix.cs` — classic machine matrix/settings UI.
- `App/Form/frmMatrix.Standalone.cs` — standalone-only UI overrides.
- `App/Control/Machine.cs` — machine tile UI.

Prefer adding narrowly scoped `*.Standalone.cs` partials where that keeps upstream files cleaner.

### Portable compatibility layers

- `App/Core/GpoCompatibility.cs` — managed replacement for PowerToys native GPOWrapper.
- `App/Core/SettingsCompatibility.cs` — MWB-local replacement for the subset of Settings.UI.Library that MWB needs.
- `App/Core/CommandEventHandler.cs` — locally owns the exact MWB PowerToys named-event constants after removing PowerToys.Interop.

## Portable product behavior

The distributed product is one self-contained `MouseWithoutBorders.exe`. It runs a hidden second copy of itself in clipboard-helper mode rather than shipping `MouseWithoutBordersHelper.exe`.

Preferences are stored beside the executable as:

`MouseWithoutBorders.prefs.json`

If the prefs file is absent, first launch offers a portable mode or a per-user self-install. The default install directory is `%LOCALAPPDATA%\Programs\Mouse Without Borders`; Start with Windows is optional and off by default. The product does not import PowerToys settings automatically.

After that choice, portable builds bypass the legacy `SetupPage` wizard and open `FrmMatrix` directly. The first matrix view reveals the generated key. Applying the matrix validates every checked tile before changing the key or settings: checked names must be nonblank and unique, including the local computer. A changed key must update `Setting.Values.MyKey` as well as `Encryption.MyKey`, must be compared case-sensitively, and must be saved synchronously before sockets reopen; otherwise the UI can appear to apply a key while a restart restores the old JSON value. Machine tiles summarize connection state in plain language while the form is open. The removed reconfigure link must not be restored unless it leads to a maintained portable flow.

The first-launch install flow creates a Start Menu shortcut, offers a desktop shortcut checked by default, and optionally enables Start with Windows. A portable user may install later from the **Installation** tab in `FrmMatrix`. That path must synchronously save current settings, write a validated installed-mode copy in the destination, retain the source prefs for recovery, then restart the installed EXE. Never delete or overwrite the only valid preferences copy before the destination write succeeds. The installer opens centered over its Settings owner without a separate taskbar button.

Keep Settings in the normal window order. When a transfer confirmation is open, check that the two-second foreground timer, a new transfer, a tray command and automatic Explorer activation cannot cover the prompt. Transfers can continue while the user decides.

**Undo clear** restores display entries in memory on this PC. Keep the original group and item identities, and treat each confirmed **Clear finished** as one action. Restoring an entry must never enqueue work, replay an automatic Explorer request or restart a copy. Keep the undo history separate from the recovery journal.

The portable build constructs the tray menu in `frmScreen.Portable.cs`. Both modes expose **Settings**, **File Transfers**, **About** and **Exit**. **Open last received folder** appears after a transfer arrives. Startup and uninstall controls belong in **Settings → Installation**. Portable mode offers **Install for me** there. Keep the legacy screen capture, all-computers broadcast, machine switching, generated log and empty Help entries out of the menu.

The **Mini Log** link remains available in the Settings window as a support aid and opens one reusable, resizable/maximizable modeless `MiniLogForm`; do not use `ShowDialog`, because a modal owned form disables the main Settings window and looks like a hang even though connection and tray processing continue. `DiagnosticLog.Create` combines the existing configuration/connection snapshot with version, portable mode, paths, OS/runtime/process facts, key length/checksum, and at most the latest 96 KiB of the on-disk log. The report must redact the actual current key and warn that names, IP addresses, and paths can appear. Its read-only multiline text box supports scrolling, selection, Ctrl+C, and an explicit **Copy all** action. Repeated clicks refresh and activate the existing viewer rather than stacking windows. Opening the report must not overwrite the clipboard. The modeless Close button was deliberately removed because `DialogResult` does not close a modeless form; use the normal title-bar X.

`MouseWithoutBordersProperties` defaults `WrapMouse` to `false` for newly created preferences. This affects only new JSON files: loading or upgrading an existing preferences file must preserve its saved value.

Keyboard shortcuts are opt-in through the persisted `KeyboardShortcutsEnabled` master flag, which defaults to false when creating or loading preferences that predate the flag. Individual direct F-key/number switching and lock, reconnect, all-PC, and Easy Mouse toggle assignments remain stored while the master switch is off. Both local `InputHook` handling and the remotely injected lock-hotkey path must check the master flag; do not implement global disable by erasing assignments. The portable `FrmMatrix` owns these supported controls directly; do not restore the stale PowerToys Settings tooltip or blanket-disable loop. Letter selections represent `Ctrl+Alt+letter` and must save through the local settings model. The obsolete Show Settings, Exit, and custom screen-capture shortcut rows are hidden because their backing settings/actions are not active in this build. The visible shortcut panel uses None for an unassigned individual command. RC9 and later use compact, wrapping rows in frmMatrix.SettingsStandalone.cs. Descriptions and initial values belong in tooltips; Two rows, Start with Windows, and machine-to-IP mappings must not show default text. Mapping instructions stay visible. RC11 uses a solid filled divider above shortcuts; a two-pixel 3D border was not visibly rendered. SettingsStack applies a child’s width before measuring its height, then uses its actual bottom edge for the next row. Test the actual settings form’s startup layout and tab/width transitions, not only tabs reparented into a test host. Verify the divider’s rendered pixels and the scroll range as well as control bounds. The IP Mappings tab uses a separate TableLayoutPanel. Keep AutoSize off and dock each editor to fill its row. Show or hide the existing scrollbar without recreating the editor so that undo and the caret survive. Keep options directly in their sections and update width constraints on size changes, never inside OnLayout. The old fixed group-height positioning is not active after layout. Keep radio-button alternatives in the same parent.

Easy Mouse is not itself a keyboard shortcut. The portable UI presents it in Other Options as **Switch computers at screen edge**, enabled by default, with Always, Hold Ctrl, and Hold Shift activation choices. Its optional toggle hotkey remains in Keyboard Shortcuts and is subject to the master switch. Preserve the engine's `EasyMouseOption.Enable`, `Ctrl`, `Shift`, and `Disable` values when translating between the checkbox/activation selector and persisted settings.

Do not depend on tooltips to explain disabled WinForms controls; disabled controls do not normally receive the hover events needed to show them. The portable form hides the deprecated `Use Key Mappings` checkbox because its setting and handler are disconnected. The unavailable sign-in/Ctrl+Alt+Del controls are hidden entirely. The portable ShowBackgroundNotifications preference defaults to false independently of the old clipboard and network flag. Only the tray can show optional background status messages. The removed legacy subnet-prefix checkbox no longer affects unmanaged portable connections; explicit managed policy remains enforced. The Allow file transfers tooltip explains drag and drop and its Share Clipboard dependency. Enabled parent controls provide hover help for disabled options. Disabling Share Clipboard disables that control while preserving its saved choice. Opening Settings must not alter it.

The portable build intentionally excludes the legacy one-minute security-key enforcement block. User-chosen keys are valid indefinitely; the app must not reopen Settings, close sockets, or display expiry/regeneration nags merely because a key is old or manually chosen.

Startup must not access `Setting.Values` before `PortableApplication.PrepareFirstLaunch()` returns successfully. The settings singleton creates a default prefs file when none exists, so initializing it before the first-launch choice would bypass setup and could leave the first process hidden. `StandaloneBootstrap.InitializeAfterFirstLaunch()` deliberately runs immediately afterward.

No Windows service is registered, so protected UAC and Windows sign-in-screen input are intentionally unsupported in the portable product.

### Application and tray icons

MSBuild embeds [PineLime.ico](../App/PineLime.ico) in `MouseWithoutBorders.exe`. The 16, 20, 24, 32 and 40 px frames use the flat [PineLime.svg](../App/PineLime.svg) design. The 48, 64, 128 and 256 px frames use the [dimensional artwork](images/app-icon.png) shown in the README. Keep the two designs aligned. Run `validate-icon.ps1` to check the ICO structure, then check a title bar, About and Explorer at small and large icon sizes.

`App/Standalone/Branding.cs` supplies the window icons. `TrayConnection` draws the status icon separately. Verify both tray states and the brief grace period when the last PC disconnects.

The machine matrix uses separate 360×288 images with transparency in `App/Icon/MachineEnabled.png` and `App/Icon/MachineDisabled.png`. Keep them aligned and preserve their aspect ratio with `PictureBoxSizeMode.Zoom`. The portable layout uses one status line per tile, expands one-row tiles into available height and calculates both rows from the matrix’s DPI-scaled client area. Check both states and layouts at 100%, 125%, 150% and 200% display scaling.

## Build validation

The [Windows x64 workflow](../.github/workflows/build.yml) runs on pushes to the main and release branches, matching tags, pull requests to main and manual dispatch. It builds the current app and test project together. The loopback tests exercise the current transport. They do not establish interoperability with earlier releases. The setup tests cover group membership, admission and reconnects separately. The hosted Windows job also exercises Explorer, records UI previews with synthetic settings, checks the published EXE version and embedded runtime, and launches the packaged app and clipboard helper when an active console is available.

### GitHub release publishing

Tags beginning with `mwb-v` run the focused build and then attach the tested `MouseWithoutBorders.exe` and its SHA-256 checksum to the matching GitHub release. A `main` commit whose message contains `[release]` does the same using the reviewed metadata in `.github/release-request.json`; this lets a coding session request a release without asking the repository owner to build or upload files manually. Matching `release/X.Y.Z-rc.N` branches can request candidates with `[prerelease]`; a stable release is promoted to `main` with `[release]` only after the intended tree passes validation. The release job has `contents: write`; ordinary branch and pull-request builds retain read-only repository access and never publish releases.

Public versions use semantic versioning. The `0.1.0-test.*` series recorded exploratory hardware tests, `1.0.0-rc.*` identified feature-complete release candidates undergoing final real-PC validation, and `1.0.0` was the first stable portable release. The `1.0.1-rc.*` development series became stable `1.1.0` because it adds substantial transfer and settings features. Keep `Directory.Build.props`, the Git tag, release title, and release notes aligned so About, diagnostics, Explorer metadata, and GitHub all identify the same build.

Temporary workflow copies of the portable EXE use a one-day retention period. They exist only to carry a tested binary into the release job and support immediate diagnosis; GitHub Release assets are the durable distribution channel.

After publishing an RC, the release job retains the two newest tags matching `mwb-vX.Y.Z-rc.N` on the Releases page and deletes older matching release entries and their assets. It deliberately leaves the corresponding Git tags and commit history intact. Test-series and stable releases do not match this cleanup rule.

The workflow validates that the downloadable package contains exactly one compiled program before publishing it.

Before considering a behavior change finished:

- build x64 Release;
- run MWB unit tests;
- for networking/input/file-transfer changes, manually test between two Windows machines;
- test first launch, portable mode, self-install, startup toggle, self-uninstall, and firewall prompting on a real Windows machine;
- test sleep/wake and reconnect on real machines.

## Extraction status

Already removed from MWB executables:

- direct `PowerToys.Interop` dependency;
- native C++ `PowerToys.GPOWrapper` dependency;
- full `Settings.UI.Library` project dependency (replaced by MWB-local compatibility types).
- PowerToys runner lifecycle coupling in portable mode;
- Microsoft PowerToys telemetry in portable mode;
- external `ManagedCommon` runtime/project dependencies;
- root PowerToys build-system and package-version dependencies;
- PowerToys-branded app/helper/service executable identities;
- the surrounding PowerToys source tree, native module interface, service executable project, and comparison-only project files.

Already proven by CI:

- the portable app and unit tests build directly from this MWB-only repository;
- unit tests run successfully on the focused Windows workflow;
- a single self-contained Windows x64 EXE is uploaded after successful builds;
- the portable prefs path, same-EXE clipboard-helper mode, and per-user startup controls compile in the cleaned repository build.

Remaining validation and cautious cleanup:

- real-Windows validation of portable settings, firewall behavior, startup, upgrades, and self-uninstall;
- optional pruning of dormant MWB-internal setup code and cosmetic names, only after a passing build and focused runtime tests prove each removal safe.

## Preferred modification style

Keep intentional product changes separate from extraction plumbing when practical. A useful commit sequence is:

1. compatibility/extraction refactor with no intended behavior change;
2. tests proving current behavior;
3. intentional feature/UX change;
4. packaging/UI polish.

This makes upstream merges and regressions much easier to reason about.

## RC6 transfer extension

See [RC6_TRANSFERS.md](RC6_TRANSFERS.md) for the current fork protocol, bounded folder traversal and UI, directory identity checks, cancellation ownership, recovery/receipt retirement, and manual-update behavior. `TransferFolders.cs`, `DurableTransfers.Folders.cs`, `TransferCenter.cs`, and `ManualUpdates.cs` contain these additions. Retain negative tests for destination replacement, traversal/case collisions, cancellation cleanup, and replay after receipt expiration. The old queued-transfer implementations remain only for prior regression coverage/legacy paths; current drag/drop requires protocol 2.

## RC8 transfer preferences

`DefaultReceivingFolder` defaults to an empty string (resolve Desktop/MouseWithoutBorders on this PC at drop time). `AutoCloseTransferWindow` defaults to true. Both live in the existing preferences document and survive self-install. These are local preferences, not peer-synchronized transfer commands. Choosing a folder validates a local absolute path, directory identities, and write access using a temporary probe that deletes on close. A custom folder that disappears fails clearly; never silently redirect or recreate it. Existing transfers retain their recorded destination. Explorer targets take precedence. The folder preference applies to durable drag-and-drop transfers.

Automatic closing is checked live by TransferCenter after the existing completion/cleanup predicate. Turning it off keeps finished rows visible; an explicit close still confirms cancellation and waits for cleanup. Errors remain visible in either mode.

## RC12 transfer startup and timeout handling

See [RC12_TRANSFERS.md](RC12_TRANSFERS.md) for acknowledged startup, bounded preparation, timeout classification, aggregate progress, evidence limits and two-PC tests. Existing protocol-2 job data is retained, but RC12 new drops require the StartOffer capability on the other PC.

## RC13 transfer window and queue

See [RC13_TRANSFERS.md](RC13_TRANSFERS.md) for sender-controlled queue ordering, full-width rows, cached icons, title-bar progress, failure behavior and two-PC acceptance checks. RC11 settings and RC12 startup/retry fixes are retained.

## RC14 drag previews and cancellation

See [RC14_DRAG_PREVIEW.md](RC14_DRAG_PREVIEW.md) for sharper Windows file-type artwork, transparent edges, three-type selection previews and right-click cancellation. The RC13 transfer window, queue controls and recovery behavior are retained.

## 1.1.1 RC3 matrix surface

See [RC_1.1.1_RC2.md](RC_1.1.1_RC2.md). The portable matrix initializes during Load. `MatrixSurface` paints monitor artwork and status together while retaining native name editors and checkboxes. Pointer capture handles drag previews; only successful inside releases commit the local order, and Apply retains existing persistence. Connection status is aggregated before touching controls. Do not reintroduce OLE drag/drop, timer-based swap delays or forced synchronous paints per mouse movement. No input transport changes.
