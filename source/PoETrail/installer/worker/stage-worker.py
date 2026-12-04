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
HOTKEY_CONTROL = ENTRY.with_name("poe-shortcut-control.py")
LIFE_RECOVERY = ENTRY.with_name("poe-life-flask-recovery.py")
FLASK_CAPTURE = ENTRY.with_name("poe-flask-capture.py")
FLASK_PROFILES = ("poe-flask-profiles.py", "poe-flask-tooltip.ps1", "silver-flask-neck.png",
                  "utility-flask-emblems.png")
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
    "poe-quicksilver-before-hud.png": ((225, 493, 242, 502), (228, 512, 239, 524)),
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


def replace_once(content, old, new):
    if content.count(old) != 1:
        raise ValueError(f"Packaged flask integration could not find {old.splitlines()[0]}")
    return content.replace(old, new, 1)


def integrate_profiles(campaign, timed):
    campaign = replace_once(campaign,
        '    shortcut = (FLASK_SHORTCUT["FlaskShortcut"](desktop, lambda: target)\n'
        '                if flasks_only and os.environ.get("POE_FLASK_SHORTCUT", "1") != "0" else None)',
        '    shortcut = FLASK_SHORTCUT["FlaskShortcut"](desktop, lambda: target) if flasks_only else None\n'
        '    references.flask_input_snapshot = shortcut.equipment_input.snapshot if shortcut is not None else None')
    campaign = replace_once(campaign,
        '        if shortcut is not None:\n'
        '            shortcut.start()\n'
        '            emit_result({"source": "flask-shortcut", "shortcut": FLASK_SHORTCUT["SHORTCUT_NAME"],\n'
        '                         "trigger": "middle-down", "reason": "flask-shortcut-ready"})\n'
        '            return campaign_loop(tick, continuous=True, sleep=shortcut.ready.wait)',
        '        if shortcut is not None:\n'
        '            shortcut.start()\n'
        '            if shortcut.enabled:\n'
        '                emit_result({"source": "flask-shortcut", "shortcut": FLASK_SHORTCUT["SHORTCUT_NAME"],\n'
        '                             "trigger": "middle-down", "reason": "flask-shortcut-ready"})\n'
        '                return campaign_loop(tick, continuous=True, sleep=shortcut.ready.wait)')
    campaign = replace_once(campaign,
        'def timed_flask_field(references, entry, owner_pid):\n'
        '    region = entry["region"]\n'
        '    kind = references.patterns.select(region).kind\n'
        '    if kind == "town" or region in ("은신처", "Hideout"):\n'
        '        return False\n'
        '    if kind == "field" or region in TIMED_FLASK_FIELD_REGIONS:\n'
        '        return True',
        'def timed_flask_field(references, entry, owner_pid):\n'
        '    return timed_flask_area_mode(references, entry, owner_pid) == "field"\n\n\n'
        'def timed_flask_area_mode(references, entry, owner_pid):\n'
        '    region = entry["region"]\n'
        '    kind = references.patterns.select(region).kind\n'
        '    if region in ("은신처", "Hideout"):\n'
        '        return "hideout"\n'
        '    if kind == "town":\n'
        '        return None\n'
        '    if kind == "field" or region in TIMED_FLASK_FIELD_REGIONS:\n'
        '        return "field"')
    campaign = replace_once(campaign,
        '    area = instance[1] if instance and instance[0] == owner_pid else ""\n'
        '    parts = area.split("_")',
        '    if not instance or instance[0] != owner_pid:\n'
        '        return None\n'
        '    area = instance[1]\n'
        '    parts = area.split("_")')
    campaign = replace_once(campaign, '    references.timed_flask_area = identity, field\n    return field',
        '    boss = re.fullmatch(r"(?:[1-4]|EndGame)_Labyrinth_boss_[1-3]", area)\n'
        '    mode = "field" if field else "labyrinth-boss" if boss else None\n'
        '    references.timed_flask_area = identity, mode\n'
        '    return mode')
    campaign = replace_once(campaign, "def run_support_only(",
        'FLASK_PROFILES = runpy.run_path(str(ROOT / "poe-flask-profiles.py"))["FlaskProfiles"]\n'
        'FLASK_HUD_CAPTURE = runpy.run_path(str(ROOT / "poe-flask-capture.py"))["FlaskHudCapture"]\n\n\n'
        "def run_support_only(")
    campaign = replace_once(campaign, '    if enable_gems:\n        result["gemAutomation"] = True',
        '    profiles = getattr(references, "flask_profiles", None)\n'
        '    if profiles is None:\n'
        '        references.flask_profiles = profiles = FLASK_PROFILES()\n'
        '    if enable_gems:\n        result["gemAutomation"] = True')
    campaign = replace_once(campaign, '    context = (hwnd, owner, entry["region"], entry["enteredAt"]) if foreground else None',
        '    if foreground and getattr(profiles, "window", None) != (hwnd, owner):\n'
        '        profiles.clear()\n'
        '        profiles.window = hwnd, owner\n'
        '    context = (hwnd, owner, entry["region"], entry["enteredAt"]) if foreground else None')
    campaign = replace_once(campaign,
        '    capture = getattr(desktop, "foreground_frame", desktop.frame)\n'
        '    started_at = time.monotonic()\n'
        '    frame, width, height = capture(hwnd)\n    captured_at = time.monotonic()\n    with frame:',
        '    hud_capture = getattr(references, "flask_hud_capture", None)\n'
        '    if hud_capture is None and getattr(references, "flask_hud_only", False):\n'
        '        references.flask_hud_capture = hud_capture = FLASK_HUD_CAPTURE(desktop, action["Declined"])\n'
        '    capture = hud_capture or getattr(desktop, "foreground_frame", desktop.frame)\n'
        '    started_at = time.perf_counter()\n'
        '    frame, width, height = capture(hwnd)\n'
        '    captured_at = time.monotonic()\n'
        '    decision_started = time.perf_counter()\n'
        '    result["captureMs"] = round((decision_started - started_at) * 1000, 2)\n'
        '    if hud_capture is not None:\n'
        '        result["captureSource"] = hud_capture.source\n'
        '    if result["captureMs"] >= 250:\n'
        '        emit_result({"source": "flask-timing", "reason": "flask-capture-slow",\n'
        '                     "captureMs": result["captureMs"]})\n'
        '    with frame:')
    campaign = replace_once(campaign,
        '            result.update(decision=decision, captureMs=round((captured_at - started_at) * 1000, 1),\n'
        '                          decisionMs=round((time.monotonic() - captured_at) * 1000, 1))',
        '            result.update(decision=decision, decisionMs=round((time.perf_counter() - decision_started) * 1000, 2))')
    campaign = replace_once(campaign,
        '    process = target = None\n    shortcut = FLASK_SHORTCUT["FlaskShortcut"]',
        '    process = target = None\n'
        '    references.flask_hud_only = flasks_only\n'
        '    shortcut = FLASK_SHORTCUT["FlaskShortcut"]')
    campaign = replace_once(campaign,
        '        disconnect()\n        if tray_process is not None:\n            tray_process.Close()',
        '        references.flask_hud_only = False\n'
        '        hud_capture = getattr(references, "flask_hud_capture", None)\n'
        '        if hud_capture is not None:\n'
        '            hud_capture.close()\n'
        '            references.flask_hud_capture = None\n'
        '        disconnect()\n        if tray_process is not None:\n            tray_process.Close()')
    campaign = replace_once(campaign,
        '            scene = references.classify(fitted)\n'
        '            if scene != "hud-visible":\n'
        '                references.support_entry = None\n'
        '                references.patterns.last_life_sample = None\n'
        '                return {**result, "reason": scene}',
        '            scene = references.classify(fitted)\n'
        '            if scene in ("hud-visible", "inventory-visible"):\n'
        '                read_equipment = getattr(references, "flask_input_snapshot", None)\n'
        '                equipment_stamp = read_equipment() if read_equipment is not None else None\n'
        '                profiles.set_inventory(scene == "inventory-visible", equipment_stamp)\n'
        '                try:\n'
        '                    profiles.observe(fitted, desktop, hwnd, width, height, captured_at)\n'
        '                except (action["Declined"], OSError, *desktop.native_errors):\n'
        '                    pass\n'
        '                if profiles.tooltip_status is not None:\n'
        '                    result["flaskTooltip"] = profiles.tooltip_status\n'
        '            if scene != "hud-visible":\n'
        '                if scene == "inventory-visible":\n'
        '                    references.patterns.known_life_slots.clear()\n'
        '                    references.patterns.partial_life_sample.clear()\n'
        '                    references.patterns.last_trial_fill.clear()\n'
        '                references.support_entry = None\n'
        '                references.patterns.last_life_sample = None\n'
        '                return {**result, "reason": scene}')
    campaign = replace_once(campaign,
        '            ready = references.patterns.charged_flask_slots(fitted)\n'
        '            proposal = references.patterns.flask_only_recovery(ready, life, mana)',
        '            ready = profiles.recovery_slots(references.patterns.charged_flask_slots(fitted), fitted)\n'
        '            for slot in profiles.slots:\n'
        '                references.patterns.partial_life.pop(slot, None)\n'
        '            proposal = references.patterns.flask_only_recovery(ready, life, mana)')
    campaign = replace_once(campaign, '            buff_slot = None\n            timed_slot = None',
        '            if profiles.slots:\n'
        '                decision["profiledFlaskSlots"] = {slot: item.details.kind for slot, item in profiles.slots.items()}\n'
        '                hud_flasks = profiles.hud_flasks(captured_at)\n'
        '                if hud_flasks:\n'
        '                    decision["hudFlasks"] = hud_flasks\n'
        '            buff_slot = None\n            timed_slot = None\n            profiled_utility = None')
    campaign = replace_once(campaign,
        '            if enable_timed_flask and proposal is None and buff_slot is None:\n'
        '                if life.get("state") == "visible" and timed_flask_field(references, entry, owner[1]):',
        '            if enable_timed_flask:\n'
        '                area = timed_flask_area_mode(references, entry, owner[1])\n'
        '                if area is not None:')
    campaign = replace_once(campaign,
        '                    moving = support_move_intent(desktop, hwnd, width, height)\n'
        '                    slot = references.timed_flask.observe(fitted, moving=moving, now=captured_at)\n'
        '                    timed_slot = slot if moving else None\n'
        '                    decision.update(timedFlaskStatus=references.timed_flask.status,\n'
        '                                    timedFlaskSlots=references.timed_flask.proposed_slots, timedFlaskMoveIntent=moving)\n'
        '                else:\n'
        '                    decision["timedFlaskStatus"] = "timed-flask-field-or-life-unverified"',
        '                    timer = references.timed_flask\n'
        '                    slot = timer.observe(fitted, now=captured_at, ignored_slots=profiles.slots)\n'
        '                    if profiles.effect_blocked("speed", captured_at):\n'
        '                        slot = None\n'
        '                    utilities = profiles.utility_slots(\n'
        '                        captured_at, timer.excluded_slots,\n'
        '                        timer.status in ("quicksilver-effect-active", "quicksilver-timing-guard"),\n'
        '                        timer.last_used_slot)\n'
        '                    speed = utilities.get("speed")\n'
        '                    prev = timer.last_used_slot\n'
        '                    if slot is not None and (speed is None or (slot <= prev, slot) < (speed <= prev, speed)):\n'
        '                        utilities["speed"] = slot\n'
        '                    timed_slot = next(iter(utilities.values()), None)\n'
        '                    profiled_utility = timed_slot if timed_slot in profiles.slots else None\n'
        '                    decision.update(timedFlaskStatus=timer.status, timedFlaskSlots=timer.proposed_slots,\n'
        '                                    timedFlaskArea=area, readyUtilitySlots=utilities)\n'
        '                else:\n'
        '                    decision["timedFlaskStatus"] = "timed-flask-area-unverified"')
    campaign = replace_once(campaign,
        '            if timed_slot is not None and not support_move_intent(desktop, hwnd, width, height):\n'
        '                return {**result, "reason": "timed-flask-move-intent-changed"}\n', '')
    campaign = replace_once(campaign,
        '                    elif timed_slot is not None:\n                        references.timed_flask.record(time.monotonic(), slot=confirmed_slot)',
        '                    elif proposal is None and timed_slot is not None:\n'
        '                        if profiled_utility is None:\n'
        '                            references.timed_flask.record(time.monotonic(), slot=confirmed_slot)\n'
        '                        elif confirmed_slot is not None and profiles.is_speed(confirmed_slot):\n'
        '                            references.timed_flask.last_used_slot = confirmed_slot')
    campaign = replace_once(campaign,
        '                    confirmed_slot = decision.get("flaskSlot") if result.get("releaseSent") is True else None',
        '                    confirmed_slot = decision.get("flaskSlot") if result.get("releaseSent") is True else None\n'
        '                    if confirmed_slot is not None:\n'
        '                        profiles.record(confirmed_slot, time.monotonic())')
    campaign = replace_once(campaign,
        '            if timed_slot is not None:\n                reason = "timed-flask-input-delivered"',
        '            if proposal is None and buff_slot is None and timed_slot is not None:\n'
        '                reason = "timed-flask-input-delivered"')
    campaign = replace_once(campaign,
        '        sleep(.05 if under_pressure or (support_mode and result.get("foreground") is True) else .2)',
        '        if support_mode and result["ok"] and reason in ("flasks-only-input-delivered",\n'
        '                                                       "timed-flask-input-delivered"):\n'
        '            # Recheck every effect on a fresh HUD immediately after releasing the key.\n'
        '            continue\n'
        '        sleep(.05 if under_pressure or (support_mode and result.get("foreground") is True) else .2)')
    timed = replace_once(timed, 'def observe(self, frame, *, moving, now):',
                                'def observe(self, frame, *, now, ignored_slots=()):')
    timed = replace_once(timed, 'MIN_REUSE_SECONDS = 6.0', 'INPUT_SETTLE_SECONDS = 1.25\nUNCHANGED_FILL_RETRY_SECONDS = 5.0')
    timed = replace_once(timed, 'now - self.last_use < MIN_REUSE_SECONDS', 'now - self.last_use < INPUT_SETTLE_SECONDS')
    timed = replace_once(timed, '        self.last_seen_effect = None\n',
                                '        self.last_seen_effect = None\n'
                                '        self.retry_slots = {}\n'
                                '        self.liquid_by_slot = {}\n')
    timed = replace_once(timed, '        self.proposed_slots = ()\n        if frame.size',
                                '        self.proposed_slots = ()\n        self.liquid_by_slot = {}\n        if frame.size')
    timed = replace_once(timed, '225, 513, 242, 526', '225, 493, 242, 502')
    timed = replace_once(timed, 'center - 8, 513, center + 9, 526', 'center - 8, 493, center + 9, 502')
    timed = replace_once(timed,
        '            self.crest = ready.crop((225, 493, 242, 502))',
        '            self.crest = ready.crop((225, 493, 242, 502))\n'
        '            self.emblem = ready.crop((228, 512, 239, 524))')
    timed = replace_once(timed,
        '            if error(frame, (center - 8, 493, center + 9, 502), self.crest) > 13:\n'
        '                continue\n'
        '            recognized.append(center)',
        '            if slot in ignored_slots or error(frame, (center - 8, 493, center + 9, 502), self.crest) > 13:\n'
        '                continue\n'
        '            if min(error(frame, (center + dx - 5, 512, center + dx + 6, 524), self.emblem)\n'
        '                   for dx in (-1, 0, 1)) > 16:\n'
        '                continue\n'
        '            recognized.append(center)')
    timed = replace_once(timed,
        '            green = sum(g >= 95 and g - r >= 35 and g - b >= 22\n'
        '                        for r, g, b in (pixels[x, QUICKSILVER_HALF_CHARGE_ROW]\n'
        '                                        for x in range(center - 8, center + 9)))\n'
        '            if green >= 3:',
        '            green_rows = [\n'
        '                sum(g >= 95 and g - r >= 35 and g - b >= 22\n'
        '                    for r, g, b in (pixels[x, y] for x in range(center - 8, center + 9)))\n'
        '                for y in range(524, 530)\n'
        '            ]\n'
        '            liquid = sum(green_rows) if max(green_rows) >= 3 else 0\n'
        '            self.liquid_by_slot[slot] = liquid\n'
        '            if not liquid:\n'
        '                self.retry_slots.pop(slot, None)\n'
        '            previous, retry_at = self.retry_slots.get(slot, (0, 0))\n'
        '            if liquid and (now >= retry_at or liquid > previous):')
    timed = replace_once(timed, '            self.last_used_slot = slot\n',
                                '            self.last_used_slot = slot\n'
                                '            self.retry_slots[slot] = (self.liquid_by_slot.get(slot, 0),\n'
                                '                                      now + UNCHANGED_FILL_RETRY_SECONDS)\n')
    timed = replace_once(timed, '        elif not moving:\n'
                                '            self.status = "quicksilver-waiting-for-movement"\n', '')
    timed = replace_once(timed, '# A base Quicksilver uses 30 of 60 charges. Its liquid reaches this row\n'
                                '# after one use from full, on both the reference and the live 960×540 HUD.\n'
                                'QUICKSILVER_HALF_CHARGE_ROW = 518\n', '')
    return campaign, timed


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
        for name in FLASK_PROFILES:
            shutil.copyfile(ENTRY.with_name(name), stage_root / name)
        shutil.copyfile(LIFE_RECOVERY, stage_root / LIFE_RECOVERY.name)
        shutil.copyfile(FLASK_CAPTURE, stage_root / FLASK_CAPTURE.name)
        patterns = stage_root / "poe-play-patterns.py"
        with patterns.open("a", encoding="utf-8") as installed:
            installed.write(
                '\n\nPlayPatterns = runpy.run_path(str(ROOT / "poe-life-flask-recovery.py"))'
                '["with_partial_life_recovery"](PlayPatterns, FLASK_SLOT_CENTERS, usable_resource)\n'
            )
        shutil.copyfile(source / "poe-flask-shortcut.py", stage_root / "poe-flask-shortcut-core.py")
        shutil.copyfile(HOTKEY, stage_root / "poe-flask-shortcut.py")
        shutil.copyfile(HOTKEY_CONTROL, stage_root / HOTKEY_CONTROL.name)
        # The campaign already loads the shortcut by filename. Use the active
        # trigger in its ready receipt while supporting the legacy default.
        campaign, timed_flasks = integrate_profiles(campaign, timed_flasks)
        campaign = replace_once(campaign,
            'FLASK_SHORTCUT["run_sequence"](desktop, hwnd, allowed, action["Declined"], receipt)',
            'FLASK_SHORTCUT["run_sequence"](desktop, hwnd, allowed, action["Declined"], receipt,\n'
            '                                               physical_control=shortcut.physical_control)')
        (stage_root / "poe-campaign.py").write_text(campaign.replace(
            '"trigger": "middle-down", "reason": "flask-shortcut-ready"',
            '"trigger": FLASK_SHORTCUT.get("TRIGGER_NAME", "middle-down"), "reason": "flask-shortcut-ready"',
        ), encoding="utf-8")
        (stage_root / "poe-timed-flask.py").write_text(timed_flasks, encoding="utf-8")
        shutil.copyfile(ENTRY, stage_root / ENTRY.name)
        curate_templates(source / "report" / "evidence", stage_root / "report" / "evidence")
        manifest = {"python": "3.11.9", "architecture": "x64", "dependencies": DEPENDENCIES,
                    "templates": len(FRAME_TEMPLATES) + len(NATIVE_TEMPLATES) + len(ATLAS_SIZES)}
        (stage_root / MANIFEST).write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
        subprocess.run([str(stage_root / "python.exe"), "-B", "-u", "-X", "utf8", str(stage_root / ENTRY.name), "--probe"],
                       cwd=stage_root, check=True, timeout=30)
        subprocess.run([str(stage_root / "python.exe"), "-B", "-X", "utf8", str(ENTRY.with_name("test-flask-areas.py"))],
                       cwd=stage_root, check=True, timeout=30)
        subprocess.run([str(stage_root / "python.exe"), "-B", "-X", "utf8", str(ENTRY.with_name("test-flask-capture.py"))],
                       cwd=stage_root, check=True, timeout=30)
        subprocess.run([str(stage_root / "python.exe"), "-B", "-X", "utf8", str(ENTRY.with_name("test-flask-hotkey.py"))],
                       cwd=stage_root, check=True, timeout=30)
        subprocess.run([str(stage_root / "python.exe"), "-B", "-X", "utf8",
                        str(ENTRY.with_name("test-life-flask-recovery.py"))],
                       cwd=stage_root, check=True, timeout=30)
        subprocess.run([str(stage_root / "python.exe"), "-B", "-X", "utf8",
                        str(ENTRY.with_name("test-flask-profiles.py"))],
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
