# AGENTS.md — Mouse Without Borders portable fork

These instructions apply to this cleaned portable repository on the `main` branch.

## Product intent

This repository turns Microsoft PowerToys Mouse Without Borders into a clean portable Windows application while staying close enough to upstream MWB that fixes can continue to be reviewed and ported.

Do not treat this as a greenfield rewrite. Prefer small compatibility layers and focused changes over replacing mature input/network/file-transfer code.

## Branches

- `main` is the cleaned portable product branch and default repository view.
- Use short-lived branches from `main` for focused changes, then remove them after merging.
- Review upstream changes directly from `microsoft/PowerToys`; do not merge the full PowerToys tree into this repository.

## Build numbering

Give each new build distributed to the user its own patch version, including small fixes and rollbacks. After 1.4.2, the next such build is 1.4.3. Keep the version, release request, tag and README in sync. Never replace an already published binary. Internal validation of the same build can reuse its pending version.

## Compatibility-sensitive behavior

Unless the requested feature deliberately changes it, preserve:

- MWB packet/wire protocol and network constants;
- keyboard and mouse capture/injection behavior;
- clipboard text/image sharing;
- file copy/paste and drag/drop transfer;
- machine matrix and peer discovery;
- normal-desktop behavior without requiring an installed service;
- named IPC/event strings used by modern PowerToys MWB;
- current PowerToys MWB `settings.json` shape where practical.

Do not assume compatibility with the old Garage standalone `2.2.1.0327`; explicitly test it before claiming it.

## Deliberate fork behavior: security key UX

This fork intentionally differs from upstream:

- users may type their own shared key;
- minimum manual key length is 4 characters;
- generated keys are 12 characters;
- generated alphabet is `abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789`;
- sample with `RandomNumberGenerator` until all three character classes are present;
- do not restore the upstream forced lower/upper/digit/symbol position pattern;
- UI should warn that short manually chosen keys are easier to guess, but should not block them solely for strength.

Do not weaken the underlying PBKDF2/AES stream encryption unless explicitly requested and security-reviewed.

## Deliberate fork behavior: portable product

The distributed product is one self-contained `MouseWithoutBorders.exe` with
`MouseWithoutBorders.prefs.json` beside it. The same EXE also runs the hidden
clipboard-helper mode; do not reintroduce a distributed helper executable.

If no prefs file exists, first launch offers portable use or a per-user
self-install. The default install location is
`%LOCALAPPDATA%\Programs\Mouse Without Borders`, and Start with Windows is
optional and off by default.

The portable product deliberately does not install a Windows service. Protected
UAC prompts and the Windows sign-in screen are unsupported; do not claim those
scenarios work unless the product direction changes and they are tested again.

## Portable compatibility layers

Prefer these instead of reintroducing PowerToys project dependencies:

- `App/Core/GpoCompatibility.cs` — managed policy access replacing native `PowerToys.GPOWrapper`.
- `App/Core/SettingsCompatibility.cs` — local subset of `Settings.UI.Library` used by MWB.
- `App/Core/PowerToysRuntimeCompatibility.cs` — standalone logging plus no-op PowerToys runner/telemetry APIs.
- `App/Core/CommandEventHandler.cs` — owns preserved MWB named-event strings locally.

PowerToys telemetry must remain a no-op in the standalone product.

## Important source areas

Treat these as high-risk and test behavior after editing:

- `App/Class/InputHook.cs`
- `App/Class/InputSimulation.cs`
- `App/Class/SocketStuff.cs`
- `App/Class/TcpServer.cs`
- `App/Class/MachinePool.cs`
- `App/Core/Encryption.cs`
- `App/Core/Clipboard.cs`
- `App/Core/DragDrop.cs`
- `App/Class/IClipboardHelper.cs`
- `App/Core/Service.cs`

For standalone-only UI tweaks, prefer narrowly scoped `*.Standalone.cs` partial files when that avoids unnecessary upstream diffs.

## Build/test loop

Use `.github/workflows/build.yml` as the focused Windows x64 validation path.

Before calling a change complete:

1. Build Release x64.
2. Run MWB unit tests.
3. If input/network/clipboard/file transfer changed, test between two Windows machines.
4. Test normal desktop, lock/unlock, sleep/wake, and reconnect on real machines.

A compile-only success does not prove file-transfer or service correctness.

## Commit attribution

For changes produced through the connected ChatGPT coding workflow, include:

`Assisted-by: ChatGPT (GPT-5.6 Sol)`

GitHub will still show the authenticated account (`aeae1`) as the actual author/committer. See `docs/AI_ASSISTANCE.md`.

## More context

Read:

- `docs/README.md`
- `docs/DEVELOPMENT.md`
- `docs/UPSTREAM_SYNC.md`
- `docs/AI_ASSISTANCE.md`
