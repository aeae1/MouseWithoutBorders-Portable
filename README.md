<p align="center">
  <img src="docs/images/app-icon.png" width="112" alt="Mouse Without Borders pine and lime arrows">
</p>

<h1 align="center">Mouse Without Borders Portable</h1>

<p align="center">
  Share one mouse and keyboard across up to four Windows PCs.<br>
  Move across a screen edge to switch computers. Your keyboard follows the pointer.
</p>

<p align="center">
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.5.6-rc.1/MouseWithoutBorders.exe"><strong>Download MouseWithoutBorders.exe for Windows x64</strong></a><br>
  Experimental 1.5.6-rc.1 · One EXE · .NET 10 included<br>
  <a href="#getting-started">Setup</a> ·
  <a href="#everyday-use">Everyday use</a> ·
  <a href="#screen-edges">Screen Edges</a> ·
  <a href="#updating">Updating</a> ·
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/tag/mwb-v1.5.6-rc.1">Release notes</a> ·
  <a href="https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.5.6-rc.1/MouseWithoutBorders.exe.sha256">SHA-256</a>
</p>

<p align="center">
  <a href="docs/images/machine-setup.png"><img src="docs/images/machine-setup.png" width="730" alt="Machine Setup with a desktop on the left and two connected PCs to its right"></a>
  <br><sub>Pair your PCs and arrange the screens once. The layout updates across the group.</sub>
</p>

Copy a link on your desktop, slide the pointer over to your laptop, and paste it. Drag a folder back the same way. Each PC keeps its own screen and apps.

## Drag Lab · experimental

Run this build on both PCs. Finish transfers and exit the previous version first. Keep each PC’s own preferences file and a copy of the [stable EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/latest) for switching back.

Open **Settings → Drag Lab** (or **Lab** on narrow displays) on the PC that holds the files. Each choice takes effect on the next drag from that PC and resets when you exit. For comparable results, start on the PC with your physical mouse and drag to its neighbor.

| Test | What changes |
| --- | --- |
| A · Original | Fetch the normal preview over a new connection. Start with both sliders at zero. |
| B · Generic preview | Skip the request. Show the generic file card with its cancel hint. |
| C · Compact preview | Send the name or a few file types and the item count over the existing encrypted connection. |
| D · TCP pointer | Use TCP for pointer movement during the drag. Keep the normal preview. |
| E · No preview | Fetch details as usual and hide the card. Right-click still cancels. |

In A, D and E, **Extra data** adds up to 4,096 KiB of dummy bytes to the preview response. **Delay** holds the details for up to 2,000 ms after the response arrives. Try one at a time. Neither slider changes file contents. B and C bypass both controls.

Move in circles for a few seconds after crossing. Right-click to cancel before releasing the left button. A normal release can start a real transfer. Use **Copy selected** on each PC to compare the same offer number. The largest movement gap includes any pause you make. Reports are local and omit filenames, paths and pointer coordinates.

## Getting started

### Choose how to run it

[Download the EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.5.6-rc.1/MouseWithoutBorders.exe) on each PC and connect them to the same trusted network. You don’t need to install PowerToys or .NET separately.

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
- **Crossing by accident?** Try [Light resistance and the edge glow](#screen-edges). You can reach a scroll bar without sliding onto the next PC.
- **Copy and paste.** Copy text or take a screenshot, move to the other PC, and press **Ctrl+V**.
- **Jump back home.** If you’d like a shortcut, enable **Return to this PC** in **Settings → General**. Press **Ctrl+Alt+Home** on that keyboard to bring control back.

### Adjusting screen edges and shortcuts

Open **Settings → Screen Edges** for the group or **Settings → General** for this PC. A filled gray circle means the option is on by default. A hollow circle means off. Hover over a setting for its default and a short explanation. The checkbox shows your current choice.

- **Switch at edges** offers **Always**, **Hold Ctrl** and **Hold Shift**. Choose a modifier to keep sharing the clipboard and files while preventing accidental crossings.
- **Wrap around the layout** connects opposite ends. **Block switching near corners** keeps window buttons and scroll bars easier to reach.
- To stop sharing completely, finish any file transfers, then right-click the MWB tray icon and choose **Exit**.
- **Stay on this PC in full-screen apps** is on by default. Clear it to allow an edge switch during a full-screen app or presentation.
- **Keyboard shortcuts** opens the assignments. **Return to this PC** works independently, even when the other shortcuts are disabled.

### Copying text between PCs

With 1.2.8 or later on both PCs, MWB asks the other PC to clear its clipboard as soon as it detects a new text copy. If you paste while the clipboard is empty, wait a moment and press **Ctrl+V** again. An early paste won’t run automatically later.

MWB shares up to 8 million text characters, with room for formatting. If the copy exceeds the [limits](docs/RELEASE_1.2.8.md#text-limits), the original stays on the sending PC and the receiving clipboard stays empty after it clears. Use drag and drop to send a large document as a file.

### Check which PCs are connected

Hover over the two arrows by the Windows clock. The tooltip shows the same layout as **Machine Setup**. **This PC** is highlighted, and the other tiles show which PCs are online.

| Tray icon | Connection |
| :---: | --- |
| <img src="docs/images/tray-idle.png" width="24" alt="Solid green arrows"> | **Solid green** means no other PC is connected. |
| <img src="docs/images/tray-live.png" width="24" alt="Lime arrows with green edges"> | **Lime** means at least one other PC is connected. |

During a transfer, a blue badge appears on the arrows. Hover to see progress above the PC tiles, including the direction, data left, speed and estimated time. A red exclamation mark means a transfer failed. Open **File Transfers** to review it.

When the last connection drops, the icon waits three seconds before changing color. A quick reconnect won’t make it flicker, and you can use your local mouse and keyboard right away.

MWB runs quietly by default. Open **Settings → Network** to see which PCs connected or disconnected and when. For occasional Windows alerts, turn on **Show background notifications** under **General**.

Right-click the tray icon for **Settings**, **File Transfers**, **About**, or **Exit**. After you receive files, **Open last received folder** takes you straight to them.

### File transfers

Drag a file or folder across the screen edge and drop it into an open File Explorer folder. Drop it elsewhere to use the receiving PC’s default folder, initially `Desktop\MouseWithoutBorders`. The original stays where it was.

On the other PC, the preview shows Windows icons and the name or number of items you’re copying. **Right-click to cancel** while you’re still holding the left mouse button. File contents start moving only after you drop. The preview uses the receiving PC’s file-type icons, so they may look different from the ones on the sending PC.

Files you copy in Explorer stay on that PC, even when you move the pointer to another screen. For example, you can paste a screenshot across PCs. To send a saved PNG, drag it over.

<p align="center">
  <a href="docs/images/file-transfers.png"><img src="docs/images/file-transfers.png" width="760" alt="File Transfers showing outgoing and incoming folders, progress, Open and Clear actions on completed files, and Undo clear"></a>
  <br><sub>Blue shows where you’re sending from. Green shows where incoming files are saved.</sub>
</p>

Choose **Open** to view a finished file or **Open folder** to find it in Explorer. For programs, scripts, shortcuts and unfamiliar file types, **Open** selects the file in Explorer.

**Clear** removes a finished file or folder from the list. **Clear finished** tidies up the whole list after you confirm. Click **Undo clear** once for each action you want to reverse, even if you cleared the whole list. Your files stay on disk.

In Settings, the **File Transfers** button pulses blue during transfers. The line below the label shows the combined speed and the estimated time until the last active file finishes. It excludes queued files. Paused transfers stay visible in the tooltip. If you’ve turned off animations in Windows or use high contrast, the button stays still.

Close **File Transfers** with **X** or **Alt+F4** to keep working. Transfers continue in the background. Open **File Transfers** from the tray menu or Settings to see progress, pause or cancel. A new drop opens the window again. If **Open folder after receiving files** is enabled, File Explorer still opens the destination after a successful transfer.

Click anywhere during the countdown to keep the window open. **Exit** in the tray menu stops MWB. If you restart with unfinished transfers, open **File Transfers** and choose **Resume** for paused items.

MWB can send the next part of a file while the other PC checks and saves the previous one. It adjusts the speed while you use the remote mouse or keyboard. [How file transfers work](docs/RELEASE_1.3.0.md#transfer-speed)

**Pause** keeps the unfinished copy so you can resume. **Cancel** removes the unfinished copy and leaves completed files in place. If a drive is offline or another app has the file open, MWB shows **Cleanup pending** and retries.

Pick a different receiving folder in **Settings → General**. See the [file transfer guide](docs/FILE_TRANSFERS.md) for pausing, resuming, and recovering interrupted copies.

<details>
<summary>Curious about your connection?</summary>

Open **Settings → Network** to compare response times over the last minute. Each connected PC has its own color. Click a row to highlight that PC’s line, then click the same row again to clear the highlight.

<p align="center">
  <a href="docs/images/network.png"><img src="docs/images/network.png" width="730" alt="One shared round-trip graph, a row of readings for each PC and recent connections"></a>
</p>

**Mini Log** has connection errors and detailed readings. If dragging feels choppy, check the log on both PCs right after the drag. The sending PC records how long Explorer took to identify the selection. The receiving PC records how long it took to move and draw the preview. You’ll find **Use UDP for pointer movement** in **Settings → General**. [How to read the Network tab](docs/RELEASE_1.2.6.md#reading-the-network-tab)

To [measure file transfer speed and input latency](docs/RELEASE_1.2.9.md#transfer-tests), open **Mini Log → Test transfers…** on both PCs and start **Quick test** on one. This optional test can temporarily use most of your network bandwidth.

To [test clipboard sharing](docs/RELEASE_1.2.8.md#clipboard-tests), open **Mini Log → Test clipboard…** on both PCs. Choose **Quick test** on just one. Tests replace both clipboards with generated samples.

</details>

## Screen Edges

New installs use **None** with the glow off. The pointer crosses as soon as it reaches a connected edge. If you sometimes overshoot a scroll bar or a window border, open **Settings → Screen Edges** and try **Light**.

<p align="center">
  <a href="docs/images/screen-edges.png"><img src="docs/images/screen-edges.png" width="730" alt="Screen Edges with Always selected, Light resistance and a jade glow enabled"></a>
</p>

With **Hold Ctrl** or **Hold Shift**, hold the selected key on the keyboard you're using. When the glow is enabled, pressing or releasing that key near a shared edge shows or hides the glow, even if the pointer is resting on another PC. Either side of the keyboard works.

### Try a push

1. Move toward the next PC. A soft glow appears near the shared edge, even before the pointer touches it.
2. Stop at the edge. The pointer stays put and the glow stays visible. You can move along the edge without building pressure.
3. Keep moving the mouse **toward the next PC**. The glow expands as you push, then the pointer crosses. The same gesture works while dragging a file.

Waiting alone won’t switch PCs. When the pointer rests, the glow holds its last frame until something changes.

**Adjust the feel.** If you still cross by accident, increase the distance from **Light** (700 input pixels) to **Medium** (1,300) or **Strong** (2,000). All three use a 10 ms minimum push and reset after 50 ms of inactivity.

**Adjust the glow.** Choosing a strength from **None** turns on the glow. Pick a preset or **Custom…** for a color that stands out on your desktop.

- To keep **resistance only**, clear **Show a glow near the edge**. Changing strengths remembers that choice.
- To keep **the glow only**, select **None** first, then turn the glow back on.

### Sharing settings

Use the same build on each PC. New members adopt the group’s settings. The switching mode, wrap, corner blocking, resistance, glow and color sync automatically. The newest edit to each setting wins, including offline changes. Keep the PCs’ clocks accurate. **General** settings and keyboard shortcuts stay local.

The former **Off** switching mode becomes **Always** on upgrade. The old toggle shortcut no longer disables switching. When upgrading from 1.4.9, Light push becomes Light and Firm push becomes Strong.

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
