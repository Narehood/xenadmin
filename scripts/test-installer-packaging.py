#!/usr/bin/env python3
"""Regression checks for package identities, version ordering, and payload ownership."""

import io
import importlib.util
import json
import os
from pathlib import Path
import tempfile
import tarfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
import zipfile

import package_shell as packaging

verifier_spec = importlib.util.spec_from_file_location("shell_package_verifier", Path(__file__).with_name("verify-shell-package.py"))
verifier = importlib.util.module_from_spec(verifier_spec)
verifier_spec.loader.exec_module(verifier)


NS = {"w": packaging.WIX_NAMESPACE}


class InstallerPackagingTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="xcpng-packaging-unit-")
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.payload = self.root / "payload"
        self.payload.mkdir()
        for name in ("XcpNgCenter.Shell.exe", "XcpNgCenter.Shell.dll", "LICENSE", "THIRD-PARTY-NOTICES.txt", "INSTALL.TXT"):
            (self.payload / name).write_text(name, encoding="utf-8")
        (self.payload / "en").mkdir()
        (self.payload / "en/resources.dll").write_bytes(b"localized assembly")

    def source(self, version="2026.12.14.1", fixture=False):
        source, code = packaging.create_msi_source(self.payload, version, self.root / ("source-" + version), fixture)
        return ET.parse(source), code

    def test_msi_versions_preserve_date_and_entire_revision_order(self):
        versions = ("2025.12.31.65534", "2026.1.1.0", "2026.2.28.65534", "2026.3.1.0",
                    "2028.2.28.65534", "2028.2.29.0", "2028.2.29.65534", "2028.3.1.0")
        mapped = [tuple(map(int, packaging.msi_version(version).split("."))) for version in versions]
        self.assertEqual(mapped, sorted(mapped))
        self.assertEqual(len(mapped), len(set(mapped)))
        for major, minor, revision in mapped:
            self.assertLessEqual(major, 255)
            self.assertLessEqual(minor, 255)
            self.assertLessEqual(revision, 65534)

    def test_invalid_release_versions_are_rejected(self):
        for version in ("2026.12.14", "2026.12.14.-1", "2026.12.14.65535", "2026.02.14.1",
                        "2026.2.30.1", "2026.12.14.1 /bad", "2026.12.14.1\n"):
            with self.subTest(version=version), self.assertRaises(ValueError):
                packaging.msi_version(version)

    def test_product_codes_change_and_file_components_remain_stable(self):
        old, old_code = self.source("2026.12.14.1")
        new, new_code = self.source("2026.12.15.1")
        self.assertNotEqual(old_code, new_code)
        old_components = {node.attrib["Id"]: node.attrib["Guid"] for node in old.findall(".//w:Component", NS)}
        new_components = {node.attrib["Id"]: node.attrib["Guid"] for node in new.findall(".//w:Component", NS)}
        for name in ("XcpNgCenter.Shell.exe", "en/resources.dll"):
            component = packaging.identifier("C_", name)
            self.assertEqual(old_components[component], new_components[component])
        self.assertEqual(self.source("2026.12.14.1")[1], old_code)

    def test_fixtures_cannot_upgrade_regular_installs(self):
        regular, _ = self.source()
        fixture, _ = self.source(fixture=True)
        product = regular.find("w:Product", NS)
        test_product = fixture.find("w:Product", NS)
        self.assertNotEqual(product.attrib["UpgradeCode"], test_product.attrib["UpgradeCode"])
        fixture_registration = fixture.findall(".//w:RegistryValue", NS)
        self.assertTrue(all(".InstallerTests" in value.attrib["Key"] for value in fixture_registration))

    def test_all_windows_payload_files_are_tracked(self):
        tree, _ = self.source()
        files = tree.findall(".//w:File", NS)
        self.assertEqual(len(packaging.payload_files(self.payload)) + 1, len(files))
        self.assertIn(packaging.MARKER, {node.attrib["Name"] for node in files})
        for component in tree.findall(".//w:Component", NS):
            self.assertEqual("yes", component.attrib["Win64"])
        references = {node.attrib["Id"] for node in tree.findall(".//w:ComponentRef", NS)}
        self.assertEqual(references, {node.attrib["Id"] for node in tree.findall(".//w:Component", NS)})

    def test_shortcuts_and_repair_cache_belong_to_the_msi(self):
        tree, _ = self.source()
        shortcut = tree.find(".//w:Shortcut", NS)
        self.assertEqual("ApplicationMenuFolder", shortcut.attrib["Directory"])
        self.assertEqual("ApplicationIcon.exe", shortcut.attrib["Icon"])
        self.assertEqual("0", shortcut.attrib["IconIndex"])
        icon = tree.find(".//w:Icon", NS)
        self.assertEqual("ApplicationIcon.exe", icon.attrib["Id"])
        self.assertEqual(packaging.ROOT / "XcpNgCenter.Shell/Assets/Images/AppIcon.ico", Path(icon.attrib["SourceFile"]))
        cached_source = tree.find(".//w:RemoveFolder[@Id='RemoveCachedInstaller']", NS)
        self.assertEqual("uninstall", cached_source.attrib["On"])
        self.assertIsNone(tree.find(".//w:Directory[@Id='AppDataFolder']", NS))
        self.assertIsNone(tree.find(".//w:Directory[@Id='LocalAppDataFolder']", NS))

    def test_renamed_fixture_keeps_upgrade_and_install_directory_identity(self):
        source, _ = packaging.create_msi_source(self.payload, "2026.1.1.0", self.root / "legacy", True, True)
        old = ET.parse(source)
        new, _ = self.source("2026.1.2.0", fixture=True)
        previous = old.find("w:Product", NS)
        updated = new.find("w:Product", NS)
        self.assertNotEqual(previous.attrib["Name"], updated.attrib["Name"])
        self.assertIn("XCP-NG Center - Unofficial", updated.attrib["Name"])
        self.assertEqual(previous.attrib["UpgradeCode"], updated.attrib["UpgradeCode"])
        self.assertEqual(old.find(".//w:RegistrySearch", NS).attrib, new.find(".//w:RegistrySearch", NS).attrib)

    def test_payload_metadata_requires_matching_platform_and_canonical_version(self):
        path = self.payload / "package-version.json"
        path.write_text(json.dumps({"version": "2026.12.14.1", "runtimeIdentifier": "win-x64"}))
        self.assertEqual("2026.12.14.1", packaging.published_version(self.payload, "win-x64"))
        with self.assertRaisesRegex(ValueError, "runtime identifier"):
            packaging.published_version(self.payload, "linux-x64")
        path.write_text(json.dumps({"version": "2026.012.14.1", "runtimeIdentifier": "win-x64"}))
        with self.assertRaises(ValueError):
            packaging.published_version(self.payload, "win-x64")

    def test_msi_upgrade_is_transactional_and_blocks_downgrades(self):
        tree, _ = self.source()
        remove = tree.find(".//w:RemoveExistingProducts", NS)
        self.assertEqual("InstallInitialize", remove.attrib["After"])
        self.assertEqual("NOT NEWERVERSIONDETECTED", tree.find(".//w:Condition", NS).text)
        detect = tree.find(".//w:UpgradeVersion[@Property='NEWERVERSIONDETECTED']", NS)
        self.assertEqual("yes", detect.attrib["OnlyDetect"])

    def test_msi_cache_rule_must_exist_once_before_and_after_patching(self):
        header = "FileKey\tComponent_\tFileName\tDirProperty\tInstallMode\ns72\ts72\tL255\ts72\ti2\nRemoveFile\tFileKey\n"
        original = "RemoveCachedInstaller\tInstallerSourceCleanup\t\tVersionCacheFolder\t2\n"
        patched = original.replace("\t\tVersionCacheFolder", "\tinstaller.msi\tVersionCacheFolder")
        cases = [(original, "", True), (patched, "installer.msi", True),
                 ("", "", False), (patched + patched, "installer.msi", False),
                 (original, "installer.msi", False),
                 (patched.replace("VersionCacheFolder", "INSTALLFOLDER"), "installer.msi", False),
                 (patched.replace("\t2\n", "\t1\n"), "installer.msi", False)]
        for rows, expected, valid in cases:
            with self.subTest(rows=rows, expected=expected), patch.object(packaging.subprocess, "run") as command:
                command.return_value.stdout = header + rows
                if valid:
                    packaging.verify_cached_installer_removal("fixture.msi", expected)
                else:
                    with self.assertRaises(RuntimeError):
                        packaging.verify_cached_installer_removal("fixture.msi", expected)

    @unittest.skipIf(os.name == "nt", "POSIX executable bits require a native Linux filesystem.")
    def test_linux_staging_preserves_new_helper_execute_bits(self):
        helper = self.payload / "new-native-helper"
        helper.write_bytes(b"helper")
        helper.chmod(0o744)
        data = self.payload / "plain-data"
        data.write_bytes(b"data")
        data.chmod(0o664)
        stage = self.root / "helper-stage"
        packaging.stage_linux(self.payload, stage, "2026.12.14.1", "deb")
        app = stage / packaging.INSTALL_ROOT.lstrip("/")
        self.assertEqual(0o755, (app / helper.name).stat().st_mode & 0o777)
        self.assertEqual(0o644, (app / data.name).stat().st_mode & 0o777)

    def test_exe_wraps_msi_and_preserves_windows_installer_exit_codes(self):
        msi = self.root / "example.msi"
        msi.write_bytes(b"signed MSI payload")
        script = packaging.create_exe_source(msi, "2026.12.14.1", self.root / "setup.exe")
        self.assertIn('ExecWait \'"$SYSDIR\\msiexec.exe" /i "$OUTDIR\\installer.msi"', script)
        self.assertIn("RequestExecutionLevel admin", script)
        self.assertIn("InstallerCache\\2026.12.14.1", script)
        self.assertIn("StrCmp $0 3010 reboot", script)
        self.assertNotIn("WriteUninstaller", script)
        self.assertNotIn("System::", script)
        self.assertNotIn("nsDialogs::", script)

    def test_nsis_literals_cannot_inject_commands(self):
        self.assertEqual('a$$b$\\"c', packaging.nsis_string('a$b"c'))
        with self.assertRaises(ValueError):
            packaging.nsis_string("file\nExec bad")

    def test_windows_smoke_requires_splash_handoff_and_allows_auxiliary_windows(self):
        main = "XCP-NG Center - Unofficial"
        splash = main + " - Starting"
        self.assertIsNone(verifier.main_window_after_splash({10: splash}))
        self.assertIsNone(verifier.main_window_after_splash({10: main, 11: splash}))
        self.assertEqual(10, verifier.main_window_after_splash({10: main, 11: "Auxiliary window", 12: ""}))
        self.assertIsNone(verifier.main_window_after_splash({11: "Auxiliary window"}))

    def test_installer_rejects_plugin_calls_after_expanding_ui_macros(self):
        msi = self.root / "payload.msi"
        msi.write_bytes(b"MSI fixture")
        with patch.object(packaging.subprocess, "run") as compiler:
            compiler.return_value.stdout = "Unicode true\n  nsDialogs::Create 1018\n"
            with self.assertRaisesRegex(RuntimeError, "unsigned runtime"):
                packaging.build_exe(msi, "2026.12.14.1", self.root / "output", "compiler.exe")

    def test_managed_markers_are_not_accepted_as_portable_payloads(self):
        (self.payload / packaging.MARKER).write_text(packaging.marker("2026.12.14.1", "msi"), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "unmarked"):
            packaging.payload_files(self.payload)

    def test_zip_traversal_is_rejected_before_extracting(self):
        archive = self.root / "bad.zip"
        with zipfile.ZipFile(archive, "w") as package:
            package.writestr("../escape.txt", "escape")
        with self.assertRaisesRegex(ValueError, "escapes"):
            packaging.extract_payload(archive, self.root / "expanded", True)
        self.assertFalse((self.root / "escape.txt").exists())

    def test_tar_links_are_rejected_before_extracting(self):
        archive = self.root / "bad.tar.gz"
        with tarfile.open(archive, "w:gz") as package:
            link = tarfile.TarInfo("linked-file")
            link.type = tarfile.SYMTYPE
            link.linkname = "../escape.txt"
            package.addfile(link)
        with self.assertRaisesRegex(ValueError, "regular files"):
            packaging.extract_payload(archive, self.root / "expanded", False)

    def test_linux_stages_keep_settings_out_of_the_package(self):
        for kind in ("deb", "rpm"):
            with self.subTest(kind=kind):
                stage = self.root / kind
                packaging.stage_linux(self.payload, stage, "2026.12.14.1", kind)
                app = stage / packaging.INSTALL_ROOT.lstrip("/")
                self.assertEqual(kind, json.loads((app / packaging.MARKER).read_text())["packageType"])
                self.assertEqual((self.payload / "XcpNgCenter.Shell.dll").read_bytes(), (app / "XcpNgCenter.Shell.dll").read_bytes())
                self.assertTrue((stage / "usr/share/applications/xcp-ng-center-shell.desktop").is_file())
                self.assertTrue((stage / "usr/bin/xcp-ng-center-shell").is_file())
                self.assertFalse((stage / "home").exists())
                self.assertFalse((stage / "etc").exists())


if __name__ == "__main__":
    unittest.main()
