# Testing Mouse Without Borders Lite

This beta changes how the app sends input and packages the Windows runtime. Keep the working Portable copy for rollback. See the [setup guide](../README.md) for the runtime and migration steps.

## What the automated checks cover

The [Windows workflow](../.github/workflows/lite.yml) builds Release x64 on Windows and builds a second, unmodified copy from the [Portable 1.1.1 source](https://github.com/aeae1/MouseWithoutBorders-Portable/commit/e9feba6da37b35a763a638a7e071c7189180cc14). The reference runs only in the compatibility tests. Locally, set `MWB_COMPAT_DLL` to the reference assembly with its dependencies alongside it to run the same test.

- **Mixed versions.** [PortableWireTests](../MouseWithoutBorders.UnitTests/Core/PortableWireTests.cs) exercises real encrypted TCP streams in both directions on Windows loopback. It checks packet bytes, an optional resume field, and a stalled sender with 5,000 moves followed by a click, drag and release. It bypasses global hooks, discovery and desktop injection.
- **Poor connections.** [LiteNetworkTests](../MouseWithoutBorders.UnitTests/Core/LiteNetworkTests.cs) checks position coalescing, relative deltas, ordering boundaries, sequence wrap, held input, stale and altered datagrams, real UDP loopback and loss of a peer.
- **Data and installation.** Tests cover interrupted transfers, names that already exist, folder recovery, settings backups, clipboard bursts and keeping installed versions separate. The packaged executable must open its Lite welcome window.
- **Scope.** Automated checks do not measure real Wi-Fi latency. A successful build does not establish full desktop compatibility.

## Two-PC checklist before promotion

Start with disposable files and no pending transfers. Test each direction. Keep the settings and log files out of screenshots unless you have reviewed them for private data.

| Scenario | What to verify |
| --- | --- |
| Lite on A, 1.1.1 on B | Both see the correct computer names. Cross edges in both directions, type punctuation and shortcuts, scroll, drag a window and return locally. Network shows TCP. |
| Both on Lite | Check that timing appears. Turn on UDP on one PC, then both. Expect TCP until both agree, followed by rising UDP counters during absolute movement. |
| Degraded Wi-Fi | Copy a large file while drawing small circles and clicking precise targets. Compare the same task on TCP and UDP. Record jitter, queue time and traffic. Stop movement and check that the pointer settles at the intended position. |
| Loss and recovery | Turn UDP off at one end during motion. Verify TCP takes over. Interrupt the network with Shift or a button held. Confirm local control returns, no button remains pressed, and reconnect works without stale input. |
| Displays and power | Check unequal display scales, stacked monitors and relative movement. Test lock/unlock and sleep/wake after returning to the normal desktop. |
| Clipboard | Try quick consecutive copies, mixed case, formatted text, a screenshot and a large image. Copy files and a folder between Lite PCs, decline the first offer, then accept a new one. Check that disabling sharing stops new copies. |
| File queue | Drag a nested folder with empty directories and duplicate names. Pause, disconnect, retry, then compare file hashes. Check that existing destination files remain intact. |
| Rollback | Exit Lite and relaunch 1.1.1 from its original folder. Verify its key, layout, shortcuts and startup choice. |

## Transport details

An authenticated TCP stream remains the source of connection state. Each stream has a bounded sender, and only one stream per peer carries outgoing input at a time. The receiver shares its duplicate window and held input across connections from the same peer. Consecutive absolute moves can replace one another. Relative moves are combined only when the resulting displacement fits the limit. A button, wheel or key preserves the ordering boundary.

Lite peers exchange timing probes using a message type that 1.1.1 ignores. With UDP enabled on both sides, encrypted TCP carries the temporary ports. Directional AES-GCM keys use material from both encrypted streams. A datagram can carry a probe, reply or absolute position. Replay checks and a TCP sequence number reject duplicate positions and late motion from before a click. Lite also sends reliable position updates during motion, after it stops and before input transitions. If probe replies stop for about a second, motion goes back to TCP.

Large copies use the clipboard connection. File writers pace their output while remote input is active. New outgoing work can use up to four workers when idle and one while busy. Existing transfers continue at the adjusted pace. Resume progress messages require support at both ends.
