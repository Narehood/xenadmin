# Windows startup and project review, 2026-12-11

The review started at `origin/development` commit `30f8bb0f1`. The repository
had 2,809 tracked files. The pass covered all nine solution projects, three
probe projects, central dependencies, release scripts, workflows and the
current operating instructions. Automated source searches covered C# files
outside the generated designer output. Manual review concentrated on startup,
profile persistence, console lifecycle, shared collections, archives and
release packaging. The archived clients, generated XenAPI surface, vendor
resources and installer were left in place.

## Findings and fixes

| Area | Finding | Change and regression coverage |
| --- | --- | --- |
| Shell launch | Exceptions during Avalonia initialization escaped the splash error handler. The main window could close before the shutdown policy was set. | Trace initialization stages, rotate the trace, record exception types and stack frames, and establish shutdown ownership before showing the window. Test early failures and unwritable logs. |
| Profiles | Creating the certificate directory during bootstrap could fail before the main window. An unreadable pin file appeared empty. An unreadable vault prompted for a password that could never unlock it. | Defer directory creation, save pins atomically, reject connections with unreadable pins and skip automatic unlock on vault load failure. Tests preserve unreadable files. |
| Shared cache | Several dictionary operations threw at runtime. Removing a stale key/value pair could delete a newer value. | Implement collection and dictionary contracts and exercise notifications, copying, enumeration and stale removals on both frameworks. |
| Archive I/O | ZIP copies ignored cancellation, ZIP digest verification was missing, and stream verification could read past an entry or accept early EOF. | Use a shared relative-path check, check cancellation during copies, verify exact byte counts and implement ZIP digests. Cover directory markers, bounded reads, short streams and invalid paths. |
| Console and WinForms | Resume could lose a required full-frame request after resizing. A storage wizard subscribed to focus events during repeated text initialization and touched controls from a finalizer. | Synchronize pause and close, release blocked reads via the transport, preserve a full refresh after resize and subscribe once during control creation. Run scripted RFB and WinForms compatibility probes. |
| Build and release | An SDK-only Windows machine lacked the RDP importer. Windows package validation only ran invalid updater commands. | Use the installed Framework importer as a fallback. Require a visible, responsive packaged main window and clean shutdown. Test the unsigned rejection path for optional signing. |

## Validation

Windows x64, .NET SDK 10.0.405, runtime 10.0.16. The
[December .NET update](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
also applies to the runtime bundled in the new portable ZIP. Locked restore
passed. NuGet reported no known vulnerable direct or transitive packages and
no remaining same-major updates in the solution at review time.

- All 30 steps of `scripts/Invoke-PlatformAcceptance.ps1` passed. Both solution
  configurations built with zero warnings or errors. All three standalone probe
  projects also built with warnings treated as errors.
- The shell passed 1,217 tests in each configuration. The shared suite passed
  160 tests on .NET 10 and 160 on .NET Framework 4.8.1 in each configuration.
  The acceptance runner covered Release for the shared suite. A separate run
  covered Debug. All 3,074 test executions passed without skips.
- The WinForms probe loaded 32,138 resources from 289 sets. Both configurations
  passed 349 lifecycle/designer checks, 23 plugin checks and the settings
  regressions. Twelve loopback proxy cases passed.
- Seven Avalonia probes passed 548 assertions across networking, settings,
  access/recovery, inventory layout, RDP and New VM. The inventory probe
  exercised synthetic pools up to 64 hosts and 5,000 VMs.
- All 14 notice, seven release-note, nine performance and seven PowerShell
  acceptance fixtures passed. Actionlint passed both workflows. The solution
  analyzer pass reported no edits. Its workspace loader reported missing
  metadata matches for CommandLib, XenCenterLib and XenOvfApi. All three
  built directly in the solution on both target frameworks.
- The local unsigned ZIP passed five consecutive desktop runs with fresh
  profiles. The package verifier also rejected malformed arguments in four
  updater modes. All 250 root binaries and runtime metadata files matched
  the staged output. A separate incomplete copy missing Avalonia.Win32.dll
  produced a pre-splash failure log and nonzero exit. The installation
  checker correctly identified that missing DLL and an altered metadata file.

## What remains open

The original intermittent launch failure was not reproduced. There was no
matching application crash or policy block in the local Windows logs checked.
Use the [Windows guide](../windows-startup.md) to correlate a future event
with a build and file. Local testing did not exercise download reputation,
the positive cloud signing path, a real elevated update, native Linux,
physical display scaling or any live servers.

The bulk of the remaining synchronous waits are in legacy connection and
administrative workers. A future migration needs cancellation and session
ownership tests with a disposable pool. The shared archive base types now
require stream binding and reader digest support in subclasses. Both in-tree
formats implement them. Out-of-tree subclasses must implement these members
before rebuilding.
