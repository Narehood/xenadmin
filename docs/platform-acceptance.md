# Platform acceptance

Use the same source commit and packaged archives throughout an acceptance pass.
Record the commit, calendar version, archive SHA-256, OS version, desktop/session
type, display scale, and pass/fail evidence. A missing environment means **pending**,
not passed. The .NET 10 migration does not by itself establish desktop or pool
compatibility.

## Automated on every PR

`Test Builds` uses the SDK in `global.json` on Windows and Ubuntu 24.04:

| Gate | Windows | Native Linux |
| --- | --- | --- |
| Locked source restore | Entire solution | Shared and shell project graphs |
| Full WinForms/RDP build | Release and Debug, Windows SDK or Framework importer | Not applicable |
| Shared tests | net481 and net10.0 | net10.0 |
| Shell tests | Release and Debug | Release and Debug |
| Performance capture | Provider-isolated collection, shutdown/overload/blocked-output tests and nine report fixtures | Same; real desktop CLI capture and synthetic summary during package smoke |
| Redistribution notices | 14 notice fixtures and exact package/runtime identities | Same |
| Release notes | Seven isolated Git-history and CLI fixtures | Same |
| Acceptance evidence failure fixtures | PowerShell 5.1 native exit/UI-log failures and skipped coverage | PowerShell native exit/UI-log failures and skipped coverage |
| Self-contained package | win-x64 ZIP | linux-x64 tar.gz |
| Package execution | Four malformed updater helper modes reject with exit 1 | Same, using the native Linux executable |
| Runtime boundary | Bundled .NET 10; startup hooks remain disabled even with a hostile hook environment | Same |
| Desktop startup | Packaged process shows its main window, dismisses the splash, stays visible for three seconds and exits normally on WM_CLOSE | Real Avalonia main window becomes visible under Xvfb/Openbox, completes post-window startup, and survives three seconds |

`scripts/Publish-Shell.ps1` seeds RID-specific lockfiles under each project's
`obj` directory and leaves checked-in portable locks unchanged. CI checks that
invariant after publishing. It packages a fresh publish directory, keeps shell
and runtime files at the archive root for deployed updaters, and preserves Linux
executable permissions. Download the nested ZIP/tar.gz from Actions; uploading a
bare Linux directory would lose its executable modes.

The isolated CI desktop starts Openbox on its private Xvfb display to exercise a
normal X11 window-manager session. The verifier still requires the exact visible
main-window title, its owning process ID, completed startup, and a surviving
process; starting a window manager does not bypass those checks. Failed window
discovery includes raw X11 window identities in the uploaded evidence.
[Openbox supplies the window-manager metadata](https://github.com/danakj/openbox/blob/master/obt/prop.c)
used by the smoke verifier. The verifier waits for its EWMH readiness property
before starting Avalonia. Avalonia 12.1.3 now
[creates missing X11 atoms](https://github.com/AvaloniaUI/Avalonia/blob/12.1.3/src/tools/DevGenerators/X11AtomsGenerator.cs);
the isolated Openbox session still exercises ordinary window-manager behavior.

`scripts/verify-shell-package.py` extracts and **executes a trusted local build**.
It checks archive-root contents, bundled runtime metadata, Linux executable mode,
and actual helper exit codes with `DOTNET_STARTUP_HOOKS` pointing at a missing
assembly. On Windows, `--desktop-smoke` uses a fresh temporary profile and skips
the background release check. Windows repeats the launch in a second isolated
profile with `--safe-mode` and checks the mode in the startup trace.
The verifier checks native window ownership and
title, the post-startup trace and the process exit code. This test launches a
local build. Download reputation and enforced Windows policies need separate
acceptance. Linux desktop startup uses isolated XDG config/cache/data directories.
It never opens saved profiles or connects to a pool. Its trace must reach
`post-window-startup` and the visible window must have the main-window title, so
a surviving splash or startup-failure dialog cannot satisfy the check. The smoke
terminates its own process afterward; this does not validate ordinary UI shutdown.

The release workflow uses the same packaging and executable checks before
attaching an asset. Smoke JSON, startup logs, and test TRX files are uploaded even
when a check fails. This is not a substitute for a release soak.

Local examples, after a locked source restore and the test suites:

For a complete local automated pass, run
`./scripts/Invoke-PlatformAcceptance.ps1`. An SDK outside `PATH` can be supplied
with `-DotnetPath /absolute/path/to/dotnet`; Python can be supplied with
`-PythonPath`. Windows uses the SDK's `aximp.exe` or Windows PowerShell 5.1
with the .NET Framework ActiveX importer. A machine can also use explicit
`-SkipRdpAxImp` with existing trusted interop DLLs. The latter records that
limitation and does not establish that the interop-generation tools work.

The runner records source commit/working-tree state, each command's exit status,
TRX results, actual editor checks, package SHA-256 and runtime smoke evidence in
a fresh `artifacts/platform-acceptance` directory. It stops on failure and writes
`acceptance.json` even when a command fails. Linux requires `pwsh` and the native
desktop dependencies below. Only the native platform is exercised; the manifest
always leaves physical desktop, live-pool and real installation checks pending.
The UI probes use synthetic inventory and isolated settings without saved
profiles or a pool connection.
The Linux CI job invokes this runner directly for both shell configurations,
shared tests, packaging and desktop smoke. `-BuildRevision` preserves the CI
package revision in the manifest and published archive.

Each Windows editor probe must exit successfully and write a nonempty
`results.log` without a `FAIL:` line before its check can pass. The final summary
rechecks all eight logs. The desktop features probe exercises search, favorites,
bulk selection, memory warnings, schedule controls and Diagnostics at two widths.
It starts synthetic restart children that exit, time out or report readiness after
the old two-second grace period. Linux records eight explicit `skipped` entries
for the Windows UI probes. `scripts/Test-PlatformAcceptanceChecks.ps1` exercises native failures,
missing/empty/failed UI evidence, final evidence validation, benign native stderr,
and skipped coverage. CI runs these fixtures on both Windows and Linux.

The AD/DR probe invokes the actual bound buttons through Avalonia's public
automation peer and checks the credential textboxes after decline, failure, and
close. Default dimensions are captured before showing each window; both client
and layout bounds must match the requested default/minimum size. For these hidden
probe windows only, infinite maxima become finite requested dimensions so
[Avalonia's Win32 tracking limits](https://github.com/AvaloniaUI/Avalonia/blob/12.1.3/src/Windows/Avalonia.Win32/WindowImpl.AppWndProc.cs)
allow the intended client size on a small CI desktop. Desktop resolution and
production window limits are unchanged. Rendered 1x/1.5x/2x images test layout and
rendering; physical display scaling remains a separate manual check.

```powershell
./scripts/Publish-Shell.ps1 -RuntimeIdentifier win-x64 -ArchivePath artifacts/shell.zip
python scripts/verify-shell-package.py --archive artifacts/shell.zip --rid win-x64 --evidence-directory artifacts/smoke-windows --desktop
```

```bash
pwsh ./scripts/Publish-Shell.ps1 -RuntimeIdentifier linux-x64 -ArchivePath artifacts/shell.tar.gz
xvfb-run -a python3 scripts/verify-shell-package.py --archive artifacts/shell.tar.gz --rid linux-x64 --evidence-directory artifacts/smoke-linux --desktop --window-manager
```

The verifier requires Python 3.12+; Linux also needs `xvfb`, `xauth`, `xdotool`, `openbox`, `x11-utils`,
`libice6`, `libsm6`, and `libfontconfig1`. Run each package on its native OS.
An existing desktop session may be used in place of Xvfb for a local smoke;
omit `--window-manager` when that session already has a window manager.

## Desktop and updater acceptance: pending user validation

The user reconfirmed on 2026-09-27 that no disposable pool, VM, or test machine
is available for this implementation pass. The following checks remain deferred. Keep every row pending
until its evidence is recorded; ordinary unit tests do not prove UAC behavior,
token ownership, graphics-driver compatibility, or a successful server operation.

Use a disposable profile and installation directory, retaining an untouched copy
of the original profile for recovery. A migrated main-password profile must not
be reopened by an older client. Use a version newer than the installed binary for
update offers and record both versions. Never exercise failure injection or
network reconfiguration against a production management path.

| Scenario | Procedure and required outcome |
| --- | --- |
| Windows desktop | Start supported Windows versions at 100/150/200% scaling; verify splash handoff, empty/saved/locked profiles, Settings tabs, dark/light/system themes, color picker, tooltips, minimum-size layout, and ordinary close/reopen. |
| Linux desktop | Start on the target distribution under X11 and Wayland/XWayland; repeat settings, scaling, clipboard dialog, file pickers, and close/reopen. Confirm native dependencies and fonts without the build SDK installed. |
| Writable portable update | On Windows and Linux, update a disposable writable installation. Confirm fresh release authentication, progress, version after restart, settings retention, shell/runtime files replaced, cleanup, and Linux executable modes. |
| Protected Windows update | Install under a protected directory; accept UAC. Confirm staging and helpers are administrator-owned, replacement succeeds, the progress window survives shutdown, and the relaunched full app has the original user's **unelevated** token. Record owner and integrity level. |
| UAC cancellation | Cancel elevation. Original app remains available; version and files are unchanged; error/retry UI is usable; no elevated full app remains. |
| Different-account elevation | Supply a separate administrator account. Confirm the original user's profile is retained, staging is protected, and the full app restarts as the original user without an elevated token. |
| Authentication failure | Disconnect networking during fresh release authentication or use a deliberately corrupted copy of an archive. Installation must not begin from unauthenticated/cached executable content. Record retained installation hashes and visible recovery guidance. |
| Replacement failure/rollback | In an isolated test installation, hold a replaceable file open or inject an I/O failure. Confirm original files are restored, failure stays visible, the app can reopen, and retry works. Process-crash recovery does not establish power-loss durability. |
| Broker/restart failure | Prevent the restarted executable from surviving startup. Confirm the progress UI reports failure instead of declaring completion; recovery must never launch the full app elevated. |
| Legacy/custom repository | Verify a legacy bootstrap gets manual-upgrade guidance; a custom repository gets manual-install guidance before protected/elevated installation. Do not relax authentication to make either path automatic. |

## Live-pool acceptance: pending user validation

Use an isolated pool with out-of-band host access, an expendable guest, test
storage, and a documented recovery path. Record server versions and driver/NIC
capabilities. A before/after inventory and completed server task are stronger
evidence than a dismissed UI dialog.

| Workflow | Acceptance evidence |
| --- | --- |
| Connect/TLS/vault | First trust, matching and changed pins, lock/unlock, saved metadata, reconnect after loss, and no credentials in logs. |
| Guest/host console | Dock/pop out/full-screen, resize/fold, keyboard release, fit vs 1:1 scrolling, clipboard review/consent/cancellation, retry after guest failure, and host-console retry limits. Check actual guest keystrokes with a harmless draft. |
| Basic networking | Create/edit/remove a private network and VLAN; add/edit/remove/connect/disconnect VIFs; confirm server state, hot-plug guidance, management/cluster protection, and draft preservation across cache refresh. |
| Advanced networking | Exercise supported bond modes, host IPv4/IPv6 configuration, and SR-IOV only on compatible expendable hardware. Confirm warning/confirmation behavior, stale-selection rejection, rollback/reconnect plan, physical-link recovery, and management/cluster restrictions. Unsupported capability must remain unavailable with an explanation. |
| Migration | Move an expendable running and stopped guest to an eligible host/storage; verify task progress, resulting host/storage, console reconnection, and rejection when prerequisites change. |
| Import/export | Import/export an expendable VM as XVA and supported OVF/OVA; verify disks, boot, manifests, cancellation, temporary-file cleanup, and unchanged source appliance after failure. Include a large OVA without UI stalls. |
| Performance/history | On a representative large inventory, capture tree refresh/selection responsiveness, allocations/GC, console activity, and long-range RRD polling. Record workload and timings before proposing a performance refactor. |
| Graph editor | Add/remove/reorder graphs and sources on a host and running VM; rename, save, reopen in both clients, and confirm Cancel leaves the saved layout unchanged. Retain an unavailable source, select empty and populated week/year ranges, and compare timestamps with the server, including DST transitions. Confirm denied/stale saves retain the draft. |
| Pool HA | Review candidate heartbeat storage, protected VM eligibility, and server-calculated failover capacity. Enable HA, change restart policies/tolerance, reopen in both clients, and disable normally. Verify permitted/restricted roles, stale pool/host/SR/VM rejection, and invalidated review after draft edits. In a disposable pool only, exercise a planned host failure and verify actual VM restart and heartbeat recovery. Record partial or unconfirmed action outcomes and reconcile server state before retry; loss of the client response is not proof HA was disabled. |
| AD and RBAC | On a disposable directory and pool, retain a tested local root login, then join/leave the domain and resolve/add/remove users and groups. Change roles and verify both permitted and denied sessions, including nested group membership. Reject stale reviews and attempts to remove the current session's authority. Interrupt a domain change and reconcile authentication on every host before another attempt; confirm passwords never enter logs or persisted settings. |
| Disaster recovery | Use expendable replicated storage and a separate destination pool. Discover and inspect metadata, review existing SR UUID matches and network assignments, then recover halted VMs without overwriting existing identities. Verify per-VM partial results and a halted metadata rehearsal on isolated networks; cleanup must remove only owned, unchanged rehearsal VM records and preserve disks. A metadata rehearsal does not establish successful guest boot, application recovery, or storage isolation for a running rehearsal. |
| Reported reboot hang | Record client version, guest/server versions and trigger. Compare SSH or another console during the symptom to distinguish guest failure from the viewer; retain sanitized client/server task and console evidence. Exercise reconnect through fragmented transport and ordinary guest reboot. A protocol regression test alone does not resolve the reported incident. |

### Host IP editor scope

Select a host and use **Configure host IP** in its Network tab. Select an attached
interface, then IPv4 or IPv6 and the assignment mode. Static IPv4 accepts a dotted
subnet mask; static IPv6 requires an address/prefix pair. DNS entries must match
the selected address family. The other family's addresses and DNS are retained.
The editor preserves the management interface and its preferred address family;
it does not move management to another NIC. Apply one family at a time and keep
host console access available before confirming.

HA, cluster/protected interfaces, bond members, tunnels, unmanaged interfaces,
and SR-IOV interfaces are rejected. Multiple existing static IPv6 addresses must
be managed with server tools because this API accepts one address per call.
Changes to an interface's identity or configuration while the editor is open are
rejected before submission. A lost connection is reported as an unconfirmed
operation: inspect the host's address and reconnect manually, verifying its
certificate, before retrying. Automatic rollback or reconnect to an unverified
new address is not promised.

IPv4 Static/DHCP uses the same single-host `ChangeNetworkingAction` as WinForms.
Disabling IPv4 calls `PIF.async_reconfigure_ip` directly with the reviewed empty
address, mask, and gateway; the shared bring-up path retains the previous address
for non-static modes. IPv6 uses `PIF.async_reconfigure_ipv6`; both direct paths
use shared task polling. The planner is covered with
synthetic-cache regression cases for stale identities/config, management-family
protection, address/mask/gateway/DNS validation, duplicate addresses, unchanged
settings, family preservation, DHCP/autoconf, protected topology, and drafts.
Loopback JSON-RPC tests execute the IPv4-disable worker and verify its exact
request, preserved DNS/IPv6/management state, stale-identity rejection, cleanup,
and no mutation retry after a server rejection or invalid session.
Actual connectivity and server task behavior remain the user's manual check.
The [XAPI interface reference](https://xapi-project.github.io/new-docs/xen-api/classes/index.print.html#pif)
documents the configuration calls; current [XAPI implementation](https://github.com/xapi-project/xen-api/blob/master/ocaml/xapi/xapi_pif.ml)
preserves opposite-family DNS and rejects disabling the primary management family.

## Evidence template

The shell's [external RDP adapter](remote-desktop.md) adds these manual cases:
Windows Remote Desktop and system Remmina with its RDP plugin, IPv4/global IPv6
and a custom port, guest tools absent/manual entry, guest credentials and native
certificate handling, user cancellation, and visible missing-client/plugin
guidance. Confirm no hypervisor credential is supplied to the native client.
The Windows review-dialog probe runs without launching a client; Linux portable
tests do not establish native client availability or a guest login.

Copy this into the PR/release acceptance record. Replace every pending item with
a result and evidence location only after that check has run.

```text
Source commit / version:
Archive / SHA-256:
OS / desktop session / scale:
Server version / topology / NIC driver (where relevant):
Scenario:
Expected result:
Actual result: pending | pass | fail
Logs / screenshots / task IDs (remove secrets):
Remaining limitations:
Tester / UTC date:
```

Implementation references: [setup-dotnet global.json support](https://github.com/actions/setup-dotnet)
and [NuGet lock-file location and locked restore](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#locking-dependencies).
