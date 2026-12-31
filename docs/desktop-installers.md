# Desktop installers

The desktop app is displayed as **XCP-NG Center - Unofficial**. Existing
installer, package, executable and profile identifiers retain their original
names so upgrades keep their registered directory and saved settings.

Releases provide x64 installers alongside the portable ZIP and tarball. All
formats bundle the .NET runtime. Close the application before changing its
installation. Saved connections, settings, certificate pins and credentials
stay in the user profile during installation, upgrade and removal.

| Download | Purpose | Installation |
| --- | --- | --- |
| `XcpNgCenter.Shell-Setup-win-x64-<version>.exe` | Interactive Windows setup | Machine-wide, administrator access required |
| `XcpNgCenter.Shell-win-x64-<version>.msi` | Windows deployment, repair and removal | Windows Installer, same product as the EXE |
| `XcpNgCenter.Shell-win-x64-<version>.zip` | Portable Windows app | Extract into a directory you own |
| `xcp-ng-center-shell_<version>_amd64.deb` | Debian/Ubuntu package | Native package manager |
| `xcp-ng-center-shell-<version>-1.x86_64.rpm` | RPM package | Native package manager |
| `XcpNgCenter.Shell-linux-x64-<version>.tar.gz` | Portable Linux app | Extract into a directory you own |

Each download has a matching `.sha256` file. On Linux, run
`sha256sum -c <download>.sha256` from the download directory. On Windows,
compare `Get-FileHash <download> -Algorithm SHA256` with the sidecar. Checksums
detect changed bytes; obtain them from the trusted release page.

## Windows

Run the EXE for the license and installation-directory pages. It installs
the MSI and creates an all-users Start menu shortcut. The default location
is `%ProgramFiles%\XCP-NG Center - Unofficial`. Upgrades through the EXE retain the
registered installation directory. Uninstall first to relocate a copy.

The EXE and MSI install the same Windows Installer product. Choose either
download, and use Settings > Apps for removal. The EXE retains its exact MSI
under `%ProgramFiles%\Qutzl\XcpNgCenter.Shell\InstallerCache\<version>` for
repair. This protected source cache is removed on uninstall. Keep a standalone
MSI available if you install directly from an MSI and later need repair.
Failed setup removes its newly staged MSI or restores a pre-existing repair
source. Cleanup removes only setup-created files and empty directories.

From an elevated command prompt, substitute the downloaded filenames below.
MSI exit code 0 means success; 3010 means success with a restart required.

```bat
msiexec /i "XcpNgCenter.Shell-win-x64-<version>.msi" /qn /norestart /L*v install.log
msiexec /i "XcpNgCenter.Shell-win-x64-<version>.msi" /qn /norestart INSTALLFOLDER="C:\Apps\XCP-NG Center - Unofficial"
XcpNgCenter.Shell-Setup-win-x64-<version>.exe /S /D=C:\Apps\XCP-NG Center - Unofficial
```

NSIS requires `/D=` to be the final argument, without quotes around its path.
It selects the directory for a new installation. An EXE upgrade retains the
existing directory. Use Windows Installer repair through Apps, or
`msiexec /fa {ProductCode} /qn /norestart` with the installed product code.

The MSI uses a stable upgrade family and a different product code for each
release. Newer releases replace older ones; an older MSI is blocked when a
newer release is installed. The internal MSI version encodes the number of
days since January 1, 2000 as `days / 256 . days % 256 . revision` using
integer division. For example, `2026.12.14.1` becomes `38.116.1` in Windows
Installer and Apps. This preserves date ordering and all supported revisions
within Microsoft's three-field MSI version limits. The application, setup
EXE, download names and installation marker retain the full release version.
The application's `--version` option prints to the invoking console or an
existing redirected output handle without starting the desktop.

When release signing is enabled, the workflow signs the application files,
then the MSI, then builds and signs the EXE containing that signed MSI. Windows
signature checks require a trusted timestamp and the verified publisher
**Qutzl LLC**. See [startup and signing](windows-startup.md) if a device policy
blocks a download. PR builds remain unsigned and cannot obtain the release
signing identity.

## Linux

Install the package matching your distribution and use the same command for
future downloaded versions. The package manager resolves desktop-library
dependencies. The application files are under `/opt/xcp-ng-center-shell`,
with a desktop-menu entry and the `xcp-ng-center-shell` command on PATH.

```sh
sudo apt install ./xcp-ng-center-shell_<version>_amd64.deb
sudo apt remove xcp-ng-center-shell

sudo dnf install ./xcp-ng-center-shell-<version>-1.x86_64.rpm
sudo dnf remove xcp-ng-center-shell

xcp-ng-center-shell --version
```

Packages are published on GitHub. No APT/DNF repository or Linux package
signing key is configured by this change. The maintainer field is
`Qutzl LLC <support@qutzl.net>`. Native acceptance covers Ubuntu 24.04 for DEB
and Fedora 44 for RPM. Other distributions must satisfy the declared native
dependencies and have not received the same installation coverage.

## Updates and portable copies

Windows copies installed with Setup or MSI can upgrade from the update
button starting with Helium. If you see only the Windows Installer notice
in an older build, open **Releases**, close the app, and run the new Setup EXE
once. You can upgrade directly without uninstalling the old version.

For later updates, choose **Download update**, then **Restart & install**.
The app downloads Windows Setup and the ZIP containing the update helpers.
After administrator approval the installed app checks the release again
and verifies both downloads in protected staging. It closes active sessions,
runs Setup in the registered folder and reopens the app as the original user.
If Setup requests a Windows restart, restart Windows before reopening.
Windows Installer handles rollback during the upgrade. For a startup failure
after Setup completes, use Windows repair.

If the release lacks either verified download, you use a custom repository,
or your account can write to a custom install folder without elevation,
use **Releases** to get the installer. DEB and RPM copies still use the native
package manager. Portable updates cannot overwrite package-owned files,
even if the folder is writable or the app is elevated. Keep the installation
marker `XcpNgCenter.Shell.installation.json` in place.

Portable ZIP and tarball copies keep the existing in-app updater. Do not
extract a portable archive over an installer-managed directory. To switch
from a portable copy, close it and install into a separate directory. The
new copy uses the same per-user settings. Keep the old portable folder until
you have checked the installed copy, then remove that folder yourself.

## Free toolchain and validation

MSIs are generated with GNOME **msitools/wixl** and **msibuild** on Ubuntu.
The source format uses WiX 3 XML, but no WiX Toolset binaries are downloaded
or used. Ubuntu's wixl 0.103 lacks a RemoveFile authoring element; msibuild
sets the specific cached-MSI removal row in the native MSI database before
signing, checking the exact row before and after the change. Windows Installer
performs installation, rollback and removal without custom executable actions.

The EXE uses **NSIS 3.13** with its zlib stub and Modern UI 2's native
license, directory and progress pages. Segoe UI, branded headers and completion
text replace the classic wizard styling. No runtime plug-in DLLs are extracted;
the build checks the fully expanded UI script to enforce that.
NSIS is free for commercial use under
its [zlib/libpng license](https://nsis.sourceforge.io/License), copyright
1999–2026 Contributors. `Get-NsisCompiler.ps1` checks the official download
against a pinned SHA-256 before running it. `dpkg-deb` and `rpmbuild` create
Linux packages. These installer tools require no paid subscription. Existing
Azure signing service charges are independent of the package builders.

Test Builds first validates both portable payloads, then builds installers
from those exact payloads. Windows acceptance checks MSI installation,
registered shortcuts, application startup, repair, EXE installation and
cached-source repair, and removal. Separate tiny fixture MSIs check major
upgrade, obsolete-file removal and rejected downgrade without registering as
the production application. Linux acceptance checks install, upgrade,
obsolete-file removal, PATH launch, desktop startup, reinstall and removal.
Both platforms check preservation of a unique probe in the actual per-user
settings directory. Smoke launches use isolated profiles and synthetic data.
Six Windows sandbox checks execute the generated NSIS cache logic with
simulated MSI results, covering failure cleanup, preservation of an existing
repair source, successful replacement and a required restart. These checks
run without elevation and complement the real MSI lifecycle checks.
An additional Windows check launches the application from a hidden, isolated
console and reads that console's screen buffer, so redirected stdout cannot
mask missing interactive version output. Linux package staging retains
executable status from the payload and grants execution to all installed
users; a helper with an unfamiliar name receives the same treatment.

The release workflow repeats native acceptance after Windows signing and
publishes only when all platform and installer jobs pass. Acceptance reports
and native installer logs are retained as workflow artifacts. Local packaging
logic checks run with `python scripts/test-installer-packaging.py`.
