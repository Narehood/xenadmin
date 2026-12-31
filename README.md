# XCP-ng Center

Windows and Linux management client for [XCP-ng](https://xcp-ng.org) environments — manage hosts, pools, storage, networks, and virtual machines.

**XCP-NG Center - Unofficial** (codename Helium) is the Avalonia client for Windows and Linux. The classic WinForms client, `XenAdmin`, remains in this repository for Windows. The official graphical client for XCP-ng is [Xen Orchestra](https://xen-orchestra.com). XCP-ng Center is maintained by community members and hosted by the XCP-ng project.

![XCP-NG Center - Unofficial](branding-xcp-ng/Images/XCP-ng_Center_Screenshot.png)

## Get the app

Download a stable release from [GitHub Releases](https://github.com/Narehood/xenadmin/releases/latest). Tags look like `v2026.9.22.2`. Releases built with the installer workflow offer these downloads:

| Platform | Downloads |
|----------|---------|
| Windows x64 | Setup EXE, MSI, portable ZIP |
| Linux x64 | DEB, RPM, portable tar.gz |

All formats include the .NET runtime. See [installation and upgrades](docs/desktop-installers.md) for setup, silent deployment, repair and removal. Installers keep user settings and connections. Windows installations can upgrade from the app through Windows Installer. If an older build only offers **Releases**, close the app and run the new Windows Setup EXE once. DEB and RPM installations use their package manager.

For a portable copy, extract the whole archive into a folder you can write to, and run it from there. Leave the shell files at the root of that folder, next to `INSTALL.TXT`.

In-app updates replace files in that folder once the installed shell includes the current updater. A shell from before that updater still runs its own update code, so extract a current release into the same folder once. Later updates can replace files in place. A folder under Program Files works, and each update will ask for administrator approval.

The in-app updater defaults to regular releases. Enable **Settings → About → Receive beta updates** to include manually published beta prereleases. Drafts are always ignored, and an update is offered only when its `year.month.day.revision` exceeds the installed version. See [beta channels and manual releases](docs/beta-updates.md).

### Windows

1. Create a folder you own, for example `%USERPROFILE%\Apps\XCP-NG Center - Unofficial`.
2. Extract the entire zip into that folder. The files belong at the root of the folder, alongside `INSTALL.TXT`.
3. Run `XcpNgCenter.Shell.exe`.

Keep the extracted folder intact. If Windows blocks the app or it closes before the main window opens, see [Windows startup and signing](docs/windows-startup.md). Keep Windows protections enabled. A managed startup failure records its last stage in `startup-crash.log`. Windows can block a file before the app has a chance to write anything.

### Linux

A normal desktop session already has the libraries Helium needs. On a minimal system, install the [Avalonia desktop libraries](https://docs.avaloniaui.net/docs/deployment/linux) `libx11-6`, `libice6`, `libsm6`, and `libfontconfig1` (Debian/Ubuntu names; other distributions ship the same libraries under their own package names).

1. Extract into a directory you own:

   ```bash
   mkdir -p ~/Apps/xcp-ng-center-shell
   tar -xzf XcpNgCenter.Shell-linux-x64-*.tar.gz -C ~/Apps/xcp-ng-center-shell
   chmod +x ~/Apps/xcp-ng-center-shell/XcpNgCenter.Shell
   ~/Apps/xcp-ng-center-shell/XcpNgCenter.Shell
   ```

2. Leave the extracted files together. Updates keep the executable bit on `XcpNgCenter.Shell`.

### Where your data lives

Settings, saved servers, certificate pins, and the optional main password stay in your user profile, outside the application folder.

| | Settings | Update downloads |
|--|----------|------------------|
| Windows | `%APPDATA%\XCP-ng\XCP-ng Center Shell\` | `%LOCALAPPDATA%\XCP-ng\XCP-ng Center Shell\Updates` |
| Linux | `$XDG_CONFIG_HOME/XCP-ng/XCP-ng Center Shell/` or `~/.config/XCP-ng/XCP-ng Center Shell/` | `$XDG_CACHE_HOME/XCP-ng/XCP-ng Center Shell/Updates` or `~/.cache/XCP-ng/XCP-ng Center Shell/Updates` |

If the shell fails before the window opens, check `startup-crash.log`. On Windows it is in `%LOCALAPPDATA%\XCP-ng\XCP-ng Center Shell\`. On Linux it is in `$XDG_DATA_HOME/XCP-ng/XCP-ng Center Shell/` when that variable is set, and `~/.local/share/XCP-ng/XCP-ng Center Shell/` otherwise.

## What’s included

Helium connects to pools and hosts, with a prompt the first time a management certificate is seen and again if that certificate changes. From there you can work with VMs, storage, networks (including VLANs and VM interfaces), the RFB console, alerts, performance graphs, and logs.

Press **Ctrl+K** to search the inventory and star favorite hosts or VMs.
**Health** summarizes host memory, storage usage and connection issues.
**Bulk VMs** reviews start, clean shutdown and clean reboot requests before
running them. On supported pools, the VM **Snapshots** tab can schedule disk
snapshots with retention. See the [desktop guide](docs/desktop-workflows.md)
for limits, safe mode and diagnostics.

Day-to-day operations in the shell include power actions, snapshots, clone, copy, migrate, move, delete, new VM and storage, and XVA/OVF import and export. **Paste text…** on a console types a reviewed clipboard draft as keystrokes. Settings cover connection and proxy options, Dark/Light/System appearance with a custom accent, security prompts, confirmations, and privacy masking. Saved passwords can be protected by Windows DPAPI, a per-user AES key file (`device.key`) in the settings directory, or an optional main password. On Linux that key file is limited to user read and write.

The classic WinForms client remains the supported Windows client and includes RDP, HA, Active Directory, and disaster recovery. The shell now includes NIC bonding, host IP configuration, and SR-IOV provisioning; see the [platform acceptance checklist](docs/platform-acceptance.md) before using these disruptive operations on a live pool. CI publishes that client as the `drop-release` and `drop-debug` artifacts on the Test Builds workflow. Shell CI artifacts are `drop-shell-win-x64` and `drop-shell-linux-x64`.

Shell and WinForms settings are separate. Installing Helium does not import an older WinForms profile.

## Building from source

Install the .NET 10 SDK selected by `global.json` (10.0.405 or a later patch in the same feature band). Shared libraries target `net481` and `net10.0`. WinForms is `net10.0-windows`. The shell is `net10.0`. Integration happens on the `development` branch.

For framework-dependent WinForms builds, install .NET Desktop Runtime 10.0.16 or later to receive the December 2026 security fixes. Self-contained shell installations receive runtime fixes through a newly published application package.

`XenAdmin.sln` includes the WinForms app. On Windows it builds the Remote Desktop bindings from the system ActiveX control using the SDK's `aximp.exe` or the .NET Framework importer in Windows PowerShell 5.1.

```bash
dotnet build XenAdmin.sln -c Release -p:BuildRevision=1
dotnet test XcpNgCenter.Shell.Tests/XcpNgCenter.Shell.Tests.csproj -c Release
dotnet test XenCenterLib.Tests/XenCenterLib.Tests.csproj -c Release
```

On Linux, build and test the shell and the shared library without the WinForms app. The shared tests use `net10.0` there; `net481` is the Windows target.

```bash
dotnet test XcpNgCenter.Shell.Tests/XcpNgCenter.Shell.Tests.csproj -c Release
dotnet test XenCenterLib.Tests/XenCenterLib.Tests.csproj -c Release -f net10.0
```

For a portable release archive, run the corresponding PowerShell command on the target OS. The script keeps the reviewed NuGet locks intact and includes the install notes.

```powershell
./scripts/Publish-Shell.ps1 -RuntimeIdentifier win-x64 -ArchivePath artifacts/shell-win-x64.zip
./scripts/Publish-Shell.ps1 -RuntimeIdentifier linux-x64 -ArchivePath artifacts/shell-linux-x64.tar.gz
```

Contributor notes: [`CONTRIBUTING.md`](./CONTRIBUTING.md), [`UI_REWRITE.md`](./UI_REWRITE.md), and [`MODERNIZATION.md`](./MODERNIZATION.md). The [Building wiki](https://github.com/xcp-ng/xenadmin/wiki/Building) covers the full WinForms toolchain.

## Reporting bugs

Use the issue tracker. For the shell, review `startup-trace.log` and `startup-crash.log` in the log directory above and share only the entries for the failed launch. Leave settings, saved servers, passwords and certificate data out of reports. For the WinForms client, review `XCP-ng Center.log` in `%APPDATA%\XCP-ng\XCP-ng Center\logs\` and redact any sensitive data before sharing.

## Contributions

Fork on GitHub and open a pull request against **`development`**. Discussion also happens on the [XCP-ng forum](https://xcp-ng.org/forum).

## License

BSD 2-Clause. See [LICENSE](LICENSE).

Builds include the complete license and [third-party notices](THIRD-PARTY-NOTICES.txt).
Read them offline in Settings → About (shell) or About → View Legal Notices
(WinForms). Preserve both files when redistributing a build; see
[notice maintenance](docs/legal-notices.md).

## Maintainers

See [MAINTAINERS.md](./MAINTAINERS.md) and [CREDITS.md](./CREDITS.md).
