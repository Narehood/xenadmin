#!/usr/bin/env python3
"""Exercise install, upgrade, reinstall, desktop startup and removal on native Linux."""

import argparse
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

import package_shell as packaging


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--format", required=True, choices=("deb", "rpm"))
    parser.add_argument("--package-directory", required=True, type=Path)
    parser.add_argument("--archive", required=True, type=Path)
    parser.add_argument("--evidence-directory", required=True, type=Path)
    args = parser.parse_args()
    evidence = args.evidence_directory.resolve()
    evidence.mkdir(parents=True, exist_ok=True)
    candidates = list(args.package_directory.glob("*." + args.format))
    if len(candidates) != 1:
        raise ValueError("Expected exactly one candidate Linux package.")
    candidate = candidates[0].resolve()
    report = {"format": args.format, "passed": False, "checks": []}
    sudo = [] if os.geteuid() == 0 else ["sudo", "--non-interactive"]
    package = packaging.PACKAGE
    managed = Path(packaging.INSTALL_ROOT)
    owns_install = False
    saved = None

    def execute(command, label, elevated=False):
        with (evidence / (label + ".log")).open("w", encoding="utf-8") as log:
            subprocess.run((sudo if elevated else []) + [str(arg) for arg in command],
                           stdout=log, stderr=subprocess.STDOUT, check=True, timeout=300)
        report["checks"].append(label)

    def require(condition, message):
        if not condition:
            raise RuntimeError(message)

    installed = subprocess.run(["dpkg-query", "-W", "-f=${Status}", package] if args.format == "deb" else ["rpm", "-q", package],
                               capture_output=True, text=True)
    require(installed.returncode != 0 or args.format == "deb" and "install ok installed" not in installed.stdout,
            "Acceptance must not replace an existing application installation.")
    require(not managed.exists(), "Acceptance must not replace an existing unmanaged application directory.")
    try:
        with tempfile.TemporaryDirectory(prefix="xcpng-linux-installer-test-") as scratch:
            scratch = Path(scratch)
            payload = packaging.extract_payload(args.archive, scratch / "payload", False)
            version = packaging.published_version(payload, "linux-x64")
            date, revision = packaging.version_parts(version)
            previous = f"{date.year}.{date.month}.{date.day}.{revision - 1}" if revision else (
                (date - dt.timedelta(days=1)).strftime("%Y.%-m.%-d") + ".65534")
            (payload / "installer-obsolete-fixture.txt").write_text("must disappear during upgrade", encoding="utf-8")
            old = packaging.build_linux(payload, previous, scratch / "old", kinds=(args.format,))[0]
            profile = Path(os.environ.get("XDG_CONFIG_HOME") or Path.home() / ".config") / "XCP-ng/XCP-ng Center Shell"
            profile.mkdir(parents=True, exist_ok=True)
            with tempfile.NamedTemporaryFile(mode="w", dir=profile, prefix="installer-preserve-", suffix=".json",
                                             encoding="utf-8", delete=False) as probe:
                saved = Path(probe.name)
                probe.write('{"saved":"keep"}')

            def install(path, label, reinstall=False):
                if args.format == "deb":
                    command = ["apt-get", "install", "--yes"] + (["--reinstall"] if reinstall else []) + [path]
                else:
                    command = ["dnf", "reinstall" if reinstall else "install", "--assumeyes", path]
                execute(command, label, elevated=True)

            owns_install = True
            install(old, "install-old")
            require((managed / "installer-obsolete-fixture.txt").is_file(), "The old package did not install its fixture file.")
            install(candidate, "upgrade")
            require(not (managed / "installer-obsolete-fixture.txt").exists(), "Upgrade retained an obsolete package-owned file.")
            metadata = json.loads((managed / packaging.MARKER).read_text())
            require(metadata["version"] == version and metadata["packageType"] == args.format, "Installed metadata differs from the candidate package.")
            require(Path("/usr/share/applications/" + package + ".desktop").is_file(), "The desktop menu entry is missing.")
            executable = managed / "XcpNgCenter.Shell"
            expected_hash = hashlib.sha256(executable.read_bytes()).hexdigest()
            command_version = subprocess.run([package, "--version"], capture_output=True, text=True, timeout=30, check=True)
            require(command_version.stdout.strip() == version, "The PATH launcher reports the wrong version.")
            execute(["xvfb-run", "-a", sys.executable, packaging.ROOT / "scripts/verify-shell-package.py",
                     "--installed-directory", managed, "--expected-version", version, "--rid", "linux-x64",
                     "--evidence-directory", evidence / "desktop", "--desktop", "--window-manager"], "desktop")
            execute(["unlink", executable], "remove-owned-file", elevated=True)
            install(candidate, "reinstall", reinstall=True)
            require(hashlib.sha256(executable.read_bytes()).hexdigest() == expected_hash, "Reinstall did not restore the executable.")
            remove = ["apt-get", "remove", "--yes", package] if args.format == "deb" else ["dnf", "remove", "--assumeyes", package]
            execute(remove, "uninstall", elevated=True)
            owns_install = False
            require(not executable.exists() and not Path("/usr/bin/" + package).exists(), "Uninstall retained application files.")
            require(not Path("/usr/share/applications/" + package + ".desktop").exists(), "Uninstall retained its desktop entry.")
            require(saved.read_text() == '{"saved":"keep"}', "Package operations changed user settings.")
            report["version"] = version
            report["passed"] = True
    except Exception as error:
        report["error"] = str(error)
        raise
    finally:
        if owns_install:
            try:
                execute(["apt-get", "remove", "--yes", package] if args.format == "deb" else ["dnf", "remove", "--assumeyes", package],
                        "cleanup", elevated=True)
            except Exception as error:
                report["cleanupError"] = str(error)
        if saved and saved.exists():
            saved.unlink()
        (evidence / "installer-acceptance.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
