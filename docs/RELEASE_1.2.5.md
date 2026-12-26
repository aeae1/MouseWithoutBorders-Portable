# Mouse Without Borders Portable 1.2.5

[Download MouseWithoutBorders.exe for Windows x64](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.5/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.5/MouseWithoutBorders.exe.sha256)

## Copy locally, drag between PCs

Copy a file in Explorer, move your mouse to another PC and return to paste it where you intended. Switching screens leaves that file on the original PC. The same goes for folders and multiple selections.

| What you want to do | How to do it |
| --- | --- |
| Paste a paragraph or a screenshot on another PC | Copy it, switch screens and press **Ctrl+V**. |
| Send a saved photo, a document or an entire folder | Drag it over the edge into Explorer on the other PC. |
| Use the other PC’s default receiving folder | Drop the selection on its desktop. The initial location is `Desktop\MouseWithoutBorders`. |

The tray’s **Receive copied items** command, file confirmation prompt and **Copy again** action are gone. **Ctrl+V** and **Shift+Insert** go to the active application. Each PC keeps its own local file selections until something else replaces its clipboard, including new shared text or images.

[File Transfers](FILE_TRANSFERS.md) still shows the destination and lets you pause, resume, open and clear entries. Keep **Share Clipboard** and **Allow file transfers** enabled on both PCs for drag and drop.

## Upgrading

Finish active transfers and exit MWB from the tray. For a portable copy, replace only the EXE. For an installed copy, launch the new EXE from another folder and choose **Install for me** with your current installation folder. Keep preferences and recovery files in place.

Check **Settings → About** for **1.2.5** on every PC. An older PC can still start sending a copied file because it announces single files and large clipboard images the same way. Version 1.2.5 stops reading at the file header and saves no clipboard file. Two older PCs can still transfer files the old way.

## Old clipboard copies

Version 1.2.5 leaves previous temporary copies untouched. To review them manually on each PC that received files, exit older copies of MWB and paste this path into the File Explorer address bar.

```text
%LOCALAPPDATA%\MouseWithoutBorders\Clipboard
```

If the folder is missing, there’s nothing to clean up there. Look inside the randomly named subfolders. Move anything you want to keep somewhere permanent. You can then remove the unwanted subfolders and their matching `.mwb` receipts from **Clipboard**. Leave the parent folder, your receiving folder and transfer recovery data alone.
