# Mouse Without Borders Portable 1.2.6

[Download MouseWithoutBorders.exe for Windows x64](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.6/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.6/MouseWithoutBorders.exe.sha256)

If the pointer feels sluggish on one laptop, open **Settings → Network**. You can now compare all your PCs on the same graph and see whether their response times rose together. The layout stays in place as the readings change.

![Network tab showing one shared graph, per-PC readings and recent connections](images/network.png)

## Reading the Network tab

The graph covers the last 60 seconds. Match a line to the color beside a computer name. Click a PC’s row to highlight its line once it has timing data. Click the same row again to clear the highlight. You can also use **Tab** to reach a row and **Space** to select it.

| Reading | What it means |
| --- | --- |
| Status | A quick summary of connection quality. A PC can show **Connected** before timing data arrives. Offline PCs appear in gray. |
| Pointer | The transport available for ordinary pointer movement. **UDP** can reduce delays on busy links. **TCP** handles relative movement and serves as the fallback. |
| Ping | The latest TCP round trip in milliseconds, including the other PC’s time to reply. Lower is faster. |
| Jitter | How much response times vary. A low value means steadier timing. |
| UDP loss | The estimated percentage of UDP test packets that missed the reply deadline. Clicks always use TCP. |
| Files | Combined file traffic across all connections in MiB/s. |

A dash means the reading is unavailable. A gap in a line means MWB has no timing samples for that interval. The graph measures TCP round trips even when the pointer uses UDP.

**Recent connections** shows up to 50 connections and disconnections since MWB started, newest first. Use **Older** and **Newer** to move three entries at a time. Failed attempts and name lookup errors go to **Mini Log**. Open it again to refresh the report, including queue delays, response time percentiles, reconnects and TCP fallbacks.

## Pointer settings

**Automatically use UDP for movement** has moved to **Settings → Other Options**, under **Use relative mouse movement**. Your saved choice carries over. New setups have it on by default. MWB switches to TCP if UDP is unavailable. Clicks, drags, typing, scrolling and relative movement always use TCP.

## New application icon

<img src="images/app-icon.png" width="96" alt="Dimensional pine and lime application icon">

The new rounded arrows have depth at larger desktop sizes and a flat design in window title bars. The tray icon keeps its familiar colors. Solid green means no other PC is connected. Lime means at least one is connected.

## Upgrading

Finish transfers and exit MWB from the tray. For a portable copy, replace only `MouseWithoutBorders.exe`. For an installed copy, run the new EXE from another folder, choose **Install for me** and select your current installation folder. Keep your preferences and recovery files in place.

You can update one PC at a time. Check **Settings → About** for **1.2.6**. As in [1.2.5](RELEASE_1.2.5.md), copying files in Explorer stays local. Drag files and folders to send them to another PC. Text and images still work across PCs with copy and paste.
