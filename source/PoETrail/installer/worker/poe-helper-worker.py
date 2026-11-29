"""Entry point for the packaged PoE flask worker."""

import argparse
from importlib import metadata
import json
import os
from pathlib import Path
import runpy
import struct
import sys


ROOT = Path(__file__).resolve().parent
REQUIRED_VERSIONS = {"numpy": "2.4.4", "Pillow": "13.0.0", "pywin32": "311"}


def verify_runtime():
    if sys.platform != "win32" or struct.calcsize("P") != 8 or sys.version_info[:3] != (3, 11, 9):
        raise RuntimeError("Windows x64 Python 3.11.9 required")
    if Path(sys.executable).resolve() != ROOT / "python.exe" or not sys.flags.isolated:
        raise RuntimeError("Use the Python runtime included in this package")
    import numpy
    import PIL
    import win32event

    for module in (numpy, PIL, win32event):
        if not Path(module.__file__).resolve().is_relative_to(ROOT / "Lib" / "site-packages"):
            raise RuntimeError(f"Package dependency loaded externally: {module.__name__}")
    versions = {name: metadata.version(name) for name in REQUIRED_VERSIONS}
    if versions != REQUIRED_VERSIONS or (numpy.__version__, PIL.__version__) != (versions["numpy"], versions["Pillow"]):
        raise RuntimeError("Package dependency versions do not match this worker build")
    return versions


def flask_module():
    return runpy.run_path(str(ROOT / "poe-campaign.py"))


def emit(ok, reason, **details):
    print(json.dumps({"ok": ok, "mode": "flasks-only", "reason": reason, "inputEvents": 0, **details}), flush=True)


def probe():
    versions = verify_runtime()
    campaign = flask_module()
    action, _, _ = campaign["load_runtime"]()
    action["Desktop"]()
    timed = runpy.run_path(str(ROOT / "poe-timed-flask.py"))
    timed["TimedFlask"](excluded_slots=())
    mana = runpy.run_path(str(ROOT / "poe-mana-labels.py"))
    life = runpy.run_path(str(ROOT / "poe-life-labels.py"))
    mana_templates = mana["templates"]
    life_templates = life["life_templates"](mana["normalized"], mana_templates)
    if not all(mana_templates()) or not all(life_templates):
        raise RuntimeError("Life or mana label templates could not be loaded")
    shortcut = campaign["FLASK_SHORTCUT"]
    emit(True, "worker-probe-ok", python=sys.version.split()[0], numpy=versions["numpy"],
         pillow=versions["Pillow"], pywin32=versions["pywin32"], shortcut=shortcut["SHORTCUT_NAME"],
         shortcutTrigger=shortcut["TRIGGER_NAME"])
    return 0


def run_worker(stop_file, owner_pid):
    verify_runtime()
    import pywintypes
    import win32api
    import win32event

    # The campaign loop uses this same owner PID, with a SYNCHRONIZE-only handle,
    # to cooperatively release inputs when the tray exits or is terminated.
    if stop_file.exists():
        emit(True, "operator-stopped", sessionEnded=True)
        return 0
    try:
        owner = win32api.OpenProcess(0x00100000, False, owner_pid)
    except (OSError, pywintypes.error):
        emit(False, "worker-owner-unavailable", sessionEnded=True)
        return 1
    try:
        if win32event.WaitForSingleObject(owner, 0) != win32event.WAIT_TIMEOUT:
            emit(False, "worker-owner-unavailable", sessionEnded=True)
            return 1
        os.environ["POE_FLASK_STOP_FILE"] = str(stop_file)
        os.environ["POE_FLASK_OWNER_PID"] = str(owner_pid)
        sys.argv = [str(ROOT / "poe-campaign.py"), "--flasks-only"]
        return flask_module()["main"]()
    finally:
        owner.Close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--probe", action="store_true")
    parser.add_argument("--stop-file", type=Path)
    parser.add_argument("--owner-pid", type=int)
    args = parser.parse_args()
    if args.probe:
        if args.stop_file is not None or args.owner_pid is not None:
            parser.error("--probe accepts no worker options")
    elif args.stop_file is None or not args.stop_file.is_absolute() or not args.owner_pid or args.owner_pid < 1:
        parser.error("Worker mode requires an absolute --stop-file and a positive --owner-pid")

    try:
        return probe() if args.probe else run_worker(args.stop_file, args.owner_pid)
    except Exception as error:
        emit(False, "worker-start-failed", errorType=type(error).__name__)
        print(error, file=sys.stderr, flush=True)
        return 1


if __name__ == "__main__":
    sys.exit(main())
