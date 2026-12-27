# Mouse Without Borders Portable 1.2.9

[Download the Windows x64 EXE](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.9/MouseWithoutBorders.exe) · [SHA-256](https://github.com/aeae1/MouseWithoutBorders-Portable/releases/download/mwb-v1.2.9/MouseWithoutBorders.exe.sha256)

## Transfer speed

Drag files and folders across the screen edge as usual. MWB now adjusts how quickly it sends file data while you use the remote mouse or keyboard. There is no setting to configure.

- On a healthy connection, the sender starts with a target of 8 MiB/s during active input. It raises the target gradually when round trips stay short.
- Persistent delay, missed replies on an active UDP path or queued input bring the target down. A large delay can halve the target in one step. A blocked UDP path still allows the sender to use TCP feedback.
- While input is active, simultaneous sends share a ceiling of about 15.6 MiB/s. After about 650 ms without shared input, MWB stops imposing this pacing. Actual throughput still depends on both PCs, the disks and the network.
- Windows high-resolution timers help avoid oversleeping between writes. MWB falls back to ordinary waits if these timers are unavailable.

The sender reuses normal connection measurements. It does not run a speed test during your transfer. File verification, [pause and resume](FILE_TRANSFERS.md), and [clipboard behavior](RELEASE_1.2.8.md) remain unchanged. A Wi-Fi handoff or network outage can still cause a pause.

## Transfer tests

1. Connect just two PCs running 1.2.9 with two-way clipboard and file sharing enabled. Finish normal transfers first.
2. On both PCs, open **Settings → Network → Mini Log → Test transfers…**.
3. Start **Quick test** on one PC. It runs both directions. Use **Stop** on either PC to end the test.
4. Use **Copy results** for a text report or **Export CSV** for the individual measurements. Review adapter details before sharing the report.

Quick takes about 2–3 minutes and can move up to 2 GiB. Full repeats comparisons, takes about 9–13 minutes and can move up to 12 GiB. Both can temporarily saturate a network. The tests generate data in memory. The disk test uses temporary storage that Windows deletes when the file closes. No test folders appear in your destination and the runs do not change settings.

The tests compare strategies under controlled conditions. The 1.2.8 row models the previous behavior. Balanced and Latency use frequent test probes. The everyday 1.2.9 sender uses the normal, less frequent connection readings, so none of these rows predicts an exact file speed. The Live stage needs real remote input. Other stages can run unattended.

Compare the **MiB/s** column with **TCP p95** and **UDP p95**. A p95 of 25 ms means 95% of measured round trips finished in 25 ms or less. These readings include time spent waiting in queues. They cannot measure display delay. If the idle baseline fails, check for an interruption or Wi-Fi roam and repeat the comparison when the connection settles.

## Upgrading

Finish transfers, then choose **Exit** from the tray on each PC. For portable use, replace only MouseWithoutBorders.exe. For a per-user installation, start the download from a different folder and choose **Install for me** with the existing installation folder. Keep preferences and recovery files in place.

Restart MWB and confirm **1.2.9** in **Settings → About**. The sending PC controls file pacing, so update both PCs for both directions and the test window. The EXE is unsigned and Windows may show a SmartScreen warning.
