<p align="center">
  <img src="App/ClassicGreen.svg" width="96" alt="">
</p>

<h1 align="center">Mouse Without Borders Portable</h1>

<p align="center">
  Share one mouse and keyboard across up to four Windows PCs.<br>
  Move across a screen edge to switch computers. Your keyboard follows the pointer.
</p>

<p align="center">
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe"><strong>Download MouseWithoutBorders.exe for Windows x64</strong></a><br>
  Stable 1.2.0 · About 54 MB · .NET 10 included<br>
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/tag/mwb-v1.2.0">Release notes</a> ·
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe.sha256">SHA-256</a> ·
  <a href="#upgrading">Upgrade an existing copy</a>
</p>

Copy text and images between PCs, or drag files and folders from one screen to another. This independent fork runs without PowerToys, a separate .NET installation or a Windows service. The EXE includes the clipboard helper. PowerToys telemetry is disabled.

## Connect your PCs

1. **Run the EXE on each PC.** Connect the PCs to the same trusted network. Choose **Run portable here** to keep settings beside the EXE, or **Install for me** for a per-user installation.
2. **Use the same key on every PC.** In **Machine Setup**, select **New Key** on one PC. Check **Show text** and enter the key on the other PCs, matching capitalization.
3. **Arrange your screens.** On each PC, check an empty tile, enter the other computer’s Windows device name, then drag the tiles to match your desk. Repeat for each additional PC. Select **Apply**.
4. **Try switching.** Once the other PC shows **Connected**, move the pointer through the shared screen edge. Try typing and copying a line of text.

<p align="center">
  <img src="docs/images/machine-setup.png" width="760" alt="Machine Setup with a masked key and sample computers arranged in one row">
</p>

<details>
<summary>Portable or installed?</summary>

Both modes use the same EXE. A portable copy stores preferences in `MouseWithoutBorders.prefs.json` beside the EXE. Use a folder your Windows account can write to. Each PC needs its own preferences file, which contains its identity and the shared key.

**Install for me** defaults to `%LOCALAPPDATA%\Programs\Mouse Without Borders`. You can choose a desktop shortcut and enable startup at sign-in. **Settings → Installation** lets you install a configured portable copy later, manage startup or uninstall an installed copy.

<p align="center">
  <img src="docs/images/welcome.png" width="610" alt="First launch offers Run portable here and Install for me">
</p>

</details>

## What’s new in 1.2.0

The self-contained EXE is **39% smaller** than 1.1.1, down from 88.3 MB to 53.8 MB with .NET still included.

### Mouse movement on a busy network

Each connection has its own input queue. Consecutive pointer positions can be combined when a connection falls behind. File transfers give input priority while you’re moving the mouse or typing.

With the default settings on two updated PCs, MWB uses UDP for absolute pointer movement and falls back to TCP if replies stop. **Clicks, drags, scrolling, typing and relative movement stay on TCP.**

Open **Settings → Network** to see the last minute of round-trip times, estimated UDP probe loss and transfer activity. Select **Mini Log** for a separate diagnostic window. See [how to read the graph](docs/RELEASE_1.2.0.md#reading-the-network-tab).

<p align="center">
  <img src="docs/images/network.png" width="760" alt="Network tab with a sample latency graph, UDP statistics and Mini Log">
  <br><sub>Sample readings from the Windows UI tests.</sub>
</p>

**Want a shortcut back to the PC in front of you?** Enable **Return to this PC** in **Other Options** on the PC with your keyboard. Press **Ctrl+Alt+Home** to bring control back. This shortcut is off by default and works independently of the other hotkeys.

### File Transfers

Drag files or whole folders across a screen edge. Drop them over an open Explorer folder or use the receiving folder configured under **Other Options**. The default is the **MouseWithoutBorders** folder on the receiving PC’s Desktop. If a name is already in use, MWB saves a numbered copy.

<p align="center">
  <img src="docs/images/file-transfers.png" width="760" alt="A paused outgoing transfer and a completed incoming file with separate source and receiving folder buttons">
</p>

- **Find a file.** Use **Open folder** beside the saved path. Explorer opens after a successful receipt by default and reuses an existing folder window when possible.
- **Keep the window open.** Click anywhere in File Transfers during the ten-second countdown. You can turn off automatic closing and automatic folder opening separately in **Other Options**.
- **Bring the same window back.** Select **File Transfers** on any Settings tab or in the tray. The last finished list stays in memory until you clear it, dismiss a newer list or exit MWB.
- **Manage a queue.** Expand folders, reorder waiting files, pause, resume or retry. **Clear finished** and **Cancel all** ask first. Clearing the list leaves your files alone.

Clipboard copies use the same window. **Clipboard copy in** identifies a temporary location until you paste. On two updated PCs, copied folders and multi-file selections can enter the queue after confirmation. See the [file transfer and recovery guide](docs/FILE_TRANSFERS.md).

## Upgrading

Finish or cancel transfers and exit MWB from the tray on each PC. [Download the stable EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe).

- For a **portable copy**, replace only `MouseWithoutBorders.exe` in its existing folder. Leave the preferences, transfer recovery files and backups in place.
- For an **installed copy**, run the new EXE from a separate folder, choose **Install for me** and select your existing installation folder.

Open **Settings → About** to confirm **1.2.0**. This tab also has **Help / Project page** and **Check for updates**. Checking contacts GitHub only when you select it. You choose when to download and install the next version.

You can upgrade one PC at a time from 1.1.1 or a 1.2.0 beta. A connection to 1.1.1 uses TCP. Update both ends for UDP, network diagnostics and the full transfer feature set. See the [upgrade and recovery notes](docs/RELEASE_1.2.0.md#upgrading).

## Troubleshooting

| If you see this | Try this |
| --- | --- |
| A PC won’t connect | Check the exact Windows names and shared key on each PC. If name lookup fails, see **IP Mappings**. |
| The pointer lags during a copy | Compare the graph in **Network** with automatic UDP on and off. Busy Wi-Fi can still slow input. |
| A transfer is paused after a restart | Reconnect both PCs and open **File Transfers**. Check the source and destination before choosing **Resume** or **Retry**. |
| File transfers are unavailable | Check **Share Clipboard** and **Allow file transfers** under **Other Options** on both PCs. |

The EXE is unsigned, so Windows may show a SmartScreen prompt. This edition runs on the normal Windows desktop without a Windows service. It cannot control protected UAC prompts or the sign-in screen. Review logs for computer names, addresses and paths before sharing them.

## Project

[Development guide](docs/DEVELOPMENT.md) · [Windows builds](https://github.com/aeae1/MouseWithoutBorders-Portable/actions/workflows/build.yml) · [Project history](docs/README.md) · [Upstream changes](docs/UPSTREAM_SYNC.md) · [AI assistance](docs/AI_ASSISTANCE.md)

[Contributing](CONTRIBUTING.md) · [Security policy](SECURITY.md) · [Code of conduct](CODE_OF_CONDUCT.md)

Derived from Microsoft PowerToys Mouse Without Borders under the [MIT License](LICENSE). Truong Do created Mouse Without Borders. Microsoft and the PowerToys contributors developed the upstream version. [Third-party notices](NOTICE.md) are included. This independent fork is maintained by `aeae1` with assistance from ChatGPT. Microsoft does not endorse or maintain this fork.
