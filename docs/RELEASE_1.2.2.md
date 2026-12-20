# Mouse Without Borders Portable 1.2.2

[Windows x64 EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.2/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.2/MouseWithoutBorders.exe.sha256) · [Transfer controls and recovery](FILE_TRANSFERS.md)

## Drag files back to the PC with your mouse

Previously, leaving a remote screen could release the mouse button in Explorer before MWB picked up the file. The remote PC now holds that button until its helper captures the selection. A timeout releases the button if the helper stops responding. Other buttons and keys release as usual.

A fast drop on the local PC can also happen before the remote PC finishes identifying the files. With both PCs updated, MWB matches that reply to the original drag and uses the window where you released the mouse. If the target has changed or the Explorer tab is ambiguous, MWB asks where to save the files.

## Open or clear one transfer

![File Transfers with actions on completed files](images/file-transfers.png)

- **Open** on a finished file opens the saved copy or the original on the sending PC. Expand a folder to open a file inside it. The existing **Open folder** and **Open source folder** buttons still take you to Explorer.
- Programs, scripts, shortcuts and unfamiliar file types are selected in Explorer. You decide what to do with them there.
- **Clear** removes one finished item or one completed folder group from the list. Saved files and other transfers stay in place. **Clear finished** still asks for confirmation before clearing all finished entries.

## Upgrading

Use the same self-contained EXE on each PC. The .NET 10 desktop runtime and clipboard helper are included. Finish transfers and exit MWB from the tray. For portable use, replace only `MouseWithoutBorders.exe`. Leave the preferences and recovery files beside it. For an installed copy, run the new EXE from a different folder and choose **Install for me** with the existing installation folder.

Update the remote PC that holds the files first. Then update the PC with the mouse to handle quick drops. Confirm **1.2.2** in **Settings → About** on both. You can update one PC at a time from 1.1.1, 1.2.0 or 1.2.1.

The executable is unsigned. Windows may show a SmartScreen warning. As before, the normal Windows desktop is supported. Protected UAC and sign-in screens are unavailable.

[Network readings](RELEASE_1.2.1.md#reading-the-network-tab) · [Previous release](RELEASE_1.2.1.md)
