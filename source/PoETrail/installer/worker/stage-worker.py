"""Build the isolated Windows x64 PoE flask worker installer payload."""

import argparse
from hashlib import sha256
from importlib import metadata
import json
from pathlib import Path
import runpy
import shutil
import struct
import subprocess
import sys
from tempfile import TemporaryDirectory
from urllib.request import urlopen
from zipfile import ZipFile

from PIL import Image


PYTHON_VERSION = (3, 11, 9)
PYTHON_ARCHIVE = "python-3.11.9-embed-amd64.zip"
PYTHON_SHA256 = "009d6bf7e3b2ddca3d784fa09f90fe54336d5b60f0e0f305c37f400bf83cfd3b"
ENTRY = Path(__file__).with_name("poe-helper-worker.py")
HOTKEY = ENTRY.with_name("poe-flask-hotkey.py")
DEPENDENCIES = runpy.run_path(str(ENTRY))["REQUIRED_VERSIONS"]
MANIFEST = "poe-worker-build.json"
SOURCES = (
    "poe-region-log.py", "poe-route-memory.py", "poe-combat-stream.py",
    "poe-field-scan.py", "poe-death-replay.py", "poe-action.py",
    "poe-hud-levels.py", "poe-coast-route.py", "poe-play-patterns.py", "poe-hostile-observe.py",
    "poe-mana-labels.py", "poe-life-labels.py", "poe-combat-policy.py", "poe-timed-flask.py",
)
FRAME = (960, 540)
RESPAWN_CHOICES = ((438, 132, 522, 146), (424, 152, 536, 166))
PAUSE = ((419, 98, 542, 121), (461, 148, 500, 161))
MERCY_TRACKER = ((780, 105, 826, 115), (780, 115, 934, 127))

# Keep only pixels read by existing detectors at their original coordinates.
# Lossless PNG output strips metadata and preserves the legacy lookup filenames.
FRAME_TEMPLATES = {
    "poe-lioneyes-watch-0747-return-20261123.jpg": ((647, 59, 690, 70),),
    "poe-lioneyes-coast-exit-return-20261123.png": ((416, 116, 459, 127),),
    "poe-lioneyes-coast-exit-highlighted-20261123.png": ((416, 116, 459, 127),),
    "poe-town-coast-label-after-dialogue-20261124.png": ((0, 0, 44, 13), (0, 16, 44, 29), (0, 32, 44, 45), (0, 48, 44, 61)),
    "poe-right-coast-entrance.png": ((329, 81, 399, 93), (170, 115, 234, 176), (244, 267, 304, 325)),
    "poe-coast-lioneyes-exit-recovery-20261123.png": ((431, 189, 501, 201),),
    "poe-coast-lioneyes-near-left-20261123.png": ((321, 249, 391, 261),),
    "poe-coast-lioneyes-entrance-close-20261124.png": ((453, 169, 524, 181),),
    "poe-coast-lioneyes-entrance-window-capture-20261124.png": ((453, 169, 523, 181),),
    "poe-coast-tidal-island-label-0632-20261124.png": ((665, 439, 701, 451),),
    "poe-tidal-island-coast-return-0637-20261124.png": ((628, 52, 671, 63), *MERCY_TRACKER),
    "poe-tidal-island-coast-return-0708-20261124.png": ((281, 57, 325, 69), *MERCY_TRACKER),
    "poe-coast-mud-flats-label-0730-20261124.png": ((473, 56, 500, 70),),
    "poe-coast-respawn-20261123.jpg": RESPAWN_CHOICES,
    "poe-coast-fate-panel-20261123.png": ((677, 109, 701, 132), (398, 341, 424, 361), (433, 342, 527, 365)),
    "poe-basic-attack-w.jpg": ((736, 511, 758, 530),),
    "poe-coast-ground-slam-cast.jpg": ((763, 509, 784, 529),),
    "poe-wreck-respawn-check.jpg": ((442, 143, 518, 154),),
    "poe-twilight-respawn.jpg": ((604, 141, 685, 156),),
    "poe-twilight-paused.jpg": PAUSE,
    "poe-twilight-club-equipped.jpg": ((756, 29, 822, 44),),
    "poe-rf-strength-level-three.jpg": ((30, 427, 76, 434), (884, 427, 930, 434), (120, 513, 145, 532),
                                        (4, 481, 20, 518), (944, 480, 959, 517)),
    "poe-coast-ground-flask-frontier-20261123.png": ((70, 437, 118, 539),),
}
DIALOGUE = ((83, 4, 225, 33), (258, 123, 298, 140), (9, 140, 302, 151))
NATIVE_TEMPLATES = {
    "poe-town-bestel-dialogue-20261124.png": DIALOGUE,
    "poe-town-bestel-dialogue-window-capture-20261124.png": DIALOGUE,
    "poe-coast-west-retreat-before.png": ((135, 45, 213, 105), (158, 154, 228, 218), (390, 251, 413, 273)),
    "poe-steelskin-ready-skillbar.png": ((119, 9, 145, 31),),
    "poe-quicksilver-before-hud.png": ((225, 513, 242, 526),),
    "poe-quicksilver-active-hud.png": ((81, 7, 108, 31),),
}
ATLAS_SIZES = {"poe-life-reserved-labels.png": (82, 132), "poe-mana-numeric-glyphs.png": (70, 144)}
PYWIN32_ROOTS = {"win32com", "pywin32_system32"}
PYWIN32_FILES = {
    "pythoncom.py", "pywin32.pth", "win32/license.txt", "win32/_win32sysloader.pyd",
    "win32/win32api.pyd", "win32/win32event.pyd", "win32/win32gui.pyd", "win32/win32process.pyd",
    "pythonwin/license.txt", "pythonwin/mfc140u.dll", "pythonwin/win32ui.pyd",
}


def digest(path):
    with path.open("rb") as binary:
        return sha256(binary.read()).hexdigest()


def embedded_python(cache):
    cache.mkdir(parents=True, exist_ok=True)
    archive = cache / PYTHON_ARCHIVE
    if not archive.exists():
        url = f"https://www.python.org/ftp/python/3.11.9/{PYTHON_ARCHIVE}"
        with TemporaryDirectory(prefix="python-download-", dir=cache) as download:
            temporary = Path(download) / PYTHON_ARCHIVE
            with urlopen(url, timeout=45) as response, temporary.open("wb") as output:
                shutil.copyfileobj(response, output)
            if digest(temporary) != PYTHON_SHA256:
                raise ValueError("Python.org embedded package hash differs from the pinned build")
            temporary.replace(archive)
    if digest(archive) != PYTHON_SHA256:
        raise ValueError(f"Cached embedded package has an unexpected SHA-256: {archive}")
    return archive


def dependency_member(name, relative):
    parts = relative.parts
    package = parts[0]
    if ".." in parts or relative.is_absolute() or any(part in {"__pycache__", "tests", "test", "demos"} for part in parts):
        return False
    if relative.suffix == ".pyc":
        return False
    if package.endswith(".dist-info"):
        return len(parts) > 1 and (parts[1] == "licenses" or parts[1] in {"METADATA", "WHEEL"})
    if name == "numpy":
        return package in {"numpy", "numpy.libs"}
    if name == "Pillow":
        return package in {"PIL", "pillow.libs"}
    return (package in PYWIN32_ROOTS or relative.as_posix().lower() in PYWIN32_FILES
            or parts[:2] in {("win32", "lib"), ("win32comext", "shell")})


def copy_dependencies(destination):
    for name, version in DEPENDENCIES.items():
        package = metadata.distribution(name)
        if package.version != version:
            raise ValueError(f"Expected {name}=={version}, found {package.version}")
        for relative in package.files:
            if not dependency_member(name, relative):
                continue
            target = destination / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(package.locate_file(relative), target)


def curate_templates(source, destination):
    destination.mkdir(parents=True)
    for name, boxes in {**FRAME_TEMPLATES, **NATIVE_TEMPLATES}.items():
        with Image.open(source / name) as original, original.convert("RGB") as rgb:
            size = FRAME if name in FRAME_TEMPLATES else rgb.size
            with rgb.resize(size, Image.Resampling.BILINEAR) as fitted, Image.new("RGB", size) as template:
                for box in boxes:
                    left, top, right, bottom = box
                    if not (0 <= left < right <= size[0] and 0 <= top < bottom <= size[1]):
                        raise ValueError(f"Template crop outside {name}: {box} on {size}")
                    with fitted.crop(box) as crop:
                        template.paste(crop, (left, top))
                template.save(destination / name, format="PNG", optimize=True)
    for name, size in ATLAS_SIZES.items():
        with Image.open(source / name) as original:
            if original.size != size:
                raise ValueError(f"Unexpected numeric atlas dimensions in {name}")
            with Image.new("L", size) as atlas:
                atlas.paste(original.convert("L"))
                atlas.save(destination / name, format="PNG", optimize=True)


def stage(source, destination, cache):
    if sys.platform != "win32" or sys.version_info[:3] != PYTHON_VERSION or struct.calcsize("P") != 8:
        raise ValueError("Build requires Windows x64 Python 3.11.9")
    if not (source / "poe-campaign.py").is_file():
        raise ValueError("PoE worker source directory does not contain poe-campaign.py")
    campaign = (source / "poe-campaign.py").read_text(encoding="utf-8-sig")
    timed_flasks = (source / "poe-timed-flask.py").read_text(encoding="utf-8-sig")
    if (not all(name in campaign for name in ("POE_FLASK_STOP_FILE", "POE_FLASK_OWNER_PID",
            "POE_FLASK_SHORTCUT", "PoE-Campaign.FlaskInput", "flask-worker-ready"))
            or "POE_FLASK_SKIP_SLOTS" not in timed_flasks):
        raise ValueError("PoE worker sources must support tray process ownership and settings")
    if destination == source or destination.is_relative_to(source) or destination in source.parents:
        raise ValueError("Worker payload must be staged outside the PoE source directory")
    if destination.exists() and not (destination / MANIFEST).is_file():
        raise ValueError(f"Destination already exists and is not a generated worker payload: {destination}")

    destination.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(prefix="poe-worker-stage-", dir=destination.parent) as temporary:
        stage_root = Path(temporary) / "new"
        with ZipFile(embedded_python(cache)) as bundle:
            bundle.extractall(stage_root)
        (stage_root / "python311._pth").write_text("python311.zip\n.\nLib/site-packages\nimport site\n", encoding="ascii")
        copy_dependencies(stage_root / "Lib" / "site-packages")
        for name in SOURCES:
            shutil.copyfile(source / name, stage_root / name)
        shutil.copyfile(source / "poe-flask-shortcut.py", stage_root / "poe-flask-shortcut-core.py")
        shutil.copyfile(HOTKEY, stage_root / "poe-flask-shortcut.py")
        # The campaign already loads the shortcut by filename. Use the active
        # trigger in its ready receipt while supporting the legacy default.
        (stage_root / "poe-campaign.py").write_text(campaign.replace(
            '"trigger": "middle-down", "reason": "flask-shortcut-ready"',
            '"trigger": FLASK_SHORTCUT.get("TRIGGER_NAME", "middle-down"), "reason": "flask-shortcut-ready"',
        ), encoding="utf-8")
        shutil.copyfile(ENTRY, stage_root / ENTRY.name)
        curate_templates(source / "report" / "evidence", stage_root / "report" / "evidence")
        manifest = {"python": "3.11.9", "architecture": "x64", "dependencies": DEPENDENCIES,
                    "templates": len(FRAME_TEMPLATES) + len(NATIVE_TEMPLATES) + len(ATLAS_SIZES)}
        (stage_root / MANIFEST).write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
        subprocess.run([str(stage_root / "python.exe"), "-B", "-u", "-X", "utf8", str(stage_root / ENTRY.name), "--probe"],
                       cwd=stage_root, check=True, timeout=30)
        subprocess.run([str(stage_root / "python.exe"), "-B", "-X", "utf8", str(ENTRY.with_name("test-flask-areas.py"))],
                       cwd=stage_root, check=True, timeout=30)
        previous = Path(temporary) / "previous"
        if destination.exists():
            destination.replace(previous)
        try:
            stage_root.replace(destination)
        except OSError:
            if previous.exists():
                previous.replace(destination)
            raise
    print(destination)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--destination", type=Path, required=True)
    parser.add_argument("--cache", type=Path, required=True)
    args = parser.parse_args()
    stage(args.source.resolve(strict=True), args.destination.resolve(), args.cache.resolve())


if __name__ == "__main__":
    main()
