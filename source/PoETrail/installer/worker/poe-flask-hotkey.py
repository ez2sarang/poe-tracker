"""Configure the tray worker's trigger while keeping the campaign's input sequence."""

import os
from pathlib import Path
import runpy
from time import monotonic, sleep


CORE = runpy.run_path(str(Path(__file__).with_name("poe-flask-shortcut-core.py")))
CONTROL = CORE["CONTROL"]
SHIFT = 0x10
ALT = 0x12
MODIFIERS = ((0x20000, CONTROL, "Ctrl"), (0x10000, SHIFT, "Shift"), (0x40000, ALT, "Alt"))
WINDOWS_KEYS = (0x5B, 0x5C)
MOUSE_KEYS = {0x04: "MiddleClick", 0x05: "Mouse4", 0x06: "Mouse5"}
held = CORE["held"]


def configuration(value):
    mask, key = map(int, value.split(":"))
    if mask & ~0x70000:
        raise ValueError("Invalid flask shortcut modifiers")
    if key in MOUSE_KEYS:
        name = MOUSE_KEYS[key]
    elif key == 0x20:
        name = "Space"
    elif 0x30 <= key <= 0x39 or 0x41 <= key <= 0x5A:
        name = chr(key)
    elif 0x70 <= key <= 0x7B:
        name = f"F{key - 0x6F}"
    else:
        raise ValueError("Invalid flask shortcut key")
    included = [(code, label) for flag, code, label in MODIFIERS if mask & flag]
    return key, tuple(code for code, _ in included), "+".join([label for _, label in included] + [name])


KEY, REQUIRED, SHORTCUT_NAME = configuration(os.environ.get("POE_FLASK_HOTKEY", "131072:4"))
TRIGGER_NAME = "middle-down" if KEY == CORE["MOUSE_MIDDLE"] else "mouse-down" if KEY in MOUSE_KEYS else "key-down"
EXCLUDED = tuple(code for _, code, _ in MODIFIERS if code not in REQUIRED) + WINDOWS_KEYS


class ConfiguredShortcut(CORE["FlaskShortcut"]):
    def sample(self):
        target = self.target_reader()
        if target is None or not self.desktop.foreground(target[0]):
            self.reset_chord()
            return
        trigger_down = held(self.desktop, KEY)
        required_down = all(held(self.desktop, code) for code in REQUIRED)
        excluded_down = any(held(self.desktop, code) for code in EXCLUDED)
        with self.lock:
            pressed = trigger_down and not self.middle_was_down
            self.middle_was_down = trigger_down
            if self.busy or excluded_down:
                self.pending = None
                self.ready.clear()
            elif pressed and required_down:
                self.pending = target, self.clock()
                self.ready.set()


if SHORTCUT_NAME == CORE["SHORTCUT_NAME"]:
    FlaskShortcut = CORE["FlaskShortcut"]
    run_sequence = CORE["run_sequence"]
else:
    FlaskShortcut = ConfiguredShortcut

    def run_sequence(desktop, hwnd, allowed, declined, receipt, *, clock=monotonic, wait=sleep):
        # The existing right-click permits Ctrl. Let selected Shift and Alt go
        # before that click so they cannot change its action in the game.
        release_first = tuple(code for code in (SHIFT, ALT) if code in REQUIRED)
        deadline = clock() + CORE["CONTROL_RELEASE_GRACE"]
        while any(held(desktop, code) for code in release_first):
            if not allowed():
                raise declined("flask-shortcut-context-changed")
            remaining = deadline - clock()
            if remaining <= 0:
                raise declined("flask-shortcut-input-held")
            wait(min(.02, remaining))
        if CONTROL not in REQUIRED and held(desktop, CONTROL):
            raise declined("flask-shortcut-input-held")
        CORE["run_sequence"](desktop, hwnd, allowed, declined, receipt, clock=clock, wait=wait)
