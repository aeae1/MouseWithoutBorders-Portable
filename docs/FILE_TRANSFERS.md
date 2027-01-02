# File transfers in Mouse Without Borders Portable

Use version 1.2.5 or later on both PCs to keep Explorer file copies local. Turn on **Share copied text and pictures** and **Drag files and folders between PCs** under **Settings → General** on each PC. Choose **File Transfers** in the tray or on any Settings tab to restore the window.

Select one or more files or folders in Explorer, drag them across the screen edge and release them on the other PC. You can drag in either direction. Right-click during the drag to cancel.

## What crosses the edge

With 1.5.6 or later on both ends, a direct drag uses the existing connection to send a single name or the item count and up to three representative types. The receiving PC supplies its own Windows icons. Preview details are limited to 768 bytes before protocol headers. If the details arrive late or cannot be used, the generic card still supports dropping and right-click cancellation.

With 1.5.7 on all PCs, MWB checks that a late Explorer response still belongs to the current drag. When you control a second PC and drag a file from there to a third, MWB also checks that the offer belongs to the current visit to that screen.

Older versions and some drags forwarded through a third PC use a separate request for preview details. Leaving that screen or cancelling the drag ends the pending preview request on an updated receiver. Actual copying still starts only when you release over a destination.

**Copying in Explorer stays local.** You can copy a file, use the other PC, then come back and paste it on the original PC. Crossing the edge on its own starts no file transfer. You can still copy text or a screenshot and paste it across PCs. [Find temporary copies from earlier versions](RELEASE_1.2.5.md#old-clipboard-copies).

![Two outgoing and two incoming folders in File Transfers](images/file-transfers.png)

## Reading the window

A heading identifies the two PCs and the direction. A blue **Source folder** bar opens the original on this PC. A green **Receiving folder** bar opens the actual local destination, including a numbered folder when the original name was taken. The sender sees its local source. The destination path stays on the receiving PC.

Completed locations fold while other transfers are active. Click the arrow to expand one without leaving the queue. Folders from different PCs stay separate. The same folder can appear twice if another folder sits between its files in the queue. This keeps the displayed sequence consistent with the priority arrows.

### Selection limits

Select up to 256 top-level files or folders at once. A batch can contain up to 4,096 entries including directories, and its file list must fit in 4 MiB. For very deep paths or many long filenames, send a few folders at a time.

## Bringing a file back to the PC with your mouse

Drag from Explorer on the remote PC across the shared screen edge and release over the local folder you want. Starting with 1.2.2, the remote PC keeps the drag active until the helper captures the selection or times out. When both PCs are updated, MWB remembers where you released the button even if the file details arrive a moment later. A new press or a cancelled drag invalidates the pending drop.

If you still see a file stop at the border, check **Settings → About** on both PCs. Check whether a preview appeared before you released the mouse and whether the source was a regular Explorer folder.

## Where files go

Drag selected files or folders across the screen edge and release them over an open Explorer folder to copy there. Otherwise, MWB uses this PC’s receiving-folder preference under **Settings → General**. The initial destination is **Desktop / MouseWithoutBorders**. MWB checks the window where you released the mouse. If Explorer changed or more than one tab could be the target, choose the destination when prompted.

MWB preserves the selected folder’s structure beneath the destination. If that name already exists, MWB creates a numbered copy and leaves the existing folder intact. Loose files follow the same separate-copy rule. Source files stay in place.

A missing or inaccessible custom receiving folder produces an error. MWB does not silently redirect that transfer elsewhere. Changing the preference affects future drops only.

### Finding a received file

Select **Open** on a completed file to open the exact saved copy, including any number added to its name. On the sending PC, it opens the original. Expand a completed folder to open individual files inside it. Common documents, images, media, CAD files and archives use the associated Windows application. Programs, scripts, shortcuts, unfamiliar file types and files without a registered application are selected in Explorer. A missing file produces a message. Opening a folder uses its existing folder button.

On the receiving PC, use **Open folder** beside the displayed path. MWB will try to select a single completed file, including a renamed copy. On the sender, **Open source folder** takes you to your local original. If a path is shortened, hover over it to see the whole path.

**Open folder after receiving files** in **Settings → General** is on by default. After a batch succeeds, MWB requests Explorer once for each distinct top-level destination. Nested subfolders do not each open a window. If Explorer already has that folder open, MWB requests that Windows restore it and bring it forward.

The tray’s **Open last received folder** remembers the last successful destination. Clearing the last finished entry for that folder can remove the shortcut. **Undo clear** restores it unless a newer destination has taken its place.

## Before dropping

The receiver shows a preview beside the pointer. A single item has its type icon and name. Multiple items show up to three representative types, including folders when selected, and a total such as **Copy 27 items**. Same-type selections use a small stack. The count covers selected items, not every file inside a selected folder.

Windows supplies icons from the receiving PC's file associations without opening source files or transferring thumbnails. Right-click during the cross-PC drag to cancel it before copying starts. Once a transfer has been accepted into the list, use its Cancel control instead.

## The transfer window

With [1.3.0](RELEASE_1.3.0.md#transfer-speed) on both PCs, MWB can send the next part of a file while the receiving PC checks and saves the previous one. The sending PC shows progress as those checks finish. A brief difference between the two progress bars is normal.

The window appears with preparation feedback, then lists files and folder groups. Expand a folder to inspect its children. Queued files have separate progress bars and controls. The title bar summarizes the active queue. Additional drops join the same window.

You can pause, resume, retry or cancel individual queue entries. A file needing attention stays visible while other runnable work continues. The time estimate covers copying. Verification and recovery can take longer.

The up/down arrows change priority. The sender confirms the order, so the other window may take a few seconds to catch up.

| Action | Behavior |
| --- | --- |
| Move a waiting file | Changes its place among unfinished entries. |
| Move a folder that has started | Files already copying finish. The remaining files follow the new priority. |
| Move a copying file | Pause it first and wait for its worker to stop. |
| Move a paused or failed entry | Changes position without resuming or retrying it. Runnable work can pass it. |
| Move a child file | Reorders it within the same folder, without changing its destination. |
| Drop more items | Appends them after existing queued work. |

Each sender/destination pair has its own queue. The sender shares up to four workers across destinations. When input is active it starts new file work one at a time. Each available slot can take another file right away. Transfers coming from different senders do not share one global priority order.

## Interruptions and failures

| Situation | What happens |
| --- | --- |
| Brief connection failure | A sending file can make two retries after its initial attempt, with short delays. Saved progress is checked before continuing. |
| A PC stays offline | Attempts are bounded. Reconnect, review unfinished work, then Resume/Retry or Cancel if it has stopped. The windows may temporarily disagree while a peer is unreachable. |
| Sleep or restart | Sleep can interrupt copying. MWB quietly restores unfinished work as **Paused** on startup. Check the count in the tray menu, then open **File Transfers** and choose **Resume**. |
| Preparation fails or expires | A visible error remains. Fix the cause and drag the selection again. |
| Disk full, folder inaccessible, or unreadable file | That file reports an error. Fix the problem and Retry. Other files can continue. |
| Source file changed | Cancel its old entry and drag the current version again. |
| Partial data is damaged | Checksums prevent accepting invalid saved progress. That file may need to be recopied. |
| Final acknowledgement is lost | A saved completion receipt or a checked existing destination can confirm completion. Retry the existing entry before starting a fresh drag. |
| Cancel | MWB removes unfinished copies and keeps completed files and originals. If the other PC is offline, MWB retries the cancellation when it reconnects. |
| Canceled on the other PC | The other PC canceled the transfer. A connection failure by itself won’t produce this message. |
| Cleanup pending | Windows blocked cleanup. Close the app using the file or reconnect the receiving drive. MWB retries automatically, even after a restart. |

**Folder copies can partially complete.** Files that arrived successfully stay in place. Retry just the failed file. Dragging the whole folder again creates another separate copy.

Hidden `.mwb-<id>.partial` files remain while work is paused/recoverable. Cancelling removes owned partials and unfinished empty directories. Completed directories and saved files remain. An offline PC cannot clean up until it is running and reachable. Keep the adjacent recovery metadata and the original source/destination locations if you want to resume after restarting.

## Reviewing recent transfers

**File Transfers** appears at the upper right of every Settings tab and in the tray. Both commands bring the original transfer window forward, restore it if minimized and stop its countdown.

The first transfer opens the window. Further arrivals leave it in the background or minimized if that’s where you put it. The **Open folder after receiving files** setting controls Explorer separately.

Errors appear on the affected row. When a drop fails before there’s a row, the tray menu shows **File Transfers (needs attention)**. Open it to read or dismiss the latest notice.

After a transfer finishes, the × and the automatic countdown hide the window. Reopen it to see the same rows, completion check marks, expanded folders and folder buttons. Reopening does not resend anything or open Explorer again.

MWB keeps the last finished list in memory alongside new transfers. The next time you dismiss a newer finished list, it takes the previous list's place.

![The finished list and countdown](images/transfers-finished.png)

## Undo a clear

After you clear a finished entry, **Undo clear** appears at the bottom of File Transfers. Each click reverses one clear, starting with the most recent. You can use it even after clearing the last visible item.

| What you cleared | What one click restores |
| --- | --- |
| **Clear** beside a finished file | That file’s entry |
| **Clear** on a finished folder group | The group and its cleared entries |
| **Clear finished** after confirmation | All entries removed together by that confirmation |

Clearing and undoing affect the list on this PC. They leave files on disk and active transfers alone. Undo never sends or receives a file again and cannot recover a file deleted in Explorer.

You can hide File Transfers and reopen it from Settings or the tray without losing your undo history. MWB keeps up to 64 recent clear actions in memory. For large lists it drops older actions to stay within 16,384 rows, always keeping the newest action intact. Exiting MWB discards the undo history.

## Closing and cleanup

**Clear** removes one finished file or folder group immediately, including entries in the list reopened from Settings. **Clear finished** asks before removing the entries that were finished when the prompt opened. Choose **Cancel** or press Escape to keep the list. **Cancel all** asks separately before stopping unfinished work. Neither action affects transfers that arrive while you decide.

<p align="center"><img src="images/transfers-confirm.png" alt="Clear finished transfers? Cancel and Clear finished are centered below an explanation of what is removed."></p>

File Transfers briefly stays on top when it opens. A confirmation stays in front of the transfer window even after those two seconds pass. While you decide, new transfers can run in the background and automatic folder opening waits. Settings no longer stays above other apps.

**X** and **Alt+F4** close the window without a prompt. Active transfers keep copying in the background. Paused transfers stay paused. Reopen **File Transfers** from the tray menu or Settings to check progress or cancel. A new drop opens the window again. If you enabled **Open folder after receiving files**, Explorer still opens the destination after a successful receive.

The tray menu marks transfers that need attention. If cleanup is waiting for a missing drive, reconnect the drive to let cleanup finish. Closing the window is different from choosing **Exit**, which stops MWB.

After local cleanup, completed or cancelled queues count down for ten seconds. Click anywhere inside the window during that countdown to keep it open. Moving the pointer or clicking another window leaves the countdown running. More work interrupts it. Turn off **Auto-close File Transfers window** under **General** to keep windows open on this PC.

## Reporting a problem

For pointer stutter, open **Settings → Network → Mini Log** on both PCs. **Recent file drags** keeps the last three local summaries in memory. Match an offer number and the corresponding visit to the screen. A long gap in **Local mouse** can include time you held still. Compare it with **Sent**, **Arrived** and **Applied** to see where a gap first appears. Preview timing measures a separate operation. The clocks start separately on each PC.

For transfer problems, open **Settings → Network → Mini Log** on both PCs as soon as practical. Include which PC was sending, the versions, what you dragged, the error, and whether either PC slept or disconnected. Logs contain names, addresses and paths, so review them before sharing publicly.

Busy Wi-Fi can still make mouse movement lag during full-speed transfers. Relative mouse movement changes pointer behavior, not network capacity.

Use **Retry** to rescan a temporarily unreadable regular file. Links and unreadable directory trees remain skipped. Paused transfers do not reserve space on the receiving drive. MWB checks space again when you resume. Recovery storage errors pause work visibly until storage is writable and Resume/Retry is requested.
