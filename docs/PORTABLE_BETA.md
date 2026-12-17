# Trying Mouse Without Borders Portable 1.2.0 beta 5

This Windows x64 build includes .NET 10, Windows Forms and the clipboard helper in one compressed `MouseWithoutBorders.exe`. It creates preferences, logs, recovery data and a runtime cache as needed. The EXE is unsigned. Use the normal Windows desktop. Sign-in and protected UAC screens remain unsupported.

## Keep a working copy

1. Finish transfers and exit MWB from the tray on both PCs. Leave the working copy and its settings in place.
2. Place the beta EXE into a **separate writable folder** on each PC. Choose **Run portable here** for a clean start. Configure the same key on both PCs.
3. To reuse a portable 1.1.1 layout, copy that PC's own `MouseWithoutBorders.prefs.json` into its new folder before first launch. This skips the welcome dialog. Preferences contain the key and PC identity. Keep them private and use each PC's own file. For an existing per-user installation, start with an empty beta folder so copied settings do not put the beta into installed mode.
4. To roll back, exit the beta and start the old EXE. Leave installation, startup and uninstall options alone during testing.

## Settings → Other Options

Under **Mouse and screen switching**, **Return to this PC (Ctrl+Alt+Home)** is off by default. If you enable it on the PC with the physical keyboard, press Ctrl+Alt+Home while controlling another PC to bring the mouse and keyboard back here. This works even when other keyboard shortcuts are off. Existing preferences are preserved.

### Transfer window

Choose **File Transfers** in the top right of Settings or in the tray. Drag-and-drop and clipboard copies share one window. After it closes, that same window reopens with its progress bars, expanded folders and folder controls intact. A manual review stops the countdown and leaves the window open. MWB keeps the last finished list in memory until you clear it, close a newer finished list or exit MWB.

**Clear finished** and **Cancel all** ask before proceeding. **No** is selected initially. Clearing removes finished entries and the tray shortcut to the last received folder. Active transfers and your files are unaffected. The × asks before cancelling unfinished work. The bulk action buttons disappear when the list is empty.

Both settings below are on by default and apply to this PC. Change them under **Other Options → Clipboard and file transfers**.

- **Open folder after receiving files** opens Explorer once when the incoming batch succeeds. MWB tries to restore and bring forward a window already showing that folder. Windows may prevent it from taking focus. Use **Open folder** at any time or **Open last received folder** in the tray after the window closes.
- **Automatically close finished transfers** waits for verification and local cleanup, then shows a ten-second countdown. Click anywhere inside that window to stop it for this window only. The countdown disappears without a replacement message. Buttons still work. The × closes a finished window immediately. Errors stay visible.

The receiving PC shows where the files are going. A separate path appears for each top-level item when destinations differ. The sender shows the original local folder. Hover over a long path to see it in full. For a single completed file, MWB asks Explorer to select the actual saved copy, including any number added to avoid overwriting an existing file.

An ordinary clipboard file can be temporarily stored before you paste it. **Clipboard copy in** identifies that local working folder. MWB cannot know which folder you will eventually paste into. Temporary clipboard copies do not automatically open Explorer.

## Settings → About

Find the running version and **Help / Project page** here. **Check for updates** contacts GitHub only when you select it.

## Settings → Network

Select **Mini Log** to open a separate diagnostic window. You can keep using Settings while it is open. Select **Mini Log** again to refresh the same window.

Select a paired PC. The mouse-event rate and file throughput at the top cover all peers.

| Control or reading | What it means |
| --- | --- |
| Automatically use UDP | On by default. Both peers must support and enable it. Only absolute pointer positions with no button held can use it. Uncheck it on either end to compare with TCP. |
| Latency and jitter | The plot shows TCP probe round trips over the last minute. Gaps mean samples are missing. Median is the middle reply time. P95 and P99 show the slower end of the range. These figures include processing time. Actual mouse-to-screen delay also depends on the devices and displays. |
| Estimated UDP probe loss | The share of completed checks without a round-trip response within 750 ms. Pending checks are excluded. Both directions, late replies and filtering affect the estimate. It cannot tell you exactly how many pointer packets were lost. |
| Queue and moves combined | Queue age shows waiting time on the sender. A rising move count means the sender combined consecutive positions while preserving the order of clicks, keys and wheel actions. |

Portable 1.1.1 uses TCP and does not report the new probe data. Use the beta at both ends to try the new diagnostics and UDP. Both settings are saved per PC.

## What changed

- Each paired PC has its own bounded input queue. The keyboard hook can continue while a socket write waits. The receiver tracks held keys and buttons across connections to that peer.
- The encrypted TCP connection negotiates temporary UDP ports. Per-session authenticated datagrams carry positions or probes. The receiver rejects stale or altered positions. TCP checkpoints also send the final position before a click and when motion stops. Motion returns to TCP if UDP replies stop for about a second.
- Keys, clicks, scrolling, relative movement and drags stay on TCP. The return shortcut switches locally first, clears pending remote input, requests release of held keys and buttons, and briefly prevents an immediate switch back.
- Transfers give input priority while the mouse or keyboard is busy. Copied selections of multiple files or folders use the transfer queue after confirmation on the other updated PC. A fresh remote clipboard update retires the previous local file offer.
- The build keeps single-file compression and leaves .NET trimming off. It removes unused service and compatibility dependencies and uses the platform-neutral threading assembly from the same Microsoft package for clipboard messaging.

## Before promoting this build

The [Windows workflow](../.github/workflows/portable-beta.yml) builds the pinned 1.1.1 reference separately. It exercises encrypted loopback traffic, a stalled queue of 5,000 pointer positions, negotiated UDP, fallback, emergency release ordering and local clipboard messaging. It checks both compressed and uncompressed manifests and launches the welcome screen. The settings and helper launch check requires an active Windows console. Check the workflow log for its result.

Test the following on two physical PCs, in both directions, using disposable files.

- Start with one 1.1.1 peer. Check switching, typing, scroll, clicks and clipboard. Then run the beta at both ends and check that absolute movement increases the UDP counters.
- Copy a large file over your usual Wi-Fi. Move in small circles, stop on a target and click. Repeat with automatic UDP off. Compare pointer behavior, queue time and P95.
- Interrupt the connection while holding Shift or dragging a window. Check release, local recovery and reconnection. With the return shortcut enabled on the controller, test Ctrl+Alt+Home during remote control. Disable it, restart and verify the choice persists.
- Copy formatted text and an image, decline a folder offer, then accept a fresh one. Interrupt and resume a folder drag. Compare file hashes and existing files at the destination.
- Drop into two different Explorer folders. Repeat with an existing name and a minimized Explorer window. Check the actual saved name, window reuse, the last received folder in the tray and a click during the countdown. Repeat with automatic opening off.
- Expand a folder, let the countdown finish and use **File Transfers** in Settings. Check that the folder is still expanded and Explorer stays put. Minimize the window and restore it from the tray. Add a clipboard copy and another transfer. Decline **Cancel all** and confirm the transfer continues. Clear the finished items and confirm the new transfer is still listed.
- Check mixed display scales, lock/unlock and sleep/wake, then relaunch the original version and confirm its settings.
