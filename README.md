<p align="center">
  <img src="docs/images/app-icon.png" width="112" alt="Mouse Without Borders pine and lime arrows">
</p>

<h1 align="center">Mouse Without Borders Portable</h1>

<p align="center">
  Share one mouse and keyboard across up to four Windows PCs.<br>
  Move across a screen edge to switch computers. Your keyboard follows the pointer.
</p>

<p align="center">
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe"><strong>Download MouseWithoutBorders.exe for Windows x64</strong></a><br>
  Version 1.4.9 · One EXE · .NET 10 included<br>
  <a href="#getting-started">Setup</a> ·
  <a href="#everyday-use">Everyday use</a> ·
  <a href="#updating">Updating</a> ·
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest">Release notes</a> ·
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe.sha256">SHA-256</a>
</p>

<p align="center">
  <a href="docs/images/machine-setup.png"><img src="docs/images/machine-setup.png" width="730" alt="Machine Setup with a desktop on the left and two connected PCs to its right"></a>
  <br><sub>Pair your PCs and arrange the screens once. The layout updates across the group.</sub>
</p>

Copy a link on your desktop, slide the pointer over to your laptop, and paste it. Drag a folder back the same way. Each PC keeps its own screen and apps.

## Experimental Edge Lab · 1.5.0-rc.3

The links above point to stable 1.4.9. The experimental build is available for testing through the [Windows build workflow](https://github.com/aeae1/MouseWithoutBorders-Portable/actions/workflows/build.yml?query=branch%3Arelease%2F1.5.0-rc.3). Exit MWB before switching versions. Keep the experimental EXE in another folder with a copy of that PC’s own preferences.

Open **Settings → Edge Lab**. Each launch starts on **E · Gradual strong** with a 1,510 px target, 10 ms minimum push and 58 ms idle reset. Sliders and number fields take effect immediately and keep separate values per preset for this session. Reset restores only the selected preset.

Choose **Edge effects…** to try 12 live swatches. **Mist**, **Bloom**, **Beam** and **Aura** grow with pressure without a bar or markers. By default, the lime Glow starts to appear 120 px before you reach a connected edge. Set **Approach** to 0 to turn off the early glow or try up to 500 px. Approaching an edge contributes no push distance or time and creates no attempts.

Glow starts at 148 px long and 120 px deep, with 100% opacity and speed, a 139 ms fade, push accent and arrival enabled, and exit flash off. The fill follows your actual progress toward the crossing threshold. Push accent brightens the effect with movement speed. A hard flick can brighten it without filling it. Try either the automatic preview or scrub the pressure slider on any of the four sides. The preview never switches PCs.

Run this build on both PCs. Each screen uses its own style, color, speed, size and fade. A switch can light up both the exit and the arrival. When a different PC is processing the mouse, MWB sends optional visual updates over the existing connection. Slow links can drop visual frames. No changes to pairing, cursor parking, or the gesture thresholds you set.

Push distance ranges from 1 to 4,000 px. Above 400 px the slider moves in 10 px steps. Type a value for single-pixel adjustments. Idle reset ranges from 1 to 500 ms. A gap longer than your selected interval clears the push, so try a higher value if the history keeps showing **Timed out**.

| Preset | What to try |
| --- | --- |
| Original | Select None, Light or Firm in Options for the 1.4.9 behavior. |
| A | Push 100 pixels beyond the edge. A fast movement can cross immediately after contact. |
| B | Push for at least 150 ms and travel 120 pixels. Earlier movement counts in full. |
| C, D, E | Keep pushing for at least 60, 120 or 10 ms respectively. E requires much more outward travel. A fast initial burst cannot supply all the pressure. |
| F | Touch the edge, retreat 12 pixels and hit the same edge again within 300 ms. |
| G | Keep pushing for one second. Use this to check whether resistance is active. |
| H | Compare a SkyGlide-style cap on progress based on total elapsed time, 80 px over 180 ms with a 300 ms reset. |

Start with G, then compare D and H. Resting at an edge never completes a push. Try diagonal movement, a quick trip back and a file drag. Relative movement uses the other PC’s preset on the way back. Keep presets alike on both PCs for that test.

The meter shows the last eligible edge attempt on this PC. Travel is the raw outward distance, or inward retreat for F. The percentage shows how far that movement progressed toward crossing. A pass means the resistance check permitted a switch. Freeze pauses the display while measurement continues. Copy results copies up to 32 attempts without names or keys. Clipboard sharing may send the report to paired PCs.

## Getting started

### Choose how to run it

[Download the EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest/download/MouseWithoutBorders.exe) on each PC and connect them to the same trusted network. You don’t need to install PowerToys or .NET separately.

When you first open the EXE, you’ll see two choices.

<p align="center">
  <a href="docs/images/welcome.png"><img src="docs/images/welcome.png" width="656" alt="First launch with Run portable here and Install for me, an install location, and optional sign-in and desktop shortcuts"></a>
</p>

| Choose | What happens |
| --- | --- |
| **Run portable here** | Runs from the current folder and saves settings beside the EXE. Pick a folder you can write to. You can skip the install options. |
| **Install for me** | Copies the app into the folder you choose and adds it to your Windows Start menu. You can add a desktop shortcut and have it start when you sign in. |

You can run it portably on one PC and install it on another. Each PC remembers its choice.

<details>
<summary>Can I install my portable copy later?</summary>

Yes. Open **Settings → Installation → Install for me**. Your security key, computer layout, and preferences move with you.

<p align="center">
  <a href="docs/images/portable-install.png"><img src="docs/images/portable-install.png" width="656" alt="Installing an existing portable copy while keeping its settings"></a>
</p>

The default install folder is `%LOCALAPPDATA%\Programs\Mouse Without Borders`. Once installed, use **Settings → Installation** to change **Start with Windows** or uninstall the app.

</details>

### Connect your PCs

1. **Open Machine Setup.** On each PC, right-click the Mouse Without Borders icon near the Windows clock and choose **Settings**.
2. **Make one PC discoverable.** Choose **Make this PC discoverable**. You have two minutes to find it from the other PC.
3. **Pair from the other PC.** Click **Find PCs**, then **Connect** beside the right computer. If all six digits match, click **Numbers match** on both screens. MWB shares the key automatically.
4. **Match your desk.** The solid green name bar identifies this PC. Drag the tiles into position on either PC and click **Apply** once. Repeat the pairing step to add more PCs, up to four in total.

**Already have the key?** Enter the other PC’s Windows name and saved key under **Manual setup**, then click **Apply**. You can change the shared key later with **Apply**.

**Combining two groups?** When each group has two PCs, put all four online and make sure the saved keys match. Make one PC discoverable in the first group. In the second group, click **Find PCs → Connect**. The first group keeps its layout and the two joining PCs fill its empty slots. Groups stay separate until someone connects.

**Need room?** Offline PCs still count toward the four-PC limit. Choose **Remove** and **Apply** to free a slot. The removed PC can join again with the key. To revoke the old key, check **Also change key** before applying and keep the remaining PCs online. To move a single PC out of a group, use **Leave group** on that PC.

Once you see **Connected**, move the pointer through the shared edge. Move it back through the same edge to return.

If MWB can’t find a PC by name, you can [enter its local IP address](docs/RELEASE_1.2.7.md#adding-a-mapping) in **Settings → IP Mappings**.

## Everyday use

- **Switch and type.** Move to the other screen, click in a document, and start typing. You can start from either PC.
- **Copy and paste.** Copy text or take a screenshot, move to the other PC, and press **Ctrl+V**.
- **Jump back home.** If you’d like a shortcut, enable **Return to this PC** in **Settings → Options**. Press **Ctrl+Alt+Home** on that keyboard to bring control back.

### Adjusting screen edges and shortcuts

Open **Settings → Options** on the PC you want to adjust. A filled gray circle means the option is on by default. A hollow circle means off. Hover over a setting for its default and a short explanation. The checkbox shows your current choice.

- **Switch at edges** lets you switch freely, require Ctrl or Shift, or turn edge switching off.
- **Edge resistance** starts at **None**. With **Light push** or **Firm push**, reach the edge and keep moving outward. Waiting or sliding along the edge does not switch PCs. In relative mouse mode the receiving PC uses its own edge resistance.
- **Stay on this PC in full-screen apps** is on by default. Clear it to allow an edge switch during a full-screen app or presentation.
- **Keyboard shortcuts** opens the assignments. **Return to this PC** works independently, even when the other shortcuts are disabled.

### Copying text between PCs

With 1.2.8 or later on both PCs, MWB asks the other PC to clear its clipboard as soon as it detects a new text copy. If you paste while the clipboard is empty, wait a moment and press **Ctrl+V** again. An early paste won’t run automatically later.

MWB shares up to 8 million text characters, with room for formatting. If the copy exceeds the [limits](docs/RELEASE_1.2.8.md#text-limits), the original stays on the sending PC and the receiving clipboard stays empty after it clears. Use drag and drop to send a large document as a file.

### Check which PCs are connected

Look for the two arrows by the Windows clock. Hover to see which PCs are online.

| Tray icon | Connection |
| :---: | --- |
| <img src="docs/images/tray-idle.png" width="24" alt="Solid green arrows"> | **Solid green** means no other PC is connected. |
| <img src="docs/images/tray-live.png" width="24" alt="Lime arrows with green edges"> | **Lime** means at least one other PC is connected. |

When the last connection drops, the icon waits three seconds before changing color. A quick reconnect won’t make it flicker, and you can use your local mouse and keyboard right away.

MWB runs quietly by default. Open **Settings → Network** to see which PCs connected or disconnected and when. For occasional Windows alerts, turn on **Show background notifications** under **Options**.

Right-click the tray icon for **Settings**, **File Transfers**, **About**, or **Exit**. After you receive files, **Open last received folder** takes you straight to them.

### File transfers

Drag a file or folder across the screen edge and drop it into an open File Explorer folder. Drop it elsewhere to use the receiving PC’s default folder, initially `Desktop\MouseWithoutBorders`. The original stays where it was.

Files you copy in Explorer stay on that PC, even when you move the pointer to another screen. For example, you can paste a screenshot across PCs. To send a saved PNG, drag it over.

<p align="center">
  <a href="docs/images/file-transfers.png"><img src="docs/images/file-transfers.png" width="760" alt="File Transfers showing outgoing and incoming folders, progress, Open and Clear actions on completed files, and Undo clear"></a>
  <br><sub>Blue shows where you’re sending from. Green shows where incoming files are saved.</sub>
</p>

Choose **Open** to view a finished file or **Open folder** to find it in Explorer. For programs, scripts, shortcuts and unfamiliar file types, **Open** selects the file in Explorer.

**Clear** removes a finished file or folder from the list. **Clear finished** tidies up the whole list after you confirm. Click **Undo clear** once for each action you want to reverse, even if you cleared the whole list. Your files stay on disk.

Click anywhere during the countdown to keep the window open, or choose **File Transfers** in Settings to bring it back. If you restart MWB with unfinished transfers, open that same window and choose **Resume** when you’re ready.

MWB can send the next part of a file while the other PC checks and saves the previous one. It adjusts the speed while you use the remote mouse or keyboard. [How file transfers work](docs/RELEASE_1.3.0.md#transfer-speed)

**Pause** keeps the unfinished copy so you can resume. **Cancel** removes the unfinished copy and leaves completed files in place. If a drive is offline or another app has the file open, MWB shows **Cleanup pending** and retries.

Pick a different receiving folder in **Settings → Options**. See the [file transfer guide](docs/FILE_TRANSFERS.md) for pausing, resuming, and recovering interrupted copies.

<details>
<summary>Curious about your connection?</summary>

Open **Settings → Network** to compare response times over the last minute. Each connected PC has its own color. Click a row to highlight that PC’s line, then click the same row again to clear the highlight.

<p align="center">
  <a href="docs/images/network.png"><img src="docs/images/network.png" width="730" alt="One shared round-trip graph, a row of readings for each PC and recent connections"></a>
</p>

**Mini Log** has connection errors and detailed readings. You’ll find **Use UDP for pointer movement** in **Settings → Options**. [How to read the Network tab](docs/RELEASE_1.2.6.md#reading-the-network-tab)

To [measure file transfer speed and input latency](docs/RELEASE_1.2.9.md#transfer-tests), open **Mini Log → Test transfers…** on both PCs and start **Quick test** on one. This optional test can temporarily use most of your network bandwidth.

To [test clipboard sharing](docs/RELEASE_1.2.8.md#clipboard-tests), open **Mini Log → Test clipboard…** on both PCs. Choose **Quick test** on just one. Tests replace both clipboards with generated samples.

</details>

## Updating

Check **Settings → About → Check for updates** or visit [GitHub Releases](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest). Finish any transfers, then right-click the tray icon and choose **Exit**.

- For a **portable copy**, replace only `MouseWithoutBorders.exe` in its existing folder.
- For an **installed copy**, run the new EXE from a different folder, choose **Install for me**, and select the existing installation folder.

**Update all PCs together.** Replace the EXE on every PC, especially if you tried the compact setup preview. Back up each PC’s own preferences first. [How to keep your group when upgrading](docs/RELEASE_1.4.0.md#upgrading). [Where to find temporary copies from earlier versions](docs/RELEASE_1.2.5.md#old-clipboard-copies).

Leave each PC’s `MouseWithoutBorders.prefs.json` and recovery files in place. The preferences contain that PC’s identity and shared key.

## About this project

This independent fork of Microsoft PowerToys Mouse Without Borders runs on the normal Windows desktop without a Windows service. Protected UAC prompts and the Windows sign-in screen are outside its control. The EXE is unsigned, so Windows may show a SmartScreen prompt.

Truong Do created Mouse Without Borders. Microsoft and the PowerToys contributors developed the upstream version. This fork is maintained by `aeae1` with assistance from ChatGPT. Microsoft does not endorse or maintain this fork.

[Project history](docs/README.md) · [Development](docs/DEVELOPMENT.md) · [Windows builds](https://github.com/aeae1/MouseWithoutBorders-Portable/actions/workflows/build.yml) · [Upstream changes](docs/UPSTREAM_SYNC.md) · [AI assistance](docs/AI_ASSISTANCE.md)

[Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Code of conduct](CODE_OF_CONDUCT.md) · [MIT license](LICENSE) · [Third-party notices](NOTICE.md)
