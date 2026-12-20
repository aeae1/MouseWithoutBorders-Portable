# Mouse Without Borders Portable 1.2.3

[Windows x64 EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.3/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.3/MouseWithoutBorders.exe.sha256) · [Transfer controls and recovery](FILE_TRANSFERS.md)

## Bring back a cleared transfer

Use **Undo clear** at the bottom of **File Transfers** to restore the last file or finished folder group you cleared. If you confirmed **Clear finished**, one click brings back every entry removed by that confirmation.

Each click goes back one step. For example, if you clear a photo and then a folder of drawings, the first click restores the folder and the second restores the photo. Your files stay on disk, and restoring the list never starts a transfer. MWB keeps [recent clear actions](FILE_TRANSFERS.md#undo-a-clear) in memory on this PC until you exit.

## Keep confirmation dialogs visible

A confirmation could slip behind File Transfers or Settings, leaving the window looking frozen. **Clear finished** and **Cancel all** now keep their prompts in front of File Transfers while you decide. New transfers can run in the background. MWB waits for your answer before opening Explorer automatically.

Settings no longer stays above other applications. You can leave it open while you work.

## Upgrading

The single Windows x64 EXE includes the .NET 10 desktop runtime and clipboard helper. Finish transfers and exit MWB from the tray on the PC you are updating.

- **Portable copy.** Replace only `MouseWithoutBorders.exe`. Leave your preferences and transfer recovery files in place.
- **Installed copy.** Run the new EXE from another folder, choose **Install for me** and select your existing installation folder.

Check **Settings → About** for **1.2.3**. Update each PC where you want the new controls.

The EXE is unsigned. Windows may show a SmartScreen warning. MWB runs on the normal Windows desktop. Protected UAC prompts and sign-in screens are unavailable.

[Network readings](RELEASE_1.2.1.md#reading-the-network-tab) · [Previous release](RELEASE_1.2.2.md)
