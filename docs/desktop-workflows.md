# Desktop workflows

These features apply to the Avalonia shell. The classic Windows application
uses its own settings and controls.

## Locate an object

Click **Search** or press **Ctrl+K** outside the guest console. Search matches
displayed names, types, locations and status across connected inventories.
The star saves a favorite host or VM by object type and UUID. **Favorites only**
shows matching objects in the current inventory. Network results open the
Network tab of the owning pool or standalone host. **Refresh** rereads the
client cache. A reconnect may change object references, so reopen a stale result.

## Inspect a host

Select a host and open **General** to see its processor model, speed, socket
and core counts, server model, BIOS, and software versions. The fields depend
on what the host reports. Logical CPUs include hardware threads.

Open **Performance** on a host or running VM to see the latest readings
below each chart. The legend wraps as the window narrows. Move the pointer
over the plot to read samples near the displayed time. Click to pin the
readings while you scroll through a long list of CPUs. Click the plot again
and move the pointer away to return to live readings. Pins expire when the
time leaves the graph's range. Network send and receive rates use decimal
bits per second, so 125,000 bytes per second displays as 1 Mbps.

## Review health

**Health** shows host memory consumption and physical storage usage. Review
flags include offline or disabled hosts, broken storage paths, missing metrics
and usage of at least 90%. The threshold is a local display rule. No alert,
maintenance or capacity policy changes on the server. The dashboard uses the
latest cached values when opened or refreshed. Missing metrics require a
separate check before drawing conclusions about available capacity.

## Run a batch

Open **Bulk VMs**, check the target VMs and choose Start, Shut down or Reboot.
Selection persists as you filter the list. Clear the filter and review all
checked rows, including the pool and VM UUID when visible, before applying
the action. The confirmation shows the first ten VMs and a count of any
others. Cancel to return to the list and review or change the selection.
Enable VM names before reviewing a batch. The shell checks each VM again immediately
before dispatch and skips changed, locked, duplicate or ineligible targets.
Start applies to halted VMs. Shutdown and reboot request clean guest operations.
The shell never escalates to a forced power action.

Progress and individual outcomes appear in the dialog. **Stop after current**
prevents more work from starting. See **Logs** for individual server results.
Successful earlier operations remain in effect.

## Schedule disk snapshots

Select a VM and open **Snapshots → Schedule**. Supply a name, choose hourly,
daily or weekly, then select the time and how many scheduled snapshots to
keep (1–10). Review the settings before creating the policy. Times use the
server clock and quarter-hour increments. The pool runs and expires snapshots
even when the shell is closed or in safe mode. This requires pool support,
licensing and permission to use XenAPI VMSS.

A VM with a schedule shows its existing policy. **Unassign** removes only
this VM from the schedule. Other VMs, existing snapshots and the policy remain.
The desktop does not delete shared policies or modify other assignments.
Check **Logs** if a creation or assignment fails. A policy may already have
been created on the pool if the subsequent assignment failed.

## Console and startup

A live RFB tunnel opens while the Console tab or a pop-out is active.
When a guest disconnects, the shell clears the old frame and retries the guest.
Use **Reconnect console** to start a fresh session without changing VM power.
Host control-domain consoles do not automatically retry a dropped session.

Use `--safe-mode` for one launch with software rendering, automatic connections
and background update checks paused. See [Windows startup](windows-startup.md)
for the diagnostics export and ZIP comparison.

The updater waits up to 90 seconds for the new desktop to signal readiness.
Even if a window appears, a missing signal can cause the restart helper to
stop the new process and its children at the deadline. If startup fails or
the desktop exits before confirmation, the installer restores replaced files,
removes files it added and asks the helper to reopen the previous version.
If the helper disappears or cannot confirm that the process stopped, the
backup stays in staging. A crash after readiness, a forced system shutdown
or a failed disk write can require manual re-extraction.
