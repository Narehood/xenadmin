#!/usr/bin/env python3
"""Run generated NSIS cache handling in a user-owned sandbox with simulated MSI results."""

import argparse
import json
import os
from pathlib import Path
import subprocess

import package_shell as packaging


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--nsis-compiler", required=True)
    parser.add_argument("--evidence-directory", required=True, type=Path)
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("Run NSIS runtime checks on Windows.")
    evidence = args.evidence_directory.resolve()
    evidence.mkdir(parents=True, exist_ok=False)
    report = {"passed": False, "checks": []}
    try:
        cases = [("failed-empty", False, 1603, False), ("failed-new", False, 1603, True),
                 ("failed-existing", True, 1603, True), ("successful-new", False, 0, True),
                 ("successful-existing", True, 0, True), ("reboot-existing", True, 3010, True)]
        for name, existing, exit_code, keep_unowned in cases:
            case = evidence / name
            case.mkdir()
            cache = case / "cache"
            cache.mkdir()
            if existing:
                (cache / "installer.msi").write_bytes(b"previous repair source")
            unowned = cache / "unowned.txt"
            if keep_unowned:
                unowned.write_bytes(b"keep this file")
            msi = case / "source.msi"
            msi.write_bytes(b"new embedded repair source")
            setup = case / "setup.exe"
            source = packaging.create_exe_source(msi, "2026.12.14.1", setup)
            source = source.replace("RequestExecutionLevel admin", "RequestExecutionLevel user")
            location = '"$PROGRAMFILES64\\Qutzl\\XcpNgCenter.Shell\\InstallerCache\\2026.12.14.1"'
            if source.count(location) != 1:
                raise RuntimeError("The sandbox must replace exactly one protected cache directory.")
            source = source.replace(location, '"' + packaging.nsis_string(cache) + '"')
            instructions = source.splitlines()
            launches = [index for index, line in enumerate(instructions) if line.strip().startswith("ExecWait ")]
            if len(launches) != 1:
                raise RuntimeError("The sandbox must replace exactly one MSI launch.")
            instructions[launches[0]] = "  StrCpy $0 " + str(exit_code)
            script = case / "setup.nsi"
            script.write_text("\n".join(instructions) + "\n", encoding="utf-8")
            with (case / "compile.log").open("w", encoding="utf-8") as log:
                subprocess.run([args.nsis_compiler, "-V2", str(script)], check=True, stdout=log, stderr=subprocess.STDOUT)
            result = subprocess.run([str(setup), "/S"], timeout=30)
            expected_exit = exit_code if exit_code in (0, 3010) else 1
            if result.returncode != expected_exit:
                raise RuntimeError(f"{name} returned {result.returncode}, expected {expected_exit}.")
            cached = cache / "installer.msi"
            if exit_code == 1603 and not existing:
                if cached.exists():
                    raise RuntimeError("Failed setup retained its newly staged MSI.")
            else:
                expected = b"previous repair source" if exit_code == 1603 else msi.read_bytes()
                if cached.read_bytes() != expected:
                    raise RuntimeError("Setup did not preserve the correct repair source.")
            if (keep_unowned and unowned.read_bytes() != b"keep this file") or list(cache.glob("*.tmp")):
                raise RuntimeError("Setup changed an unowned file or retained a temporary backup.")
            if not keep_unowned and exit_code == 1603 and cache.exists():
                raise RuntimeError("Failed setup retained its empty version cache directory.")
            report["checks"].append({"case": name, "exitCode": result.returncode})
        report["passed"] = True
    except Exception as error:
        report["error"] = str(error)
        raise
    finally:
        (evidence / "setup-cache.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
