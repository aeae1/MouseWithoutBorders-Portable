# Mouse Without Borders Portable 1.2.4

[Windows x64 EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.4/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.4/MouseWithoutBorders.exe.sha256) · [Transfer controls and recovery](FILE_TRANSFERS.md)

## Glance at the tray

<img src="images/tray-idle.png" width="24" alt="Solid green"> No other PCs connected &nbsp;&nbsp;&nbsp; <img src="images/tray-live.png" width="24" alt="Lime"> At least one PC connected

The rounded arrows stay the same size. Solid green means no other PC is connected. Lime with a green edge means you’re connected to at least one other PC. Hover to see the live count and names. If you have three PCs and one laptop goes to sleep, the icon stays lime while the other PC remains connected.

When the last connection drops, MWB waits three seconds before changing the color. A quick reconnect cancels the change. That delay applies only to the icon. Input recovery and the connection list can respond immediately.

## Check a connection when you want to

Open **Settings → Network** to inspect a PC, even when it’s offline. See **Recent connection activity** for the latest 50 events. Repeated failures for the same PC share a row and a count. This list stays in memory until you exit.

Routine status messages are silent by default, including after an upgrade. To see occasional Windows alerts, enable **Settings → Other Options → Show background notifications**. MWB requests at most one alert every five seconds and suppresses repeats for a minute. Windows controls how long alerts appear.

Help still appears when you pause over an option. Setup, decisions about files and problems that prevent safe startup or exit can still require your attention.

## Paste when you’re ready

After copying a folder or several files, move to the receiving PC. Press **Ctrl+V** or **Shift+Insert** in an Explorer file list or on the desktop. You can also choose **Receive copied items…** from the tray menu. Review the destination and choose **Receive** within 30 seconds of the copy.

The selection goes to the receiving folder shown in the prompt. To target a different Explorer folder directly, drag the items there. Single files, text and images keep their usual clipboard behavior. See the [transfer guide](FILE_TRANSFERS.md#pasting-a-folder-or-multiple-files) for details.

The first transfer opens **File Transfers**. Later arrivals respect a minimized or background window. If you want Explorer to stay in the background too, turn off **Open folder after receiving files** in **Other Options**. That separate preference stays on by default.

After a restart, recovered transfers stay paused. Open **File Transfers** from Settings or the tray to review them. The menu shows paused work or an issue needing attention. Errors appear beside the affected file or in a notice inside the window.

## Upgrading

Finish transfers and exit MWB from the tray. For a portable copy, replace only the EXE. Leave the preferences and recovery files in place. For an installed copy, launch the new EXE from another folder, choose **Install for me** and select your existing installation folder.

Check **Settings → About** for **1.2.4**. You can update one PC at a time. Each receiver controls when it asks about copied folders and multiple files, so an older receiver can still prompt on switching.

The single Windows x64 EXE includes .NET 10 and the clipboard helper. The file is unsigned, so Windows may show a SmartScreen warning. Protected UAC prompts and sign-in screens remain unavailable.

[Network readings](RELEASE_1.2.1.md#reading-the-network-tab) · [Previous release](RELEASE_1.2.3.md)
