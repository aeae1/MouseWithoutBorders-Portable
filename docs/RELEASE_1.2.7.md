# Mouse Without Borders Portable 1.2.7

[Download MouseWithoutBorders.exe for Windows x64](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.7/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.7/MouseWithoutBorders.exe.sha256)

The **IP Mappings** tab now fits the Settings window. Only the [list of addresses](images/ip-mappings-long.png) scrolls when it gets long. The example and DNS checkbox stay in view.

MWB could skip the first PC in your list, even if it was the only one. It now reads administrator and personal entries separately. You can keep your saved entries as they are.

![IP Mappings in Settings with a short example and room to enter computer names and addresses](images/ip-mappings.png)

## Adding a mapping

If your PCs already connect, you can leave this box empty. If a desktop can’t find a laptop by name, add the laptop’s address on the desktop.

1. On the laptop, open **Settings → Machine Setup** and look for the tile marked **This computer**. Note its name, then find the laptop’s local IPv4 address in Windows network settings.
2. On the desktop, open **Settings → IP Mappings**. Enter the laptop’s name and address separated by a space, as in `OFFICE-PC 192.168.1.20`.
3. Use a separate line for each additional PC. Close Settings to save.

If a PC’s address changes, update its entry. Hover over the editor for more help.

## Icon sizes

The pine and lime icons carry over from [1.2.6](RELEASE_1.2.6.md). Window title bars and small EXE icons (16–40 px) use the flat arrows. Larger EXE icons (48–256 px) use the dimensional design. The tray still shows solid green when no other PC is connected and lime when at least one is connected.

## Upgrading

Finish transfers and exit MWB from the tray. For a portable copy, replace only `MouseWithoutBorders.exe`. For an installed copy, run the download from another folder, choose **Install for me** and select the existing installation folder. Keep your preferences and recovery files in place.

You can update one PC at a time. Open **Settings → About** to check for **1.2.7**.
