# Mouse Without Borders Portable 1.2.8

[Download MouseWithoutBorders.exe for Windows x64](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.8/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.8/MouseWithoutBorders.exe.sha256)

## Dragging windows

When a remote window moves slowly, the pointer can get ahead of it. MWB now skips redundant positions in a backlog of left-button drag movements. It keeps the final position and key turns along the path, and processes clicks and releases in order. You can still drag files and folders between PCs. Copying a file in Explorer keeps it on that PC.

## Copying text

Update both PCs and turn on clipboard sharing. When you copy text on one PC, MWB asks the other PC to clear its clipboard before the new text finishes transferring. This reduces the chance that a quick paste inserts the previous item.

| What happens | What to expect |
| --- | --- |
| You paste before the clear reaches the other PC | The old item can still paste. A lost connection or another app holding the clipboard open can delay or prevent clearing. |
| You paste after clearing but before the text arrives | The clipboard is empty. Press **Ctrl+V** again when the new text is ready. MWB never queues your paste. |
| You make another copy during the transfer | A newer copy supersedes the pending one. Late data from the earlier copy is discarded. |
| Both PCs copy at nearly the same time | The two PCs compare copy counters and use a consistent PC identifier to break a tie. The Windows clocks can differ. |
| The connection drops after clearing | The receiving clipboard can stay empty. Reconnect and copy again. |
| You copy more than the limits below | The original stays on the source PC. After clearing, the receiving clipboard stays empty. There’s no placeholder or pop-up. |

### Text limits

MWB accepts up to **8,000,000** plain-text characters and **8,800,000** total across plain text, Rich Text Format and HTML, including markup. These are counts of UTF-16 units before compression. Some characters, including many emoji, take two units. If the formatting breaks the combined limit, MWB skips the whole copy. It won’t strip the formatting or truncate the text.

Small text copies travel over the existing connection. Larger copies use a separate connection that MWB can reuse. Images keep their own limits. For a very large document, save it and [drag the file](FILE_TRANSFERS.md) instead.

## Clipboard tests

**Tests replace both clipboards.** Save anything you need first. The tests generate text and images locally and never take screenshots.

1. Connect just the two PCs you want to test. Open **Settings → Network → Mini Log → Test clipboard…** on both.
2. Click **Quick test** on one PC. Keep both windows open. Either PC can start a test while both are open.
3. Select a result for details. **Empty** shows when the sender received confirmation of the clear. **Ready** includes confirmation that the receiver wrote the new item. Both include time for a reply to travel back.
4. Use **Copy results** to copy a summary, or **Export CSV…** for individual measurements. **Copy results** uses normal clipboard sharing.

![Mini Log at its smallest size with a sample connection. Test clipboard is at the lower left and Copy all at the lower right.](images/mini-log.png)

**More tests → Clear timing** compares small and large text copies in both directions. **Images** checks generated pictures. **Endurance** and **Run all** save measurements in the `Clipboard-tests` folder beside the EXE. Use **Cancel** to stop a run. Close the test window when you’re finished.

### Reading the results

| Column or route | Meaning |
| --- | --- |
| Packed bytes | Size after compression. A million repeated letters can take less space than a short page of random text. |
| Inline | The copy travels on the same connection as mouse and keyboard input. This saves setup time for small copies. |
| Background | MWB opens a separate connection for this transfer. |
| Persistent | MWB can reuse a separate connection for subsequent copies, saving setup time. |
| Verified | The tester read back the clipboard on the other PC and matched it to the generated sample. |

For normal text copies between two updated PCs, MWB chooses Inline up to 64 KiB after compression and Persistent above that. The tests deliberately try different routes with the same sample to compare them.

The Mini Log’s **Copy all** button copies the entire diagnostic report, even when just one line is selected. Check the report before sharing it. It can contain computer names, IP addresses and file paths.

## Upgrading

Finish transfers and choose **Exit** from the tray menu. Keep each PC’s preferences and recovery files where they are.

- For a portable copy, replace only `MouseWithoutBorders.exe`.
- For an installed copy, run the download from another folder, choose **Install for me** and select the existing installation folder.

Check **Settings → About** for **1.2.8**. Earlier versions use compatibility behavior. Update both PCs for early clearing, ordered transfers and the clipboard tester.

The Windows x64 EXE includes .NET 10. It is unsigned, so Windows may display a SmartScreen warning. Protected UAC prompts and sign-in screens remain outside MWB’s control.
