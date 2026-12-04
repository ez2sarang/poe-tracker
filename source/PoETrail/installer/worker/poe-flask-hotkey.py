"""Run the tray shortcut in the active game window."""

import os
from contextlib import nullcontext
from pathlib import Path
import runpy
from time import perf_counter, sleep


CORE = runpy.run_path(str(Path(__file__).with_name("poe-flask-shortcut-core.py")))
CONTROL_STATE = runpy.run_path(str(Path(__file__).with_name("poe-shortcut-control.py")))
CONTROL = CORE["CONTROL"]
SHIFT = 0x10
ALT = 0x12
MODIFIERS = ((0x20000, CONTROL, "Ctrl"), (0x10000, SHIFT, "Shift"), (0x40000, ALT, "Alt"))
WINDOWS_KEYS = (0x5B, 0x5C)
MOUSE_KEYS = {0x04: "MiddleClick", 0x05: "Mouse4", 0x06: "Mouse5"}
T_KEY = ord("T")
DEFAULT_TIMING_MS = (150, 220, 2500)
T_CONTROL_SETTLE = .075
T_INPUT_WAIT = .8
RELEASE_TIMEOUT = 3.0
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


def shortcut_timing_ms(value):
    parts = value.split(":")
    if len(parts) == 3 and all(part.isascii() and part.isdecimal() for part in parts):
        try:
            before, hold, after = map(int, parts)
        except ValueError:
            return DEFAULT_TIMING_MS
        if 0 <= before <= 10000 and 10 <= hold <= 5000 and 0 <= after <= 30000:
            return before, hold, after
    return DEFAULT_TIMING_MS


KEY, REQUIRED, SHORTCUT_NAME = configuration(os.environ.get("POE_FLASK_HOTKEY", "131072:4"))
BEFORE_T, T_HOLD, AFTER_T = (ms / 1000 for ms in shortcut_timing_ms(os.environ.get("POE_FLASK_SHORTCUT_TIMING", "")))
TRIGGER_NAME = "middle-down" if KEY == CORE["MOUSE_MIDDLE"] else "mouse-down" if KEY in MOUSE_KEYS else "key-down"
EXCLUDED = tuple(code for _, code, _ in MODIFIERS if code not in REQUIRED) + WINDOWS_KEYS
IMMEDIATE_MOUSE = KEY in MOUSE_KEYS and REQUIRED == (CONTROL,)


class FlaskShortcut(CORE["FlaskShortcut"]):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.physical_control = CONTROL_STATE["PhysicalControl"]() if IMMEDIATE_MOUSE else None
        self.equipment_input = CONTROL_STATE["FlaskEquipmentInput"]()
        self.enabled = os.environ.get("POE_FLASK_SHORTCUT", "1") != "0"

    def watch(self):
        with self.equipment_input.listen(self.desktop, self.physical_control if self.enabled else None):
            super().watch()

    def sample(self):
        target = self.target_reader()
        foreground = target is not None and self.desktop.foreground(target[0])
        self.equipment_input.follow(target[0] if foreground else None)
        if self.equipment_input.attached:
            self.desktop.win32gui.PumpWaitingMessages()
        if not self.enabled:
            return
        if not foreground:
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


def run_sequence(desktop, hwnd, allowed, declined, receipt, *, physical_control=None, clock=perf_counter, wait=sleep):
    started = clock()
    receipt["shortcutStepMs"] = {}
    receipt["shortcutReleaseMs"] = {}
    receipt["triggerHeldAtStart"] = held(desktop, KEY)

    def require_context():
        if not allowed():
            raise declined("flask-shortcut-context-changed")

    def delay(seconds):
        deadline = clock() + seconds
        while True:
            require_context()
            remaining = deadline - clock()
            if remaining <= 0:
                return
            wait(min(.02, remaining))

    def held_keys(keys):
        return tuple(key for key in keys if held(desktop, key))

    def await_release(keys, *, deadline=None, reason="flask-shortcut-release-timeout"):
        if deadline is None:
            deadline = clock() + RELEASE_TIMEOUT
        while True:
            require_context()
            if not held_keys(keys):
                return
            remaining = deadline - clock()
            if remaining <= 0:
                raise declined(reason)
            wait(min(.02, remaining))

    def tap(name, events, blocked, hold, *, mouse=False, deadline=None):
        key, down, up = events
        require_context()
        conflicts = held_keys((key, *blocked))
        if conflicts:
            if name == "t":
                return None, conflicts
            raise declined("flask-shortcut-input-held")
        neutral_t = name == "t" and IMMEDIATE_MOUSE and held(desktop, CONTROL)
        control = CONTROL_STATE["plain_control"](desktop, physical_control, held, allowed, declined)
        with control if IMMEDIATE_MOUSE else nullcontext():
            if neutral_t:
                # Let the game observe plain T on its own frames, apart from Ctrl+T.
                delay(T_CONTROL_SETTLE)
            require_context()
            if mouse:
                point = desktop.win32api.GetCursorPos()
                client = desktop.win32gui.ScreenToClient(hwnd, point)
                if desktop.screen_point(hwnd, client) != point or desktop.win32api.GetCursorPos() != point:
                    raise declined("flask-shortcut-pointer-changed")
                require_context()
            if name == "t":
                if clock() >= deadline:
                    raise declined("flask-shortcut-input-held")
                conflicts = held_keys((key, *modifiers))
                if conflicts:
                    return None, conflicts
            if not desktop.send(down):
                raise declined("flask-shortcut-input-unavailable")
            receipt["inputEvents"] += 1
            receipt["shortcutStepMs"][name] = round(1000 * (clock() - started))
            try:
                delay(hold)
            finally:
                receipt["releaseSent"] = desktop.send(up)
                released_at = clock()
                if not receipt["releaseSent"]:
                    raise declined("flask-shortcut-release-rejected")
                receipt["shortcutReleaseMs"][name] = round(1000 * (released_at - started))
            receipt["shortcutSteps"].append(name)
            if neutral_t:
                delay(min(T_CONTROL_SETTLE, AFTER_T))
        return released_at, ()

    modifiers = (CONTROL, SHIFT, ALT, *WINDOWS_KEYS)
    without_control = (SHIFT, ALT, *WINDOWS_KEYS)
    right_blocked = without_control if CONTROL in REQUIRED else modifiers
    # Non-mouse bindings still wait for their modifiers to avoid modified taps.
    await_release(tuple(key for key in (SHIFT, ALT) if key in REQUIRED))
    right_released_at, _ = tap("right-click", desktop.mouse_events(right=True), right_blocked, CORE["INPUT_HOLD"], mouse=True)
    delay(max(0, right_released_at + BEFORE_T - clock()))
    if not IMMEDIATE_MOUSE:
        await_release((*REQUIRED, T_KEY) if KEY == T_KEY else REQUIRED)
    blocked = without_control if IMMEDIATE_MOUSE else modifiers
    deadline = clock() + T_INPUT_WAIT
    t_events = desktop.key_events(T_KEY)
    retried_control = False
    while True:
        released_at, conflicts = tap("t", t_events, blocked, T_HOLD, deadline=deadline)
        if released_at is not None:
            break
        receipt["shortcutDeferredKeys"] = list(conflicts)
        if clock() >= deadline:
            raise declined("flask-shortcut-input-held")
        if IMMEDIATE_MOUSE and conflicts == (CONTROL,) and not retried_control:
            # A held Ctrl can reassert itself during the game's neutral frames.
            retried_control = True
            continue
        await_release(conflicts, deadline=deadline, reason="flask-shortcut-input-held")
    delay(max(0, released_at + AFTER_T - clock()))
    tap("left-click", desktop.mouse_events(), blocked, CORE["INPUT_HOLD"], mouse=True)
