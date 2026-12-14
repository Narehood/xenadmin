#!/usr/bin/env python3
"""Verify GUI-app version output using a real, isolated Windows console buffer."""

import argparse
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import subprocess
import sys


class Coord(ctypes.Structure):
    _fields_ = [("x", wintypes.SHORT), ("y", wintypes.SHORT)]


class ScreenBufferInfo(ctypes.Structure):
    _fields_ = [("size", Coord), ("cursor", Coord), ("attributes", wintypes.WORD),
                ("window", wintypes.SMALL_RECT), ("maximum_window", Coord)]


def check_console(args):
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.GetStdHandle.argtypes = [wintypes.DWORD]
    kernel.GetStdHandle.restype = wintypes.HANDLE
    kernel.GetConsoleMode.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
    kernel.GetConsoleScreenBufferInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(ScreenBufferInfo)]
    kernel.ReadConsoleOutputCharacterW.argtypes = [wintypes.HANDLE, wintypes.LPWSTR, wintypes.DWORD,
                                                  Coord, ctypes.POINTER(wintypes.DWORD)]
    output = kernel.GetStdHandle(wintypes.DWORD(-11))
    mode = wintypes.DWORD()
    if not kernel.GetConsoleMode(output, ctypes.byref(mode)):
        raise RuntimeError("This test requires console stdout, not a redirected pipe or file.")
    screen = ScreenBufferInfo()
    if not kernel.GetConsoleScreenBufferInfo(output, ctypes.byref(screen)):
        raise ctypes.WinError(ctypes.get_last_error())
    start = screen.cursor
    hidden = subprocess.STARTUPINFO()
    hidden.dwFlags = subprocess.STARTF_USESHOWWINDOW
    hidden.wShowWindow = subprocess.SW_HIDE
    # Inherit the real console. Never redirect the app's stdout for this check.
    result = subprocess.run([str(args.executable), "--version"], startupinfo=hidden, timeout=30)
    length = min(4096, screen.size.x * (screen.size.y - start.y) - start.x)
    buffer = ctypes.create_unicode_buffer(length + 1)
    count = wintypes.DWORD()
    if not kernel.ReadConsoleOutputCharacterW(output, buffer, length, start, ctypes.byref(count)):
        raise ctypes.WinError(ctypes.get_last_error())
    text = buffer.value.strip()
    report = {"consoleStdout": True, "exitCode": result.returncode, "output": text,
              "expectedVersion": args.expected_version,
              "passed": result.returncode == 0 and text == args.expected_version}
    args.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    if not report["passed"]:
        raise RuntimeError("The GUI app did not print its version to its invoking console.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--executable", required=True, type=Path)
    parser.add_argument("--expected-version", required=True)
    parser.add_argument("--report", required=True, type=Path)
    parser.add_argument("--child", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("Run the console acceptance check on Windows.")
    args.executable = args.executable.resolve(strict=True)
    args.report = args.report.resolve()
    args.report.parent.mkdir(parents=True, exist_ok=True)
    if args.child:
        check_console(args)
        return
    hidden = subprocess.STARTUPINFO()
    hidden.dwFlags = subprocess.STARTF_USESHOWWINDOW
    hidden.wShowWindow = subprocess.SW_HIDE
    result = subprocess.run([sys.executable, str(Path(__file__).resolve()), "--child", "--executable", str(args.executable),
                             "--expected-version", args.expected_version, "--report", str(args.report)],
                            creationflags=subprocess.CREATE_NEW_CONSOLE, startupinfo=hidden, timeout=45)
    if not args.report.is_file():
        raise RuntimeError("The console probe failed without producing evidence.")
    report = json.loads(args.report.read_text(encoding="utf-8"))
    print(json.dumps(report, indent=2))
    if result.returncode != 0 or not report["passed"]:
        raise RuntimeError("Interactive Windows version output failed; see the console evidence.")


if __name__ == "__main__":
    main()
