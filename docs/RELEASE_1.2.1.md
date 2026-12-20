# Mouse Without Borders Portable 1.2.1

[Windows x64 EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.1/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.1/MouseWithoutBorders.exe.sha256) · [All releases](https://github.com/aeae1/MouseWithoutBorders-Portable/releases)

One self-contained EXE includes the .NET 10 desktop runtime and clipboard helper. Choose portable mode or a per-user installation. The app runs on the normal Windows desktop and cannot control the sign-in screen or protected UAC prompts.

## Find the right file

![File transfers by PC, direction and folder](images/file-transfers.png)

The window groups transfers by computer and direction. Each local folder has its own Explorer button. A finished location folds while other transfers continue. Expand it to review the files. Light, dark and high-contrast colors follow Windows.

**Clear finished** opens a centered confirmation with **Cancel** selected first. Clearing finished rows leaves the files and active work alone. Click anywhere during the ten-second countdown to keep the window open. Open **File Transfers** from Settings or the tray to bring back the same window. See [transfer controls and recovery](FILE_TRANSFERS.md).

## File safety and recovery

- MWB no longer deletes old files from the Desktop ScreenCaptures folder. Existing files there stay in place. New temporary clipboard copies have separate folders and cleanup checks ownership and file changes.
- If you copy something new while waiting for a file, the incoming file stays available through **Copy again**. Copied-folder offers can follow a switch by keyboard or mouse.
- A drop uses the Explorer window at mouse release. When the target changes or tabs are ambiguous, MWB asks you to choose the folder. Existing names get numbered copies.
- Large selections are checked before the batch enters recovery storage. A rejected batch stops. An uncertain reply gets a bounded retry using the original file identities.
- Keeping folder identities separate from the visible history protects completed directories during cancellation. Clearing a list that cannot be saved leaves its entries visible.
- The next waiting file can start when a worker finishes. Small files use smaller reusable buffers. The receiver still verifies file contents and saves recovery information around the final rename.

## Reading the Network tab

Open **Settings → Network** and select a computer. The graph shows recent round trips, including the time the other PC takes to reply. This is different from measuring the time between moving your hand and seeing the cursor.

| Reading | How to use it |
| --- | --- |
| UDP ready | Absolute pointer positions can use UDP. Keyboard, clicks, scrolling, drags and relative movement use TCP. |
| Last move sent or received | Shows the most recent movement transport and its age. An idle mouse will show an older value. |
| Queue and peak | Compare current input delay with the highest recent delay to spot a short stall. |
| P95 and P99 | The time within which 95% and 99% of measured replies arrived. A small number of samples can make these close to the maximum. |
| UDP probe loss and fallbacks | Late or missing probe replies can trigger TCP fallback. Loss of probe replies is an estimate, not a count of missed clicks. |
| All PCs | File traffic includes clipboard file copies. During active input, transfers have per-PC budgets and an overall limit. |

A late probe reply in one direction no longer blocks reception of valid movement in the other direction. On a disconnect, MWB can retry the missing peer without deliberately restarting healthy connections. The optional reverse DNS check expires temporary failures. The same-subnet option checks each address against active interface prefixes.

## Other fixes

The focus helper no longer simulates a click when Windows declines focus. The All PCs shortcut consumes its trigger, releases held input on previous targets and has a tray escape. The lock shortcut sends modifiers older peers understand. **Return to this PC** remains off by default.

Unexpected clipboard helper exits trigger a restart with backoff. Mini Log includes helper resource use. Updates detect existing startup and desktop shortcut choices. Setup rejects commas in PC names, and ordinary braces in error messages no longer disrupt logging.

## Upgrading

1. Finish transfers and exit MWB on both PCs. Back up the adjacent preferences file privately. It contains the shared key.
2. For portable mode, replace only `MouseWithoutBorders.exe`. Leave preferences, transfer journals and backups beside it. For installed mode, run the new EXE from another directory, choose **Install for me**, select the existing installation directory and check the shortcut choices.
3. Start the app and verify **1.2.1** in **Settings → About**. Check the PC names, receiving folder and optional hotkeys.

Upgrade one PC at a time from 1.1.1 or 1.2.0. Older 1.1.1 peers use TCP. Update both ends to get the fixes on both PCs. Windows checks exchange frames with both earlier builds on loopback. They cannot establish behavior on every Wi-Fi connection, physical keyboard, Windows sleep cycle or mixed-DPI display arrangement.

The executable is unsigned. Windows may show a SmartScreen warning. Download from this project's release page and compare the SHA-256 with the published checksum.
