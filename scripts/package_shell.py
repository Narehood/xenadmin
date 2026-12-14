#!/usr/bin/env python3
"""Build native installers from the existing self-contained portable packages."""

import argparse
import csv
import datetime as dt
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import uuid
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parent.parent
PRODUCT = "XCP-NG Center - Unofficial"
LEGACY_PRODUCT = "XCP-ng Center Shell"
PUBLISHER = "Qutzl LLC"
PACKAGE = "xcp-ng-center-shell"
INSTALL_ROOT = "/opt/" + PACKAGE
MARKER = "XcpNgCenter.Shell.installation.json"
UPGRADE_CODE = uuid.UUID("d2b92639-27a3-57bd-bcac-a41cdcd30462")
FIXTURE_UPGRADE_CODE = uuid.UUID("c2060c08-f09e-54da-8ee8-12f7cc05b670")
WIX_NAMESPACE = "http://schemas.microsoft.com/wix/2006/wi"
ET.register_namespace("", WIX_NAMESPACE)


def run(arguments, **kwargs):
    subprocess.run([str(value) for value in arguments], check=True, **kwargs)


def version_parts(version):
    if not re.fullmatch(r"\d{4}\.\d{1,2}\.\d{1,2}\.\d{1,5}", version):
        raise ValueError("Use the four-part release version, year.month.day.revision.")
    year, month, day, revision = map(int, version.split("."))
    date = dt.date(year, month, day)
    if not 0 <= revision <= 65534:
        raise ValueError("The release revision must be between 0 and 65534.")
    if version != f"{year}.{month}.{day}.{revision}":
        raise ValueError("Use a canonical release version without leading zeroes.")
    return date, revision


def msi_version(version):
    """Encode the date in two bytes and retain the complete 16-bit revision."""
    date, revision = version_parts(version)
    days = (date - dt.date(2000, 1, 1)).days
    if not 0 <= days <= 65535:
        raise ValueError("The release date is outside the MSI version mapping range.")
    return f"{days // 256}.{days % 256}.{revision}"


def marker(version, package_type):
    version_parts(version)
    if package_type not in ("msi", "deb", "rpm"):
        raise ValueError("Unknown native package type.")
    return json.dumps({"schemaVersion": 1, "packageType": package_type, "version": version}, indent=2) + "\n"


def published_version(payload, runtime_identifier):
    metadata = Path(payload) / "package-version.json"
    if not metadata.is_file() or metadata.stat().st_size > 4096:
        raise ValueError("Missing published package version metadata.")
    data = json.loads(metadata.read_text(encoding="utf-8-sig"))
    if data.get("runtimeIdentifier") != runtime_identifier:
        raise ValueError("The portable package has the wrong runtime identifier.")
    version = data.get("version", "")
    version_parts(version)
    return version


def payload_files(directory):
    directory = Path(directory).resolve()
    files = []
    seen = set()
    for path in sorted(directory.rglob("*")):
        if path.is_symlink():
            raise ValueError("Installer payloads cannot contain symbolic links.")
        if path.is_file():
            relative = path.relative_to(directory).as_posix()
            if relative.casefold() in seen or ":" in relative or "\\" in relative:
                raise ValueError("The payload contains ambiguous Windows file paths.")
            seen.add(relative.casefold())
            files.append((relative, path))
    if not files or len(files) > 50000:
        raise ValueError("The installer payload has an invalid file count.")
    if (directory / MARKER).exists():
        raise ValueError("Build installers from an unmarked portable payload.")
    return files


def extract_payload(archive, destination, windows):
    archive = Path(archive)
    destination = Path(destination).resolve()
    destination.mkdir(parents=True)
    if windows:
        with zipfile.ZipFile(archive) as package:
            for entry in package.infolist():
                name = entry.filename.replace("\\", "/")
                target = (destination / name).resolve()
                if ":" in name or not target.is_relative_to(destination):
                    raise ValueError("An archive entry escapes the payload directory.")
                if (entry.external_attr >> 16) & 0o170000 == 0o120000:
                    raise ValueError("Installer payload archives cannot contain symbolic links.")
            package.extractall(destination)
    else:
        with tarfile.open(archive, "r:gz") as package:
            if any(not (entry.isfile() or entry.isdir()) for entry in package):
                raise ValueError("Installer payload archives can contain only regular files and directories.")
            package.extractall(destination, filter="data")
    executable = "XcpNgCenter.Shell.exe" if windows else "XcpNgCenter.Shell"
    for name in (executable, "XcpNgCenter.Shell.dll", "LICENSE", "THIRD-PARTY-NOTICES.txt"):
        if not (destination / name).is_file():
            raise ValueError(f"Missing self-contained payload file {name}.")
    payload_files(destination)
    return destination


def wix(parent, tag, **attributes):
    return ET.SubElement(parent, f"{{{WIX_NAMESPACE}}}{tag}", {key: str(value) for key, value in attributes.items()})


def identifier(prefix, name):
    return prefix + hashlib.sha256(name.casefold().encode("utf-8")).hexdigest()[:32]


def create_msi_source(payload, version, output, fixture=False, legacy_fixture=False):
    """Keep component GUIDs stable by path; each release receives a new product code."""
    payload, output = Path(payload).resolve(), Path(output).resolve()
    output.mkdir(parents=True, exist_ok=True)
    family = FIXTURE_UPGRADE_CODE if fixture else UPGRADE_CODE
    product_code = str(uuid.uuid5(family, version)).upper()
    if legacy_fixture and not fixture:
        raise ValueError("Legacy branding is only available to isolated lifecycle fixtures.")
    product_name = (LEGACY_PRODUCT if legacy_fixture else PRODUCT) + (" Installer Tests" if fixture else "")
    icon_id = "ApplicationIcon" if legacy_fixture else "ApplicationIcon.exe"
    registry_key = r"Software\Qutzl\XcpNgCenter.Shell" + (".InstallerTests" if fixture else "")
    cache_name = "XcpNgCenter.Shell" + (".InstallerTests" if fixture else "")
    document = ET.Element(f"{{{WIX_NAMESPACE}}}Wix")
    product = wix(document, "Product", Id=product_code, Name=product_name, Language="1033",
                  Version=msi_version(version), Manufacturer=PUBLISHER, UpgradeCode=str(family).upper())
    wix(product, "Package", Id="*", InstallerVersion="500", Compressed="yes", InstallScope="perMachine")
    wix(product, "Media", Id="1", Cabinet="application.cab", EmbedCab="yes")
    wix(product, "Property", Id="ARPCOMMENTS", Value=f"{PRODUCT} {version}")
    wix(product, "Property", Id="XCPNGRELEASEVERSION", Value=version)
    wix(product, "Property", Id="ARPURLINFOABOUT", Value="https://github.com/Narehood/xenadmin")
    wix(product, "Property", Id="ARPPRODUCTICON", Value=icon_id)
    # Advertised shortcuts require a PE icon resource whose extension matches
    # their executable target. An ICO blob works in Apps but fails for shortcuts.
    icon_source = ROOT / "XcpNgCenter.Shell/Assets/Images/AppIcon.ico" if legacy_fixture else payload / "XcpNgCenter.Shell.exe"
    wix(product, "Icon", Id=icon_id, SourceFile=str(icon_source))
    search = wix(product, "Property", Id="INSTALLFOLDER", Secure="yes")
    wix(search, "RegistrySearch", Id="PreviousInstallDirectory", Root="HKLM", Key=registry_key,
        Name="InstallDirectory", Type="raw", Win64="yes")
    upgrade = wix(product, "Upgrade", Id=str(family).upper())
    wix(upgrade, "UpgradeVersion", Minimum="0.0.0", IncludeMinimum="yes", Maximum=msi_version(version),
        IncludeMaximum="no", Property="PREVIOUSVERSIONSINSTALLED")
    wix(upgrade, "UpgradeVersion", Minimum=msi_version(version), IncludeMinimum="no", OnlyDetect="yes",
        Property="NEWERVERSIONDETECTED")
    wix(product, "Property", Id="PREVIOUSVERSIONSINSTALLED", Secure="yes")
    wix(product, "Property", Id="NEWERVERSIONDETECTED", Secure="yes")
    wix(product, "Condition", Message=f"A newer version of {PRODUCT} is already installed.").text = "NOT NEWERVERSIONDETECTED"
    sequence = wix(product, "InstallExecuteSequence")
    wix(sequence, "RemoveExistingProducts", After="InstallInitialize")

    target = wix(product, "Directory", Id="TARGETDIR", Name="SourceDir")
    program_files = wix(target, "Directory", Id="ProgramFiles64Folder")
    app = wix(program_files, "Directory", Id="INSTALLFOLDER", Name=product_name)
    programs = wix(target, "Directory", Id="ProgramMenuFolder")
    menu = wix(programs, "Directory", Id="ApplicationMenuFolder", Name=product_name)
    cache_vendor = wix(program_files, "Directory", Id="CacheVendorFolder", Name="Qutzl")
    cache_app = wix(cache_vendor, "Directory", Id="CacheApplicationFolder", Name=cache_name)
    cache_parent = wix(cache_app, "Directory", Id="InstallerCacheFolder", Name="InstallerCache")
    cache_directory = wix(cache_parent, "Directory", Id="VersionCacheFolder", Name=version)
    feature = wix(product, "Feature", Id="Complete", Title=product_name, Level="1")
    directories = {"": app}

    def directory_for(relative):
        if relative not in directories:
            parent, _, name = relative.rpartition("/")
            directories[relative] = wix(directory_for(parent), "Directory", Id=identifier("D_", relative), Name=name)
        return directories[relative]

    files = payload_files(payload)
    marker_path = output / MARKER
    marker_path.write_text(marker(version, "msi"), encoding="utf-8")
    install_help = ROOT / "XcpNgCenter.Shell/packaging/INSTALLED.TXT"
    for relative, source in files + [(MARKER, marker_path)]:
        if relative == "INSTALL.TXT":
            source = install_help
        parent, _, name = relative.rpartition("/")
        component_id = identifier("C_", relative)
        component = wix(directory_for(parent), "Component", Id=component_id,
                        Guid=str(uuid.uuid5(family, "file:" + relative.casefold())).upper(), Win64="yes")
        file_id = identifier("F_", relative)
        file = wix(component, "File", Id=file_id, Source=str(source), Name=name, KeyPath="yes")
        if relative == "XcpNgCenter.Shell.exe":
            wix(file, "Shortcut", Id="ApplicationShortcut", Directory="ApplicationMenuFolder",
                Name=product_name, WorkingDirectory="INSTALLFOLDER", Icon=icon_id, IconIndex="0")
        wix(feature, "ComponentRef", Id=component_id)

    for relative, directory in list(directories.items()) + [("menu", menu)]:
        name = identifier("Cleanup_", relative)
        component = wix(directory, "Component", Id=name,
                        Guid=str(uuid.uuid5(family, "directory:" + relative.casefold())).upper(), Win64="yes")
        wix(component, "RemoveFolder", Id=identifier("Remove_", relative), On="uninstall")
        wix(component, "RegistryValue", Root="HKLM", Key=registry_key + r"\Directories", Name=name,
            Type="integer", Value="1", KeyPath="yes")
        wix(feature, "ComponentRef", Id=name)

    registry = wix(app, "Component", Id="ApplicationRegistration", Win64="yes",
                   Guid=str(uuid.uuid5(family, "registration")).upper())
    wix(registry, "RegistryValue", Root="HKLM", Key=registry_key, Name="InstallDirectory", Type="string",
        Value="[INSTALLFOLDER]", KeyPath="yes")
    wix(registry, "RegistryValue", Root="HKLM", Key=registry_key, Name="ReleaseVersion", Type="string", Value=version)
    wix(feature, "ComponentRef", Id="ApplicationRegistration")

    # The EXE retains its signed MSI in protected Program Files for repair. The
    # MSI owns removal of that version's cached source, including EXE installs.
    cache_component = wix(cache_directory, "Component", Id="InstallerSourceCleanup", Win64="yes",
                          Guid=str(uuid.uuid5(family, "cache:" + version)).upper())
    wix(cache_component, "RegistryValue", Root="HKLM", Key=registry_key + r"\InstallerSources", Name=version,
        Type="integer", Value="1", KeyPath="yes")
    # wixl 0.103 can author RemoveFolder but not RemoveFile. After compilation,
    # msibuild sets this row's FileName to installer.msi in the native MSI table.
    wix(cache_component, "RemoveFolder", Id="RemoveCachedInstaller", On="uninstall")
    wix(cache_component, "RemoveFolder", Id="RemoveVersionCacheFolder", On="uninstall")
    wix(feature, "ComponentRef", Id="InstallerSourceCleanup")
    for directory in (cache_parent, cache_app, cache_vendor):
        name = directory.attrib["Id"]
        component_id = "Cleanup" + name
        component = wix(directory, "Component", Id=component_id, Win64="yes",
                        Guid=str(uuid.uuid5(family, "cache-directory:" + name)).upper())
        wix(component, "RegistryValue", Root="HKLM", Key=registry_key + r"\Directories", Name=component_id,
            Type="integer", Value="1", KeyPath="yes")
        wix(component, "RemoveFolder", Id="Remove" + name, On="uninstall")
        wix(feature, "ComponentRef", Id=component_id)

    path = output / "installer.wxs"
    ET.indent(document, space="  ")
    ET.ElementTree(document).write(path, encoding="utf-8", xml_declaration=True)
    return path, product_code


def verify_cached_installer_removal(msi, expected_filename):
    export = subprocess.run(["msiinfo", "export", str(msi), "RemoveFile"], check=True,
                            capture_output=True, text=True, encoding="utf-8").stdout
    rows = list(csv.reader(io.StringIO(export), delimiter="\t"))
    if len(rows) < 3 or rows[0] != ["FileKey", "Component_", "FileName", "DirProperty", "InstallMode"]:
        raise RuntimeError("The MSI RemoveFile table has an unexpected schema.")
    rules = [row for row in rows[3:] if row and row[0] == "RemoveCachedInstaller"]
    expected = ["RemoveCachedInstaller", "InstallerSourceCleanup", expected_filename, "VersionCacheFolder", "2"]
    if rules != [expected]:
        raise RuntimeError("The MSI must contain exactly one correct cached-installer removal rule.")


def build_msi(payload, version, output_directory, fixture=False, legacy_fixture=False):
    output_directory = Path(output_directory).resolve()
    output_directory.mkdir(parents=True, exist_ok=True)
    name = ("fixture-" if fixture else "XcpNgCenter.Shell-win-x64-") + version + ".msi"
    destination = output_directory / name
    with tempfile.TemporaryDirectory(prefix="xcpng-msi-build-") as scratch:
        source, code = create_msi_source(payload, version, scratch, fixture, legacy_fixture)
        run(["wixl", "--arch", "x64", "--output", destination, source])
        verify_cached_installer_removal(destination, "")
        run(["msibuild", destination, "-q",
             "UPDATE `RemoveFile` SET `FileName` = 'installer.msi' WHERE `FileKey` = 'RemoveCachedInstaller'"])
        verify_cached_installer_removal(destination, "installer.msi")
    if not destination.is_file():
        raise RuntimeError("The MSI compiler did not create its output.")
    return destination, code


def nsis_string(value):
    value = str(value)
    if "\n" in value or "\r" in value:
        raise ValueError("NSIS values cannot contain newlines.")
    return value.replace("$", "$$").replace('"', '$\\"')


def create_exe_source(msi, version, destination):
    version_parts(version)
    if not Path(msi).is_file():
        raise ValueError("Build and sign the MSI before building its EXE wrapper.")
    # Only built-in NSIS pages/instructions are used. No unsigned plug-in DLLs
    # are extracted by the setup wizard on Smart App Control machines.
    source = f'''Unicode true
!include "MUI2.nsh"
Name "{PRODUCT}"
Caption "{PRODUCT} Setup"
OutFile "{nsis_string(destination)}"
InstallDir "$PROGRAMFILES64\\{PRODUCT}"
Var ExistingInstallDirectory
Var CacheDirectory
Var PreviousCache
Var CacheBackedUp
Var CacheCreated
RequestExecutionLevel admin
SetCompressor zlib
SetCompress off
Icon "{nsis_string(ROOT / 'XcpNgCenter.Shell/Assets/Images/AppIcon.ico')}"
!define MUI_ICON "{nsis_string(ROOT / 'XcpNgCenter.Shell/Assets/Images/AppIcon.ico')}"
!define MUI_BGCOLOR FFFFFF
!define MUI_TEXTCOLOR 20242E
!define MUI_INSTFILESPAGE_COLORS "20242E FFFFFF"
!define MUI_ABORTWARNING
SetFont "Segoe UI" 10
XPStyle on
ManifestDPIAware true
BrandingText "{PUBLISHER} | {version}"
VIProductVersion "{version}"
VIAddVersionKey /LANG=1033 "ProductName" "{PRODUCT} Setup"
VIAddVersionKey /LANG=1033 "CompanyName" "{PUBLISHER}"
VIAddVersionKey /LANG=1033 "FileDescription" "{PRODUCT} Setup"
VIAddVersionKey /LANG=1033 "FileVersion" "{version}"
VIAddVersionKey /LANG=1033 "ProductVersion" "{version}"
VIAddVersionKey /LANG=1033 "LegalCopyright" "XCP-ng contributors"
!define MUI_PAGE_HEADER_TEXT "License information"
!define MUI_PAGE_HEADER_SUBTEXT "Free software for managing XCP-ng environments."
!insertmacro MUI_PAGE_LICENSE "{nsis_string(ROOT / 'LICENSE')}"
!define MUI_PAGE_CUSTOMFUNCTION_PRE SelectInstallDirectory
!define MUI_DIRECTORYPAGE_TEXT_TOP "Close the application before continuing. Setup installs for all users. Saved connections and settings are kept."
!insertmacro MUI_PAGE_DIRECTORY
!define MUI_INSTFILESPAGE_FINISHHEADER_TEXT "Setup complete"
!define MUI_INSTFILESPAGE_FINISHHEADER_SUBTEXT "Open {PRODUCT} from the Start menu."
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
ShowInstDetails nevershow
AutoCloseWindow false

Function .onInit
  SetRegView 64
  SetShellVarContext all
  ReadRegStr $ExistingInstallDirectory HKLM "Software\\Qutzl\\XcpNgCenter.Shell" "InstallDirectory"
  StrCmp $ExistingInstallDirectory "" +2
  StrCpy $INSTDIR $ExistingInstallDirectory
FunctionEnd

Function SelectInstallDirectory
  StrCmp $ExistingInstallDirectory "" +2
  Abort
FunctionEnd

Section
  StrCpy $0 -1
  StrCpy $CacheBackedUp 0
  StrCpy $CacheCreated 0
  StrCpy $PreviousCache ""
  StrCpy $CacheDirectory "$PROGRAMFILES64\\Qutzl\\XcpNgCenter.Shell\\InstallerCache\\{version}"
  ClearErrors
  SetOutPath "$CacheDirectory"
  IfErrors failed
  IfFileExists "$CacheDirectory\\installer.msi" 0 stage
  GetTempFileName $PreviousCache "$CacheDirectory"
  IfErrors failed
  Delete "$PreviousCache"
  IfErrors failed
  Rename "$CacheDirectory\\installer.msi" "$PreviousCache"
  IfErrors failed
  StrCpy $CacheBackedUp 1
stage:
  StrCpy $CacheCreated 1
  ClearErrors
  File /oname=installer.msi "{nsis_string(Path(msi).resolve())}"
  IfErrors failed
  DetailPrint "Installing {PRODUCT}..."
  ClearErrors
  ExecWait '"$SYSDIR\\msiexec.exe" /i "$OUTDIR\\installer.msi" /qn /norestart INSTALLFOLDER="$INSTDIR"' $0
  IfErrors failed
  StrCmp $0 0 finished
  StrCmp $0 3010 reboot
  StrCmp $0 1641 reboot
failed:
  StrCmp $CacheCreated 1 0 restore_cache
  Delete "$CacheDirectory\\installer.msi"
restore_cache:
  StrCmp $CacheBackedUp 1 0 cleanup_temporary
  ClearErrors
  Rename "$PreviousCache" "$CacheDirectory\\installer.msi"
  IfErrors restore_failed
  StrCpy $PreviousCache ""
cleanup_temporary:
  StrCmp $PreviousCache "" cleanup_directory
  Delete "$PreviousCache"
cleanup_directory:
  SetOutPath "$EXEDIR"
  RMDir "$CacheDirectory"
  MessageBox MB_ICONSTOP "Windows Installer could not complete setup (exit $0). Check the Windows Installer event log for details." /SD IDOK
  SetErrorLevel 1
  Abort
restore_failed:
  MessageBox MB_ICONSTOP "Setup failed and could not restore the previous repair source. It is retained at $PreviousCache." /SD IDOK
  SetErrorLevel 1
  Abort
reboot:
  SetRebootFlag true
  SetErrorLevel 3010
  Goto finished
finished:
  StrCmp $CacheBackedUp 1 0 complete
  Delete "$PreviousCache"
complete:
SectionEnd
'''
    return source


def build_exe(msi, version, output_directory, compiler=None):
    output_directory = Path(output_directory).resolve()
    output_directory.mkdir(parents=True, exist_ok=True)
    destination = output_directory / f"XcpNgCenter.Shell-Setup-win-x64-{version}.exe"
    with tempfile.TemporaryDirectory(prefix="xcpng-exe-build-") as scratch:
        script = Path(scratch) / "setup.nsi"
        script.write_text(create_exe_source(msi, version, destination), encoding="utf-8")
        executable = compiler or os.environ.get("NSIS_COMPILER", "makensis")
        expanded = subprocess.run([executable, "-PPO", str(script)], check=True, capture_output=True,
                                  text=True, encoding="utf-8", errors="replace").stdout
        if re.search(r"(?m)^\s*[A-Za-z][A-Za-z0-9_.-]*::[A-Za-z]", expanded):
            raise RuntimeError("Setup must not extract or execute unsigned runtime plug-in DLLs.")
        run([executable, "-V3", script])
    if not destination.is_file():
        raise RuntimeError("The EXE compiler did not create its output.")
    return destination


def stage_linux(payload, stage, version, kind):
    app = stage / INSTALL_ROOT.lstrip("/")
    shutil.copytree(payload, app)
    for path in app.rglob("*"):
        if path.is_file():
            # Install for every user, including helpers whose publish mode is 0744.
            path.chmod(0o755 if path.stat().st_mode & 0o111 else 0o644)
        elif path.is_dir():
            path.chmod(0o755)
    (app / MARKER).write_text(marker(version, kind), encoding="utf-8")
    shutil.copyfile(ROOT / "XcpNgCenter.Shell/packaging/INSTALLED.TXT", app / "INSTALL.TXT")
    applications = stage / "usr/share/applications"
    applications.mkdir(parents=True)
    shutil.copyfile(ROOT / "XcpNgCenter.Shell/packaging/xcp-ng-center-shell.desktop", applications / f"{PACKAGE}.desktop")
    icons = stage / "usr/share/pixmaps"
    icons.mkdir(parents=True)
    shutil.copyfile(ROOT / "XcpNgCenter.Shell/Assets/Images/xcp-ng-logo.png", icons / f"{PACKAGE}.png")
    docs = stage / "usr/share/doc" / PACKAGE
    docs.mkdir(parents=True)
    shutil.copyfile(ROOT / "LICENSE", docs / "copyright")
    shutil.copyfile(ROOT / "THIRD-PARTY-NOTICES.txt", docs / "THIRD-PARTY-NOTICES.txt")
    commands = stage / "usr/bin"
    commands.mkdir(parents=True)
    launcher = commands / PACKAGE
    launcher.write_text(f'#!/bin/sh\nexec {INSTALL_ROOT}/XcpNgCenter.Shell "$@"\n', encoding="utf-8")
    launcher.chmod(0o755)


def deb_control(version, size):
    version_parts(version)
    return f'''Package: {PACKAGE}
Version: {version}
Architecture: amd64
Maintainer: {PUBLISHER} <support@qutzl.net>
Section: admin
Priority: optional
Installed-Size: {size}
Depends: libc6 (>= 2.34), libgcc-s1, libstdc++6, zlib1g, libgssapi-krb5-2, libssl3 | libssl3t64, libicu72 | libicu74 | libicu76 | libicu78 | libicu70, libx11-6, libxext6, libxrender1, libxi6, libxrandr2, libxcursor1, libice6, libsm6, libfontconfig1, libgl1
Homepage: https://github.com/Narehood/xenadmin
Description: XCP-ng Center desktop client
 Unofficial desktop client for managing XCP-ng hosts, pools and virtual machines.
 Includes its .NET runtime. Saved connections and credentials remain in the user profile.
'''


def rpm_spec(version):
    version_parts(version)
    return f'''Name: {PACKAGE}
Version: {version}
Release: 1
Summary: XCP-ng Center desktop client
License: BSD-2-Clause
URL: https://github.com/Narehood/xenadmin
BuildArch: x86_64
Requires: glibc >= 2.34
Requires: libgcc, libstdc++, zlib, krb5-libs, openssl-libs, libicu, libX11, libXext, libXrender, libXi, libXrandr, libXcursor, libICE, libSM, fontconfig, mesa-libGL
AutoReqProv: no
%global debug_package %{{nil}}
%global __os_install_post %{{nil}}

%description
Unofficial desktop client for managing XCP-ng hosts, pools and virtual machines.
Includes its .NET runtime. User settings and credentials are kept during upgrades and removal.

%prep
%build
%install
mkdir -p "%{{buildroot}}"
cp -a "%{{payloadroot}}/." "%{{buildroot}}/"

%files
%defattr(-,root,root,-)
{INSTALL_ROOT}
/usr/bin/{PACKAGE}
/usr/share/applications/{PACKAGE}.desktop
/usr/share/pixmaps/{PACKAGE}.png
%doc /usr/share/doc/{PACKAGE}
'''


def build_linux(payload, version, output_directory, kinds=("deb", "rpm")):
    output_directory = Path(output_directory).resolve()
    output_directory.mkdir(parents=True, exist_ok=True)
    outputs = []
    with tempfile.TemporaryDirectory(prefix="xcpng-linux-packages-") as scratch:
        scratch = Path(scratch)
        for kind in kinds:
            stage = scratch / kind
            stage_linux(payload, stage, version, kind)
            if kind == "deb":
                control = stage / "DEBIAN"
                control.mkdir()
                size = sum(path.stat().st_size for path in stage.rglob("*") if path.is_file()) // 1024 + 1
                (control / "control").write_text(deb_control(version, size), encoding="utf-8")
                destination = output_directory / f"{PACKAGE}_{version}_amd64.deb"
                run(["dpkg-deb", "--root-owner-group", "--build", stage, destination])
                outputs.append(destination)
            else:
                top = scratch / "rpmbuild"
                top.mkdir()
                spec = top / "application.spec"
                spec.write_text(rpm_spec(version), encoding="utf-8")
                run(["rpmbuild", "-bb", "--define", f"_topdir {top}", "--define", f"payloadroot {stage}",
                     "--define", "_build_id_links none", spec])
                packages = list((top / "RPMS").rglob("*.rpm"))
                if len(packages) != 1:
                    raise RuntimeError("Expected exactly one RPM output.")
                destination = output_directory / packages[0].name
                shutil.copyfile(packages[0], destination)
                outputs.append(destination)
    return outputs


def build_fixtures(directory):
    with tempfile.TemporaryDirectory(prefix="xcpng-installer-fixtures-") as scratch:
        payload = Path(scratch)
        for name in ("XcpNgCenter.Shell.exe", "XcpNgCenter.Shell.dll", "LICENSE", "THIRD-PARTY-NOTICES.txt", "INSTALL.TXT"):
            (payload / name).write_text("Installer lifecycle fixture\n", encoding="utf-8")
        for version, contents in (("2026.1.1.0", "old"), ("2026.1.2.0", "new")):
            (payload / "installer-lifecycle-fixture.txt").write_text(contents, encoding="utf-8")
            old_file = payload / "installer-obsolete-fixture.txt"
            if contents == "old":
                old_file.write_text("must disappear during upgrade", encoding="utf-8")
            else:
                old_file.unlink()
            build_msi(payload, version, directory, fixture=True, legacy_fixture=contents == "old")


def build_native(args):
    if not args.windows_archive or not args.linux_archive:
        raise ValueError("Both portable platform archives are required.")
    outputs = []
    with tempfile.TemporaryDirectory(prefix="xcpng-all-installers-") as scratch:
        payload = extract_payload(args.windows_archive, Path(scratch) / "windows", True)
        version = published_version(payload, "win-x64")
        if args.version and version != args.version:
            raise ValueError("Windows package version differs from the release version.")
        msi, code = build_msi(payload, version, args.output_directory)
        outputs.append(msi)
        payload = extract_payload(args.linux_archive, Path(scratch) / "linux", False)
        linux_version = published_version(payload, "linux-x64")
        if args.version and linux_version != args.version:
            raise ValueError("Linux package version differs from the release version.")
        outputs.extend(build_linux(payload, linux_version, args.output_directory))
    if args.fixtures_directory:
        build_fixtures(args.fixtures_directory)
    report = {"windowsVersion": version, "linuxVersion": linux_version, "windowsProductCode": code,
              "windowsMsiVersion": msi_version(version), "packages": []}
    for path in outputs:
        with path.open("rb") as source:
            digest = hashlib.file_digest(source, "sha256").hexdigest()
        Path(str(path) + ".sha256").write_text(f"{digest}  {path.name}\n", encoding="utf-8")
        report["packages"].append({"file": path.name, "sha256": digest})
    args.output_directory.mkdir(parents=True, exist_ok=True)
    (args.output_directory / "installer-build.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", choices=("windows-msi", "windows-exe", "linux", "fixtures", "native-packages"))
    parser.add_argument("--version")
    parser.add_argument("--archive", type=Path)
    parser.add_argument("--msi", type=Path)
    parser.add_argument("--windows-archive", type=Path)
    parser.add_argument("--linux-archive", type=Path)
    parser.add_argument("--fixtures-directory", type=Path)
    parser.add_argument("--nsis-compiler")
    parser.add_argument("--output-directory", required=True, type=Path)
    args = parser.parse_args()
    if args.kind == "native-packages":
        build_native(args)
        return
    if args.kind == "fixtures":
        build_fixtures(args.output_directory)
        return
    if not args.version:
        parser.error("--version is required for individual package builds")
    version_parts(args.version)
    if args.kind == "windows-exe":
        if not args.msi:
            parser.error("--msi is required for the EXE wrapper")
        print(build_exe(args.msi, args.version, args.output_directory, args.nsis_compiler))
        return
    if not args.archive:
        parser.error("--archive is required")
    with tempfile.TemporaryDirectory(prefix="xcpng-installer-payload-") as scratch:
        payload = extract_payload(args.archive, Path(scratch) / "payload", args.kind != "linux")
        if args.kind == "windows-msi":
            print(build_msi(payload, args.version, args.output_directory)[0])
        elif args.kind == "linux":
            for package in build_linux(payload, args.version, args.output_directory):
                print(package)


if __name__ == "__main__":
    main()
