# Mouse Without Borders Portable 1.4.0

## Upgrading

Update **every PC in the group**. Older unfinished transfers have no saved device identity. Cancel any that remain and start them again after upgrading. Version 1.4.0 uses a group credential for mouse, keyboard, clipboard and file connections. It cannot connect to 1.3.0.

1. Finish transfers, exit MWB from the tray on each PC and keep a backup of that PC’s preferences.
2. Replace the portable EXE in place, or use **Install for me** for an installed copy. Keep each PC’s own preferences and transfer history.
3. Start MWB on all PCs. Existing layouts with the same set of names and key can reconnect even if the saved tile order differs. Arrange the screens once and click **Apply** to synchronize them. If the old lists disagree, leave the old group on each PC and pair again.

## Pair computers

Open **Settings → Machine Setup**. Choose **Make this PC visible** on one PC. On the other, choose **Find PCs** and **Compare numbers** beside the correct name. Check both screens. Click **Numbers match** on both only if all six digits match. Reject any unexpected request.

Visibility lasts two minutes at most. **Hide this PC** ends it early. Closing Settings, locking the session, sleeping or changing networks ends the invitation. To add several PCs, make the new ones visible and search from the existing group. Pair one at a time. Other unexpired results stay available.

On two fresh PCs the visible PC supplies the key. A deliberately applied key takes priority over a default key. If both were deliberately set, the earlier recorded choice wins. An existing group keeps its key regardless of which side starts the search. Two former members starting over with retained credentials get a fresh key after comparison.

For manual setup, open **Manual setup** on the joining PC, enter the other PC’s Windows name and matching key, then click **Apply**. To set a key on this PC first, leave the name blank. The generated 12-character keys include upper and lowercase letters and numbers. Custom keys are case-sensitive, accept 4 to 22 characters and ignore spaces. Keep the generated key if possible. Short or common keys are easier to guess.

## Change a group

Drag the tiles on one PC, choose **Two rows** if needed and click **Apply**. Keep the PCs you want to retain online for layout, pairing or key changes. An offline PC can still be removed. If a remaining PC cannot save or respond, resolve that problem and retry. If the final confirmation was interrupted, keep the affected PCs online so they can reconcile.

- **Remove** takes the PC out of the layout. It can explicitly reconnect while it knows the shared key. Removing an offline PC can leave the old group on its screen. Choose **Leave group** there when it comes back.
- To prevent reconnection with the old key, remove the PC, generate or enter a new shared key and click **Apply**. Only the remaining PCs receive the new key.
- **Leave group** and **Apply** let you switch groups. If another PC is editing, choose **Leave anyway & reset key** and then **Apply**. The reset affects the departing PC only. The other editor does not have to wait for this decision.
- Two groups cannot be merged by discovery. Leave the old group on the PC you want to move, make it visible and pair it with the new group.

## Network and privacy

Use a trusted local network. Setup supports on-link private IPv4 Ethernet or Wi-Fi. The default data ports are TCP 15100 and 15101. The group control listener uses TCP 15102 (15104 if 15102 conflicts with a customized data port). It accepts authenticated group updates and manual joins even with Settings closed. Visibility controls search responses only. Discovery uses UDP 15102 and a temporary TCP invitation port. Allow the executable on your private network if Windows Firewall asks. No service or router port forwarding is needed.

If search is empty, check visibility, network isolation and Windows Firewall. When broadcast is blocked, use **Manual setup**. **IP Mappings** can help when Windows name resolution fails. Keep preferences private. Anyone with a copy can have the shared key and group information.

## Validation

Automated coverage includes the native WinForms page, real loopback sockets with up to four independent setup controllers, consent and rejection, malformed messages, concurrent changes, offline removal, recovery and preference failures. A loopback run does not exercise two physical desktops, Wi-Fi isolation, real sleep or Windows lock transitions.
