"""Check the staged worker shortcut without sending desktop input."""

from pathlib import Path
from types import SimpleNamespace
import os
import runpy
import unittest
from unittest.mock import patch


WORKER = Path(__file__).resolve().parents[2] / "out" / "payload" / "worker"
TARGET = (42, (3, 123))
CTRL, SHIFT, F8, MIDDLE, SIDE_1 = 0x11, 0x10, 0x77, 0x04, 0x05


def campaign_module(setting):
    with patch.dict(os.environ, POE_FLASK_HOTKEY=setting):
        return runpy.run_path(str(WORKER / "poe-campaign.py"))


class Desktop:
    def __init__(self):
        self.keys = set()
        self.focused = True
        self.now = 0.0
        self.sent = []
        self.win32api = SimpleNamespace(GetAsyncKeyState=lambda key: 0x8000 if key in self.keys else 0,
                                        GetCursorPos=lambda: (12, 24))
        self.win32gui = SimpleNamespace(ScreenToClient=lambda hwnd, point: point)

    def foreground(self, hwnd):
        return self.focused

    def screen_point(self, hwnd, point):
        return point

    def mouse_events(self, *, right=False):
        return (2, "right-down", "right-up") if right else (1, "left-down", "left-up")

    def key_events(self, key):
        return key, "t-down", "t-up"

    def send(self, event):
        self.sent.append((event, self.now, set(self.keys)))
        return True


class FlaskHotkeyTests(unittest.TestCase):
    def setUp(self):
        self.desktop = Desktop()

    def watch(self, value):
        module = campaign_module(value)["FLASK_SHORTCUT"]
        return module["FlaskShortcut"](self.desktop, lambda: TARGET, clock=lambda: self.desktop.now)

    def sample(self, watch, *keys):
        self.desktop.keys = set(keys)
        watch.sample()

    def test_default_and_mouse_button_only(self):
        for value, keys in (("131072:4", (CTRL, MIDDLE)), ("0:5", (SIDE_1,))):
            with self.subTest(value=value):
                watch = self.watch(value)
                self.sample(watch)
                self.sample(watch, *keys)
                self.assertTrue(watch.take(TARGET))

    def test_keyboard_chord_replaces_default_and_rearms_on_release(self):
        watch = self.watch("196608:119")
        self.sample(watch, CTRL)
        self.sample(watch, CTRL, MIDDLE)
        self.assertFalse(watch.take(TARGET))
        self.sample(watch, CTRL, F8)
        self.sample(watch, CTRL, SHIFT, F8)
        self.assertFalse(watch.take(TARGET))
        self.sample(watch, CTRL, SHIFT)
        self.sample(watch, CTRL, SHIFT, F8)
        self.assertTrue(watch.take(TARGET))
        watch.finish()
        self.sample(watch, CTRL, SHIFT, F8)
        self.assertFalse(watch.take(TARGET))
        self.sample(watch, CTRL, SHIFT)
        self.sample(watch, CTRL, SHIFT, F8)
        self.desktop.focused = False
        self.sample(watch, CTRL, SHIFT, F8)
        self.assertFalse(watch.take(TARGET))

    def test_shift_releases_before_original_click_and_t_sequence(self):
        module = campaign_module("65536:119")["FLASK_SHORTCUT"]
        self.assertEqual((module["SHORTCUT_NAME"], module["TRIGGER_NAME"]), ("Shift+F8", "key-down"))
        self.desktop.keys = {SHIFT, F8}

        def advance(seconds):
            self.desktop.now += seconds
            if self.desktop.now >= .1:
                self.desktop.keys.clear()

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                               clock=lambda: self.desktop.now, wait=advance)
        events, times, keys = zip(*self.desktop.sent)
        self.assertEqual(events, ("right-down", "right-up", "t-down", "t-up", "left-down", "left-up"))
        self.assertGreaterEqual(times[0], .1)
        self.assertAlmostEqual(times[4] - times[3], 2)
        self.assertFalse(any(keys))

    def test_campaign_reports_configured_trigger_and_can_disable_it(self):
        session = campaign_module("196608:119")["run_support_session"]
        for enabled in ("1", "0"):
            receipts = []
            with patch.dict(os.environ, POE_FLASK_SHORTCUT=enabled, POE_FLASK_STOP_FILE=""), patch.dict(
                    session.__globals__, emit_result=receipts.append, campaign_loop=lambda *_args, **_options: 0):
                self.assertEqual(session(None, None, None, self.desktop, flasks_only=True), 0)
            shortcuts = [receipt for receipt in receipts if receipt["reason"] == "flask-shortcut-ready"]
            if enabled == "1":
                self.assertEqual([(receipt["shortcut"], receipt["trigger"]) for receipt in shortcuts],
                                 [("Ctrl+Shift+F8", "key-down")])
            else:
                self.assertFalse(shortcuts)


if __name__ == "__main__":
    unittest.main()
