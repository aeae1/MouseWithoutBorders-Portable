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
  Stable 1.2.2 · About 54 MB · .NET 10 included<br>
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/tag/mwb-v1.2.2">Release notes</a> ·
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe.sha256">SHA-256</a> ·
  <a href="#upgrading">Upgrade an existing copy</a>
</p>

Copy text and images between PCs, or drag files and folders from one screen to another. This independent fork runs without PowerToys, a separate .NET installation or a Windows service. The EXE includes the clipboard helper. PowerToys telemetry is disabled.

## File Transfers in 1.2.2

Drag files back to the PC with your mouse, even if you release the button just after crossing the screen edge. Update both PCs to 1.2.2 for the complete fix.

See where each file is going when you’re sending and receiving at the same time. **Blue** shows the folders you’re sending from. **Green** shows where files land on this PC. Each folder has its own Explorer button.

<p align="center">
  <a href="docs/images/file-transfers.png"><img src="docs/images/file-transfers.png" width="760" alt="File Transfers sending a CAD model to LAPTOP and receiving a render from STUDIO. Four folders have separate Open buttons."></a>
  <br><sub>In this example, the Photos folder folds away while the CAD model and render are still moving.</sub>
</p>

- **Drop into a folder.** Drag files or folders across a screen edge and release over Explorer. Elsewhere, MWB uses the receiving PC’s default folder, initially <code>Desktop&#92;MouseWithoutBorders</code>. Name collisions get a numbered copy.
- **Find the copy.** Click **Open folder** beside the saved path. By default, MWB opens each successful destination and brings its existing Explorer window forward when Windows allows.
- **Open a finished file.** Select **Open** on the file’s row to open the received copy or the original on the sending PC. Programs, shortcuts, scripts and unrecognized formats are selected in Explorer.
- **Clear one item.** Select **Clear** on a finished file or folder to remove just that entry from the list. Your files stay on disk.
- **Manage the queue.** Pause, resume, reorder waiting files or retry a failed item. Click a completed folder’s arrow to see its contents again.

Click anywhere during the ten-second countdown to keep the window open. **File Transfers** in Settings or the tray reopens the same window and its last finished list. **Clear finished** asks before removing all finished entries from the list. Automatic folder opening and automatic closing have separate switches under **Other Options**.

Copying a folder or several files gives the receiver a choice before adding them to the queue. A single clipboard file uses a temporary folder until you paste it. If you copy something else while waiting, **Copy again** puts the saved file back on the clipboard when you choose.

[Transfer controls and recovery](docs/FILE_TRANSFERS.md) · [What changed in 1.2.2](docs/RELEASE_1.2.2.md)

## Connect your PCs

1. **Run the EXE on each PC.** Connect the PCs to the same trusted network. Choose **Run portable here** to keep settings beside the EXE, or **Install for me** for a per-user installation.
2. **Use the same key on every PC.** In **Machine Setup**, select **New Key** on one PC. Check **Show text** and enter the key on the other PCs, matching capitalization.
3. **Arrange your screens.** On each PC, check an empty tile, enter the other computer’s Windows device name, then drag the tiles to match your desk. Repeat for each additional PC. Select **Apply**.
4. **Try switching.** Once the other PC shows **Connected**, move the pointer through the shared screen edge. Try typing and copying a line of text.

<p align="center">
  <img src="docs/images/machine-setup.png" width="730" alt="Machine Setup with a masked key and sample computers arranged in one row">
</p>

<details>
<summary>Portable or installed?</summary>

Both modes use the same EXE. A portable copy stores preferences in `MouseWithoutBorders.prefs.json` beside the EXE. Use a folder your Windows account can write to. Each PC needs its own preferences file, which contains its identity and the shared key.

**Install for me** defaults to `%LOCALAPPDATA%\Programs\Mouse Without Borders`. You can choose a desktop shortcut and enable startup at sign-in. **Settings → Installation** lets you install a configured portable copy later, manage startup or uninstall an installed copy.

<p align="center">
  <img src="docs/images/welcome.png" width="610" alt="First launch offers Run portable here and Install for me">
</p>

</details>

## Mouse movement on a busy network

Each connection has its own input queue. While you control another PC, MWB paces file traffic for each destination and keeps a shared limit across transfers. Consecutive pointer positions can be combined when a connection falls behind. File transfers give input priority while you’re moving the mouse or typing.

With the default settings on two updated PCs, MWB uses UDP for absolute pointer movement and falls back to TCP if replies stop. **Clicks, drags, scrolling, typing and relative movement stay on TCP.**

Open **Settings → Network** to see the last minute of round-trip times, recent queue peaks, TCP fallbacks, estimated UDP probe loss and file traffic. Select **Mini Log** for a separate diagnostic window. See [how to read the graph](docs/RELEASE_1.2.1.md#reading-the-network-tab).

<p align="center">
  <img src="docs/images/network.png" width="730" alt="Network tab with a sample latency graph, UDP statistics and Mini Log">
  <br><sub>Sample readings from the Windows UI tests.</sub>
</p>

**Want a shortcut back to the PC in front of you?** Enable **Return to this PC** in **Other Options** on the PC with your keyboard. Press **Ctrl+Alt+Home** to bring control back. This shortcut is off by default and works independently of the other hotkeys.

## Upgrading

Finish or cancel transfers and exit MWB from the tray on each PC. [Download the stable EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe).

- For a **portable copy**, replace only `MouseWithoutBorders.exe` in its existing folder. Leave the preferences, transfer recovery files and backups in place.
- For an **installed copy**, run the new EXE from a separate folder, choose **Install for me** and select your existing installation folder.

Open **Settings → About** to confirm **1.2.2**. This tab also has **Help / Project page** and **Check for updates**. Checking contacts GitHub only when you select it. You choose when to download and install the next version.

You can upgrade one PC at a time from 1.1.1, 1.2.0 or 1.2.1. A connection to 1.1.1 uses TCP. For the drag fix, update the PC holding the files first, then the PC with your mouse. See the [upgrade and recovery notes](docs/RELEASE_1.2.2.md#upgrading).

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
