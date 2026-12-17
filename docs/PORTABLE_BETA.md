# Portable 1.2.0 beta archive

**[1.2.0 is now stable](RELEASE_1.2.0.md).** See [upgrading](RELEASE_1.2.0.md#upgrading) for how to move from a beta to the stable EXE. The original [Beta 5 guide](https://github.com/aeae1/MouseWithoutBorders-Portable/blob/mwb-v1.2.0-beta.5/docs/PORTABLE_BETA.md) and [Beta 5 release](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/tag/mwb-v1.2.0-beta.5) remain available.

## Two-PC regression checklist

These checks are useful for future changes to mouse sharing, network diagnostics or file transfers. The [Windows workflow](../.github/workflows/build.yml) covers encrypted loopback traffic with a 1.1.1 reference. Physical testing also exercises Wi-Fi, displays and device input.

Test the following on two physical PCs, in both directions, using disposable files.

- Start with one 1.1.1 peer. Check switching, typing, scroll, clicks and clipboard. Then run 1.2.0 at both ends and check that absolute movement increases the UDP counters.
- Copy a large file over your usual Wi-Fi. Move in small circles, stop on a target and click. Repeat with automatic UDP off. Compare pointer behavior, queue time and P95.
- Interrupt the connection while holding Shift or dragging a window. Check release, local recovery and reconnection. With the return shortcut enabled on the controller, test Ctrl+Alt+Home during remote control. Disable it, restart and verify the choice persists.
- Copy formatted text and an image, decline a folder offer, then accept a fresh one. Interrupt and resume a folder drag. Compare file hashes and existing files at the destination.
- Drop into two different Explorer folders. Repeat with an existing name and a minimized Explorer window. Check the actual saved name, window reuse, the last received folder in the tray and a click during the countdown. Repeat with automatic opening off.
- Expand a folder, let the countdown finish and use **File Transfers** in Settings. Check that the folder is still expanded and Explorer stays put. Minimize the window and restore it from the tray. Add a clipboard copy and another transfer. Decline **Cancel all** and confirm the transfer continues. Clear the finished items and confirm the new transfer is still listed.
- Check mixed display scales, lock/unlock and sleep/wake, then relaunch MWB and confirm its settings.
