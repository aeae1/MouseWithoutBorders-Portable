<p align="center">
  <img src="App/ClassicGreen.svg" width="124" alt="Green Mouse Without Borders icon">
</p>

<h1 align="center">Mouse Without Borders Lite</h1>

<p align="center">
  <strong>1.2.0-lite-beta.1 · Windows x64</strong><br>
  Share one mouse, keyboard, clipboard and file queue across up to four Windows PCs.
</p>

[Lite beta builds](https://github.com/aeae1/MouseWithoutBorders-Portable/actions?query=branch%3Alite) · [Stable Portable 1.1.1](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/tag/mwb-v1.1.1) · [Test checklist](docs/LITE.md)

The Lite EXE is about **4.9 MB**. Each PC running Lite needs the **[.NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)**. A PC with that runtime already installed can run the EXE directly. Lite uses the shared runtime and Windows Forms, keeps the green tray icon, and runs its clipboard helper from the same EXE. No PowerToys installation, service or telemetry is required.

## Try Lite on one PC first

1. Sign in to GitHub, open a successful **MWB Lite Windows beta** run and download its x64 artifact. These unsigned test builds are retained for 30 days. The publish step logs the EXE size and SHA-256.
2. Finish or cancel ongoing transfers and **exit Portable** from the tray on this PC. Leave the other PC on 1.1.1 for a mixed-version test.
3. Extract `MouseWithoutBorders.exe` to a **new writable folder**. Keep the original directory intact. To retain this PC's pairing key and layout, copy only **this PC's** `MouseWithoutBorders.prefs.json` into the new folder before launch. Leave transfer journals and partial files with their original copies.
4. Run the EXE. If starting fresh, choose **Run portable here** or **Install for me** and configure the same key and layout. The optional installer uses its own Lite folder, shortcuts and startup entry. Leave automatic startup off while testing.
5. Open **Settings → Network** to check connections. Try switching screens, typing, scrolling, pasting and dragging files before enabling UDP.

To roll back, finish or cancel Lite transfers, disable Lite startup if enabled, exit Lite, then start the original Portable EXE. Both editions use the same ports and input hooks. Run only one edition at a time on a given PC. Keep preferences and backups private because they contain the shared key.

## What works across versions

| Feature | Lite with Portable 1.1.1 | Lite on both PCs |
| --- | --- | --- |
| Mouse, keyboard and switching | Existing TCP protocol | TCP with optional UDP pointer movement |
| Text, images and single-file clipboard | Existing formats | Small inline messages and separate connections for larger copies |
| Multiple files or whole folders | Drag and drop | Drag and drop or copy, cross to the other PC within 30 seconds and accept the transfer |
| Transfer queue | Existing pause, retry and recovery formats | Additional progress messages during resume verification |
| Network tab | Local queue, reconnects and activity | Also shows round-trip time, jitter and UDP counters |

These are compatibility targets. Windows CI exercises encrypted packets in both directions against the original 1.1.1 implementation. Two-PC desktop testing is still needed. Compatibility with the old Microsoft Garage standalone app is unverified.

## When the network is busy

Each connection has a bounded send queue. Lite combines consecutive moves, preserves input order around clicks and keystrokes, and paces file transfers while you use the remote PC. On a failed connection it discards stale input, attempts to release held buttons and keys and returns control locally.

**UDP is off by default.** Enable **Use UDP for absolute pointer movement when available** under **Settings → Network** on both Lite PCs. Leave **Use relative mouse movement** off to exercise it. After a two-way check, the tab shows **UDP ready**. Check whether the motion counters rise. When the check fails, Lite sends positions over TCP. Clicks, scrolling, dragging, keys and relative motion keep using TCP.

Use paired PCs on a trusted network. The default TCP ports are 15100 and 15101. UDP uses a temporary port per connection. No router port forwarding is needed on the same LAN. Protected UAC prompts and the Windows sign-in screen are unsupported.

## Build and verify

In Visual Studio Developer PowerShell with the .NET 10 SDK and Windows desktop tools, choose an empty output directory.

```powershell
.\build.ps1 -Platform x64 -Configuration Release -RunTests
.\publish-portable.ps1 -Platform x64 -Destination "$env:TEMP\MWB-Lite"
```

The [Lite workflow](.github/workflows/lite.yml) supplies the 1.1.1 assembly for the mixed-version test, checks the single-file output and starts it through the welcome window. It uploads a test artifact. Publishing a release is separate.

[Testing and design](docs/LITE.md) · [File transfer controls](docs/FILE_TRANSFERS.md) · [Stable branch documentation](https://github.com/aeae1/MouseWithoutBorders-Portable/tree/main) · [Upstream history](docs/UPSTREAM_SYNC.md) · [AI assistance](docs/AI_ASSISTANCE.md)

Derived from Microsoft's PowerToys Mouse Without Borders under the [MIT License](LICENSE). Microsoft and the original contributors retain attribution for their work. See the [third-party notices](NOTICE.md). This independent fork is developed for aeae1 with ChatGPT and has no Microsoft affiliation or endorsement.
