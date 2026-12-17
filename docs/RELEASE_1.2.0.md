# Mouse Without Borders Portable 1.2.0

[Windows x64 download](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.0/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.0/MouseWithoutBorders.exe.sha256) · [Release page](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/tag/mwb-v1.2.0)

1.2.0 promotes the [Beta 5 application](https://github.com/aeae1/MouseWithoutBorders-Portable/tree/mwb-v1.2.0-beta.5/App) to stable. If you tested Beta 5, the controls and transfer behavior will be familiar. The stable build identifies itself as **1.2.0** and checks for newer stable versions when you select **Settings → About → Check for updates**.

## Upgrading

Finish or cancel active transfers, then exit MWB from the tray on the PC you’re updating. Repeat on each PC.

| Current setup | How to update |
| --- | --- |
| Portable 1.1.1 or a portable 1.2.0 beta | Replace `MouseWithoutBorders.exe` in the same folder. Leave `MouseWithoutBorders.prefs.json`, `MouseWithoutBorders.transfers.json` and their backups in place. |
| Installed for your Windows account | Download the EXE into a separate folder. Run it, choose **Install for me**, select your existing install folder and check your startup and shortcut choices. |
| First time using MWB | Follow [Connect your PCs](../README.md#connect-your-pcs). Each PC needs its own copy. |

Launch MWB and confirm **Portable · Version 1.2.0** in **Settings → About**. Check the layout, switch screens and try a small file transfer. If unfinished work is recovered, it starts paused. Review the original source and destination before choosing **Resume** or **Retry**. Avoid downgrading with unfinished transfers.

Keep each computer’s preferences private. They include the shared key and PC identity. To back up a setup, save a separate copy of each PC’s files after closing MWB.

### Can I update one computer at a time?

Yes, for a pair running this fork’s 1.1.1 and 1.2.0. Basic input still uses TCP with a 1.1.1 peer. The older PC does not report the new timing data. Update both PCs for automatic UDP movement, the full Network display and copied folder or multi-file offers. Compatibility with the old Microsoft Garage standalone edition has not been verified.

## What changed since 1.1.1

### A smaller self-contained download

The Windows x64 EXE is about 54 MB, down from 88 MB. It still includes .NET 10, Windows Forms and the clipboard helper. The bundle uses compression, omits unused dependencies and keeps runtime trimming disabled. Windows extracts runtime components into a local cache as needed. The app also creates preferences, logs and transfer recovery data.

### Mouse and keyboard

Each paired PC has a separate input queue. When a connection slows down, the sender can combine consecutive pointer positions while preserving the order of clicks, keystrokes and scrolling. Copies give input priority during mouse and keyboard activity.

With automatic UDP enabled at both ends, ordinary absolute pointer movement can use UDP while no mouse button is held. The sender also sends the final position over TCP before a click and when movement stops. If UDP replies stop for about a second, movement returns to TCP. Relative movement, clicks, dragging, typing and scrolling always use TCP.

**Return to this PC (Ctrl+Alt+Home)** is off by default. Enable it under **Other Options** on the PC with the physical keyboard. It brings control back locally and requests release of held keys and buttons on the remote PC. The shortcut works even when the other keyboard shortcuts are disabled.

### Reading the Network tab

Pick a PC under **Settings → Network**. The graph and timing readings refer to the selected PC. The mouse event and file transfer rates at the top cover all peers.

| Reading | How to use it |
| --- | --- |
| Round-trip graph | Shows the last 60 seconds of TCP probe replies. Gaps indicate missing samples. These times include processing and exclude display delay. |
| Median, P95 and P99 | The median is the middle sample. P95 and P99 help reveal occasional slow replies that a typical value can hide. |
| Estimated UDP probe loss | Counts completed probes that did not return within 750 ms. A late or filtered reply also counts as a miss. The estimate covers both directions. It cannot tell you how many mouse movements were lost. |
| Queue and moves combined | Queue age measures how long input has waited to be sent. The move count shows how many consecutive positions the sender combined. |

If the pointer feels uneven during a large copy, try the same movement with **Automatically use UDP for absolute pointer movement** turned off on one PC. Compare the response, queue age and P95. Restore the setting to allow UDP again. For more detail, open **Mini Log** on both PCs. Selecting it again refreshes the existing window. Review names, addresses and paths before sharing a log.

### Finding transferred files

**File Transfers** in Settings and the tray restores the same window after it hides. It retains progress bars, expanded folders and locations. The finished list stays in memory until you clear it, dismiss a newer list or exit the app. Reopening it does not send files or bring Explorer forward again.

**Open folder after receiving files** and **Automatically close finished transfers** are on by default in **Other Options**. Click anywhere during the ten-second countdown to keep the window open. A temporary clipboard copy waits for you to paste it and does not automatically open Explorer. See [file transfers and recovery](FILE_TRANSFERS.md) for queue controls, name conflicts and interrupted copies.

## Validation and limits

The [1.2.0 validation run](https://github.com/aeae1/MouseWithoutBorders-Portable/actions/runs/50170761295) passed 202 tests with no failures. The suite intentionally skips one logging test that depends on .NET internals. Explorer restored the existing folder window and selected the received file.

The [Windows build](../.github/workflows/build.yml) compiles the 1.1.1 reference separately for encrypted loopback tests, runs the Windows x64 suite, checks the EXE version and compressed bundle, and tests the packaged app and clipboard helper on an active console. The [release assets](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/tag/mwb-v1.2.0) include a checksum for the published EXE.

The build is unsigned. Windows may show a SmartScreen prompt. The app runs without a Windows service and cannot control the sign-in screen or a protected UAC prompt. Physical PC combinations, network conditions, sleep and wake behavior, and mixed monitor scaling still need real-world testing.

[Previous stable release](RELEASE_1.1.1.md) · [Project README](../README.md)
