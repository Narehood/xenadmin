# Astra / Astro handoff

Last updated 2026-12-30 (local date). Helium Windows updates, virtualized Avalonia infrastructure tree, WinForms Memory tab batching for pools, Hextile decoder fixes, WinForms certificate pin parsing, WinForms Storage tab refresh and folder membership index.

## Start here

### Windows Installer updates and Helium (2026-12-30, R04 follow-up)

Commit `7b1377e8d` enables **Download update** and **Restart & install** for
Windows x64 copies installed by Setup or MSI. Awa users seeing the installer
notice must run the Setup EXE once to acquire the new updater. Helium is the
default codename in MSBuild, local publishing, the manual release workflow
and release notes. See [desktop installers](desktop-installers.md).

The release ZIP supplies the helper and restart broker. The same release's
Setup EXE performs the MSI upgrade and preserves the repair source. This
downloads both files. The installed bootstrap authenticates both against
fresh publisher metadata in protected staging before starting the helpers.
Setup runs only after broker acknowledgement and app exit. The confirmation
asks for approval only when the helper needs elevation. While Setup runs,
the helper holds a delete-on-close marker that pauses the broker's timeout.
Protected cleanup waits for the verified restart broker to exit and retains
staging if that wait times out. The installation marker and machine
registration must agree on the folder and release. Windows Installer owns
rollback. A completed upgrade that fails to launch needs Windows repair.
A Windows restart request suppresses automatic relaunch. Failed and reboot
cases can leave staging files. Portable replacement still rejects package
markers, and DEB/RPM updates remain manual.

`WindowsInstallerUpdateTests`, `ShellUpdateBootstrapTests` and
`ShellUpdateChannelTests` cover offer and cache eligibility, download,
channel selection, private-copy verification, tampering, elevation arguments
and Setup exit codes. Regression tests cover both elevation states, a slow
installation, a delayed broker read and a timeout. A Linux process probe
delayed the staged broker by 600 ms and confirmed its relaunch callback ran
before cleanup. A simulated Windows restart request kept the app closed
and staging intact. A temporary Avalonia headless probe checked the popup button
in all three states. A Linux probe simulating Windows build
`2026.12.29.341` downloaded and verified the published `2026.12.30.342` ZIP
and Setup EXE. Both releases' MSIs were checked for matching registration,
upgrade family and installation markers. These checks did not run Windows
Setup, UAC, an actual in-app MSI upgrade or a post-upgrade desktop restart.

### Virtualized infrastructure tree (2026-12-30)

PR #103 replaces the Avalonia infrastructure `TreeView`, which
realized a container for every row, with `InfrastructureTree`. It shows the
visible rows of the same `InfraTreeNode` model in a virtualizing list, so only
the rows in the viewport have containers. `InfrastructureTreeProjection`
follows `IsExpanded` and child collection changes (add, remove, move,
replace, reset, moves between parents) with one range change each. Row
content is built once per container and rebound when it is recycled; a new
item template gets new rows.

The model selection (`SelectedInfraNode`) stays pinned while its row is
hidden by a collapsed ancestor or during a move. The tree never writes a
hidden node or null back, and it selects the row and scrolls it into view
when it returns, including migrations to a collapsed host. Refreshes restore
the scroll position by anchor node instead of by raw offset, using the
arranged row spacing (33.6 DIP at 125% scaling, not the nominal 33); a
selection scrolled into view meanwhile wins. Right-click selects the row under
the pointer. Double-clicking a row with children toggles it, as on the tree
view item's header; double clicks on the chevron or the indent do not.
Keyboard: Up/Down, Left/Right (collapse or parent, expand or first
child), Enter, +/-/*, Ctrl for the subtree, and now Home/End/PageUp/PageDown,
which did nothing in the tree view. Focus stays in the tree when the focused
row is recycled or hidden. Automation reports a tree, tree items with
ExpandCollapse, position in set and size of set (kept current on every
realized row, also one without a peer yet); the level is in the help
text because AT-SPI only reads levels from headings. A recycled row's peer
raises name, status, help text and expand state changes for its new node.
Rows keep the Fluent tree view's 33 px height, 16 px indent, chevron, icon
and two text lines, and its item chrome (`ListBoxItem.infrastructure` in
`MainWindow.axaml`): the `TreeViewItem*` state brushes and transparent 1 px
border. The window's `TreeViewItem ... Border#SelectionBorder` styles match
nothing in Fluent 12; the old tree drew those `TreeViewItem*` brushes.

`InfrastructureTreeProjectionTests` cover nested moves, replacements, resets,
hidden mutations and updater migrations (no node shown twice).
`InfrastructureTreeRenderingTests` cover 5,000 VMs with bounded realization,
row layout parity, selected and pointer-over brushes in both themes, the
selection pin, migration and anchor scrolling (also at 125% and 150%
scaling), keyboard and focus across recycled rows, automation of recycled
rows and of rows without peers, double-click expansion, and right-click. Headless
renders of normal, selected, hover and selected-hover rows in dark and light
are pixel-identical to the tree view's. The
UiProbe `--modernization` run asserts bounded realized rows. It passes with
390 checks under Avalonia headless on Linux, but its own entry point still
requires Windows.

Measured before (`695e94886`) and after on the same synthetic workloads,
fully expanded, one pinned CPU, `DOTNET_TieredCompilation=0`, 5 samples
after 2 warmups (medians):

| Workload | Before | After |
|---|---:|---:|
| Attach 4 hosts/100 VMs | 247 ms, 16.6 MiB | 77 ms, 3.1 MiB |
| Attach 16/1,000 | 2,018 ms, 142 MiB | 101 ms, 3.9 MiB |
| Attach 64/5,000 | 10,578 ms, 698 MiB | 101 ms, 7.6 MiB |
| Disconnect 64/5,000 | 2,392 ms | 71 ms |
| Dropped connection 64/5,000: clearing, reattach | 2,473 ms, 11,414 ms | 61 ms, 103 ms |
| Window show, 8/500/5,000 saved accounts | 358 ms / 2.66 s / 15.7 s | 305 / 361 / 361 ms |
| Window show allocations, 5,000 accounts | 2,554 MiB | 3.9 MiB |
| Attach 64/5,000 under MemoryMax=512M, no swap | killed (out of memory) | 109 ms, 228 MB peak RSS |

Per-event refreshes at 64/5,000 are 0.40-0.97x. At 4/100, the medians of
five alternating runs are 0.97-1.08x. Down/Up, 30x Down, toggling a host or
the pool and selecting a nearby VM are 0.87-1.02x.

Remaining limitations: rows are realized while scrolling. A jump to the end
of 5,000 VMs costs 36 ms instead of 30 ms (1.20x), and one page costs 35 ms
instead of 30 ms (1.17x, 0.8 MiB; the tree view item chrome adds about 3 ms
of that). Selecting a distant VM at 4/100 costs 72 ms instead of
56 ms (1.29x); at 64/5,000 it is 1.03x. Most of that cost is Avalonia's
`VirtualizingStackPanel` detaching and reattaching recycled rows. Thirty Down
presses allocate 111 MiB instead of 51 MiB. Home/End and PageUp/PageDown now
change the selection, so they cost as much as any selection (157 ms and
67 ms at 64/5,000). Not measured: a live pool, a physical Windows desktop,
and a screen reader.

### Folder membership index (2026-12-30)

`Folder.AddObject` ran `List<IXenObject>.Contains` before every append, so
filing n objects into one folder cost O(n²) on the WinForms event thread.
Saved connections attach the folder listener before the cache fills, so each
object arrives in its own queued callback. There is no bulk insert. A folder
with 32 or more members now hashes its members' `opaque_ref`s when every
member is an exact `VM`, `Host`, `Pool`, `SR`, `VDI` or `Network` (all use
`XenObject.Equals`, which compares `opaque_ref` only, ignoring type and
connection) or a child `Folder` (still compared with `Folder.Equals`, by
path). Nulls, subclasses, null references and duplicate references keep the
list scan. Removal still uses `List.Remove`'s first-match search.

`opaque_ref` has a public setter without notification. The SDK file
`XenModel/XenAPI/XenObject.cs` now backs it with a field and calls the partial
`OnOpaqueRefChanged` when an assigned reference changes. For the six indexed
types only, the extension bumps `XenObjectReferences.Version`. Other types,
such as `Session.logout` clearing its reference, cannot reach an index. Every
folder then uses the list for eight adds without further changes before
rebuilding. Cached objects of those types receive their reference once, before
publication, so the version rarely moves. References change without the folder
lock, so the version is read again after a build and after each indexed probe.
If it moved, the folder drops the index and answers from the list. Keep the
hook when refreshing the SDK. Dropping its declaration breaks the build, and
`FolderMembershipTests` fail if the call is lost.

Rejected: the earlier draft's "canonical cache identity" index disagreed with
`List.Contains` after a member's reference changed (3 of 9 probe scenarios).
A temporary set per add was 3-10x slower. A set scoped to `Folders.UpdateAll`
(a connection added after its cache filled) helped only that path. The startup
cache fill stayed at 1.1x.

`FolderMembershipTests` (10) replay each operation on a plain list and require
the same members, order and return values. They cover duplicates, equal objects
of other types and connections, ordinal references, members renamed on this or
another thread, null references assigned later, removal and re-add across the
threshold, folder path asymmetry, nulls and custom equality. They also run the
listener lifecycle and queued event-thread batches with concurrent readers.
Two private seams, set by reflection, rename a member on another thread inside
`AddObject`: one after the index is built, one after it is probed. Without the
version re-reads, both of those tests fail. The earlier draft fails two others.
They pass on net10.0 and, under Mono, on net481.

Synthetic Linux .NET 10 harness with the real `Folder`/`Folders`/`Cache` and
inline event dispatch. CPUs pinned; medians of 5 warmed runs, before -> after:

| One folder | 5,000 objects | 20,000 objects |
| --- | ---: | ---: |
| `Folder.AddObject` only | 370.0 -> 2.52 ms | 6,137 -> 9.61 ms |
| Cache fill with listener (startup) | 539.1 -> 102.7 ms | 8,502 -> 411.3 ms |
| Reconnect after clear | 525.1 -> 97.1 ms | 7,099 -> 407.3 ms |
| Listener attach to filled cache | 500.2 -> 21.4 ms | 8,152 -> 34.8 ms |
| Move 1,000 out and back | 140.2 -> 14.3 ms | 541.1 -> 12.0 ms |
| Reference change before every add | 368.0 -> 359.6 ms | 5,473 -> 5,414 ms |
| One subclass member (list scan) | 358.2 -> 367.2 ms | 6,454 -> 5,459 ms |

Baselines at 20,000 objects varied between runs: the startup fill took
6.1-9.2 s here, and 6,461 ms in an earlier series (455 ms after). Refreshes with
unchanged folders and disconnects are unchanged. In the earlier series at 1,000
objects, the add alone dropped from 20.9 to 0.42 ms and reconnect from 36.3 to
16.0 ms. Cold first-in-process runs at that size are noisy. The index adds
0.8 MB at 20,000. Before the rebuild delay, a reference change before every
add cost 4.4x baseline.

Limitations: removal is still O(n). Any reassigned reference of an indexed type
invalidates every index, which then rebuilds after the delay. Assigning a first
reference (null to value) is not counted. Counting it would invalidate on every
new cached object during the startup fill. A folder blocked by a null-reference
member therefore stays on the list scan until a removal, which is still exact.
`Cache.AddFolder` writes the folder dictionary without the lock that
`Cache.Folders` and `RemoveFolder` take. A reader of `Cache.Folders` on another
thread threw during folder creation in a test. Folders detached by a clearing
disconnect keep their old members. Both behaviours predate this change and are
untouched. Windows UI cost, live pools and real event batches were not
measured.

### WinForms Storage tab refresh (2026-12-30)

Commit `6fcb86a5d` removes two repeated inventory scans from each refresh of
the classic Storage tab. Every existing grid row was checked against a list
of the SR's shown VDIs, and the VM column of every suspend image scanned all
VMs in the cache again. `SrStoragePageData` now sorts rows into kept, removed
and added with a hash set that uses the same opaque-reference equality; an
empty grid skips the set. `SrStorageVmNames` finds the owners of all suspend
images with one pass over the VMs, made for one refresh when the first
suspend image needs it. Cell text is still produced on the event thread. That
thread applies cache changes and has the forced en-US culture, so the index
sees the same cache as `VDI.VMsOfVDI` and size text keeps its format. The
worker now gets the grid's rows as a list read once on the event thread.
Removals go bottom-up by live row index. Other `VDI.GetVMs` and `VMsOfVDI`
callers are unchanged.

`SrStoragePageTests` (14 cases, run on net10.0 and net481) compare the VM
column with `VDI.VMsOfVDI` for suspend, crashdump and shared VBD disks. The
cases include null, empty and duplicate UUIDs, unresolved references, hidden
and temporary VMs, snapshots and empty names. They also cover row order,
hidden and intermediate disks, opaque-reference membership, owners on two
connections, renames, moves, resume, deletion and disconnect/reconnect. With
30 suspend images and 100 VMs, a refresh resolves 100 suspend references
instead of 3,000. Removing the sort, null-UUID matching, the hidden-VM rule
or the single pass makes them fail.

A synthetic probe, not checked in, times the replaced work on real XenModel
cache records and first checks that rows, order and every cell match the
`695e94886` code. The pool has 64 hosts, four shared SRs, two disks per VM and
5% suspended VMs. At 20,000 VMs and 10,400 rows, the median of five
processes on two CPUs fell from 5,425 ms to 84 ms with every row kept. It
fell from 2,342 ms to 71 ms when all rows were added; allocation fell from
72 MB to 8-9 MB. On one CPU with `MemoryMax=512M`, the same cases took 5,492 to
101 ms and 2,903 to 71 ms. At 5,000 VMs the kept-row case fell from 260 ms to
17 ms. Without suspended VMs, 20,000 VMs took 2,211 to 71 ms. A dropped
connection and an empty grid without suspended VMs were unchanged.

Not measured: DataGridView row changes, sorting and painting, which cannot
run on Linux; the real Windows event thread; and live pools. Locally, the
WinForms client only had a C# compile with the RDP interop DLLs from CI.
Resource generation stops on Linux file-name case, and Windows CI does the
full build.

### WinForms certificate pins: duplicate lines and per-callback parsing (2026-12-30)

Commit `e5cb8e25e` stops `Settings.KnownServers` from throwing when
Settings.xml repeats a pin line. Before, an exact duplicate or a null
`<string>` entry made the getter throw inside `SSL.ValidateServerCertificate`,
so every TLS connection failed, including OS-trusted update checks. The
getter now skips malformed and null lines and keeps the first pin for a
repeated hostname. The next write stores one line per hostname.

`SSL.cs` now calls `Settings.TryGetKnownServer`. It keeps a case-insensitive,
first-occurrence index of the current `KnownServers` array. The index is
rebuilt when the array reference changes (setter, `Settings.Load`, a new
`Settings.Default`) or when any element was edited in place. Only parsing is
cached. Each callback still compares the certificate and checks the pin
before OS trust. The prompts, the silent-replace policy and the validation
lock are unchanged.

`WinFormsCertificatePinTests` compiles the real `Settings.cs`,
`Properties/Settings.cs` and `SSL.cs`. It covers exact and case-variant
duplicates, malformed and null lines, and both prompts. Rejections are not
remembered. It also covers silent replace and add, in-place edits, settings
replacement, XML reload and concurrent callbacks. Three of its 13 tests fail
against `695e94886`. Each of these mutations fails at least one test:
skipping invalidation, skipping the element snapshot, or letting a later
line win.

These numbers come from Linux .NET 10 on a shared host (CPU pressure
27–64%). With full JIT, a matched callback at 1,024 pins took 327 µs and
315 KB before and 2.4 µs and 208 B after. At 5,000 pins it took 3.19 ms
and 1.49 MB before and 9.3 µs after.

A real loopback TLS connection through `HTTP.ConnectStream` used less CPU
after the change:

- 1,024 pins: 2.98 ms before and 2.63 ms after (5.85 and 5.75 ms wall).
- 5,000 pins: 6.18 ms before and 2.71 ms after (9.46 and 5.42 ms wall).
- 64 pins: no measurable difference.

A 64-host concurrent poll at 5,000 pins went from 366 ms CPU and 95.7 MB
to 177 ms and 0.28 MB. The index keeps about 245 KB at 1,024 pins and
1.2 MB at 5,000. The first callback after a change still parses the whole
list. With full JIT it costs 0.7–1.0× the old callback. Before tier-up it
can cost up to 2×, because that code now runs rarely.

Remaining limitations:

- The in-place check compares every element on each callback (9 µs at
  5,000 pins).
- A changed-certificate prompt for a hostname cased differently from its
  stored pin still appends a second line, and the next callback prompts
  again. This predates the change; `Uri.Host` normally lowercases both.
- Not run: a Windows desktop, a live pool, or contention on 8+ cores.

### WinForms Memory tab batching for pools (2026-12-30)

Commit `9cae973b7` stops the pool Memory tab from re-running its whole setup
for each VM change. Power, placement, disk, name, visibility and dynamic
memory changes, and VM additions or removals, now mark the page dirty. The
host rows are rebuilt once at the existing `XenObjectsUpdated` boundary. Host
membership changes still re-run setup. VM handlers are attached once per page
instead of once per host. Dynamic memory changes now also refresh pool host
rows, whose totals include them.

The change also fixes handler lifetimes. Switching selection used to detach
the new object's connection and leave the old pool attached. Host handlers
were added on each setup and never removed. Rows replaced by a rebuild stayed
subscribed to live VMs. Host rows now detach from the exact VM and metrics
records they joined. Guest metrics detach from the record that was joined.
Hiding, reselecting or disposing the page drops queued rebuilds and late
collection callbacks.

`MemoryPageTests` (18 tests, net10.0 only) compile-links the production
`BallooningPage`, `HostMemoryRow` and `HostMemoryControls` sources against
`MemoryPageSurface.cs`, a portable stand-in for the WinForms members they use.
The tests cover batching, VM additions and removals, migration, host addition
and removal, dynamic memory changes, hide and show, connection loss while
dirty, 20 pool-switch/disconnect cycles, late callbacks from another connection,
host and VM selections, replaced rows and guest metrics. Seventeen fail
against `695e94886`; the host/VM selection check passes on both. The net481
build excludes these files.

The benchmark used 64 hosts with one CPU and `MemoryMax=512M`, against that
same stand-in. Medians of 5 warm runs on a fresh page:

| Case | VMs | Before | After |
|---|---|---|---|
| One VM shutdown | 1,000 | 142.7 ms, 37.9 MB | 3.36 ms, 0.84 MB |
| One VM shutdown | 5,000 | 887 ms, 174 MB | 14.2 ms, 3.4 MB |
| 200 changes, one update | 1,000 | 8.32 s, 3.79 GB | 14.6 ms, 1.3 MB |
| 200 changes, one update | 5,000 | 64.5 s, 17.4 GB | 14.5 ms, 3.6 MB |
| 200 separate updates | 5,000 | 62.3 s | 3.05 s |
| Select pool | 5,000 | 137 ms | 15.8 ms |

Thread CPU tracks wall time. After 20 cycles at 1,000 VMs, the old code held
20,468 page and 537,040 row handlers, including 534,848 on disposed rows. One
host had 400 handlers and the heap grew from 8.2 to 90.4 MB. The new code
holds the starting 1,178 and 2,192 handlers with none on disposed rows. At
5,000 VMs, its heap stays at 48.4-48.5 MB from cycles 1 to 20. A one-time
12 MB jump at the first repopulation also occurs without the page.

Limitations: each update that dirties a pool still recreates every host row.
That is 15 ms per update at 5,000 VMs here, before native control creation.
Native controls, layout, painting, `MemoryRowLabel` and VM rows were stubbed.
Live pools, a Windows desktop and screen readers were not tested. The Linux
`XenAdmin` build stops at resource generation. The changed files and their
designers were compiled against real WinForms in a scratch
`net10.0-windows` project. Harness and raw results are outside the repository
(`~/.cache/10wh2/pr-memory/`).

### Hextile decoder fixes (2026-12-30)

Commit `1362a9d2d` fixes two Hextile decoder defects in both
`XcpNgCenter.Rfb/RfbClient.cs` and `XenAdmin/VNC/VNCStream.cs`. Neither
client advertises Hextile, so servers do not currently send it. A recovery
probe that forced Hextile on found both defects. In rectangles over 64
pixels, one-pixel-wide fills advanced `stride - 4` bytes per row and painted
a diagonal. Rectangles of 64 pixels or fewer with colored subrectangles read
each color from the network again after buffering it, losing stream alignment.
Hextile stays unadvertised.

`RfbHextileDecoderTests` sends ten scripted streams through `RfbClient` with
whole, one-byte and 1-7 byte reads. They cover raw tiles, carried colors,
monochrome and colored subrectangles, one-pixel rows and columns, 255
subrectangles, partial edge tiles, seeded incremental updates and a RAW-only
control. Each case is compared pixel by pixel with an RFC 6143 reference
decoder in the test, which is checked against hand-computed pixels, and
must reach a trailing clipboard marker. Before the fix, 21 of 31 cases failed
with up to 842 wrong pixels or a misparsed stream. All pass after it. The
stride fix alone left 15 failures; the color fix alone left 21. The WinForms
copy needs GDI+ and Win32 timers, so it is not in the suite. A scratch harness
in `~/.cache/10wh2/pr-hextile/` ran the same scenes through `VNCStream` with
small shims: 21 of 30 failed before and all 30 passed after.

This change has no performance claim. RAW decoding code is unchanged. Live
qemu/XCP-ng consoles, a Windows desktop, and 8bpp, 16bpp or big-endian
Hextile are unverified; the buffered path still assumes 32bpp little-endian.
Advertising Hextile needs its own review and measurement.

### Performance readings and host details (2026-12-29)

Commit `ba475a4d2` replaces the four-value summary and fixed-height hover
list with a wrapping legend under each plot. A click pins the readings so
the last CPU stays accessible while scrolling. Polls and layout edits restore
the pin by title, ordered source selection and interval, including selected
sources without samples. The chart and pin both use the span from the
earliest to the latest plotted sample, even when traces have gaps.
Identical graphs match in display order. Each legend has a color
before its chart loads, then shares the chart's theme-adjusted brushes.
PIF and VIF send and receive labels use decimal bits per second. Missing
or unknown rate metadata defaults to bytes per second. Only the displayed
value changes, preserving the relative scale of mixed disk/network graphs.

Host General reads cached CPU, hardware, BIOS and software fields. It uses
the host's own CPU records for missing details and avoids guessing physical
cores from logical processors alone. Available fields vary by host.

`GraphLayoutTests` checks pin restoration when two graphs look identical
while a source is missing. `PerformanceChartRenderingTests` covers colors,
gaps, reordering, duplicates, resizing with 32 CPUs and scrolling through
256 pinned readings after a refresh. `NetworkPerformanceTests` covers host
and VM rates, scaling, missing samples and mixed graphs. `HostGeneralSummaryTests`
checks partial inventory and zero extra RPCs. A separate headless run used
64 synthetic CPUs in dark and light themes. Live servers and physical
desktops remain unverified.

### WinForms Search metric polling (2026-12-26)

`QueryPanel` supplies the complete set of matching hosts and VMs on each
refresh. `MetricUpdater` drops removed entries and distinguishes equal host
references on different connections. Each VM still needs its resident host
or the pool coordinator. Removals alone need no extra request. New members
wake the worker even while its previous request is in progress.

`MetricUpdaterTests` cover narrowing, empty results, re-expansion, duplicates,
equal-sized swaps, connection and host replacements, and slow or failed
requests. Three follow-up cases failed against `157f8ac9e`. A restarted worker
now polls again. Recreating a disconnected server row leaves the active set
intact. On migration, the VM keeps a copy of its last sample until the new
host responds. An in-flight poll can finish, but its late data stays detached
from migrated or removed and re-added VMs.

On a synthetic loopback run against `e1c5ec15` with 50 hosts and 5,000 VMs,
narrowing to one host and one VM reduced each pulse from 50 GETs
(8,500,850 response bytes) to one (170,017 bytes). Empty results dropped
from 50 GETs to zero. Three warm narrow pulses had a median of 368 ms
before and 7 ms after, or 1,421 ms and 88 ms with 80 ms per response.
Broad results still fetched all 50 hosts and took 362 ms before and 380 ms
after. Rechecking an unchanged 5,050-row result cost 3.39 ms before and
5.77 ms after with zero measured allocation. These short Linux .NET 10
runs exclude the Windows UI and live pools.

### Icon and window-identity review follow-up (2026-12-14)

The splash title is distinct from the main title again. Windows smoke
requires the actual main window after splash dismissal and permits other
visible process windows. Classification regressions cover splash-only,
overlapping splash/main, auxiliary windows and a missing main window.

Windows ExtractIconEx successfully loaded both sizes from ICO bytes cached
under an `.exe` name. MSI authoring now uses that compact ICO stream with
the required `.exe` icon identifier. Acceptance checks the real shortcut's
extension, parsed index, existing source and native extraction, without
requiring a duplicate apphost or its file hash.

Settings, splash, startup diagnostics and update surfaces use the shared
branding constants. The separate update-progress application also assigns
its window icon explicitly. The original profile paths, accurate path hints
and HTTP user agent intentionally keep their established technical names.

Validation after reviewing `66c68efd` passed 1,262 shell tests and 160
shared tests on each target. Packaging checks passed 18 tests on Windows;
the additional POSIX permission case remains assigned to Linux CI. The
native Windows desktop smoke passes normal and safe-mode startup, splash
handoff, both window icons and clean exit. Native MSI shortcut extraction
and renamed-installer upgrade acceptance still require CI evidence.

### Desktop identity and installer appearance (2026-12-14)

The displayed product name is now `XCP-NG Center - Unofficial` in the app,
Windows setup/registration/shortcuts, Linux desktop entry and release title.
Executable/package IDs, upgrade GUIDs, registry and profile paths retain their
existing identity. The old-name upgrade fixture checks directory retention
and replacement of the old Start menu entry with the new name.

The advertised shortcut previously used raw ICO data with an extensionless
icon identifier. Its icon now uses the compact ICO under an `.exe`
identifier and index 0. Native installer acceptance checks the actual link's
icon path/index and asks Windows to extract both icon sizes.
The common Avalonia Window style now assigns the app icon explicitly. A local
real desktop launch returned both small and large icons through WM_GETICON;
packaged Windows smoke checks enforce that result in normal and safe modes.

The NSIS wizard uses Modern UI 2's native license, directory and progress
pages with Segoe UI, branded headers and completion text. It still extracts
no runtime plug-in DLLs; compilation checks the fully expanded macro output.
The six cache handling cases passed with this UI, and its license page was
visually inspected on an isolated Windows desktop without installing anything.
Local validation passed all 1,262 shell tests and 160 shared tests per target.
Packaging checks passed 18 tests locally, with one POSIX permission case
reserved for Linux CI. Modern UI compilation and all six cache cases passed.
New native shortcut-icon and renamed-installer upgrade checks await CI.

The earlier installer work in PR #75 merged as `245dc350` and was published
as `v2026.12.14.285`. Its signed Windows and Ubuntu/Fedora lifecycle tests all
passed. The previous entries below record the intermediate review state.

### Setup failure cleanup and first native run (2026-12-14)

Setup now backs up a pre-existing cached MSI before extracting its own
source, restores the original bytes on failure, and removes newly staged
files and an empty version directory. Successful setup removes its
temporary backup. Six real NSIS runtime checks execute this generated
logic without elevation in an isolated directory, substituting controlled
MSI results. They cover failure with new and existing caches, retention of
unowned files, success and the reboot-required exit code. Native MSI
lifecycle acceptance remains separate.

The payload-ownership rejection regression now supplies every required
payload file, checks the ownership-specific message, and successfully
applies the same payload after the marker is removed. Missing-file
validation can no longer hide loss of the ownership guard.

The first run of `7c089f9d` built MSI/DEB/RPM and passed all Ubuntu package
lifecycle checks, including visible desktop startup. Fedora failed before
its lifecycle checks because `xorg-x11-utils` is unavailable in Fedora 44.
Its dependency list now requests `xprop` directly. The build and Debian
lifecycle steps took about 45 seconds each; the 30-minute cap remains.
RPM and Windows installer acceptance still need a successful CI run.

### Installer review follow-up (2026-12-14)

Review of `7c089f9d` confirmed that a real Windows console received empty
`--version` output despite exit code 0. The command now attaches to its
parent console when stdout is absent, while retaining valid redirected
handles. A native hidden-console probe failed before the fix and printed
the exact four-part version afterward. Redirected capture still passed.
The probe also runs against the MSI-installed executable in CI.

The MSI builder checks exactly one cache-removal row, including its owning
component, directory, filename and uninstall-only mode, before and after
the database update. Packaging regressions reject absent, duplicate and
incorrect rows. Linux staging retains executable status from the payload
and makes executables runnable by all installed users. A Linux-only helper
regression covers a previously unknown executable with publish mode 0744.
The Release shell suite passed all 1,262 tests after these changes. The
packaging suite passed 15 tests locally, with its POSIX permission test
deferred to native Linux CI.

### Native desktop installers (2026-12-14)

The installer workflow adds an NSIS EXE wrapping an msitools/wixl MSI,
plus native DEB and RPM packages. Portable ZIP and tar.gz downloads remain.
These builders require no paid tool subscription. The existing Azure
service signs application files, then the MSI, then the EXE. PR tests have
no OIDC permission and remain unsigned. Linux packages have SHA-256
sidecars; no distribution repository or Linux signing key is configured.

`ShellInstallation` recognizes package ownership metadata and blocks
portable updates at eligibility, preparation, helper launch and file
replacement. Corrupt markers also block replacement. Portable payloads
cannot introduce an installation marker. Installed copies link to the
release page for upgrades through their installer or package manager.
The `--version` option runs without starting the desktop.

Local validation passed 1,262 Release shell tests, 160 shared tests on
each of net481 and net10.0, 14 packaging tests,
7 release-note tests and 14 redistribution-notice tests. The NSIS setup
source compiled with the pinned, SHA-256-verified 3.13 compiler. PowerShell
scripts parse under Windows PowerShell 5.1 and workflow/action YAML parses.
Native MSI/EXE install, major upgrade, repair, removal, and Ubuntu/Fedora
package lifecycle tests are wired into CI and still require their first
successful run. See [desktop installers](desktop-installers.md) for paths,
silent deployment, the MSI version mapping and retained user settings.

### Batch recovery and desktop review (2026-12-11)

Commit `24a9e8faf` keeps the viewer open when a user reconnects to the
same console. Bulk starts now await an approved HA tolerance change and
the retried start before recording the row result. Schedule creation
checks permission and name conflicts in the editor and after confirmation.
Commit `0860d18d1` adds explicit acknowledgement and child exit checks to
the restart probe. The Windows PowerShell fallback importer uses
`RemoteSigned` for its process only.

The Release shell suite passed 1,244 tests, both shared targets passed
160 tests each and all 29 Windows desktop checks passed. The WinForms
Release build used the fallback importer with a restricted parent process
and finished without warnings or errors. A timeout stopped both the
synthetic restart and its worker. HA recovery, console policy and schedule
validation used synthetic data. Live pool behavior remains unverified.

### Desktop review follow-up (2026-12-11)

Commit `625d2c8c5` compares ZIP names against an index of installed files.
Windows diagnostics opens a local ZIP on the worker. Save a provider-only
file locally first. The bulk confirmation shows ten rows and the count
omitted. The restart broker now requires a cache path before it starts,
and a timed-out restart stops the child process tree. A lost readiness
signal leaves the desktop usable, records `restart-unconfirmed` and skips
backup cleanup. The existing credential lock retries for five seconds.

All 1,237 Release shell tests, both sets of 160 shared tests and the 27
Windows desktop checks passed. A real Windows launch in a temporary profile
with no listening broker reached `post-window-startup` and closed normally.
A separate timeout test stopped a synthetic child and its worker. Comparing
the previous Windows ZIP with its staging folder matched all 250 files.
An elevated update on an installed copy remains untested.

### Keyboard navigation in the global alert history (2026-12-26, PR #85)

The Avalonia alert list now uses the alert index when Tab or Shift-Tab crosses
rows. It realizes a missing neighbor on demand and leaves navigation within a
row to Avalonia. Sorting the existing containers by screen position in
`8efe14662` could strand focus after a message taller than the viewport.

`GlobalAlertRenderingTests` walks the enabled checkboxes, Copy and Fix buttons
in both directions with short messages and a 100-line message. It verifies
that the focused control is in view and that selection survives recycling.
In a separate headless shell run, both directions reached all 65 alerts and
exited the list at five window sizes from 960 × 640 to 1920 × 1080. This
exercises synthetic alerts. A physical desktop and a live pool remain untested.

### Animated startup banner (2026-12-11)

The Avalonia splash in `4ec4230d0` (Windows build `2026.12.11.4`) draws a clockwise
orange highlight along the rounded border. `Starting...` shares the build
number's accent brush, with three dots pulsing in sequence. Avalonia's
compositor runs both animations during startup without adding a delay.

The Windows desktop probe checks transparency, the animation's layout and
the status text and color. All 27 desktop checks, 1,232 Release shell tests
and 160 shared tests per target passed. During a simulated slow startup,
18 frames in normal mode over a dark background and 18 in software safe mode
over a light background showed both animations. All 144 corner samples
matched the background. The build is unsigned. Linux and desktops without
window transparency remain untested.

### Splash window corners (2026-12-11)

The Avalonia splash now requests a transparent native window and omits the
shadow that extended beyond the rounded border. On systems without window
transparency it falls back to the theme's panel color. On Windows, all four
outside corner pixels were black in `2026.12.11.2`. In `2026.12.11.3` all
four matched the light background in normal and software-rendered safe mode.
The Release shell suite passed 1,232 tests and both shared targets passed
160 tests each. Linux and non-composited desktops were not tested.

### Desktop reliability and operations (2026-12-11)

The review began with `development` and `beta` at `30f8bb0f1`. Commit
`bd8045bb3` covers inventory and console performance, `c9a8ffa5a` adds
startup and update checks, and `f9696086c` connects them to the desktop
and adds the inventory actions and UI tests. See the
[desktop guide](desktop-workflows.md) for workflow details.

- Load the saved credential profile away from the UI dispatcher. Use
  `--safe-mode` for software rendering without startup connections,
  automatic server retries or background update checks. Settings →
  Diagnostics shows recent launches, runtime versions and a redacted
  export. On Windows it can compare binaries with a trusted same-version ZIP.
- The original user's restart helper waits for a per-launch readiness signal.
  The verified installer keeps its in-memory list of replaced files and
  backups until the decision arrives. Failed startup triggers restoration
  before relaunching the prior build. Missing confirmation retains the backup
  without replacing files under an unconfirmed process.
- Ctrl+K, favorites, health and bulk VM actions use the shell's current
  inventory. Bulk operations are sequential, confirmed and revalidated.
  Snapshot scheduling uses the pool's VMSS implementation. Console sessions
  follow the active tab and pop-out, with explicit guest reconnect and
  cleared stale frames.
- `DesktopFeaturesTests`, pixel and updater tests cover state changes,
  retention, redaction, file comparisons, readiness and rollback. The
  Windows desktop features probe exercises the new controls, long certificate
  details and child-process exit, timeout and slow successful readiness.
  Local tests passed in both configurations with 1,232 shell and 160 shared
  tests on each shared target. The 5,000-VM tree probe allocated 2,105,152
  managed bytes per build, down from 2,292,800. The warmed console resize
  cycle fell from 23,042,221 to 592 managed bytes. These are synthetic
  Windows measurements and exclude GPU memory.
- All 31 Windows acceptance steps passed. After the last dialog and
  reconnect adjustments, both configurations of the shell tests passed
  again. All eight UI probes passed, including 24 desktop features checks.
  The unsigned local win-x64 package `2026.12.11.2` passed normal and safe
  startup, window responsiveness and clean shutdown. All 250 root binary
  and runtime metadata files matched the ZIP. A separate launch with a
  temporary profile and an intentionally held credential lock responded
  to a window message during the wait and signalled readiness after 4.3 s.
  ZIP SHA-256 is
  `6c124e5560e8804f01f99f629278a1d2d4f9841fda47d64d836b2a610f12787d`.
  Rollback tests used temporary files and synthetic child processes.
  An end-to-end update of an installed release remains untested.
- The 12 default-branch Dependabot alerts (31–42) identify two win-x86
  runtime packs for XenCenterLib.Tests. Both resolve to the first patched
  version 10.0.16 locally. Recheck Dependabot after integration. Live-pool
  operations, the reported Debian reboot issue, a real elevated update,
  Linux desktop behavior and Windows signing still need separate verification.

#### Saved server startup and test isolation (2026-12-26)

[PR #93](https://github.com/Narehood/xenadmin/pull/93) at `5e51575e4` appends
deduplicated server placeholders to the empty tree during startup. Live changes
still replace individual rows and preserve selection. Restoring 5,000 synthetic
endpoints took 321 ms before and 18 ms after in the headless constructor loop.
This excludes drawing the window, unlocking passwords and reconnecting.

`SavedServerStartupTests` covers locked and empty profiles, duplicate endpoints,
custom ports, selection and connection cancellation. The fixture uses explicit
temporary paths, restores the previous privacy settings after each model and
subscribes to layout changes just once. A temporary identity check exposed the
stale global binding in all three cases before the fixture fix. Native desktop
startup and live reconnect still need separate validation.

### Windows launch diagnostics and project review (2026-12-11)

Commits `05233f820`, `53c3c574f` and `383c84c7f` cover the dependency
refresh, shared library fixes and WinForms build changes. Commit
`05257634b` covers package validation and optional signing. See the
[review and validation record](reviews/2026-12-11-windows-startup.md) and
[Windows troubleshooting guide](windows-startup.md). The shell records
managed initialization failures before the splash, no longer holds the splash
for a forced 1.8 seconds, and establishes main-window shutdown before showing
the window. Windows packaging now checks a real desktop launch and shutdown
in a disposable profile. Release signing is available through Microsoft
Artifact Signing and disabled by default. No release was published.

Use SDK 10.0.405 and runtime 10.0.16. The desktop dependency refresh includes
Avalonia 12.2.1, updated portable lockfiles and regenerated notices. On machines
without aximp.exe, the WinForms build can generate RDP bindings using the
Framework importer in Windows PowerShell 5.1. Both application builds, the
shared and shell suites, all seven Windows editor probes and packaged startup
passed locally. Native Linux, actual signing, elevated update and live-pool
acceptance are still pending. The original intermittent failure was not
reproduced. Capture the affected file and exact Windows event if it recurs.

### November .NET servicing / 11 Dependabot alerts (2026-11-14)

Open alerts #20–#30 are SDK-selected runtime downloads in
`XenCenterLib.Tests/XenCenterLib.Tests.csproj`, all resolved at 10.0.14.
Six are `Microsoft.AspNetCore.App.Runtime.win-x86` and five are
`Microsoft.NETCore.App.Runtime.win-x86`. Each advisory’s first patched version
is 10.0.15. SDK 10.0.404, released with the November 10, 2026 security update,
selects .NET, ASP.NET Core and Windows Desktop runtime 10.0.15. `global.json`
now requires that SDK and still rolls forward only within the patch band.
Central System package pins stay at 10.0.13, and the portable lockfiles are
unchanged. The bundled-runtime notice identity is 10.0.15; its license and
third-party notice bodies match the restored 10.0.15 runtime package. Notice
fixtures reject 10.0.12, 10.0.13 and 10.0.14.

A forced locked restore with SDK 10.0.404 records these exact downloads under
`project.frameworks.net10.0.downloadDependencies`:

```json
[
  { "name": "Microsoft.AspNetCore.App.Runtime.win-x86", "version": "[10.0.15, 10.0.15]" },
  { "name": "Microsoft.NETCore.App.Host.win-x86", "version": "[10.0.15, 10.0.15]" },
  { "name": "Microsoft.NETCore.App.Runtime.win-x86", "version": "[10.0.15, 10.0.15]" },
  { "name": "Microsoft.WindowsDesktop.App.Runtime.win-x86", "version": "[10.0.15, 10.0.15]" }
]
```

Local checks: 14 redistribution-notice fixtures passed. `XenCenterLib.Tests`
Release passed 151 tests on `net10.0` and 151 on `net481`, with no skips.
`XcpNgCenter.Shell.Tests` Release passed 1,207 tests, including both
`LegalNoticeTests`, with no skips. No alert was dismissed. Dependabot closes
these after the updated graph is submitted on `development`. Framework-dependent
WinForms installs need .NET Desktop Runtime 10.0.15 or later. Already published
self-contained shell packages keep 10.0.14 until a new application package is
built and installed. No release was published with this change. Full WinForms
solution builds, hosted CI, and live-pool checks were not run locally.

### New VM media, firmware, TPM and CPU topology (2026-11-02)

Branch: `fix/new-vm-installation-media`, based on `development` at `8a0b9e871`.
The Avalonia New VM wizard previously skipped installation media and always
submitted no CD, BIOS, no additional vTPM and zero cores per socket. It now has
an installation/firmware step with an explicit empty-drive option, host-visible
ISO libraries and physical DVD drives, supported BIOS/UEFI/Secure Boot modes,
template defaults, and optional virtual TPM 2.0. Templates supplying a TPM retain
it without a duplicate request. CPU configuration includes startup/max vCPUs,
cores per socket and a calculated socket count, with template/host topology
validation. The confirmation page records the new settings; Back preserves
selections and changing hosts clears inaccessible media. Creation revalidates
media and advertised security capabilities. An explicitly chosen ISO can now
create a DVD drive for a custom template lacking one; no-media custom templates
keep their existing behavior. The WinForms wizard already exposed these setup
options and keeps its existing controls.

Proof: all 13 new `NewVmWizardTests`/`NewVmCreationMediaTests` cases pass.
Restoring the old creation arguments and custom-template drive guard causes four
of those cases to fail; the fixed Release and Debug shell suites each pass all
1,191 tests. Shared Release .NET 10 and Framework each pass 151 tests (2,684
passing suite executions, no skips). Locked restores preserve the portable
lockfiles. The native Windows `--new-vm` UI probe passes four checks against the
production window and renders media/security at 100/150/200% plus both new pages
at minimum size. The rendered media/security and CPU pages were visually
inspected. CI now runs that probe and uploads its screenshots. A loopback RPC
fixture observes actual bootable, read-only DVD creation and insertion of the
chosen VDI. Evidence: `artifacts/new-vm-20261102/`, including `before-fix/`,
`focused-final/`, `release/`, `debug/`, `shared/` and `ui-r2/`.

Limits: no live pool, guest installation, Secure Boot enforcement or TPM guest
attestation was exercised. Secure Boot still depends on guest UEFI certificate
provisioning; this change does not alter pool certificates. Full WinForms build
and hosted checks run in CI. This covers the specifically requested Xen
Orchestra setup gaps, not every advanced XO creation feature: multiple
disks/NICs, URL/PXE install selection, cloud-init and passthrough remain outside
this change. See [setup behavior and remaining scope](new-vm-setup.md).
Sol-loop round 1 approved the complete behavior diff with no findings
(`gpt-6.1-sol`, `xhigh`). The reviewer independently inspected the surrounding
code, callers, recorded test evidence and UI screenshots without rerunning the
suites. Review usage was not exposed. Implementation: `f2492729f`,
[PR #72](https://github.com/Narehood/xenadmin/pull/72). Initial hosted Windows and
Linux builds, tests, package smoke and CodeQL all passed on that submission.

PR #72 runtime review follow-up: Cursor C1 confirmed that the firmware platform
write could erase the earlier CPU-topology write before cache events arrived,
and that changing maximum CPUs could violate the clone's old topology. The
action now uses a compatible temporary topology when required, then explicitly
includes the requested cores per socket in the final firmware/platform payload.
No optimistic cache write is required. Cursor C3 and CodeRabbit's overlapping
boot-order finding are fixed: explicit CD installation on a custom template
without a DVD puts `d` (CD/DVD) first, preserving other boot methods; existing
DVD templates retain their order. Creation only uses DVD slots 0–3 and reports
an error if none is free. Cursor's suggested boot letters were reversed;
`BootDevice` and the XCP-ng documentation both identify `d` as DVD, `c` as disk.

Cursor C2's blanket certificate-field gate is declined: the current
[XCP-ng Secure Boot documentation](https://docs.xcp-ng.org/guides/guest-UEFI-Secure-Boot/#83-with-varstored--120-34)
states that newer `varstored` packages supply default certificates without pool
configuration. Empty `Pool.uefi_certificates` therefore does not prove that
Secure Boot cannot start. Existing help still requires certificate provisioning
and checking actual enforcement; no pool changes are made. Regression cases
cover explicit Secure Boot with the empty field and `auto` with/without pool
certificates. CodeRabbit's PV-label finding is fixed by hiding HVM firmware/TPM
controls for PV guests and reporting paravirtualized boot in confirmation.
The minimum height is reduced to 400 with scrolling content and a tested visible
footer; the None/no-drive description and screenshot-coverage wording are corrected.

Runtime regressions execute `SetVMParams`, `SetVMBootParams` and `AddCdDrive`
against loopback XAPI responses without cache events. The submitted action fails
nine of the expanded 25 cases; the corrected full Release/Debug shell suites
each pass 1,204 tests, including 26 New VM cases. Shared .NET 10/Framework each
pass 151 (2,710 suite executions, no skips). The native UI probe passes six
checks, including PV visibility and footer layout at 600x400; the media and PV
screenshots were inspected. Locks remain unchanged. Follow-up evidence:
`cursor-before-final/`, `cursor-release/`, `cursor-debug/`, `cursor-shared/` and
`cursor-ui/` under the same evidence directory. Sol round 2 approved these
corrections and the documented C2 disagreement with no findings. It independently
reran Release shell (1,204), shared .NET 10 (151) and Framework (151), inspected
Debug/before-fix evidence and the 600x400 media/PV screenshots. Usage was not exposed.

CodeRabbit's later vTPM follow-up is also corrected: when attachment was requested
but XAPI 23.11+ omits `create_vtpm` from the cloned VM's allowed operations,
`AssignVtpm` now fails explicitly instead of silently skipping the TPM. Three
loopback cases cover no request, rejected request and successful attachment; the
rejected-request regression fails with the old return and passes with the error.
The action's existing attachment order and background Logs reporting are retained;
keeping every creation wizard open through the background action is deferred.
No TPM rollback or VM-deletion behavior is changed. Final Release/Debug shell
suites each pass 1,207 tests, including 29 New VM cases; shared .NET 10/Framework
each pass 151 (2,716 executions, no skips). Evidence: `tpm-before/`, `tpm-after/`,
`final-release/`, `final-debug/` and `final-shared/`. Sol round 3 approved the
vTPM correction and accepted the background-wizard lifecycle as a deferred nit,
with no open blocker/should findings. It independently checked the final TRX
counts and before/after TPM evidence without rerunning suites. The loop ends
after three rounds with `gpt-6.1-sol`/`xhigh`; usage was not exposed. The final
diff grew from 718 to 994 insertions, chiefly runtime fixtures and the review
record. Hosted reruns remain pending; live-pool/guest limitations above remain.

### Core async HTTP follow-up and release preparation (2026-10-27)

Branch: `modernization/finish-core-20261027`, implementation `4ba76ffbf`, including
cleanup commit `be91521ec`. Shared `HTTP.HttpGetStreamAsync` now awaits TCP, proxy negotiation,
TLS, request writes and response headers through the existing protocol engine.
Graph polling awaits setup directly instead of scheduling a worker per fetch.
A positive timeout bounds the complete setup, including redirects; cancellation
or expiry closes its current transport. Handoff retires that deadline, while the
existing per-read XML body timeouts remain. Synchronous HTTP callers retain
native synchronous I/O and their existing transport timeouts.

Transport fixtures exposed and now cover a preexisting Digest parsing defect:
unquoted `algorithm=SHA-256` fell back to MD5. Both standard unquoted and legacy
quoted challenges now produce a SHA-256 response. Tests cover Basic/Digest,
proxy reconnect, redirect request rebuilding and recipient rejection, async-only
header I/O, body ownership, cancellation during headers/proxy/TLS setup,
setup expiry, actual TLS acceptance/rejection, and poller disposal before XML.
The shared transport fixtures run on both `net481` and `net10.0`.

Initial SDK 10.0.402 Windows acceptance passed all 29 automated checks: zero-warning/error
Release/Debug solution builds, 1,173 shell tests per configuration, 146 shared
.NET 10 and 145 Framework tests (2,637 passing executions, none skipped), both
configurations' WinForms probes, six UI modes, proxy authentication and a fresh
Windows package smoke. Portable locks are unchanged; trusted existing RDP interop
was reused. Evidence: `artifacts/modernization-core-20261027/acceptance-r1/`.
Validation ran on the identical behavior patch before the implementation commit.

The complete behavior diff received Sol approval in one core review round
(`codex`, `gpt-6.1-sol`, `xhigh`), following the earlier cleanup-only approval.
The reviewer inspected source and recorded test evidence without rerunning tests.
S1 was initially recorded as a nonblocking handoff timing follow-up. It is now
addressed in the Cursor review corrections below. Review usage was not exposed.
Hosted PR checks remain pending.

PR #71 servicing follow-up: hosted Linux Release/Debug each passed 1,167 tests
with three Windows-only skips, and shared .NET 10 passed 145 with one skip.
Package smoke then rejected bundled runtime 10.0.14 because the notices still
recorded 10.0.13. The runner selected SDK 10.0.403 through the existing patch
roll-forward policy. Microsoft released that SDK/runtime in the
[October 25 out-of-band security update](https://devblogs.microsoft.com/dotnet/dotnet-october-2026-oob-security-updates/).
The minimum SDK and bundled-runtime notice generator now select 10.0.403 and
10.0.14. Exact notice fixtures require 10.0.14 and reject both 10.0.12 and
10.0.13; managed package pins are unchanged. Refreshed SDK 10.0.403/runtime
10.0.14 acceptance passed all 29 checks and the same 2,637 suite executions in
`artifacts/modernization-core-20261027/acceptance-r2-servicing/`. Sol core round 2
approved this servicing delta, independently ran all 14 notice fixtures and
matched both notice bodies against the restored runtime package.

Cursor subsequently requested changes on `e93b4b6`: the handoff race, raw
unsupported Digest algorithms/adjacent directives, and Framework DNS wait
cancellation. These overlapped with CodeRabbit's recorded follow-ups;
the unsupported-algorithm case adds an explicit authentication correctness issue.
All three are corrected in `7ba5a6f84`: setup retires abort ownership before its final
token check; the quote-aware parameter reader accepts compact commas and rejects
unimplemented algorithms before sending credentials; Framework async callers can
cancel the connect wait while a late resolver/socket failure is observed. The
new proxy regressions fail four cases on each runtime before the correction and
pass afterward. Exact SHA-256 response assertions, a cancellation-before-handoff
case and a deterministic pending-Framework-connect case cover the corrected
boundaries. Focused transport suites pass 18 .NET 10 / 19 Framework cases.
The previously deferred Digest-response assertion is included because parameter
parsing now changes; populated-summary assertions remain a test follow-up.
Integrated post-Cursor acceptance passed all 29 automated Windows checks with
SDK 10.0.403/runtime 10.0.14: zero-warning/error Release/Debug solution builds,
1,178 shell tests per configuration and 151 shared tests per framework (2,658
passing executions, none skipped), both configurations' WinForms probes, all
12 proxy cases, six UI modes and a fresh package smoke. Portable lockfiles are
unchanged; trusted RDP interop was reused. Sol core round 3 approved `7ba5a6f84`,
marked S1/C1/C2 resolved and found no new issues. It independently reran the
Release shell (1,178), shared .NET 10 (151) and Framework (151) suites with no
failures or skips, and inspected the integrated acceptance evidence. The loop
is complete: one cleanup round plus three core rounds, all with
`gpt-6.1-sol`/`xhigh`; usage was not exposed. Hosted reruns remain pending.
Evidence is under
`artifacts/modernization-core-20261027/cursor-before/`, `cursor-after/` and
`acceptance-r3-cursor/`.

The user confirmed core modernization/release readiness as this pass's scope
and reconfirmed that no disposable environments are available. Physical Windows/Linux desktops,
live-pool/reboot diagnosis, native RDP login and real updater/UAC/rollback/restart
remain pending. No production-readiness claim follows from automated
checks. Generated synchronous connection/event/action compatibility is retained;
extended DR, embedded RDP/tool parity and deferred installer/signing work require
their separately documented requirements and acceptance. No release is published
by this follow-up.

### Shell cleanup and allocation optimization (2026-10-27)

Local branch: `cleanup/sol-loop-20261027`, based on merged `development`
`0f97cc544f223bc14d381eea3565e000f166628d`. This is a bounded maintenance pass
over read-only shell detail summaries and RRD sample merging.

Eleven pool/host/VM/SR lookups now use the existing typed cache index instead of
copying and scanning whole inventory arrays. Null, empty and missing references
retain their existing fallback behavior. Console summaries use `ResolveAll`
directly: it already omits unresolved references and returns a list. Removed the
unused `InfrastructureTreeBuilder.ReplaceRoots` method and its import; current
inventory updates continue to use the node-preserving updater.

RRD merging now tracks timestamps in a local set instead of scanning all retained
points for each incoming sample. The redundant incoming sort is removed; the
final newest-first sort and archive limit remain. Existing values win over an
overlapping response, and the first incoming value wins for a new timestamp.

Regression coverage: `SummaryAllocationTests` builds all four production VM
summaries before and after adding 5,000 unrelated cached VMs. Restoring the old
VM lookups makes that regression fail (4,832 to 164,832 allocated bytes per
refresh); the indexed implementation passes. `RrdSeriesMergeTests` covers
overlaps, incoming duplicates, ordering, input preservation, empty updates,
zero/reduced limits and self-merge. The full locked Release solution build passes
with zero warnings/errors, reusing the existing trusted RDP interop assemblies
with `SkipRdpAxImp=true`. Shell Release and Debug each pass 1,157 tests; shared
.NET 10 / Framework pass 133 / 132 (2,579 passing executions, none skipped).
Portable lockfiles are unchanged. Evidence is under
`artifacts/sol-cleanup-20261027/`. Sol-loop round 1 approved the behavior diff
with no findings (`codex`, `gpt-6.1-sol`, `xhigh`); the reviewer checked existing
build/TRX evidence without rerunning it. No review-driven behavior changes were
needed, and usage was not exposed.

Limits: allocation coverage uses synthetic cached inventory, not a live pool or
desktop benchmark. RRD sorting remains; no end-to-end polling speedup is claimed.
WinForms and shared mutation/security code are unchanged by the cleanup.
Implementation: `be91521ec`, now included in the core follow-up branch above.
No release, profile access or live-pool operation was performed by the cleanup.

### Sol repository review and fixes 2026-10-22

The [repository review and remediation record](reviews/2026-10-22-sol-repository-review.md)
covers `development` at `d831f0b892b3186b79a13bac5aefbde3b6827860`.
Sol confirmed all nine findings (four P1, five P2) and implemented fixes in the
feature branch `fix/sol-review-20261022` after the user authorized proceeding
without Opus. Both configured
Opus providers failed before producing results; no independent Opus review is
claimed. Implementation commits: `e6f409a06` (F01/F05), `3893814a7` (F02),
`e737660ab` (F03), `782bfa10c` (F06-F08), `bd13a703c` (F04/F09).
The branch targets `development`; no release or deployment has been made.

Changes: untouched shell VM Properties no longer queues CPU/memory changes;
live memory edits preserve static limits and cannot restart a guest. Import
rollback deletes only VDIs created for the current VM and does not mark reused
disks as owned. Shared HTTP rejects TLS downgrade/untrusted redirects while
allowing captured authenticated pool members and updating destination headers.
WinForms PowerShell plugins encode commands and preserve substituted values as
literal data. Snapshot Revert/Delete await confirmation and revalidate targets.
XVA verification checks missing declarations; report ZIP replacement is atomic;
OVF transform commits its output before deleting its source. WinForms saved
credentials use authenticated, salted, iterated `wp2` protection with legacy
batch migration and atomic settings writes.

Coverage: `ReviewVmPropertiesTests`, `ReviewImportOwnershipTests`,
`ReviewHttpRedirectTests`, `ReviewSnapshotTests`,
`ReviewArchiveRegressionTests`, `PasswordCredentialProtectionTests` and the
built WinForms `--review-fixes` probe. The probe runs in both configurations as
part of the acceptance runner. Initial submission `f6b90d3bd` passed all 29
Windows automated acceptance checks:
zero-warning/error Release/Debug solution builds, 1,134 shell tests per
configuration, 132 shared .NET 10 and 131 Framework tests (2,531 executions,
none failed/skipped), both built WinForms probes, six UI modes, proxy and fresh
Windows package smoke. Portable locks are unchanged; trusted existing RDP
interop was reused. Local acceptance ran on the identical patch before commit;
all 23 production/test/tool files matched byte for byte. Hosted Windows/Linux
and CodeQL checks subsequently passed on `f6b90d3bd`; see follow-up below.

Limits: real profiles and pools were not used. `wp2` entries cannot be read by
older WinForms builds; the shell `mp2` format is unchanged. A plugin function
attribute now denotes a command name; data belongs in its parameter array.
Redirect aliases/custom ports need live acceptance. OVF transformation is not
atomic across an entire file batch and descriptor save. Snapshot confirmation
does not automatically create a safety snapshot. Native Linux, physical
desktop, live-pool and real updater/UAC acceptance remain pending. The separate
reported reboot hang is not resolved. Original baseline evidence:
`artifacts/repo-review-20261022/`; fix validation:
`artifacts/sol-review-fixes-20261022/acceptance-r1/`.

PR #70 review follow-up, implementation `461cf972d`: all seven inline threads
were checked against
`f6b90d3bd`; they describe six distinct valid issues (two overlap on locked-disk
cleanup). Corrections cover all PowerShell quote aliases and bulk payload
transport/cleanup, production CD ownership, authoritative bounded VDI cleanup,
IPv6/IDN redirect normalization, and output rollback after source deletion
failure. VM memory validation now rejects the whole draft before action
construction and explains that nothing has been applied. Ownership comments
refer to the client's GetIsOwner deletion path, not an unverified server cascade.
The [report](reviews/2026-10-22-sol-repository-review.md#pr-70-review-follow-up)
links every thread and its regression. All 84 touched C# methods/constructors
have audited XML summaries and matching parameter documentation; legacy hash,
framework, restart, probe usage and PowerShell help comments are refreshed.
Fresh follow-up Windows acceptance passed all 29 checks: zero-warning/error
Release/Debug builds, 1,139 shell tests per configuration, 133 shared .NET 10
and 132 Framework tests (2,543 executions, none failed/skipped), both built
WinForms regressions, all six UI modes, proxy and fresh package smoke. Portable
locks are unchanged; trusted RDP interop was reused. Evidence:
`artifacts/pr70-followup-20261022/acceptance-r1/`. The run started on the dirty
patch at `f6b90d3bd`; implementation `461cf972d` was committed during validation.
Hosted checks passed on `f6b90d3bd` and all eight subsequently passed on `f117238`.
No real profile/pool or manual desktop/updater acceptance was performed.

Additional CodeRabbit follow-up on `f117238`, implementation `4d740a424`: run the
memory action first in the Properties stop-on-error batch, so stale-memory
rejection cannot follow a saved name. A real-batch RPC regression covers both rejection before any mutation and
successful combined edits. A frozen general-save comparison snapshot prevents
an immediate memory cache update from causing a second write of the old limits;
the regression also exercises that cache timing and preserves an external memory
change before name-only Apply. Reject missing/empty/whitespace redirect locations
before reconnecting, covered by nine production CONNECT/GET/PUT cases. Remove a
duplicate `ComputeHash` parameter tag and extend the Roslyn audit to detect
duplicates; all 85 touched C# methods/constructors pass. These runtime regressions
fail against the prior behavior. Evidence: `artifacts/pr70-final-review-20261022/`.
Final Windows acceptance passes all 29 checks: zero-warning/error solution
builds, 1,152 shell tests per configuration, 133 shared .NET 10 and 132 Framework
tests (2,569 passing executions), both WinForms probes, all six UI modes, proxy
and fresh package smoke. Locks are unchanged and trusted RDP interop reused.
Evidence: `artifacts/pr70-final-review-20261022/acceptance-final/`. The run began
on the dirty patch at `f117238`, with `4d740a424` committed during validation;
later changes are documentation only. Hosted checks must rerun after pushing.
The property batch is not a transaction across all subsequent server RPCs;
other acceptance limitations above remain.

### October .NET servicing / 18 Dependabot alerts (2026-10-14)

Implementation: `429e4c328`, on `security/dotnet-10-october-servicing`.
All 18 open alerts (#2–#19) affect SDK-selected .NET 10 runtime packs at
10.0.12. SDK 10.0.402 selects patched .NET, ASP.NET Core and Windows Desktop
10.0.13; all three alerted packages now resolve to that exact version in the
shared-test restore graph. Central System/compatibility pins, affected portable
locks and all 50 application notices are refreshed. A package regression rejects
the previous unpatched runtime. See the [alert mapping and validation record](reviews/2026-10-14-dependabot-dotnet-servicing.md).

All 27 Windows acceptance checks pass on the clean implementation commit:
zero-warning Release/Debug solution builds, 1,105 shell tests per configuration,
113 shared .NET 10 and 112 Framework tests, WinForms/proxy checks, six UI modes
and a fresh self-contained package smoke pass. The package carries runtime
10.0.13; portable locks stay unchanged during acceptance. Evidence:
`artifacts/dependabot-servicing-20261014`. Existing trusted RDP interop was reused.
Independent dependency review found no defects. Hosted Windows/Linux, CodeQL and
dependency submission pass on `754ef3aab`. Alerts close after the graph refreshes on
`development`; no alert was dismissed. Existing installations require a new
self-contained application release or installed Desktop Runtime 10.0.13 or later.
No release publication or live-pool/manual desktop acceptance was performed.

PR #69 review follow-up: CodeRabbit's coverage objection conflates framework
references with the SDK's separate runtime downloads. A fresh forced locked
restore again selects all three alerted families at 10.0.13. The review record
now includes the exact assets excerpt, reproduction commands, upstream SDK source
and comment dispositions. No dependency or application correction is needed;
both required suites pass again (1,105 shell, 113 .NET 10 / 112 Framework), with
portable locks preserved. Evidence: `artifacts/dependabot-pr69-review`.
Current-head hosted checks remain pending for this documentation update.

### Shell console crash in regular release (2026-10-08)

The user reported a silent console/startup exit in regular `v2026.10.8.256`,
source `ca412a4c8`, installed through the shell updater on another Windows PC.
Their Event Viewer stack matches a local native reproduction: console geometry
calculation changes the visual's interpolation mode during rendering, and
Avalonia 12 throws `Visual was invalidated during the render pass`.

Implementation: `9f5f0d051`, in [PR #68](https://github.com/Narehood/xenadmin/pull/68).
Geometry calculation is now pure and image filtering is scoped to the drawing
context. Five rooted-compositor regressions
fail before and pass after the fix, covering fractional fitting at four display
scales and frame/fit transitions. A native Windows probe passes 120 frame/cursor
updates and repeated resizes. All 27 automated acceptance checks pass on the
clean implementation commit: zero-warning Release/Debug solution builds,
1,099 shell tests in each configuration, 113 .NET 10 and 112 Framework shared
tests, WinForms/proxy checks, six UI probes and a fresh Windows package smoke
pass. Portable locks are preserved. Evidence:
`artifacts/console-crash-acceptance-20261008`. See the
[crash review record](reviews/2026-10-08-console-render-crash.md) for evidence,
the reversible startup workaround and remaining affected-machine/live-pool
limits. No saved profiles or credentials were changed locally.

PR #68 review correction: `52084ad84` leaves the visual's bitmap interpolation
unspecified while keeping aliased edges. Avalonia's compositor and Skia option
merge retain an already specified visual mode, so the initial constructor's
`None` blocked smoothing. Four contrasting-pixel regressions fail before the
correction; all 11 console cases pass afterward, including two sharp whole-pixel
cases and unchanged visual state. Both shell configurations pass 1,105 tests;
shared .NET 10 / Framework pass 113 / 112. All 27 fresh acceptance checks pass on
the clean correction, with zero-warning solution builds, preserved locks and a
fresh package smoke pass: `artifacts/pr68-filtering-acceptance-20261008`.
A native Windows probe loads the extracted package's shell assembly and passes
120 frame/cursor updates and repeated resizes. Exact package/assembly evidence:
`artifacts/pr68-filtering-review-20261008/native-package-probe.json`.
Current-head hosted checks and review remain pending. The linked crash record includes
the verified upstream sources, coverage and remaining live-profile limits.

### Branch cleanup and async graph follow-up (2026-10-08)

The user requested local/GitHub branch cleanup and chose further async cleanup.
All 16 local feature branches were ancestors of current `development`
(`2d15539bbcca3db84373b74d1aaa83066e164ea1`) and matched their GitHub tips, with
no open PR referring to them. Those local and remote refs were removed; remote
deletion was atomic and guarded against tip changes. The clean `artifacts/pr52-review`
and `artifacts/pr53-review` worktrees retain their files at detached commits.
`development`, `beta`, `2020.03` and four unmerged remote feature/security branches
remain. Cleanup tip evidence: `artifacts/branch-cleanup-20261008/integrated-branches.json`.

Implementation: `c1b1ab355`, on `modernization/async-rrd-polling`. Initial and
incremental RRD XML body reads now await both nodes and text values, freeing
workers during body waits. Cancellation closes the stream, polling completion
includes active reads, and late fetched results cannot update retired archives.
Async fetch diagnostics retain elapsed time and report unknown allocation even
when a continuation returns to the original thread. The shared synchronous
connection/proxy/TLS/header setup remains on a worker with its existing policy;
main connection/event and action workers remain synchronous compatibility paths.

Both fragmented async-only body cases failed before the change. All 33 focused
polling/history/diagnostic cases pass afterward, including unfinished text-value
cancellation, started-poller completion, late responses, archive resolutions and
DST history. See the [follow-up record](reviews/2026-10-08-async-rrd-polling.md)
for full acceptance evidence and remaining limits. Live pool timings, physical
desktop acceptance, actual updater/UAC/rollback/restart and guest reboot diagnosis
remain pending. Installer modernization and signing remain deferred.

All 27 full local acceptance checks pass, including zero-warning Release/Debug
solution builds, 1,067 shell tests in each configuration, 113 shared .NET 10 and
112 Framework tests, WinForms/proxy checks, six UI modes and a fresh Windows
package smoke pass. Portable locks are preserved. Two final production-parser
boundary cases pass in both refreshed shell configurations: 1,069 tests each,
with no warnings, failures or skips. See the review record for exact
source/package provenance.

PR #66 review correction: `76d0c4b78` restores the HTTP stream's receive timeout
for each asynchronous RRD body read. A silent fetch closes and returns failure
without cancelling the poller, while progressing fragments can exceed a single
timeout window in total. Non-timeout streams retain their behavior. Both stalled
full/incremental regressions fail before the correction; all 47 focused cases
now pass, including healthy retries, unfinished text, both read overloads and
prompt disposal/cancellation. Both shell configurations pass 1,081 tests each;
shared .NET 10 / Framework pass 113 / 112. Fresh implementation acceptance
evidence: `artifacts/pr66-review-20261008-acceptance`. All 27 checks pass with
zero-warning Release/Debug solution builds and preserved portable locks. The
linked review record documents the finding and remaining live/desktop limits.

### Current beta publication (verified 2026-10-08)

The paste follow-up [PR #65](https://github.com/Narehood/xenadmin/pull/65) is merged
into `development` as `2d15539bb`; `beta` points to that same commit.
[Beta v2026.10.4.249](https://github.com/Narehood/xenadmin/releases/tag/v2026.10.4.249)
was published on October 4 at 17:06:50 UTC. The source-head
[Windows/Linux validation](https://github.com/Narehood/xenadmin/actions/runs/37218541493),
[CodeQL](https://github.com/Narehood/xenadmin/actions/runs/37218537588) and
[publication workflow](https://github.com/Narehood/xenadmin/actions/runs/37219107004)
all completed successfully. The earlier publication hold below is a dated
snapshot. These hosted results do not complete the manual acceptance gates.

### Paste status follow-up before beta publication (2026-10-04)

PRs [#63](https://github.com/Narehood/xenadmin/pull/63) and
[#64](https://github.com/Narehood/xenadmin/pull/64) are merged into `development`.
The beta branch was advanced to the combined merge `021fbce8d`, whose tree matches
the reviewed #64 head. Fresh beta CI exposed an intermittent paste progress
callback overwriting the terminal result. Publication was held for this fix;
the original beta remains available for testing.

Implementation: `260accfdc`, on `fix/console-paste-completion-progress`.
Progress writes, operation retirement and terminal publication share a lock;
success, cancellation and failure retire callbacks before notifying observers.
Disposal follows the same ordering, with cancellation outside the lock.
Five deterministic cases cover reentrant terminal notifications, a later
clipboard operation and disposal. Three terminal cases fail before the fix;
all 59 focused paste cases pass afterward without warnings or errors. Independent
agent review found no defects. See the [follow-up record](reviews/2026-10-04-paste-progress-release-followup.md)
for the original hosted failure and regression evidence.

Full acceptance is tracked in `artifacts/paste-progress-complete-20261004` and
the follow-up PR; verify current-head Windows/Linux, CodeQL and exact beta
package results before publication. Physical desktop/scaling, actual updater/
UAC/rollback/restart, native RDP/guest reboot and live-pool acceptance remain
pending. Installer modernization/signing remain deferred; the next build is a
testing beta, with manual sign-off still required for a final release.

### Latest stable platform migration (2026-10-04)

The next platform migration in [PR #64](https://github.com/Narehood/xenadmin/pull/64)
follows the tested beta at `c9911533c`, on branch
`modernization/latest-stable-platform`. It upgrades Avalonia to 12.1.3,
SkiaSharp/native assets to 4.153.1, HarfBuzzSharp/native assets to 14.2.1.301,
D-Bus to 0.95.1, and xUnit to the v3 MTP-off package 4.0.1. Transitive compatibility
dependencies, central pins, locks and all 50 application redistribution notices
are refreshed. Focus, clipboard, decorations, placeholders, text shaping and
rendering-test dispatch are migrated to the current APIs. Shared libraries
retain both Framework 4.8.1 and .NET 10 targets.

See the [migration record](reviews/2026-10-04-latest-stable-platform.md) for
upstream sources, regression evidence, current validation and remaining limits.
Implementation: `afcff7dd1`. All 27 local checks pass: zero-warning builds,
1,056 shell tests per configuration, 113 .NET 10 and 112 Framework shared tests,
WinForms checks, all six UI probe modes and fresh Windows package smoke.
Evidence: `artifacts/latest-stable-complete-20261004-r3`, plus a warning-free
PNG encoder probe in `artifacts/latest-stable-png-api-20261004`. No stable package
updates or known NuGet vulnerabilities remain in the audited graphs.
The follow-up targets `development` and depends on PR #63; merge the parent first
and check the upgrade PR's current-head Windows/Linux, CodeQL and review results.
The initial Linux shared restore exposed a Windows-only inferred Framework RID;
`1d996b507` makes the restore RID list explicit on all hosts. Both shared suites
pass again locally and the portable lock stays unchanged. CodeRabbit's initial
file/capacity skip remains a review availability limitation.
The user reports that the published beta seems to work; the full manual release
checklist remains pending. This follow-up does not replace or publish that beta.

### PR #63 release candidate cleanup (2026-10-04)

[PR #63](https://github.com/Narehood/xenadmin/pull/63) targets `development`.
The supported WinForms client and additive Avalonia preview retain their shared
.NET 10/Framework contracts. This pass fixes capture duration during output
draining, rejects malformed report rows, avoids repeated statistics sorting and
RPC allocations, and consolidates release-note generation with bounded Git
history and reachable release tags. Avalonia is updated to 11.3.22, log4net to
3.5.0, and test tooling to current compatible versions. All affected lockfiles
and exact redistribution notices are refreshed. The dependency audit reports
no known vulnerabilities at the time of this pass.

See the [cleanup and release evidence](reviews/2026-10-04-pr63-release-cleanup.md)
for regressions, dependency sources, validation and the implementation commit.
Implementation: `00d15d58e`. All 27 local acceptance checks pass: zero-warning
Release/Debug solution builds, 1,056 shell tests each, 113 shared .NET 10 and
112 Framework tests, WinForms/proxy checks, all six UI modes, and fresh Windows
package/legal/startup verification. Evidence:
`artifacts/pr63-cleanup-complete-20261004`; portable locks are preserved.
Hosted Windows/Linux and CodeQL also pass at `89c52b72d`. Cursor approved that
cleanup; CodeRabbit found one valid release-rerun tag baseline issue, fixed in
`2b962b007` with a failing-before/passing-after regression in both publication
modes. All seven release-note fixtures pass. Final-head checks and review
dispositions are tracked in the cleanup record and PR.
Current acceptance documentation describes the refreshed versions and fixtures.
Use that record and final-head hosted checks when assessing readiness; older
validation counts below are dated snapshots.

Earlier ownership/review fixes are implemented in `18b4052b1`, `5f6ffd530`
and `dd963ddba`. The [review follow-up](reviews/2026-10-03-pr63-review-followup.md)
records dispositions and regressions, including borrowed-client preservation,
repeated retries, elevated logout and WinForms metadata client disposal.
The [async/startup/capture record](reviews/2026-10-02-async-winforms-performance.md)
and [original modernization record](reviews/2026-10-02-legal-console-rpc-performance.md)
retain earlier implementation and acceptance evidence. Current operational
contracts are in [RPC transport](rpc-transport.md),
[capture](performance-capture.md) and [legal maintenance](legal-notices.md).

The candidate remains unsigned. Installer modernization/signing are deferred
at the user's direction; no disposable pool is available. Physical desktop and
scaling, actual MSI/updater/UAC/rollback/restart, live-pool performance/recovery,
native RDP and guest reboot checks remain pending. Startup hardening does not
establish a resolution of the reported Debian reboot hang. Main connection/event
and administrative action workers, plus RRD HTTP/XML parsing during active
phases, retain synchronous compatibility paths. TLS loopback coverage observes
chain policy without provisioning an OS-trusted root with an unreachable CRL.

### PR #62 Cursor review fixes (2026-10-01)

Implementation: `2523d9f84`, in [PR #62](https://github.com/Narehood/xenadmin/pull/62).
The later Cursor review identified two valid issues in the consolidated head.
Their [dispositions and regression evidence](reviews/2026-10-01-pr62-review-followup.md)
supersede the earlier consolidation snapshot that had no code findings.

A failed inventory rebuild is now caught/logged per connection, while the rest
of the batch proceeds. Failed work stays pending until another notification
schedules a turn; newer notifications win, and persistent failures do not
create automatic retry loops. Mapped IPv6 input now requires canonical spelling
before mapping. The RDP dialog displays the exact authority used by the client,
updates normalized address/port fields and stays open for another confirmation.
Editing fields refreshes the preview and clears the previous review notice.

The initial regressions reproduced ten failures; all 47 focused cases now pass.
Full local acceptance passes all 24 automated checks: locked restore, both full
solution builds, 977 shell tests per configuration, 73 shared tests per framework,
333 lifecycle/designer and 23 archive checks per WinForms configuration, all
32,138 resources in 289 sets, proxy checks, six UI modes, Windows package
validation/startup and unchanged portable lockfiles. The actual RDP dialog now
passes 12 checks at three render scales. Trusted local RDP interop was reused.
Check current-head Windows/Linux and CodeQL results before merge. CodeRabbit's
file/capacity skip remains a review availability limit; Cursor review sign-off
remains the reviewer's decision. Physical desktop, Visual Studio, updater/UAC,
actual RDP guest login and live-pool acceptance remain pending.

### Consolidated modernization final review (2026-10-01)

The user requested one final-review PR and asked for comment resolution before
consolidation. All comments, submitted reviews and inline threads on #58?#61
were checked first: each PR has only a CodeRabbit notice that draft review was
skipped; there are no code findings or unresolved threads. See the
[comment dispositions and consolidation record](reviews/2026-10-01-pr58-61-consolidation.md).
A bot success status does not establish that those draft changes were reviewed.

[PR #62](https://github.com/Narehood/xenadmin/pull/62), branch
`modernization/final-review`, contains all six commits from the stack and targets
`development` directly. Rebase onto current integration head
`1c1ab84b3facad3de087c971a8d1be68cb214e69` is already up to date; there are no
implementation conflicts or omissions. Original branches/commits are preserved.
The combined PR replaces the old per-layer merge sequence below and is ready
for final review. CodeRabbit attempted review but skipped it because 184 files
exceed its 100-file limit and review capacity is unavailable; it produced no
code findings. Its success status is not a completed review or approval.

Fresh combined local acceptance passes all 24 checks: both full solution
configurations, both required test suites (963 shell cases per configuration,
73 shared cases per framework), 333 lifecycle/designer and 23 archive checks
per configuration, all resources, proxy and six UI modes, package validation
and startup. Portable lockfiles are unchanged; trusted local RDP interop was
reused. Source comparison confirms only handoff/review documentation changed
in consolidation; a focused source/coverage review found no new correction.
Check hosted Windows/Linux and CodeQL results on the current #62 head before
merge. Original PRs are superseded by #62 and their branches remain available.
No integration merge, release or live-pool operation is part of consolidation.

### IE plugin tabs archived outside builds (2026-10-01)

Implementation: `56cfa2be6`, submitted as
[original PR #61](https://github.com/Narehood/xenadmin/pull/61).
Now included in the consolidated final-review branch described above.

The user chose to remove IE browser plugin tabs from the shipped clients while
preserving their source. The browser host, tab/scripting/authentication bridge,
credential dialog and resources are moved byte for byte to
[the archive](../legacy/disabled-features/ie-plugin-tabs/README.md), outside every
project root. Pool plugin-secret helpers are extracted there too; the archive
also records the removed MainWindow, loader, manager and Pool integration.
No build/package contains this implementation and no registry flag enables it.
This supersedes the earlier plan to retain the WinForms IE path.

The separate menu/command extension system keeps its existing opt-in policy.
Mixed manifests skip archived tabs and preserve valid menu commands; tab-only
plugins remain disabled with a visible archive error. Normal VM, host and
driver-domain console tabs no longer have plugin replacements. Existing
server-side secrets are untouched; no live pool/profile was used for validation.
Restoring browser integration requires deliberate source integration and a new
design/review for an actual requirement; archived code is reference only.

The native archive probe rejects the pre-archive binary and passes **23 checks
per configuration** on the new Release/Debug builds: compiled type/resource and
integration exclusions, absent pool-secret helpers, tab-only errors, retained
mixed/menu/grouped commands and malformed-feature rejection. CI and platform
acceptance run this mode. MSBuild item inspection confirms archive exclusion.
The full local acceptance pass succeeds: locked restore, both solution builds,
**963 shell tests per configuration**, **73 shared tests per framework**,
333 lifecycle/designer checks per configuration, **32,138 resources in 289
active sets**, proxy checks, all six UI modes, Windows package validation and
startup. Seven acceptance failure/coverage fixtures pass; portable lockfiles
and trusted reused local RDP interop remain unchanged. Physical desktop,
Visual Studio and live-pool release acceptance remain pending; check hosted
Windows/Linux results on the current PR head before merge.

### External Remote Desktop and remaining parity strategy (2026-10-01)

Implementation: `66e23e5f9`, originally stacked after #59 in PR #60.
Now included in the consolidated final-review branch described above.

The VM Console toolbar now offers **Remote Desktop…** for a connected running
guest. A review dialog suggests validated guest-reported addresses and accepts
a manual IPv4/IPv6 address and port. The selected VM, cache identity, connection
and power state are checked again after review. Windows launches system
`mstsc.exe` with a credential prompt; Linux launches system Remmina using a
credential-free RDP URI. Arguments are separate, no shell is involved, and no
hypervisor credentials or certificate-bypass flags are passed.

Twenty-seven endpoint/identity/draft checks and seven actual RDP dialog checks
pass. Windows CI and local acceptance run the new dialog mode. Missing clients
produce visible guidance. Actual Windows/Linux guest login, IPv6 reachability
and Linux Remmina/plugin availability remain manual checks. The shell connects
directly to the guest; embedded RDP and hypervisor tunneling are not implemented.
See [Remote Desktop](remote-desktop.md).

The integrated local acceptance pass succeeds: locked restore, both solution
builds, **963 shell tests per configuration**, **73 shared tests per framework**,
333 lifecycle/designer checks per WinForms configuration, full resources,
proxy/editor probes and Windows self-contained package validation/smoke.
After separating the new probe modes, the inventory mode passes 189 checks and
the RDP mode passes seven; acceptance failure/coverage fixtures were rerun.
Portable lockfiles and trusted reused RDP interop are unchanged. Hosted Linux
and Windows results must be checked on the PR heads before merge.

The [remaining parity plan](modernization-remaining-plan.md) defines the plugin/
external-tool strategy and staged DR scope. The subsequent IE archive decision
supersedes the original plugin-tab retention plan; arbitrary legacy tool
templates retain their supported WinForms path. Live halted recovery,
source fencing and storage isolation must be proven before adding appliance,
snapshot, special-hardware or running-guest recovery. No production pool, user
profile, external RDP client or release was changed during validation.

### Inventory refresh responsiveness (2026-10-01)

Implementation: `7819fcd1c`, submitted as
[original PR #59](https://github.com/Narehood/xenadmin/pull/59).
Now included in the consolidated final-review branch described above.

Inventory notifications now coalesce by connection into one UI refresh per
dispatcher turn. Notifications arriving during a refresh schedule another turn.
Queued callbacks retain their originating connection; disposed, removed and
replaced server connections cannot rebuild stale inventory.

The builder resolves VM/SR placement once per object. The tree updater retains
existing nodes and containers, updates changed metadata, moves/adds/removes
children without a collection Reset, and detaches migrated objects before
attaching them to another parent. The main view model still refreshes details
when the selected node instance stays the same. Selected guests keep their
identity; their destination path expands after a move.

Twenty focused inventory/scheduler/updater checks pass. The production TreeView
probe measures both replacement and reuse with the same current builder: a
64-host/5,000-VM refresh falls from **143.9 ms to 22.1 ms** median in the final
synthetic run. It verifies burst coalescing, changed metadata, selection,
collapsed hosts and migration. The [performance record](performance-baseline.md)
retains all samples and limitations. Windows CI and platform acceptance now run
the inventory layout probe. Live event streams, detail-pane costs, fully expanded
large trees and physical desktop responsiveness remain acceptance work.

### Host maintenance VM lookup follow-up (2026-12-26)

At `e1c5ec15`, reading 250 saved UUIDs from three lists copied the 5,000-VM
cache 250 times. `Host.GetVMs` now takes one fresh snapshot per nonempty list,
or three copies in that example. It scans directly for a single ID. Longer
lists keep the first ordinal match for each requested UUID, then return VMs
in saved order, deduplicated by opaque reference. The save path still sees
the unfiltered lists. Power-state checks and both clients' residency checks
remain at their existing call sites.

`HostMaintenanceVmTests` covers allocation growth with unrelated VMs,
empty and missing entries, duplicate identities, changed power states,
migration, replacement and disconnect. Snapshots contain mutable VM objects.
The offline checks do not exercise concurrent event delivery, a live pool,
the desktop confirmation dialogs or actual migrations.

### WinForms designer audit completion (2026-10-01)

Implementation: `c26bd791e`, submitted as
[original PR #58](https://github.com/Narehood/xenadmin/pull/58).
Now included in the consolidated final-review branch described above.

All **297 remaining WFO1000 declarations** have been audited against their
constructors, setters, callers and generated designer assignments. The project
suppression is removed. Runtime models, actions, connections, wizard results and
credentials are explicitly hidden; existing graph/control references and
resource-backed settings remain visible. Sixteen verified defaults and two
serialization/reset hook pairs complete the inventory. Generated designer files
and resources are unchanged. See the [audit record](reviews/2026-10-01-designer-completion.md).

`MemorySpinner.Increment` now returns its configured byte input so designer
replay cannot feed a displayed MB step back into the byte-based setter. Explicit
legacy GB assignments remain serializable. Reset restores the original numeric
step and clears the configured input. `DataGridViewEx.Enabled` uses framework
local-state omission and its custom setter on Reset, preserving inherited
disabled-parent behavior and the enabled header style.

The lifecycle/designer probe grows from 239 to **333 passing checks** on Release
and Debug. The spinner regression first reproduced 12 failures against the old
binary. New checks cover byte replay, GB thresholds, reset, inherited Enabled,
verified defaults, graph references/resources and hidden credential metadata.
Both solution builds, full resource probes (**32,240 resources in 290 sets**) and
locked restore pass; there are no WFO1000 diagnostics. Local builds reuse the
unchanged trusted RDP interop via `SkipRdpAxImp=true`; existing ACL warnings
remain. Evidence is under ignored `artifacts/modernization-20261001/`.

Actual Visual Studio designer save/reopen, active shutdown, physical installation
and live-pool acceptance remain pending. This closes the metadata audit, not
those manual acceptance gates. Earlier sections below describe dated snapshots.

### PR #56 / #57 review follow-up (2026-09-29)

Reviewed the comments against `3a27e4087` (#56) and `47859834d` (#57).
Cursor approved both; neither PR has inline review threads or actionable code
findings. CodeRabbit completed #56 with only its advisory XML-doc coverage
warning; the repository does not mandate that threshold. Its #57 review was
skipped because the stacked base is not the default branch, so its successful
status does not represent a completed review. Hosted Windows/Linux validation
passes on both reviewed heads; #56 also has passing CodeQL. The
[review record](reviews/2026-09-29-pr56-57-review.md) records the dispositions,
regression evidence and remaining manual checks. This follow-up changes
documentation only. The merge order remains #56, then retarget #57 to
`development`.

### Combo-box and grid-editor designer maintenance (2026-09-29)

Implementation: `1c061292e`, submitted as
[PR #57](https://github.com/Narehood/xenadmin/pull/57), stacked on PR #56.
Merge PR #56 first, then retarget PR #57 to `development` before merging.

This batch follows the labels/time implementation `6037faaf6` in
[PR #56](https://github.com/Narehood/xenadmin/pull/56). `EnableableComboBox.Enabled`
now delegates designer omission to the framework's local enabled-state
descriptor, rather than persisting a disabled parent's effective value. Its
protected Reset hook uses the custom setter to restore the enabled background;
both hooks remain available to the derived grid editor. Enabled remains an
editable, localizable setting.

The grid editor explicitly hides its formatted value, row index, owning grid,
dirty flag, repositioning policy and cursor from designer serialization and
property browsing. The runtime `IDataGridViewEditingControl` contract is
unchanged. The actual production grid cell/editor still initializes its owner
and row, signals dirty state after a selection and commits the selected item.
Generated designer code and resources are unchanged.

The analyzer inventory falls from **302 to 297** WFO1000 diagnostics, with five
removed and none added. The existing compatibility probe adds 42 checks for
local/inherited Enabled behavior, reset/replay, hidden runtime metadata and the
real grid edit/commit path, including the derived networking combo box. The
initial 230-check probe reproduced 16 failures before correction; the final
**239 checks** pass against Release and Debug. Locked restore, both
solution builds, **923 shell tests per configuration**, **73 shared tests per
framework**, and **32,240 resources in 290 sets** pass. Existing ACL analyzer
warnings remain. Local builds reuse unchanged trusted RDP interop with
`SkipRdpAxImp=true`; portable lockfiles are unchanged. Evidence is under ignored
`artifacts/winforms-designer-editors/`.

Memory-spinner Increment remains unaudited: generated forms already assign it,
and its getter exposes display units while its setter interprets byte increments
or derives a GB step. It cannot simply be hidden as runtime-only state. Actual
Visual Studio save/reopen, physical desktop/installation and live-pool acceptance,
and the reported reboot investigation remain pending. No release or live pool
operation was performed.

### Designer labels and snapshot time maintenance (2026-09-29)

Implementation: `6037faaf6`, submitted as
[PR #56](https://github.com/Narehood/xenadmin/pull/56).

This bounded follow-up starts from `development` at `d346ca5e5`, which merged
PR #55. Ten explicit defaults cover the eight `SectionHeaderLabel` properties,
`DecentGroupBox.Text`, and `DateTimeMinutes15.Value`. Defaults match the existing
constructors, including null captions and the snapshot picker's 1970 midnight
value. An intentionally empty group caption now remains serializable instead
of being omitted by the inherited empty-string default. Localizable metadata,
focus-control references, mnemonic escaping and quarter-hour correction remain
intact. Generated designer code and resource files are unchanged.

An unsuppressed analyzer audit reduces WFO1000 diagnostics from 312 to **302**,
with no new diagnostics. The existing `--lifecycle-designer` probe grows from
110 to **197 checks**; 30 assertions fail on the pre-change client, and all checks
pass on both Release and Debug afterward. Coverage includes omission/edit/reset/
replay, null versus empty text, existing header resources, focus references,
ampersand handling and snapshot-time defaults under three cultures.

Locked restore and both solution configurations pass. Shell tests pass **923
cases per configuration**; shared tests pass **73 cases on each framework**.
Both WinForms builds load all **32,240 resources across 290 sets**. Local builds
reuse unchanged trusted RDP interop with `SkipRdpAxImp=true`; the existing ACL
analyzer warnings remain. Evidence is under ignored
`artifacts/winforms-designer-labels/`; portable lockfiles are unchanged.

The audit and remaining limitations are recorded in the
[migration maintenance record](dotnet10-migration.md#winforms-resources-and-designer-metadata).
Actual Visual Studio designer round trips, physical desktop/installation checks,
live-pool acceptance and the reported reboot investigation remain pending. No
release or live pool operation was performed.

### PR #55 review follow-up (2026-09-28)

The three Cursor findings on `dda0e24fd` are addressed in `288667ca3`. Dialog cleanup
now reaches `base.OnFormClosed` through `finally`, including when an action or HA
teardown fails. HA detaches both listeners before stopping its worker. Registry
cleanup still precedes observers; owner focus now follows base close processing.
The wizard and dialog share a focus guard for application exit, owner closure,
Windows shutdown, and disposed/disposing owners. Reentrant owner disposal is
handled without hiding other exceptions.

The lifecycle probe now passes 110 checks in Release and Debug. Fault injection
reproduced three failing cleanup assertions before the fix. The main-window
probe seeds an isolated poison history entry: removing the ApplicationExitCall
guard was mutation-tested and now fails at the task scan before settings access.
Production source/binaries were restored afterward. No production test flag,
real action, profile load or live RPC was introduced. Both solution builds and
required test suites pass; the detailed evidence, review dispositions and
remaining manual limits are in the [PR #55 review](reviews/2026-09-28-pr55-review.md).
Hosted Windows/Linux CI and all CodeQL analyses passed on `288667ca3`.

### WinForms lifecycle and designer maintenance (2026-09-28)

Initial implementation: `6ac156e32`, with picker inheritance follow-up in
[PR #55](https://github.com/Narehood/xenadmin/pull/55).

PR #54 merged as `ab95c9239`; the resulting stable release is
[2026.9.27.209](https://github.com/Narehood/xenadmin/releases/tag/v2026.9.27.209).
With no disposable acceptance environments available, the next implemented batch
maintains the supported WinForms client. All eight obsolete closing overrides
now use current Form events. Cleanup waits for an accepted close, the folder
dialog calls base cleanup to release its owner registration, and modern
`FormClosed` observers see completed base cleanup. Main-window final
`Application.Exit()` retains its bypass of the cancellation wait, including its
timeout and settings-save failure paths; listener cancellation is respected.

Seventeen explicit defaults cover the custom tree, both picker overrides, panel
borders and three click-through strips. Eleven diagnostics are eliminated;
312 WFO1000 diagnostics still require individual review and remain suppressed.
Generated designer code and resource files are unchanged. See the
[migration maintenance record](dotnet10-migration.md#winforms-resources-and-designer-metadata).

The `--lifecycle-designer` compatibility probe runs in Windows CI and local
acceptance for Release and Debug. At `dda0e24fd`, it passed 93 checks per WinForms
configuration; the review follow-up above expands this to 110. Coverage includes
real control descriptors, HWND close/cancel
paths, owner/connection registry cleanup and guarded main-window exit paths.
The initial 75-check probe reproduced 29 failures on the old client, including
listener detachment on cancelled password close and the folder registry leak.
Six further failures caught pool/host picker overrides that need their own
defaults to preserve edited values equal to the base tree's defaults.
Both solution configurations build; all 923 shell tests pass per configuration
and all 73 shared tests pass on each framework. Both WinForms builds load all
32,240 resources across 290 sets. Local builds reuse trusted unchanged RDP interop
with `SkipRdpAxImp=true`; hosted Windows builds generate it normally. Evidence is
under ignored `artifacts/winforms-*` paths. Existing ACL test warnings remain.

This probe does not load user profiles or run live server actions. Main-window
guards omit the constructor; certificate/subject dialogs use idle action fields.
Full shutdown with running tasks, modal owner focus, Visual Studio designer round
trips, physical desktop/UAC and live AD/DR acceptance remain pending. The reported
Debian reboot hang remains undiagnosed. No pool operation or new release was run
for this maintenance batch. Continue the remaining designer audit in bounded
batches; obtain disposable infrastructure before extending live recovery scope.

### Review and merge follow-up (2026-09-27)

Cursor corrections are committed in `5db40713c` (directory access) and
`b115e790b` (recovery), integrated into the acceptance layer. Combined validation
passes 923 shell tests and 73 shared tests on each framework. The actual AD/DR
probe now passes 98 checks through production button bindings, verifies cleared
credential textboxes, and asserts default/minimum client and layout dimensions.
Probe-only finite maxima avoid the Windows small-desktop tracking limit without
changing desktop resolution. A pre-fix probe reproduced the missing credential
re-review guard. Seven isolated acceptance-runner failure/coverage fixtures pass
on PowerShell 5.1 and now run in native Windows/Linux CI. The runner rejects
missing/empty/failed UI logs and records Linux editor probes explicitly as skipped.
Full local Windows acceptance and hosted Windows sizing evidence now pass. The
complete runner also passed native Linux acceptance at `e6f6c8bd1`; its manifest
records Windows-only skips explicitly. Windows executes all applicable cases.
A hosted test-listener cancellation race is fixed in `39987f6db`, with ten repeated
affected-suite runs passing. See the
[review follow-up](reviews/2026-09-27-pr51-54-review.md) for exact results, hashes,
review dispositions and merge decisions.

PR #51 merged into `development` as `7134737d9` after Cursor approved it and
CodeRabbit completed review. CodeRabbit's sole finding incorrectly treated the
PR #50 baseline as padding-fix attribution; repository/GitHub evidence confirmed
the baseline, and CodeRabbit withdrew the finding. The user subsequently reported
completing their own Grok reviews and explicitly waived the pending CodeRabbit
reviews. All eighteen Cursor threads are addressed. PR #52 merged as `541e1e792`
and PR #53 as `33873e93f`, after green current-head CI and retargeting in order.
PR #54 is the final acceptance/documentation layer and now targets `development`.

Independent review reproduced two concurrent-edit defects. Commit `0ca061020`
keeps AD's reviewed role baseline immutable across cache events during final
server reads; its new race test failed before the fix and all 54 AD tests pass.
Commit `a6e66d8c5` checks the full DR cleanup receipt before every deletion and
advances expected state only for its own confirmed removals; nine concurrency
cases failed before the fix and all 60 DR tests pass. Separate read/write calls
still cannot provide atomic exclusion of another administrator. Guides document
that remaining limit. The Cursor corrections and regression evidence are below.

### Reviewed recovery and directory corrections (2026-09-27)

Cursor findings now have regression coverage for legitimate directional XAPI
device-model normalization, dictionary/set ordering, stable replica/network
approval across multiple recovered VMs, and refusal of automatic-power-on VMs
before import. Confirmation lists fresh per-VM storage and network names/UUIDs
and network isolation; the report identifies observed imports and all rehearsal
records remaining after cleanup failure. The shell suppresses the inner shared
recovery History entry while WinForms retains its existing default behavior.

All 94 focused DR tests pass. Before correction, the first 14 review regressions
and the next 11 cases failed; three wire-order cases also reproduced the old hash
failure. The prior cleanup concurrency correction is `a6e66d8c5`. Failed identity,
configuration or disk validation still forbids automatic NIC changes or cleanup:
the report directs manual inspection/isolation of importer-chosen networks.
No live storage/VM recovery was attempted; separate RPC validation and mutation
still cannot exclude concurrent administrative changes.


Pre-merge Cursor review corrections now bind the nonsecret directory account and
leave-machine-account cleanup choice to review; passwords remain excluded from
drafts and hashes. Typed outcomes distinguish pre-write refusal from a possibly
partial mutation. Shared join/leave failures preserve allowlisted API codes,
locally resolved host names, RBAC formatting, cancellation, and the WinForms
credential-retry type without retaining provider details or inner exceptions.
Group access changes revoke direct sessions and discovered transitive members;
enumeration, membership, or logout failure prevents a success report.

The preparatory-leave regression failed before correction. All 105 AD tests and
829 shell tests pass, plus 73 shared tests on each of `net481` and `net10.0`.
The shared `XenModel` net481 build passes without warnings. The earlier mutable
role-baseline fix is commit `0ca061020`. Live domain recovery remains pending;
session enumeration cannot exclude a concurrent login or directory membership
change, so the guide requires independent verification after the operation.


### Directory access, recovery, and console follow-up (2026-09-27)

PR #50 was merged to `development` as `123679abd`. Its earlier "unmerged"
references below describe the September 26 snapshot. This follow-up starts from
that commit; the [execution plan](modernization-execution-plan.md) records the
three implementation agents and integration/acceptance coordination requested
by the user.

The shell adds [AD and RBAC management](ad-rbac-management.md) through the shared
join/leave and subject/role actions. Domain changes use local root; an authorized
directory administrator can manage other subjects and groups with fresh
permission checks. Reviews pin pool/host/subject/role identities and the resolved
directory SID. The worker rechecks state before mutation and again between
subject creation and role assignment. Credentials are cleared from editors and
actions; shared join/leave errors discard credential-bearing server text before
logging. The guide explains root recovery and intermediate partial outcomes.

[Disaster recovery](disaster-recovery.md) adds metadata discovery and inspection,
reviewed storage/network assignments, halted standalone VM recovery and halted
metadata rehearsal. Source storage UUID and disk identity are checked against
existing attached replicas. Unsupported suspension, snapshots, appliances and
special devices require other recovery workflows. Cleanup applies only to
reviewed unchanged rehearsal VM records and preserves disks; any import-created
networks require separate inspection. No guest is automatically started. Separate
API calls cannot guarantee isolation from concurrent administrators.

The [reboot investigation](reboot-hang-investigation.md) records a confirmed
fragmented-padding defect in the shell's RFB reader, with six failing regressions
before the fix and eleven passing afterward. The actual reported incident is
still unresolved: from Windows 11, the user ran `shutdown -r now` over SSH on a
Debian 12 VM; SSH disconnected and the guest became unresponsive until a forced
shutdown. The client build, last console message and whether the console was
open are unknown. The parsing fix is not claimed to explain that incident.

`Invoke-PlatformAcceptance.ps1` now runs local native builds, both test suites,
actual editor probes and package smoke checks, recording command exits, TRX,
source state, package digest and preserved lockfile hashes. Windows CI also runs
the actual AD/DR windows with synthetic data. The user reconfirmed that no
disposable environments are available. Physical desktop, real UAC/update
installation, live AD/DR/networking/HA and the reported reboot diagnosis remain
pending in [platform acceptance](platform-acceptance.md); WinForms remains the
supported production client.

Initial local integrated acceptance passed: Release/Debug solution builds; **828 shell
tests in each configuration**; **73 shared tests on each of net481/net10.0**;
32,240 WinForms resources in 290 sets in each configuration; all 12 proxy cases;
and **53 actual AD/DR window checks**, alongside existing network/settings probes.
The 115 new tests comprise 11 RFB, 53 AD and 51 DR cases. The Windows package
passes all four helper/runtime smoke modes using bundled .NET 10.0.12, and
portable lockfiles are unchanged. Existing ACL analyzer warnings remain. Local
WinForms builds reused unchanged trusted RDP interop with `SkipRdpAxImp=true`;
hosted Windows CI must generate it normally. Evidence, package hash and the
remaining manual gates are in the [acceptance record](reviews/2026-09-27-modernization-acceptance.md).
The older .NET 8 project/build sections remain historical.

Review stack, in merge order: [#51 console](https://github.com/Narehood/xenadmin/pull/51)
(`a296d4feb`), [#52 directory access](https://github.com/Narehood/xenadmin/pull/52)
(`bb2fcb431`), [#53 recovery](https://github.com/Narehood/xenadmin/pull/53)
(`54e174aa8`), and [#54 acceptance](https://github.com/Narehood/xenadmin/pull/54)
(`221bd8525`, followed by documentation references). These were initially published as draft PRs;
each layer has native Windows/Linux checks. See the acceptance record for links
to current hosted results and retarget remaining layers to `development` as
their bases merge. No release or live pool operation was performed.

### Beta release review follow-up (2026-09-26)

The completed review of beta commit `98ee3d166` found no new application defect.
Its publishing-authority suggestion was checked against live, read-only GitHub
settings: `development` is unprotected, no repository rulesets or environments
exist, and beta has not been created. The collaborator API reports one admin;
default workflow tokens are read-only and cannot approve PRs. The
[beta guide](beta-updates.md#publishing-authority) records this dated evidence and
the continuing trust in repository writers for both release channels.

The release workflow now gives preparation, compilation and package-smoke jobs
read-only tokens, reserving `contents: write` for its two publishing jobs. This
narrows unnecessary access without changing release behavior or repository rules.
No new approval flow, release or branch was created. Review dispositions are in
the [review log](reviews/2026-09-25-pr50-review.md#beta-channel-review-2026-09-26).
The effective permissions for all five jobs were verified with steps/triggers
unchanged. Release reruns passed all 713 shell tests and 73 shared tests on each
framework using unchanged binaries; hosted results are in the PR. All five prior
inline threads remain resolved. The development-build VM reboot
hang reported separately is still undiagnosed, pending guest/client details and
whether SSH or another console remains responsive; this change does not fix it.

Hosted Linux validation of `dee6d9022` then exposed an overly strict pre-existing
CopyRect allocation test: 7,976 bytes across ten copies failed an exact-zero
assertion. Its guard now allows 64 KiB total, below 1% of a single 8.3 MB rectangle
buffer, preserving detection of the intended regression with room for small
runtime/profiler overhead. Production framebuffer code and pixel tests are
unchanged; the allocation source was not instrumented. Final results are in the PR.
After correcting the assertion, local Release and Debug each pass 713 shell
tests. The recorded performance baseline still shows the old rectangle-buffer
implementation exceeding this test's budget in a single copy.

### Manual beta update channel (2026-09-26)

PR #50 adds **Settings → About → Receive beta updates** to the Avalonia shell.
Regular releases remain the default. The persisted opt-in includes newer GitHub
prereleases and regular releases, with beta labels and independent dismissal
history. Switching channels clears prior offers and prepared-install state;
it never downgrades the installed version. Checks, downloads and installation
confirmation prevent concurrent channel changes. Installer metadata retains the
release kind, and the installed bootstrap carries explicit beta authorization
across UAC while preserving fresh publisher/digest verification.

The [beta guide](beta-updates.md) describes the manual publishing and test flow.
Test Builds now covers `beta`; publication remains `workflow_dispatch` only.
Publish Shell Release requires `beta` plus prerelease, or `development` plus a
regular release. A shared preparation job validates unique increasing numeric
tags and passes one UTC version to both platform packages. Merge the workflow
support to the default branch before starting beta releases. No release was
published, no beta branch was created, and PR #50 remains unmerged.

Local validation: Release and Debug each pass 713 shell tests, including 29 new
channel cases covering legacy/invalid settings, persistence, per-channel
dismissal, paginated release selection, beta notes, regular promotion, downgrade
prevention, offline errors, cache-kind mismatch, fresh publisher authentication,
elevation arguments and busy-state guards. All 73 shared tests pass on each of
`net481`/`net10.0`. The real Settings window passes 12 binding/layout checks at
760×650 and 440×400 (`AdvancedNetworking.UiProbe --beta-settings`). Thirteen
isolated workflow-validation scenarios pass. A Windows package built through
`Publish-Shell.ps1 -ReleaseVersion 2026.9.25.42` has that exact assembly version
and passes the packaged helper/runtime smoke checks; lockfiles are unchanged.
Hosted results are recorded in the PR. Live beta publication, end-to-end update
installation, UAC and subsequent return to a newer regular release remain manual
acceptance on disposable machines, as requested by the user.

### Proxy probe cancellation follow-up (2026-09-26)

Hosted validation of documentation commit `b43769825` exposed an intermittent
Windows shutdown failure in the existing loopback proxy probe: a cancelled
pending accept raised `SocketException`/`OperationAborted` (995). The probe now
accepts that specific error only when its cancellation token was requested;
unexpected socket errors still fail. Application proxy behavior is unchanged.
Three regressions compile the real probe source into the shell test suite and
exercise 128 pending-accept cancellation/close cycles plus an unexpected listener
abort. The 12 actual proxy authentication cases also pass locally. Release and
Debug each pass 684 shell tests; the shared suites pass 73 tests on each of
`net481`/`net10.0`. Hosted results are recorded in the PR; the HA/networking
recovery limitations below remain unchanged.

### HA review follow-up (2026-09-26)

Rechecked PR #50's completed review against HA commit `9815110b3`. There are no
new inline findings; the five earlier threads remain resolved. The latest
summary's request for recovery guidance at each intermediate HA state is valid.
The [HA guide](ha-management.md#reconcile-intermediate-states) now maps the shared
actions' actual write order to possible partial outcomes and required checks,
including policy removal before additions, changed tolerance, unconfirmed
database synchronization, and interrupted enable/disable tasks. It describes
capturing original/intended values and explicitly distinguishes matching UI
values from confirmed member synchronization.

This is a documentation change; runtime behavior and regression coverage from
`9815110b3` are retained. Local Release validation passed all 681 shell tests and
all 73 shared tests on each of `net481`/`net10.0`, using the unchanged binaries.
No automatic rollback or recovery journal was
added, and live interruption/failover validation remains manual. The generic
docstring score identifies no further concrete defect. Review dispositions are
recorded in the [review log](reviews/2026-09-25-pr50-review.md#ha-milestone-review-2026-09-26).

### Pool HA follow-up (2026-09-26)

Following graph milestone `d3b8c9a61`, [PR #50](https://github.com/Narehood/xenadmin/pull/50)
adds [pool high availability](ha-management.md) before merge. Open the editor
from a pool/host's General tab or context menu, or from an HA alert. Alert links
retain the original pool identity and cannot redirect to a different selection
or a replaced pool. Enable HA with reviewed heartbeat storage, configure VM
restart policies and failure tolerance, or disable normally. Existing startup
order/delay are preserved; unknown policies require an explicit supported choice.

Read-only server review checks storage suitability, VM agility and hypothetical
failover capacity. Draft changes invalidate approval. The action rechecks the
reviewed pool/inventory and permissions before using shared `EnableHAAction`,
`SetHaPrioritiesAction`, or `DisableHAAction`. Normal disable has separate gates
so unhealthy hosts, licensing or heartbeat/capacity problems do not block the
recovery request. Changes are sequential, with no automatic rollback or retry;
lost responses require inspecting actual server state and reopening the editor.
Long confirmation messages scroll while their buttons remain available.

HA-milestone validation: 681 shell tests passed in each of Release/Debug,
including 83 new HA cases (49 backend/loopback RPC, 20 editor, 14 alert routing).
Coverage includes successful shared enable/configure/disable task completion,
task cleanup, revoked nested permissions, cancellation, stale configuration,
capacity/agility failures and partial or unconfirmed mutation outcomes. All 73
shared tests passed on each of `net481`/`net10.0`. An actual-window probe passed
24 interaction/layout checks at default/minimum sizes, including a scrolling
confirmation containing 200 VM changes. The temporary harness and screenshots
are in ignored `artifacts/ha-editor-ui-probe`. Existing Windows ACL analyzer
warnings remain; no new production or test warnings were introduced.

The [roadmap](modernization-roadmap.md) now lists AD/RBAC and DR as subsequent
feature work. Live enable/failover/recovery and desktop acceptance remain pending
the user's manual test environment; automated coverage does not establish those
deployment outcomes. Hosted results for this follow-up are recorded in the PR.

### Graph editor follow-up (2026-09-25)

Following review update `adcb021c4` on [PR #50](https://github.com/Narehood/xenadmin/pull/50),
the next implemented milestone is the [performance graph editor](graph-editor.md).
The Performance tab now opens an isolated draft for adding/removing/reordering
graphs and sources, changing titles, and saving compatible layouts. Missing
sources remain visible and persist; Cancel and window close do not save. The
save worker copies the draft, declares `pool.set_gui_config`, checks reviewed
identities/layout against cache and server, and merges only exact target keys
into fresh server configuration. Separate get/set calls are not atomic across
different clients, and a lost save response can leave an uncertain outcome.

Week/year selections no longer show short archives under long-range labels.
RRD sample IDs and polling cursors keep UTC ticks, with local conversion only at
chart display, preventing shifted history and duplicate-hour loss across DST.
No persisted layout format or server-side source recording policy changes.
The [roadmap](modernization-roadmap.md) now lists HA, AD/RBAC and DR as subsequent
milestones. Live graph history and the user's other manual acceptance remain
pending; this follow-up does not complete those deployment gates.

Graph-milestone validation: 598 shell tests passed in each of Release/Debug;
73 shared tests passed on each of `net481`/`net10.0`. The 70 new graph cases cover
layout storage/RPC behavior (36), editor drafts and binding feedback (18), and
history/DST behavior (16). An isolated actual-window probe passed 20 keyboard,
layout, failure/retry, save/close, and Cancel checks at default/minimum sizes.
Evidence and its temporary harness are in ignored `artifacts/graph-editor-ui-probe`.
Existing Windows ACL analyzer warnings remain; the shell builds cleanly.

#### Saved graph refresh (2026-12-26)

At `e1c5ec15`, every refresh split all keys in `pool.gui_config`.
`ShellGraphLayout.Read` now checks the layout prefix and exact host or VM
suffix before calling the canonical parser. It still scans the current keys
on each read, so in-place edits and removals take effect immediately.
The saved format and write path are unchanged. `GraphLayoutTests` covers
malformed keys, numeric order, unavailable sources, fallback after removal
and allocation growth with 2,000 unrelated keys. These fixtures use a
synthetic pool. Live pool performance remains unverified.

### PR #50 comment follow-up (2026-09-25)

The [review record](reviews/2026-09-25-pr50-review.md) maps every inline finding
and the recovery/docstring suggestions to its disposition. The bond-mode and
IPv4-disable fixes were already present in `7cb543d9c`; both were rechecked.
The Basic/Digest options now explain their transfer-tunnel scope in both client
settings pages. A reproducible, isolated loopback proxy probe covers both
selections against Basic-only, Digest-only and combined challenges for the real
custom tunnel and `HttpWebRequest` (12 cases). The handler uses Digest when both
are available but can use Basic when that is the only challenge even if the
tunnel setting is Digest. Windows CI now runs that probe.

The proposed management-IP flag inversion was not adopted: the shared action
uses the same negation so a replaced management address does not enable repeated
reconnects to remembered endpoints. Four new IPv6 worker/RPC cases verify the
flag during mutation, submitted values, cleanup and error propagation. Added a
concrete per-host recovery procedure for partial bond/SR-IOV changes. Automatic
rollback and a durable action journal remain unimplemented; live failure/recovery
and the user's other manual acceptance gates remain pending.

Validation of review update `adcb021c4`: 528 shell tests passed in each of Release/Debug, including 72
host-IP cases; 73 shared tests passed on each of `net481`/`net10.0`; all 12
loopback proxy cases passed on .NET 10.0.12. WinForms Release built using the
existing RDP interop; 32,240 resources in 290 sets loaded. Actual settings layouts
passed at three WinForms widths and two shell sizes. Existing warnings remain.

### .NET 10 and advanced networking (2026-09-25, snapshot `7cb543d9c`)

Implementation: [PR #50](https://github.com/Narehood/xenadmin/pull/50), initial
commit `9d107d46b`. Check the PR's current hosted results before merging.

The modernization follow-up targets .NET 10 with SDK 10.0.401 pinned in
`global.json`, while preserving shared `net481` compatibility. System packages
are centrally pinned to 10.0.12 and portable lockfiles are refreshed. The
[migration record](dotnet10-migration.md) explains certificate loading, proxy
registration cleanup, the C# 14 accessor fix, complete OVF password-check reads,
and fragmented classic-RFB padding reads. No unsafe BinaryFormatter switch or
compatibility package is enabled. Legacy WFO1000 designer diagnostics are
suppressed only in WinForms pending a separate metadata audit.

The shell adds [advanced networking](advanced-networking.md): pool-wide NIC
bonds (create, change mode, remove), host IPv4/IPv6 configuration, and SR-IOV
provisioning/removal. Plans validate exact identities, current topology,
capabilities and dependencies again on the action worker. Shared XenModel
actions remain the execution path where available. Management bond changes,
dependent interfaces and other unsupported combinations remain blocked; changing
a management IP requires explicit disruption confirmation and manual reconnect.
Pool-wide failure can leave partial changes, so inspect actual server state
before retrying. No live pool operations were performed.

Native Linux CI now tests both shell configurations and portable shared code,
publishes a self-contained archive, verifies updater helper rejection with
startup hooks disabled, and starts the actual main window under Xvfb. Windows
CI retains full Release/Debug WinForms builds and adds runtime resource probes.
The publish script uses ignored RID-specific locks and preserves the committed
portable graphs. The release workflow uses the same package checks.

The [performance baseline](performance-baseline.md) records repeatable synthetic
inventory and console measurements. Overlap-safe CopyRect row copies reduce the
measured 4K scroll median from 98.5 ms to 5.24 ms and managed allocations from
33.2 MB to 208 bytes including presentation; pixel and allocation regressions
cover clipping and overlap. Real network/GPU/desktop timing remains unmeasured.

The retained `asv/xsa-498` SDK update was reviewed rather than merged wholesale:
it changes transport contracts and removes the XCP-ng 2.16 API mapping. Four
loopback TLS cases preserve the current certificate-validation boundary; see
the [SDK compatibility review](reviews/2026-09-25-sdk-compatibility.md).

Validation of `7cb543d9c`, before review update `adcb021c4`: full local
Release/Debug solution builds; 524 shell tests in each;
73 shared tests on each of net481/net10.0 in both configurations; all 32,239
WinForms resources in 290 sets load on .NET 10.0.12 in both configurations;
Settings initialization and fragmented RFB reads pass. The local machine lacks
AxImp, so its builds reused the unchanged RDP interop DLLs from the trusted
development CI artifact with `SkipRdpAxImp=true`; hosted Windows CI must rebuild
them normally. The NuGet transitive vulnerability audit reported no advisories.
An isolated offscreen probe exercised all three actual editor windows; native
DPI and physical desktop behavior still need acceptance testing.
The local self-contained Windows ZIP also passed all four malformed-updater
invocations with startup hooks disabled, using bundled .NET 10.0.12; SHA-256
`8cf6bafdf10dc04de96c4f559c2a6f762fe63ef540f4feeccca942b557ac9d03`.
Portable lockfile hashes were unchanged by publishing.
The first hosted pass exposed an environment-dependent implicit `net481`
reference-assembly dependency. It is now explicit and centrally pinned so
installed targeting packs do not change the locked dependency graph. Native
Linux also exposed old updater tests using Windows-only path literals; those
fixtures now use native paths; only Windows-specific checks are explicitly
skipped on Linux, without relaxing updater validation.
Review follow-up preserves unrecognized/mixed bond modes until an explicit
supported choice and sends genuinely empty address fields when disabling IPv4.
Four loopback worker/RPC regressions verify the latter, including failure cleanup,
stale identity rejection and no retry; six bond cases verify safe selection.
Windows hosted builds, resources, tests and packaged execution passed. Linux
tests and package helpers passed; its desktop smoke now initializes Openbox's
EWMH metadata before Avalonia so PID-based window discovery works on private
Xvfb displays. The final hosted pass remains visible in the PR checks.

The user has no disposable pool/VM/test machines and explicitly deferred live
and UAC checks. Keep those gates pending in [platform acceptance](platform-acceptance.md).
The [roadmap](modernization-roadmap.md) prioritizes graph editing and HA/AD/DR
after acceptance; WinForms remains the supported production client. Earlier
dated sections below are historical snapshots, including their .NET 8 counts.

Branch cleanup removed only reviewed redundant branches (9 local, 14 remote).
The local audit and verified pre-cleanup bundle remain in
`.git/branch-cleanup-20260925-205344/`; five unique remote topics were retained.

### Awa console fold (2026-09-23)

The embedded console host was fixed at 600px inside the detail scroll viewer. At the
default 1280×800 window that fold is shorter, so the bottom of the guest screen
sat below the visible area. With scale-to-fit on, the host matches the scroll
viewport and follows window resizes. With scale-to-fit off, the host grows to the
1:1 desktop height in DIPs (at least the viewport) so the same scroller can reach
the rest of the frame. It recomputes when the setting, desktop size, or DPI changes.
Object, power state, and endpoint details stay below the fold.

The default build codename is `Awa` in `Directory.Build.props` and the publish
workflow. Splash and Settings → About read that stamp. Previously published Sandy
releases keep the Sandy name.

Validation: **325 shell tests** and **73 shared tests on each of net481/net8.0**.
An offscreen layout of the main window at 1280×800 and 1280×700 showed the console
host bottom flush with the scroll viewport (578px, then 478px). Live guest consoles
remain a manual check.

### Sandy appearance release (2026-09-22)

Merged [PR #47](https://github.com/Narehood/xenadmin/pull/47) into `development`
as `2edd2edbac72bf7e8417eb994d5e3a162da43fe6` and published
[Sandy 2026.9.22.2](https://github.com/Narehood/xenadmin/releases/tag/v2026.9.22.2)
from that commit via [release run 35754905742](https://github.com/Narehood/xenadmin/actions/runs/35754905742).
The tag resolves to the merged commit. The release is stable and is the latest
published build. Revision `2` was required because `v2026.9.22.1` was already
published earlier the same UTC day.

The merge commit's build-and-test, CodeQL, and dependency-submission checks
passed before publish. Downloaded both public Windows/Linux assets and verified
their GitHub SHA-256 digests (`50384eff75516a0a36fd563e58b9c09de240567a7947ec156bb36a7455aa43e5`
and `4520962ed3c532a651760a3ff8197fe6c98b507f7d9599f931713a03af667a57`). Both
archives keep the shell, `INSTALL.TXT`, and runtime files at the archive root.
The Linux executable is mode `0755`. Both packaged `XcpNgCenter.Shell.dll`
files report file version `2026.9.22.2` and include the `Sandy` codename.
Informational version is `2026.9.22.2+2edd2edb-dirty`; the displayed calendar
version stays the four-part number. Light-theme chart readability, OS theme
changes in System mode, and Linux desktop interaction remain manual checks.

### Settings tabs and appearance (2026-09-22)

Opened [PR #47](https://github.com/Narehood/xenadmin/pull/47) from implementation
commit `c61aba71790a6104a20df77386ce80b17ae58557` against `development`.

The Avalonia Settings window now uses 14px tab labels and a single horizontal
header row. All seven tabs fit at the default 760px width; narrower windows
scroll the headers. Display has a scrollable Appearance section with Dark,
Light, and System themes, an opaque RGB/HSV/palette color picker, and Reset
appearance. Preferences apply immediately and persist in `app-settings.json`;
existing profiles keep the original dark/orange defaults. Accent previews update
live while picker changes are debounced into one durable write after interaction;
application shutdown flushes any remaining change.

`ShellThemeManager` updates live resources and Fluent accents before the splash
opens and when settings or the system theme change. Shell windows, dialogs,
gradients, and chart chrome use the live palette. Accent labels, button text,
and performance-chart series ink adapt for contrast. Series strokes, fills, and
hover markers use `ReadableSeriesColor`, which keeps a configured hue and shifts
it only enough to read against the plot. Tooltip text is still adjusted against
the tooltip surface. Console framebuffer colors retain their meaning. The
classic WinForms client is unchanged.

PR #47 review: the chart comment cited the plot fill, but the missing contrast
adjustment was the two `ColorHex` parses used for pens and hover markers. Light
`BgElevated` is under 3:1 against every configured series color, so that change
stays. The docstring-coverage warning scored 0% because all 41 touched functions
were skipped as unsupported. C# XML docs cannot move that check, so those
methods were left as they were. `ReadableSeriesColor` has a summary because the
contrast shift is not obvious at the call site.

Validation: **317 shell Release tests**, including 21 appearance cases,
and **73 shared tests on each of net481/net8.0**, with locked restores. Coverage
includes older/invalid preferences, reopen/reset, preserving unrelated settings,
opaque color normalization, debounced and shutdown-flushed persistence, contrast
for extreme accents in both themes, and chart series ink against light and dark
plot surfaces.
An offscreen Windows probe exercised actual Settings and picker popup bindings,
live main-window/gradient/chart updates, reset, default/minimum-size header
layout and scrolling, and rendered at 100/150/200%. Evidence and probe source:
`%LOCALAPPDATA%/Temp/sandy-appearance-check` (`bin/Release/net8.0/results.log`
and PNGs). It used synthetic settings and no live servers. System mode was
checked for platform delegation; changing the OS theme and Linux desktop
interaction remain manual checks. That probe predates the series-ink adjustment,
so light-theme chart readability still needs a visual check. Existing Windows
ACL test analyzer warnings remain.

### Sandy console paste release (2026-09-22)

Merged [PR #46](https://github.com/Narehood/xenadmin/pull/46) into `development`
as `7d232efb936c81b919e65c6c8f631ed7f9c0eb2e` and published
[Sandy 2026.9.22.1](https://github.com/Narehood/xenadmin/releases/tag/v2026.9.22.1)
from that commit via [release run 35724382382](https://github.com/Narehood/xenadmin/actions/runs/35724382382).
The tag resolves to the merged commit and the release is the latest stable build.

[CI run 35724354529](https://github.com/Narehood/xenadmin/actions/runs/35724354529)
passed full Release/Debug builds, both self-contained platform publishes, **296
shell tests in each configuration**, and **73 shared tests on each framework**
(738 passing executions, none failed or skipped). CodeQL actions/C# analysis and
dependency submission also passed for the merged commit. Existing Windows ACL
test analyzer warnings remain.

Downloaded both public Windows/Linux assets and verified their GitHub SHA-256
digests, required files at the archive root, and self-contained runtime payloads.
The Linux executable retains mode `0755`. Metadata inspection of both packaged
shell assemblies confirmed version `2026.9.22.1`, codename `Sandy`, and the console
paste window/view-model types. Release notes describe the feature, limits, and
platform downloads. Verification scripts, release metadata, downloads, and results:
`%LOCALAPPDATA%/Temp/sandy-console-release-check` (`verify.py`, `Program.cs`, and
`v2026.9.22.1/verification.json`).

All Cursor review threads have recorded dispositions and are resolved. The earlier
regression coverage and Windows desktop checks remain documented below. Live
guest/host paste, guest keyboard layouts, and Linux desktop interaction remain
manual validation limits; package inspection does not claim to exercise them.

### Cursor console paste review recheck (2026-09-22)

Rechecked all five Cursor inline comments in [PR #46](https://github.com/Narehood/xenadmin/pull/46)
against `08bccac17eb750706f6e45216ece23763ea6ff1e`. No additional code defects
were confirmed. The failed-read draft loss, rejected-send draft loss/status, and
editor size-limit findings remain fixed by `8310bd7f14d3e9ac0f05bd775b065b27b4656581`.
Both duplicate-dialog comments remain unconfirmed: the shared async command
disables all bound paste buttons throughout the awaited dialog lifetime.

Rebuilt and reran the Windows desktop probe against this head. Actual main and
pop-out button clicks could not open a second dialog; buttons stayed disabled
after Send and re-enabled after Close. Native paste/typing limits, rejected
binding restoration, and selection/caret checks also passed. Fresh evidence is
`%LOCALAPPDATA%/Temp/sandy-console-paste-review/bin/Release/net8.0/review-20260922.log`.
The probe uses synthetic clipboard data and transport, leaving the system
clipboard untouched. Locked Release suites passed again: **296 shell tests**
(54 paste cases), **73 shared tests on net481**, and **73 on net8.0**. Existing
Windows ACL analyzer warnings and live guest/host/Linux validation limits remain.
Only the review record changed in this follow-up.

### Console paste completion review follow-up (2026-09-21)

Confirmed the [final-character cancellation finding](https://github.com/Narehood/xenadmin/pull/46#discussion_r4057919290)
against PR head `8310bd7f14d3e9ac0f05bd775b065b27b4656581`. The sender performed
a cancellable pacing delay after its last successful write, allowing cancellation
to turn a completed paste into a misleading "Paste stopped" result. Pacing now
runs only between characters; final progress and delivery tracking still update
before completion. Cancellation before a remaining character is unchanged.

Five new regression cases exercise caller/connection cancellation on final
progress for single-character, longer, and CRLF-normalized input, plus successful
dialog status and draft cleanup when cancellation arrives on the final write.
All five cases failed before the fix and pass afterward. Locked Release validation:
**296 shell tests passed** (including 54 paste cases), plus **73 shared tests on
net481** and **73 on net8.0**. Existing Windows ACL analyzer warnings remain.
The earlier findings remain fixed or unconfirmed as recorded below; no changes
were made to toolbar ownership, clipboard scope, retry behavior, or WinForms.
Live guest/host delivery and Linux desktop checks remain outstanding.

### Console paste PR review verification (2026-09-20)

Checked all [PR #46 review findings](https://github.com/Narehood/xenadmin/pull/46#pullrequestreview-5261117169)
against the actual PR head `f421dfd56612c8c45e4651a5f626c3cfae5c5b8c` before
editing. Confirmed three defects with five failing regression cases: failed,
cancelled, and oversized clipboard loads erased the reviewed draft; rejected
sends before the first write also erased it; and the editor accepted text beyond
the cap. Only those defects were changed.

Clipboard loads now replace the draft only after a usable snapshot arrives;
failed reads preserve text, visibility, and Enter/Tab consent. Sending tracks
completed characters synchronously rather than relying on queued UI progress.
Rejection/cancellation before any write preserves the draft and reports nothing
sent. Partial sends retain their count even after later connection notifications.
An attempted write that throws can have partially reached the guest, so it still
clears the draft and reports uncertain delivery; zero completed keys alone is
not proof of no transmission. The session's final pre-write guard explicitly
distinguishes a rejection that has not attempted network output.

The editor enforces 4,096 characters for typing, native paste, and binding updates.
Native paste is intercepted before Avalonia can truncate it; oversized snapshots
or combined drafts are refused without modifying the prior draft. Selection and
caret behavior is preserved for accepted paste. Empty successful Load clipboard
still explicitly replaces the draft; empty editor paste leaves it unchanged.

The duplicate-dialog report was **not confirmed**: the generated
`AsyncRelayCommand` already disables execution for the entire awaited
`ShowDialog` lifetime. An offscreen Windows probe on the original PR head opened
the actual dialog from a popped-out console, verified that main/pop-out buttons
were disabled, and invoked their click handlers without creating another dialog.
They stayed disabled after Send and re-enabled after Close. Source search found
no other callers bypassing `CanExecute`. Toolbar visibility and command behavior
were therefore left unchanged. The generic docstring-coverage warning and the
review's informational residual notes did not establish additional defects.

Validation after the fixes: 291 shell Release tests passed (17 additional review
regression cases, 49 paste cases total); shared tests passed 73 on net481 and 73
on net8.0. Both suites used locked restores. Existing Windows ACL test analyzer
warnings remain. Coverage includes failed/cancelled/oversized reads, no-write
rejections, uncertain first writes, retained partial counts after disconnect,
reload consent, and bounded editor selection replacement.

Evidence: `%LOCALAPPDATA%/Temp/sandy-console-paste-review`, with original
`Program.baseline.txt` / `bin/Release/net8.0/baseline.log` and updated `Program.cs`
/ `review.log`. The updated desktop probe also verified oversized native paste,
combined-length rejection, typing without truncation, restored editor bindings,
and selection/caret updates. Both probes use synthetic clipboard providers and
leave the real system clipboard untouched. Live guest/host and Linux limitations
from the feature handoff remain.

### Secure console text paste (2026-09-20)

The Sandy Avalonia app now offers **Paste text…** for VM/host consoles and the
pop-out/full-screen toolbar. See [usage and limits](console-paste.md). The classic
WinForms client is unchanged. Paste reads the local clipboard only after an
explicit request, hides the draft until revealed, and sends a reviewed snapshot
as paced RFB keystrokes. It accepts up to 4,096 ASCII characters, rejects hidden
controls/non-ASCII without replacement or truncation, and requires explicit
Enter/Tab acknowledgement. It never appends Enter or retries sent text.

`ConsolePasteTarget` binds the draft to a captured transport generation. The
session requires an authenticated/encrypted `SslStream` after HTTP redirects,
blocks concurrent local input while sending, and drops the transport on write
failure. Stop now invalidates generations, and stale connection callbacks cannot
mark a replacement session connected. Existing guest/host retry policy remains.
Successful, partial, or uncertain sends and closing clear the draft; no-write
rejections preserve it. Editor undo is disabled; payloads and provider
exception details are not logged, persisted, or copied back to the local
clipboard. Managed-memory erasure and guest application history are not promised.

Validation: 274 shell Release tests passed, including 32 new paste cases; shared
tests passed 73 on net481 and 73 on net8.0 with locked restores. Existing Windows
ACL analyzer warnings remain. Synthetic streams cover real RFB bytes, write
failure, cancellation, input suppression, transport replacement, and disposal;
view-model tests cover clipboard snapshots, validation, consent, and privacy.
An offscreen Windows harness exercised the actual dialog open/close handlers,
bindings, hidden preview, disabled undo, Enter consent, exact text output, and
draft clearing; rendered it at 100/150/200% and minimum size; and checked the
host/VM pop-out toolbar at minimum size. Evidence:
`%LOCALAPPDATA%/Temp/sandy-console-paste-check` (`Program.cs`, and
`bin/Release/net8.0/results.log` plus PNGs). The harness used synthetic clipboard
providers and transports, leaving the real system clipboard untouched.
Live VM/host delivery, guest keyboard layouts, and Linux desktop interaction
remain manual validation requirements. Full WinForms builds and platform
publishes run in PR CI.

### Sandy network management (2026-09-13)

Merged via [PR #45](https://github.com/Narehood/xenadmin/pull/45) as
`5a7f1ad1def40e10ce64eb73bc97fb236d8a10f7` on `development`. PR CI run
`34764152831` passed full Release/Debug builds, both self-contained platform
publishes, 242 shell tests in each configuration, and 73 shared tests on each
framework (630 executions). CodeQL actions/C# analysis also passed.

Published [Sandy 2026.9.13.1](https://github.com/Narehood/xenadmin/releases/tag/v2026.9.13.1)
from that merged commit via release run `34764406166`. Both Windows/Linux
downloads matched their GitHub SHA-256 digests and contained the required files
at the archive root. Linux executable permissions were retained. Reading each
packaged shell assembly confirmed version `2026.9.13.1` and codename `Sandy`.
Verification script and downloaded evidence:
`%LOCALAPPDATA%/Temp/sandy-network-release-check`.

The Avalonia Network tab now exposes host/pool network creation, editing, and
removal, plus VM interface add/edit/remove/connect/disconnect. The network editor
supports private networks and VLANs on an existing physical NIC or bond, VLAN IDs
(including supported VLAN 0), uplink changes, names/descriptions/tags, automatic
inclusion on new VMs, and MTU. The VM editor selects an existing network/VLAN,
generates or sets a MAC, and configures bandwidth limits in KB/s.

`NetworkManagement` validates current cache objects and builds descriptors;
`ShellNetworkAction` rechecks on the action worker and delegates to the existing
NetworkAction, SaveChangesAction, UnplugPlugNetworkAction, and VIF actions.
Dialogs retain drafts during inventory updates, keep failures visible, and
report when hot-plug requires a VM shutdown/start. Unchanged VIF settings do not
replace the interface. Row commands retain their original connection/object
identity and resolve it again after confirmation. Advanced VIF settings and
unknown QoS parameters survive edits. Dictionary copies are modified before
assignment because generated equal-value setters otherwise retain shared data.

Management, IPv4/IPv6-configured, disallow-unplug, and cluster PIFs are protected
from topology changes/removal; active VM interfaces block VLAN/MTU changes.
Network removal requires no VIF references, including stopped VMs. Physical,
bond, tunnel, and SR-IOV topology changes are not offered. Those operations and
host management-IP reconfiguration remain in WinForms. This adds VLAN and guest
interface management without claiming parity with every legacy network wizard.

Validation: 242 shell Release tests and 73 shared tests on each of net481/net8.0
passed with locked restores. Thirty-three new cases cover VLAN/MTU bounds,
coordinator uplinks and pool-wide duplicates, protection changes after opening an
editor, VM state/operation/limit checks, missing targets, MAC/QoS validation,
descriptor isolation, advanced settings, no-op VIF edits, and row action policy.
An offscreen Windows harness exercised the actual editors and Network tab at
100/150/200% and minimum window sizes, command/target bindings, busy enablement,
protected removal, save-time close guards, and textbox-to-request updates.
The harness also ran successful/failing asynchronous actions and verified final
status delivery before the editor resumes. Completed action subscriptions are
removed so task history does not retain closed editor view models.
Evidence: `%LOCALAPPDATA%/Temp/sandy-network-check` (`Program.cs` and
`bin/Release/net8.0/results.log`, PNGs). Existing Windows ACL test analyzer
warnings remain. No live pool mutations or Linux desktop interaction were
exercised. Shared actions perform sequential API calls; a partial failure can
leave some settings changed or an old VIF removed, which the editors explain.
Full WinForms builds and both platform publishes are validated in GitHub CI.

### Sandy branding and memory performance (2026-09-11)

Merged via [PR #44](https://github.com/Narehood/xenadmin/pull/44) as
`6aa06d0469679e1cb029d118ca5867bc6da97104` on `development`. PR CI run
`34618281274` passed full Release/Debug builds, both self-contained platform
publishes, 209 shell tests in each configuration, and 73 shared tests on each
framework (564 executions). CodeQL actions/C# analysis and automated PR checks
also passed.

Published [Sandy 2026.9.11.2](https://github.com/Narehood/xenadmin/releases/tag/v2026.9.11.2)
from `9684c1d0520b96c9051c4dc21a9a329c97e020fe` via release run `34618991501`.
Both Windows/Linux downloads were checked against their GitHub SHA-256 digests
and required archive-root files. Reading each packaged shell assembly confirmed
version `2026.9.11.2` and codename `Sandy`.

The build codename defaults to `Sandy` in MSBuild and the release workflow. The
shell window/About/project title is `XCP-NG Center (Unofficial Client)` and the
sidebar footer is `Unofficial Client`.

Memory archives now retain total and free values independently, normalized to
bytes. Previously the parser replaced free with used, discarded total, and the
chart auto-scaled to the usage peak. It also paired columns by name/position,
which could match another object's data or depend on column order. The graph now
derives used only from the same object's matching timestamps, draws Used/Free/Total,
and scales to the highest recorded capacity in the selected interval. Axis,
summary, and hover labels use binary memory units (GiB/MiB). VM allocation in
bytes is paired with guest free memory in KiB; without guest data, only allocation
is displayed. Missing/invalid pairs do not fabricate usage. Missing total data
leaves a correctly labelled free-only graph with no claimed capacity.

Saved memory layouts also receive the corrected series. Saving a layout writes
only real RRD source names, deduplicating the derived used/free source so it stays
compatible with WinForms layouts. Shared WinForms graph code is unchanged.

Validation: 209 shell Release tests and 73 shared tests on each of net481/net8.0
passed with locked restores. Seventeen new regression cases cover 32 GiB capacity,
RRD column order, all four intervals, saved-layout round trips, VM unit conversion,
missing guest/total data, invalid samples, object/timestamp isolation, historical
allocation changes, and CPU percentage scaling. An offscreen desktop harness
checked the main/sidebar/About labels and Sandy splash/build name, and rendered
the actual memory chart at 100/150/200% scale, with filled and hover variants.
Evidence: `%LOCALAPPDATA%/Temp/sandy-memory-check` (`Program.cs` and
`bin/Release/net8.0/results.log`, `memory-*.png`). Existing Windows ACL test analyzer
warnings remain. Live host/guest RRD traffic and Linux desktop rendering still
need manual testing; full WinForms builds and platform publishes run in CI.

### Legacy LUN-per-VDI multipath checks (2026-12-26)

In `94b1c3f6f`, `SR.GetMultiPathStatusLunPerVDI` resolves the SR's disks once per check,
on the first usable SCSI mapping. A second mapping builds an ordinal UUID
lookup if multiple disks resolved. The lookup expires with the call.
`GetMultiPathStatusLunPerSR` is unchanged.

`SrMultipathTests` covers resolution counts, duplicate and null UUIDs,
PBD ordering, inactive and malformed paths, missing references, guest
power state, disk replacement and disconnect. Coverage uses synthetic
cache records. Live legacy storage and the Windows UI remain unverified.

### Circular update progress and standalone inventory (2026-09-11)

Merged via [PR #43](https://github.com/Narehood/xenadmin/pull/43) as
`af4dc70f673a14fd4eaeb7320523a24e84184922` on `development`. PR CI run
`34614312352` passed full Release/Debug builds, both self-contained platform
publishes, 192 shell tests in each configuration, and 73 shared tests on each
framework. CodeQL actions/C# analysis and the automated PR review also passed.

The compact update button now displays a 34-pixel progress ring inside its
36-pixel footprint. Download percentage fills the ring clockwise; checking,
unknown-length downloads, and preparation/verification use a rotating arc.
Completion hides the ring. The overlay passes pointer input through, and the
existing hover panel retains its detailed progress and release notes. The icon
padding also now accounts for the button border. A retry resets stale progress.

Infrastructure uses the shared visible-pool rule (`Helpers.GetPool`) to distinguish
an unnamed standalone pool-of-one from a visible pool. A standalone connection
returns the actual host as its root, with real VMs (including stopped VMs without
a home host) and visible storage directly underneath. It retains host identity,
status, privacy formatting, and selection/action resolution. Named one-host pools
and all multi-host pools keep the cluster/host layout and existing VM/SR placement.

Validation: 192 shell Release tests passed; shared tests passed 73 on net481 and
73 on net8.0, all with locked restores. Seven new regression cases exercise the
actual tree builder with synthetic caches and real status icons: standalone
running/stopped VMs and VM filtering, local/shared storage without duplicates,
named one-host and named/unnamed multi-host pools, topology changes preserving
object identity, and an empty cache. An offscreen desktop harness rendered the
actual update control in six states at 100/125/150/200% scale and checked geometry,
animation, live progress bindings, completion, and popup/input behavior. Evidence:
`%LOCALAPPDATA%/Temp/shell-ring-host-check` (`Program.cs`, and `bin/Release/net8.0`
containing `results.log` and `ring-*.png`). Existing Windows ACL test analyzer
warnings remain. Live server connections, real update installation, and Linux
desktop interaction still require manual testing; GitHub CI supplies the full
WinForms builds and both platform publishes.

### Saved-server startup and update hover follow-up (2026-09-08)

The main view model now restores saved-server metadata and selects the first
inventory placeholder before the main window is shown. Empty profiles retain
the welcome page; saved servers appear even without a password, with a locked
vault, or with auto-reconnect disabled. No credentials are decrypted or network
connections started by restoration. The existing post-window unlock/reconnect
path reuses the restored nodes. Invalid addresses are skipped and equivalent
host/port entries are deduplicated.

The update popup keeps light dismissal but passes overlay input through to its
trigger. Previously the overlay intercepted the stationary pointer, causing
trigger exit, delayed close, trigger entry, and repeated reopening. Keyboard
focus on the trigger also now keeps the panel open; focus loss schedules closure.

Validation: 185 shell Release tests; 73 shared tests on each of net481 and net8.0.
Four new regression cases cover metadata-only restoration with missing/locked
credentials, endpoint deduplication/invalid entries, and empty profiles. A desktop
harness checked the actual main window before/after Show with disposable empty,
saved, and locked profiles (auto-reconnect disabled). A five-second stationary
hover reproduced 15+ opens with the previous overlay behavior and exactly one
open/zero closes with the fix; entering notes kept the popup open and leaving
closed it. Harness/evidence: `%LOCALAPPDATA%/Temp/xcpng-update-restart-fix/ui`,
`%TEMP%/hover-regression.ps1`, `hover-events-*.log`, `startup-probe-results.log`.
No live pool reconnection or Linux desktop interaction was exercised. Existing
Windows ACL test analyzer warnings remain. Full platform builds run in GitHub CI.

### Update restart and compact control follow-up (2026-09-08)

Merged via [PR #41](https://github.com/Narehood/xenadmin/pull/41) as
`7bc16a686` on `development`. CI run `34178319089` passed full Release/Debug
builds, both self-contained platform publishes, shared tests on both frameworks,
and shell tests in Release and Debug. CodeQL actions/C# analysis also passed.
The release workflow for ALCYONE `2026.9.8.2` targets that merged source.

The reported source build was DRAGON `2026.8.30.8` (`b01829b8e`). Its updater
launches downloaded code from `<installation hash>/v<version>/payload`. The new
bootstrap accepts only separately authenticated `launch-<guid>` or protected
launch directories. Previously both new helper modes rejected DRAGON's arguments
silently after DRAGON had already exited. Do not fix this by accepting the old
writable cache as trusted installation input.

The staged executable now recognizes that legacy invocation for a visible
manual-upgrade explanation. It can reopen the original unelevated application
when its live parent executable establishes the installation path; it never
installs legacy cached code or restarts the full app using an elevated token.
DRAGON still needs a one-time manual extraction into a new folder to acquire the
trusted bootstrap. If its parent exits before it can be identified, the guidance
window remains but the user must reopen the application themselves.

For modern updates the original application waits for the broker's initialized
signal and the apply helper's validated-context signal before acknowledging the
broker and shutting down. A separate unelevated progress window survives the main
app, reports installation/restart status, and retains errors. Immediate process
exit after relaunch is treated as failure. This checks early process survival,
not successful login or complete desktop initialization.

The update notification is now a 36-pixel sidebar button inspired by the user's
T3 Code screenshots and its `SidebarUpdatePill` / `SidebarUpdateReleaseNotes`
components. Clicking checks again; an indicator marks updates/errors. Hover or
keyboard focus opens a scrollable panel containing all stable release notes
between the current and offered versions. GitHub history is paginated, sorted by
version, and deduplicated. Failure to load history preserves the offer and latest
notes with an explanation. Text is rendered without remote HTML/images. Downloads
stay in this panel and no longer automatically open a restart confirmation;
restart requires an explicit action.

Validation: 181 shell Release tests passed; shared tests passed 73 on net481 and
73 on net8.0. New tests cover helper readiness, legacy path recognition, paginated
history, ordering/deduplication/filtering, history failure, and readable notes.
Existing Windows ACL tests emit CA1416 analyzer warnings on this local build.
Published Windows helper probes verified the legacy guidance/recovery and the
modern broker's readiness, status window, and relaunch using disposable stub
installations. A separate desktop harness verified the actual compact control's
hover panel and multiple versions via UI Automation and a screenshot. Evidence:
`%LOCALAPPDATA%/Temp/xcpng-update-restart-fix` (`probe.ps1`, `ui-probe.ps1`,
`update-control.png`). The probes do not exercise real UAC, protected file
replacement, a live pool, or Linux execution; those limitations remain.

Read the [remediation record](reviews/2026-09-07-remediation.md) for the current
source changes, regression coverage, migration details, and remaining validation.
All thirteen initial findings now have corresponding source fixes on
`development`. Shell tests pass in Release and Debug, and shared tests pass on
both target frameworks; counts are below. Landed on `development` as
`0562401744055ecafd704776db8f0fcea8c69d46`. Desktop, live-pool, Linux runtime,
and real UAC installation checks have not been completed by this pass.

The [initial review](reviews/2026-09-07-initial-review.md) preserves the original
priorities and reproduction evidence as a dated snapshot. Its open-findings
language and baseline test counts describe the pre-remediation tree.

Reviewed branch: `development`.
Reviewed HEAD: `b01829b8e25c02d48cce7e3cb64897d404bd72cb`.

Existing user work at the start of the review:

- `.github/workflows/publish-shell-release.yml`
- `XcpNgCenter.Shell/Services/ShellUpdateInstaller.cs`
- `XcpNgCenter.Shell.Tests/ShellUpdateTests.cs`
- Untracked `XcpNgCenter.Shell/packaging/INSTALL.TXT`

Those edits wrap published portable applications in an application subfolder,
add installation instructions, and normalize the layout when staging updates.
They were preserved. The findings concern code already present at HEAD, including
the updater's existing trust design; they were also checked against the working
tree. Line numbers in the review refer to that working tree.

## Project map

| Project | Responsibility | Target |
| --- | --- | --- |
| `XenAdmin` | Supported WinForms UI, RDP/ActiveX, plugins, Windows settings | `net8.0-windows` |
| `XcpNgCenter.Shell` | Avalonia UI, view models, shell preferences/TOFU, updater | `net8.0` |
| `XcpNgCenter.Rfb` | WinForms-independent RFB protocol client | `net8.0` |
| `XenModel` | XenAPI bindings/extensions, connection/cache/events, administrative actions | `net481;net8.0` |
| `XenOvfApi` | OVF descriptors, package validation, manifests, appliance utilities | `net481;net8.0` |
| `XenCenterLib` | Archive, encryption, HTTP and other shared helpers | `net481;net8.0` |
| `CommandLib` | Shared command abstractions | `net481;net8.0` |
| `XenCenterLib.Tests` | Shared helper and security regression tests | `net481;net8.0` |
| `XcpNgCenter.Shell.Tests` | Updates, credentials/TLS, shared OVF/import security, logging, graphs, UI state/scheduling | `net8.0` |

The shell references shared libraries and RFB, not the WinForms project. Many
types in `XenModel` still use the `XenAdmin` namespace. API-generated code and
designer/schema files account for part of the repository's size; distinguish
them from manually maintained orchestration when planning cleanup.

Useful paths and flows:

- Shell startup: `Program.cs`, `App.axaml.cs`, `Services/ShellBootstrap.cs`.
  Bootstrap supplies the shared configuration provider, UI synchronization,
  proxy policy, TLS callback, and action history.
- Inventory: `XenModel/Network/XenConnection.cs` updates its cache and emits
  events; shell `MainViewModel.cs` rebuilds infrastructure and detail panes.
  `MainViewModel.Actions.cs` contains selection-dependent administrative actions.
- Mutations: shell view models adapt shared `XenModel/Actions` using
  `Services/ShellActionRunner.cs`. Review shared action semantics before adding
  a second implementation of a host/VM operation.
- Credentials: `MainPasswordVault` owns migration and the unlocked session key;
  `MainPasswordProtection` implements PBKDF2-SHA256/AES-GCM. `SavedServerStore`
  atomically stores metadata and ciphertext together. Legacy `mp1:` credentials
  migrate on successful unlock; obsolete settings are cleared afterward. The
  new `mp2:` document is a one-way upgrade, and old copied files remain exposed.
  Normal Windows storage uses DPAPI; Unix uses a private local device key.
- TLS: shell `TofuCertificateValidator`/`TofuCertificateStore` and WinForms
  `XenAdmin/Network/SSL.cs` remain separate policy implementations. Both enforce
  existing pins before accepting a CA-valid chain. Unpinned CA-valid hosts use
  OS trust without creating a TOFU pin.
- Import: shell `OvfImportViewModel` -> `XenOvfApi/Package.cs` and `OVF.Validate`
  -> shared `ImportApplianceAction` -> `Actions/OvfActions/Import.cs`.
  `OvfFilePath` contains local references; `ImportTemporaryFiles` tracks only
  files the operation created in the appliance directory. Manifests require
  descriptor/payload coverage, including ordinary `.mf`/`.cert` resources;
  references to the descriptor's actual sibling manifest/certificate are invalid
  (R06; DSP0243 §5.1 source in the remediation record). Disk/file lookups use complete IDs.
  `OvfPackageLoader` moves shell metadata loading off the UI thread.
- Both clients use `ExportVmAction` to download XVA archives and optionally
  verify them again. Each `CommandLib.Export.verify` call can reuse one
  exact-size payload buffer up to 1 MiB. Larger or differently sized payloads
  still allocate. `XvaExportTests` covers reuse, short reads, echo and progress
  ordering, padding, cancellation, truncation and integrity failures.
  `ReviewArchiveRegressionTests` covers optional checksum tables. These are
  synthetic streams. Live export and restore remain untested.
- Console: `HostedConsoleSession`, `AvaloniaRfbFramebuffer`, `RfbConsoleView`,
  and `XcpNgCenter.Rfb`. Preserve the intentional distinction between guest
  retries and host control-domain consoles (R12).
- Graphs: `Services/Performance/ShellRrdMaintainer.cs`, `RrdModels.cs`,
  `PerformanceGraphBuilder.cs`, and `MainViewModel.AlertsGraphs.cs` (R09).
- Updates: `ShellGitHubUpdateChecker`, `ShellUpdateInstaller` and its
  `.Bootstrap.cs` partial, `MainViewModel.Updates.cs`, and the publishing workflow.
  Installed code fetches fresh release metadata and verifies a copied archive
  before launching replacement code. Elevated Windows preparation uses
  administrator-owned staging and the built-in `Narehood/xenadmin` publisher;
  its elevated metadata HTTPS callback rebuilds certificate trust using the
  Windows machine chain engine. Repository overrides apply only to
  non-elevated preparation/checks. Runtime
  version must be lower than the release version to test an update offer.

### RRD review follow-up (2026-12-29, PR #86)

A portable probe of `a1f560493` parsed one five-second sample with the
WinForms reader. A missing URI or a thrown request setup error then copied
one dataset into the one-minute archive. Clearing the response list before
building the URI brought both counts to zero. WinForms can still retain
complete rows from a truncated response.

Both archives now replace an unresolved source name when a later poll
supplies its label. A VIF attached after the snapshot can still show its
device name until that poll. The same probe saw both clients recover the
network name on the next response while preserving the points. The new
`RrdLegendPollingTests` regression checks one VIF snapshot per response,
history and retention of the resolved label after another miss. Testing
used synthetic inventory and a WinForms dispatcher stub on Linux.

### RRD legend resolution (2026-12-26)

Both graph readers pass a fresh `RrdLegend` through each XML response.
It snapshots hosts, VMs and VIFs only when needed. A single guest uses
a direct search. Multiple guests share an ordinal UUID index and VIFs
grouped by VM reference. Duplicate UUIDs keep the first cache entry.
VIF labels use the first matching device with a resolvable network, in
cache order, including across a host's resident VMs. Missing and foreign
columns still occupy their original positions.

`RrdLegendTests` and `RrdLegendPollingTests` cover duplicates, case,
interleaved values, snapshot counts, migration, network changes, failed
reads, pool isolation, disconnects and reused references. The snapshots
hold live records. They do not provide an atomic view of inventory changes
while a response is being read.

Compared with `e1c5ec15`, a synthetic two-row host poll with 1,442 columns,
100 resident VMs and 5,000 cached VMs copied 15,000 VM and VIF references
instead of 11 million in both readers. In three Release processes with seven
timed polls each, median allocations per poll fell from 92.10 to 4.91 MB
for the shell (including graph construction) and from 91.75 to 4.55 MB
for WinForms (including archive load). Loopback HTTP runs checked request
counts, resets, truncated input and shell cancellation. On both revisions
the shell kept its cursor after truncation, while WinForms could publish
completed rows from a partial response. The Linux probe linked the WinForms
parser and archive with UI stubs. Native Windows rendering and live hosts
remain untested.

## Build and verification

Versions are centralized in `Directory.Packages.props`. Calendar assembly
versions come from `Directory.Build.props`; `BuildRevision` defaults to zero.
Use the supported `development` workflow, not historical Avalonia/Mono branches
or old branding build scripts. See `README.md`, `MODERNIZATION.md`, and
`UI_REWRITE.md` for feature scope and desktop-soak priorities.

With a .NET 8 SDK on PATH, run these commands individually and check each exit
code (R13 describes why combining them carelessly in PowerShell is unsafe):

```powershell
dotnet test XcpNgCenter.Shell.Tests/XcpNgCenter.Shell.Tests.csproj -c Release -p:RestoreLockedMode=true
dotnet test XenCenterLib.Tests/XenCenterLib.Tests.csproj -c Release -p:RestoreLockedMode=true
dotnet build XenAdmin.sln -c Release -p:RestoreLockedMode=true
dotnet list XenAdmin.sln package --vulnerable --include-transitive
```

This Windows machine did not have `dotnet` on PATH. A portable .NET **8.0.424**
SDK was downloaded using Microsoft's installer to:

`C:\Users\Michael\AppData\Local\Temp\xenadmin-astra-review-20260907\dotnet\dotnet.exe`

No permanent PATH or system SDK installation was made. This temporary path may
be removed later; check availability before using it.

Initial-review baseline, before the source fixes:

- Shell Release build passed; shell tests: **50 passed**.
- Shared tests: **73 passed on net8.0**, **73 passed on net481**.
- Full solution Release build stopped at `XenAdmin.csproj:75` because
  `aximp.exe` is absent. Install the Windows SDK/VS desktop prerequisites before
  claiming a full build. `SkipRdpAxImp=true` also requires existing interop DLLs;
  they were absent from `XenAdmin/RDP` here.
- NuGet vulnerability query included transitive packages and reported no known
  vulnerable packages. This does not audit the bundled runtime or prove parser
  safety.
- No live pool operations, desktop soak, Linux runtime checks, or actual UAC
  update installation were performed.

Temporary evidence is under the same `xenadmin-astra-review-20260907` directory:

| Directory/file | Contents |
| --- | --- |
| `shell-security-harness/` | Actual shell APIs: JSON credential recovery, mutable cached EXE acceptance, CA-valid pin bypass |
| `shared-security/` | Actual OVF/import APIs: source deletion, path escape, incomplete manifest, disk-ID collision |
| `shell-repro/` | Actual graph merge horizon and synchronous OVA scan measurements |
| `results/` | TRX output (shared frameworks used the same filename; the net8.0 TRX overwrote net481) |
| `package-audit.json` | NuGet vulnerability query output |
| `solution-build.log` | Full solution build and missing-aximp error |
| `machine-tls-probe/`, `machine-tls-probe.log` | Remediation: published checker authenticates GitHub with Windows machine-context TLS; nonexistent release returns expected HTTP 404 |

The harnesses used freshly compiled assemblies and disposable synthetic data.
They are temporary review evidence, not checked-in regression tests. The review
records inputs and outcomes so future agents can recreate meaningful tests even
after temporary files disappear. Do not run file-deletion reproductions against
real appliances or credentials.

### Browsing plain OVA files (2026-12-26, R10 follow-up)

Both import clients use `TarPackage.Metadata` for discovery. On seekable plain
USTAR archives with ordinary files it checks SharpZipLib headers and padded
64-bit bounds, then seeks past payloads. Only a complete scan updates the
package directory. Missing metadata can still trigger another pass, including
when the manifest or certificate precedes the first descriptor. Gzip and
non-seekable inputs stream as before. Extension records, links, directories,
ambiguous names and selected metadata over 4 MiB use a fresh streaming reader.
Manifest verification and extraction still open the full archive separately.

`XenCenterLib.Tests/OvaMetadataTests.cs` covers read counts, large offsets,
short reads, cancellation, fallback, corrupt or truncated input, sibling
selection and disk changes after verification. The follow-up to `86575dda3`
also tests a direct byte read before descriptor lookup and verifies that
SharpZipLib rejects a negative binary size before the first payload seek.
Test fixtures are synthetic.
Slow network shares and native Windows desktop behavior need separate checks.

## Remediation verification and next work

The [remediation record](reviews/2026-09-07-remediation.md) maps R01–R13 to source
and regression tests. Current-source results are **168 shell tests passed in
Release**, **168 passed in Debug**, **73 shared tests passed on net481**, and
**73 passed on net8.0**: 482 passing executions. Neither shell configuration
has compiler warnings, failures, or skipped tests. `XenModel` Release `net481`,
including `XenOvfApi`, builds with zero
warnings and errors. Self-contained Release `win-x64` and `linux-x64` publishes
also pass with zero warnings. These used CI's unlocked RID restore mode after a
forced locked publish reported missing RID graphs (`NU1004`); tracked lockfiles
were restored afterward and locked shell-test restore passes. Linux execution
remains untested. The earlier baseline remains historical evidence only. CI now
runs each shared framework and each shell configuration in a separate step with
its own TRX filename.

The published Windows executable's four invalid updater modes also exited with
code 1 and no UI when the child environment pointed `DOTNET_STARTUP_HOOKS` at a
missing DLL. Startup hooks are disabled in the runtime configuration. This was a
headless startup/error-path check, not an installation or UAC test.

The refreshed published checker's machine-context HTTPS path also authenticated
GitHub in a read-only probe and received the expected HTTP 404 for the nonexistent
release `1900.1.1.0`. No asset download, elevation, or certificate-store changes
occurred. The probe/log locations are in the evidence table above.

Complete real Windows update testing, including protected installation folders,
UAC cancellation, different-account elevation, staged-file permissions, rollback,
and an unelevated restart. Also exercise the writable portable path on Linux.
Fresh release authentication requires network access during installation.

Keep the shell files at the root of every published archive. Older deployed
shells validate the archive root, so a wrapped payload fails their preparation
with "The update package is missing required shell files" and strands them.
Their existing updater still cannot acquire the new bootstrap safely by changing
only the package it downloads, so prefer a manual install for that first hop.
For custom repositories, administrator/elevated automatic installation is
disabled with release-page guidance before UAC; use a manual installation for
those builds.

Use disposable profiles/appliances for main-password migration and import tests.
Do not open a migrated profile with an older shell that cannot understand the
new document. File replacement tests establish process-crash recovery, not
power-loss durability on every filesystem. Local OVF reparse checks do not
prevent an untrusted process from concurrently replacing the checked directory.

Continue desktop soak for large OVA loading/cancellation, long-range RRD history,
pending ISO selection across inventory events, and repeated guest-console
failures without new inventory events. Install the documented RDP prerequisites
before claiming a complete WinForms build. Profile large pools and real console
activity before broader performance refactoring.

## Reboot confirmation caption follow-up (2026-10-08)

Implementation: `41b4e4c7c`, on `fix/shell-reboot-button-label`, supersedes the
narrow `ab4a3d32d` fix. The user reported `&Yes, Reboot` in the Avalonia host
reboot prompt. The [PR #67 finding](https://github.com/Narehood/xenadmin/pull/67#discussion_r4219908865)
identified valid escaped-ampersand, missing-resource and related-caption gaps.
A null-safe resource adapter now removes single mnemonic markers, collapses
`&&` to a literal `&`, and applies to every resource-backed confirmation title,
accept button and cancel button, including host/VM HA prompts. Shared resources
keep their WinForms shortcuts. Hardcoded captions retain literal ampersands.

Thirteen regression cases cover reboot/shutdown/maintenance/HA captions, escaped
ampersands, combined escapes and mnemonics, unchanged text, empty text and null.
The isolated branch passes 1,074 shell tests in each Release/Debug configuration,
113 shared .NET 10 tests and 112 shared Framework tests, with no warnings,
failures or skips. Evidence: `artifacts/pr67-review-20261008-validation`.

An offscreen Windows probe invoked the actual reboot, shutdown and enter-
maintenance commands against a synthetic cached host, inspected their production
confirmation titles/buttons and cancelled each. The captions contain no mnemonic
markers. A production HA-enable prompt displays `Yes` / `No`; a separate real
dialog retains `Restart & install`. Evidence:
`artifacts/pr67-review-20261008-probe/probe-r2.log`. No host was connected or
changed. The earlier reboot screenshot remains in
`artifacts/reboot-label-probe-20261008`. CodeRabbit was rate-limited on this PR;
that status is not a completed code review.
This caption change does not resolve the separately reported guest reboot hang.
