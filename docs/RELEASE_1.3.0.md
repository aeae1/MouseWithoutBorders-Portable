# Mouse Without Borders Portable 1.3.0

[Download MouseWithoutBorders.exe for Windows x64](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.3.0/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.3.0/MouseWithoutBorders.exe.sha256)

## Transfer speed

Drag a file or folder across a shared screen edge as usual. With 1.3.0 on both PCs, the sender can start the next 4 MiB chunk while the receiving PC checks and saves the previous one. At most two chunks per file can be awaiting confirmation. An older receiver that lacks this feature gets one chunk at a time.

The sender counts progress only as the receiver confirms each chunk. The receiver checks the complete file before giving it its final name. If the connection drops, MWB checks the saved portion against the source before resuming.

While you use the remote mouse or keyboard, the sender starts with a target of 16 MiB/s on a healthy connection and can increase it by 25% after two good half-second intervals. Active sends share a ceiling of 64 MiB/s on that PC. Sustained delays, queued input or missing replies can lower the target. After about 350 ms without shared input, MWB lifts the extra limit.

These are pacing targets. Network capacity, disk performance and other traffic determine the speed you see. You may notice slightly more pointer delay during heavy transfers.

## Cancellation and recovery

| What you see | What it means |
| --- | --- |
| **Canceled on the other PC** | The other PC confirmed cancellation. No action is needed for that file. |
| **Confirming cancellation…** | MWB is waiting for the other PC. Reconnect both PCs if they went offline. |
| **Cleanup pending** | MWB couldn’t remove the incomplete file or folder. Close any app using it or reconnect the drive. MWB retries automatically. |
| **Paused** | Saved progress is available for a later attempt. Choose **Resume** to continue. |

**Cancel** removes the receiving PC’s unfinished copy. Originals and completed files stay in place. **Clear** removes a finished entry from the list. See the [file transfer guide](FILE_TRANSFERS.md#interruptions-and-failures) for more recovery options.

## Checking performance

To see how 1.3.0 performs on your network, drag a large file and compare the transfer rate while the pointer is idle and while you use the remote PC. **Settings → Network** shows connection round trips. The [optional transfer tests](RELEASE_1.2.9.md#transfer-tests) compare several strategies with generated data. Their results don’t measure the new two-chunk file transfer directly.

## Upgrading

1. Finish any transfers and choose **Exit** from the MWB tray menu on each PC.
2. For a portable copy, replace only `MouseWithoutBorders.exe` in its current folder. For a per-user installation, launch the download from another folder and choose **Install for me** with the existing installation folder.
3. Leave each PC’s preferences and recovery files in place. Restart MWB and confirm **1.3.0** in **Settings → About** on both PCs.

If you ran the experimental 1.3.0 build, use the direct download above. Its update checker may not recognize the test version. This Windows x64 executable is unsigned and includes .NET 10.
