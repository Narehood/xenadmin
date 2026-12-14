"""Verify a trusted, locally built shell archive and run its native executable.

Python 3.12+; Linux desktop checks additionally require Xvfb and xdotool.
This executes the package: do not pass an untrusted downloaded archive.
"""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def recorded_notice_identities(text):
    # Parse recorded headings followed by notice references, rather than finding
    # package/version prefixes or unrelated version strings in the license text.
    packages = {(name.casefold(), version.casefold()) for name, version in re.findall(
        r"(?m)^([A-Za-z0-9_.-]+)/([^\s/]+)\n[^\n]*\nNotice \d+: ", text)}
    runtimes = {(version, filename) for version, filename in re.findall(
        r"(?m)^Bundled \.NET runtime ([^\s:]+): (LICENSE\.TXT|THIRD-PARTY-NOTICES\.TXT)\nNotice \d+\b", text)}
    return packages, runtimes


def stop_process(process):
    if process.poll() is None:
        process.terminate()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=10)


def wait_window_manager(manager, environment, evidence):
    # Avalonia caches existing X11 atoms during startup. Wait for Openbox to
    # create EWMH metadata (including _NET_WM_PID) before starting the shell.
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        require(manager.poll() is None, "The isolated window manager failed to start.")
        result = subprocess.run(["xprop", "-root", "_NET_SUPPORTING_WM_CHECK"], env=environment,
                                capture_output=True, text=True, timeout=5)
        (evidence / "window-manager-ready.log").write_text(result.stdout + result.stderr, encoding="utf-8")
        ready = re.search(r"window id # (0x[0-9a-fA-F]+)", result.stdout)
        if result.returncode == 0 and ready and int(ready.group(1), 16) != 0:
            return
        time.sleep(0.1)
    raise RuntimeError("The isolated window manager did not publish its X11 readiness property.")


def check_helpers(executable, environment, evidence):
    results = []
    for mode in (
        "--prepare-shell-update",
        "--cleanup-protected-update",
        "--wait-for-shell-update-result",
        "--apply-shell-update",
    ):
        result = subprocess.run(
            [str(executable), mode],
            cwd=executable.parent,
            env=environment,
            capture_output=True,
            text=True,
            timeout=30,
        )
        (evidence / f"{mode[2:]}.log").write_text(
            f"exit_code={result.returncode}\n{result.stdout}\n{result.stderr}",
            encoding="utf-8",
        )
        require(result.returncode == 1, f"{mode} must reject missing arguments with exit 1; got {result.returncode}")
        results.append({"mode": mode, "exit_code": result.returncode})
    return results


def main_window_after_splash(windows):
    if "XCP-NG Center - Unofficial - Starting" in windows.values():
        return None
    return next((window for window, title in windows.items() if title == "XCP-NG Center - Unofficial"), None)


def check_windows_desktop(executable, environment, profile, evidence, safe_mode=False):
    import ctypes
    from ctypes import wintypes

    user = ctypes.WinDLL("user32", use_last_error=True)
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user.EnumWindows.argtypes = [callback, wintypes.LPARAM]
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    user.IsWindowVisible.argtypes = [wintypes.HWND]
    user.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    user.SendMessageTimeoutW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM,
                                       wintypes.UINT, wintypes.UINT, ctypes.POINTER(ctypes.c_size_t)]
    user.SendMessageTimeoutW.restype = wintypes.LPARAM

    # The shell creates its own fresh subdirectory under TEMP. APPDATA alone
    # cannot isolate Windows known folders. Do not touch a developer's servers.
    environment = dict(environment, TEMP=str(profile), TMP=str(profile))
    with (evidence / "desktop-stderr.log").open("w", encoding="utf-8") as stderr:
        arguments = [executable, "--desktop-smoke"]
        if safe_mode:
            arguments.append("--safe-mode")
        process = subprocess.Popen(arguments, cwd=executable.parent,
                                   env=environment, stderr=stderr)
        windows = {}

        @callback
        def inspect(hwnd, _):
            owner = wintypes.DWORD()
            user.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
            if owner.value == process.pid and user.IsWindowVisible(hwnd):
                title = ctypes.create_unicode_buffer(256)
                user.GetWindowTextW(hwnd, title, len(title))
                windows[hwnd] = title.value
            return True

        try:
            deadline = time.monotonic() + 45
            visible_since = None
            while time.monotonic() < deadline:
                require(process.poll() is None, f"Desktop exited before verification: {process.returncode}")
                require(not list(profile.rglob("startup-crash.log")), "Desktop wrote startup-crash.log.")
                windows.clear()
                require(user.EnumWindows(inspect, 0), "Could not enumerate desktop windows.")
                main = main_window_after_splash(windows)
                traces = list(profile.rglob("startup-trace.log"))
                if main and len(traces) == 1 and (
                        "post-window-startup" in traces[0].read_text(encoding="utf-8")):
                    visible_since = visible_since or time.monotonic()
                    if time.monotonic() - visible_since >= 3:
                        trace = traces[0].read_text(encoding="utf-8")
                        require((" safe-mode" in trace) == safe_mode, "Unexpected safe-mode state.")
                        for kind in (0, 1):  # WM_GETICON: small title-bar icon and large taskbar icon.
                            icon = ctypes.c_size_t()
                            require(user.SendMessageTimeoutW(main, 0x007F, kind, 0, 2, 2000, ctypes.byref(icon))
                                    and icon.value, "The main window has no explicit small/large application icon.")
                        # WM_CLOSE also proves that the UI thread is processing input.
                        require(user.PostMessageW(main, 0x0010, 0, 0), "Unable to close the main window.")
                        require(process.wait(timeout=15) == 0, "Desktop did not exit cleanly.")
                        return {"main_window_visible": True, "post_window_startup": True,
                                "survived_seconds": 3, "clean_exit": True, "application_icons": True}
                else:
                    visible_since = None
                time.sleep(0.2)
            raise RuntimeError("Windows main window did not remain visible after splash handoff.")
        finally:
            stop_process(process)
            for diagnostic in profile.rglob("startup-*.log"):
                shutil.copy2(diagnostic, evidence / diagnostic.name)


def check_linux_desktop(executable, environment, profile, evidence):
    require(sys.platform.startswith("linux"), "Desktop smoke currently requires Linux/X11.")
    require(shutil.which("xdotool"), "Install xdotool to inspect the native main window.")
    require(environment.get("DISPLAY"), "Run the desktop smoke under xvfb-run or an X11 display.")
    trace = profile / "data/XCP-ng/XCP-ng Center Shell/startup-trace.log"
    crash = trace.with_name("startup-crash.log")
    window = None
    performance = evidence / "desktop-performance.jsonl"
    with (evidence / "desktop-stdout.log").open("w", encoding="utf-8") as stdout, (evidence / "desktop-stderr.log").open("w", encoding="utf-8") as stderr:
        process = subprocess.Popen([str(executable), "--performance-capture", str(performance.resolve()),
                                    "--performance-capture-seconds", "2"],
                                   cwd=executable.parent, env=environment, stdout=stdout, stderr=stderr)
        try:
            deadline = time.monotonic() + 45
            inspected = []
            while time.monotonic() < deadline:
                require(process.poll() is None, f"Desktop exited before startup completed: {process.returncode}")
                require(not crash.exists(), "Desktop wrote startup-crash.log.")
                steps = trace.read_text(encoding="utf-8") if trace.exists() else ""
                if "post-window-startup" in steps:
                    found = subprocess.run(
                        ["xdotool", "search", "--onlyvisible", "--pid", str(process.pid)],
                        capture_output=True, text=True, timeout=5,
                    )
                    (evidence / "desktop-search.log").write_text(
                        f"pid={process.pid}\nexit_code={found.returncode}\n{found.stdout}\n{found.stderr}", encoding="utf-8")
                    inspected = []
                    if found.returncode == 0 and found.stdout.strip():
                        for candidate in found.stdout.splitlines():
                            title = subprocess.run(["xdotool", "getwindowname", candidate], capture_output=True, text=True, timeout=5)
                            owner = subprocess.run(["xdotool", "getwindowpid", candidate], capture_output=True, text=True, timeout=5)
                            inspected.append({"window": candidate, "title": title.stdout.strip(), "pid": owner.stdout.strip()})
                            if title.returncode == 0 and title.stdout.strip() == "XCP-NG Center - Unofficial" and owner.stdout.strip() == str(process.pid):
                                window = candidate
                                break
                    (evidence / "desktop-candidates.json").write_text(json.dumps(inspected, indent=2), encoding="utf-8")
                    if window:
                        break
                time.sleep(0.25)
            if not window:
                # Keep hidden windows and foreign/missing PID metadata visible in
                # failure evidence; a startup trace alone never satisfies the gate.
                all_windows = subprocess.run(["xdotool", "search", "--name", ""], capture_output=True, text=True, timeout=5)
                diagnostics = []
                for candidate in all_windows.stdout.splitlines()[:100]:
                    details = {"window": candidate}
                    for command in ("getwindowname", "getwindowpid", "getwindowgeometry"):
                        detail = subprocess.run(["xdotool", command, candidate], capture_output=True, text=True, timeout=5)
                        details[command] = {"exit_code": detail.returncode, "stdout": detail.stdout, "stderr": detail.stderr}
                    diagnostics.append(details)
                (evidence / "desktop-all-windows.json").write_text(json.dumps(diagnostics, indent=2), encoding="utf-8")
            require(window, "The real main window did not become visible after post-window startup.")
            # Catch splash/last-window-close races and immediate post-startup failures.
            time.sleep(3)
            require(process.poll() is None and not crash.exists(), "Desktop failed immediately after startup.")
            geometry = subprocess.run(["xdotool", "getwindowgeometry", window], capture_output=True, text=True, check=True, timeout=5)
            (evidence / "desktop-window.log").write_text(geometry.stdout, encoding="utf-8")
            require(performance.exists(), "Desktop did not create the requested performance capture.")
            spec = importlib.util.spec_from_file_location("performance_capture",
                                                         Path(__file__).with_name("summarize-performance-capture.py"))
            summarizer = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(summarizer)
            capture_report = summarizer.summarize(performance, "synthetic")
            require(capture_report["complete"], "Desktop performance capture did not finish its bounded duration.")
            (evidence / "desktop-performance-summary.json").write_text(json.dumps(capture_report, indent=2) + "\n", encoding="utf-8")
            return {"main_window_visible": True, "post_window_startup": True, "survived_seconds": 3,
                    "performance_capture_complete": True, "performance_evidence_kind": "synthetic"}
        finally:
            stop_process(process)
            for diagnostic in (trace, crash):
                if diagnostic.exists():
                    shutil.copy2(diagnostic, evidence / diagnostic.name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--archive", type=Path)
    source.add_argument("--installed-directory", type=Path)
    parser.add_argument("--expected-version")
    parser.add_argument("--rid", required=True, choices=("win-x64", "linux-x64"))
    parser.add_argument("--evidence-directory", required=True, type=Path)
    parser.add_argument("--desktop", action="store_true", help="Require a visible native main window.")
    parser.add_argument("--window-manager", action="store_true", help="Start isolated Openbox for an otherwise bare Xvfb display; use only with --desktop.")
    args = parser.parse_args()
    evidence = args.evidence_directory.resolve()
    evidence.mkdir(parents=True, exist_ok=True)
    report = {"rid": args.rid, "archive": args.archive.name if args.archive else None, "passed": False}
    try:
        require(os.name == "nt" if args.rid == "win-x64" else sys.platform.startswith("linux"), "Run each package on its native operating system.")
        if args.archive:
            with args.archive.open("rb") as package:
                report["sha256"] = hashlib.file_digest(package, "sha256").hexdigest()
        with tempfile.TemporaryDirectory(prefix="xcpng-package-smoke-") as temporary:
            scratch = Path(temporary).resolve()
            payload = args.installed_directory.resolve() if args.installed_directory else scratch / "payload"
            if args.installed_directory:
                require(payload.is_dir(), "The installed application directory does not exist.")
                installed = json.loads((payload / "XcpNgCenter.Shell.installation.json").read_text(encoding="utf-8"))
                require(installed.get("schemaVersion") == 1, "Missing native installation metadata.")
                require(installed.get("packageType") in (("msi",) if args.rid == "win-x64" else ("deb", "rpm")), "Incorrect installed package type.")
                if args.expected_version:
                    require(installed.get("version") == args.expected_version, "Installed package metadata has the wrong version.")
                report["installation"] = installed
            elif args.rid == "win-x64":
                payload.mkdir()
                with zipfile.ZipFile(args.archive) as archive:
                    archive.extractall(payload)
            else:
                payload.mkdir()
                with tarfile.open(args.archive, "r:gz") as archive:
                    archive.extractall(payload, filter="data")

            executable = payload / ("XcpNgCenter.Shell.exe" if args.rid == "win-x64" else "XcpNgCenter.Shell")
            for filename in (executable.name, "XcpNgCenter.Shell.dll", "XcpNgCenter.Shell.deps.json", "XcpNgCenter.Shell.runtimeconfig.json", "INSTALL.TXT", "System.Private.CoreLib.dll", "coreclr.dll" if args.rid == "win-x64" else "libcoreclr.so"):
                require((payload / filename).is_file(), f"Missing archive-root file: {filename}")
            if args.rid == "linux-x64":
                require(executable.stat().st_mode & 0o111 == 0o111, "Archive did not preserve executable permissions.")

            # A copyright summary or online link alone cannot replace the binary
            # redistribution conditions and disclaimer. Require the exact files.
            source_root = Path(__file__).resolve().parent.parent
            for notice in ("LICENSE", "THIRD-PARTY-NOTICES.txt"):
                require((payload / notice).is_file(), f"Missing archive-root redistribution notice: {notice}")
                require((payload / notice).read_bytes() == (source_root / notice).read_bytes(),
                        f"Packaged redistribution notice differs from the reviewed source: {notice}")
            report["redistribution_notices"] = ["LICENSE", "THIRD-PARTY-NOTICES.txt"]

            runtime = json.loads((payload / "XcpNgCenter.Shell.runtimeconfig.json").read_text(encoding="utf-8"))["runtimeOptions"]
            require(runtime.get("tfm") == "net10.0", "The package must target net10.0.")
            require("framework" not in runtime and "frameworks" not in runtime, "The package must be self-contained.")
            require(any(item["name"] == "Microsoft.NETCore.App" and item["version"].startswith("10.0.") for item in runtime.get("includedFrameworks", [])), "Missing bundled .NET 10 runtime metadata.")
            require(runtime.get("configProperties", {}).get("System.StartupHookProvider.IsSupported") is False, "Startup hooks must remain disabled in the published app.")
            report["runtime"] = runtime["includedFrameworks"]
            packages, runtimes = recorded_notice_identities(
                (payload / "THIRD-PARTY-NOTICES.txt").read_text(encoding="utf-8"))
            dependencies = json.loads((payload / "XcpNgCenter.Shell.deps.json").read_text(encoding="utf-8"))["libraries"]
            for name, dependency in dependencies.items():
                if dependency["type"] == "package":
                    require(tuple(part.casefold() for part in name.rsplit("/", 1)) in packages,
                            f"No recorded redistribution notice for packaged dependency: {name}")
            for framework in runtime["includedFrameworks"]:
                if framework["name"] == "Microsoft.NETCore.App":
                    require(all((framework["version"], filename) in runtimes
                                for filename in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")),
                            "Refresh third-party notices for the packaged .NET runtime version.")

            profile = scratch / "profile"
            environment = os.environ.copy()
            for suffix, variable in (("config", "XDG_CONFIG_HOME"), ("cache", "XDG_CACHE_HOME"), ("data", "XDG_DATA_HOME")):
                directory = profile / suffix
                directory.mkdir(parents=True)
                environment[variable] = str(directory)
            # A missing hook would crash the runtime before Main if this security
            # boundary were lost. Use an empty shared-runtime location as well;
            # the self-contained package must load its own bundled runtime.
            environment["DOTNET_STARTUP_HOOKS"] = str(scratch / "missing-startup-hook.dll")
            environment["DOTNET_ROOT"] = str(scratch / "missing-shared-runtime")
            environment["DOTNET_ROOT_X64"] = environment["DOTNET_ROOT"]
            if args.expected_version:
                version = subprocess.run([str(executable), "--version"], env=environment, capture_output=True, text=True, timeout=30)
                require(version.returncode == 0 and version.stdout.strip() == args.expected_version,
                        "Installed executable does not report the expected release version.")
                report["executableVersion"] = version.stdout.strip()
            report["helpers"] = check_helpers(executable, environment, evidence)
            require(not args.window_manager or args.desktop, "--window-manager requires --desktop.")
            if args.desktop:
                if args.rid == "win-x64":
                    require(not args.window_manager, "--window-manager is only supported on Linux.")
                    report["desktop"] = check_windows_desktop(executable, environment, profile, evidence)
                    safe_profile = scratch / "safe-profile"
                    safe_evidence = evidence / "safe-mode"
                    safe_profile.mkdir()
                    safe_evidence.mkdir(exist_ok=True)
                    report["safe_mode"] = check_windows_desktop(
                        executable, environment, safe_profile, safe_evidence, safe_mode=True)
                elif args.window_manager:
                    require(sys.platform.startswith("linux") and shutil.which("openbox") and shutil.which("xprop"), "Install Openbox and x11-utils for the isolated Xvfb desktop.")
                    with (evidence / "window-manager.log").open("w", encoding="utf-8") as manager_log:
                        manager = subprocess.Popen(["openbox", "--sm-disable"], env=environment, stdout=manager_log, stderr=manager_log)
                        try:
                            wait_window_manager(manager, environment, evidence)
                            report["desktop"] = check_linux_desktop(executable, environment, profile, evidence)
                            require(manager.poll() is None, "The isolated window manager exited during the desktop check.")
                        finally:
                            stop_process(manager)
                else:
                    report["desktop"] = check_linux_desktop(executable, environment, profile, evidence)
            report["passed"] = True
    except Exception as error:
        report["error"] = str(error)
        raise
    finally:
        (evidence / "package-smoke.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
