"""Check the staged worker shortcut without sending desktop input."""

from pathlib import Path
from types import SimpleNamespace
import os
import runpy
import sys
import unittest
from unittest.mock import patch


WORKER = Path(sys.executable).parent
TARGET = (42, (3, 123))
CTRL, SHIFT, F8, MIDDLE, SIDE_1 = 0x11, 0x10, 0x77, 0x04, 0x05
LEFT_CTRL, RIGHT_CTRL = 0xA2, 0xA3


def campaign_module(setting, timing=""):
    with patch.dict(os.environ, POE_FLASK_HOTKEY=setting, POE_FLASK_SHORTCUT_TIMING=timing):
        return runpy.run_path(str(WORKER / "poe-campaign.py"))


class Desktop:
    def __init__(self):
        self.keys = set()
        self.focused = True
        self.now = 0.0
        self.sent = []
        self.win32api = SimpleNamespace(GetAsyncKeyState=self.key_state,
                                        GetCursorPos=lambda: (12, 24))
        self.win32gui = SimpleNamespace(ScreenToClient=lambda hwnd, point: point)

    def foreground(self, hwnd):
        return self.focused

    def key_state(self, key):
        down = key in self.keys or (key == CTRL and bool(self.keys.intersection((LEFT_CTRL, RIGHT_CTRL))))
        return 0x8000 if down else 0

    def screen_point(self, hwnd, point):
        return point

    def mouse_events(self, *, right=False):
        return (2, "right-down", "right-up") if right else (1, "left-down", "left-up")

    def key_events(self, key):
        if key in (LEFT_CTRL, RIGHT_CTRL):
            return key, (key, "down"), (key, "up")
        return key, "t-down", "t-up"

    def send(self, event):
        self.sent.append((event, self.now, set(self.keys)))
        if isinstance(event, tuple):
            key, direction = event
            if direction == "down":
                self.keys.add(key)
            else:
                self.keys.discard(key)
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

    def test_inventory_input_only_counts_clicks_in_equipment_regions(self):
        watcher = self.watch("131072:4").equipment_input
        self.assertIsNone(watcher.snapshot())
        watcher.listening = True
        for buttons in (0, 0x0400, 0x0800):
            watcher.observe(buttons, (210, 518))
            watcher.observe(buttons, (700, 200))
        watcher.observe(0x0001, (380, 280))
        self.assertEqual(watcher.snapshot(), (0, 0))
        watcher.observe(0x0002, (210, 518))
        watcher.observe(0x0004, (760, 250))
        self.assertEqual(watcher.snapshot(), (1, 1))
        watcher.observe(0x0008, (210, 518))
        self.assertEqual(watcher.snapshot(), (1, 2))

    def test_equipment_subscription_is_limited_to_foreground_game(self):
        watch = self.watch("131072:4")
        registrations = []
        watcher = watch.equipment_input
        watcher.registration = lambda window: registrations.append(window) or True
        self.desktop.focused = False
        self.sample(watch)
        self.assertEqual(registrations, [])
        self.assertIsNone(watcher.snapshot())
        self.desktop.focused = True
        self.sample(watch)
        before_focus_change = watcher.snapshot()
        self.sample(watch)
        self.desktop.focused = False
        self.sample(watch)
        self.assertIsNone(watcher.snapshot())
        self.desktop.focused = True
        self.sample(watch)
        self.assertEqual(registrations, [TARGET[0], None, TARGET[0]])
        self.assertGreater(watcher.snapshot()[1], before_focus_change[1])

    def test_equipment_subscription_recovers_from_transient_failure(self):
        module = campaign_module("131072:4")["FLASK_SHORTCUT"]
        watcher = module["CONTROL_STATE"]["FlaskEquipmentInput"](clock=lambda: self.desktop.now)
        results = iter((False, True))
        watcher.registration = lambda _window: next(results)
        watcher.follow(TARGET[0])
        self.assertIsNone(watcher.snapshot())
        self.desktop.now = .5
        watcher.follow(TARGET[0])
        self.assertIsNone(watcher.snapshot())
        self.desktop.now = 1
        watcher.follow(TARGET[0])
        self.assertEqual(watcher.snapshot(), (1, 2))

    def test_disabled_shortcut_still_pumps_equipment_events(self):
        with patch.dict(os.environ, POE_FLASK_SHORTCUT="0"):
            watch = self.watch("131072:4")
        pumped = []
        self.desktop.win32gui.PumpWaitingMessages = lambda: pumped.append(True)
        watch.equipment_input.attached = True
        self.sample(watch)
        self.sample(watch, CTRL, MIDDLE)
        self.assertEqual(len(pumped), 2)
        self.assertFalse(watch.take(TARGET))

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
        self.assertAlmostEqual(times[2] - times[1], .15)
        self.assertAlmostEqual(times[4] - times[3], 2.5)
        self.assertFalse(any(keys))

    def held_mouse(self, *sides, timing=""):
        module = campaign_module("131072:4", timing)["FLASK_SHORTCUT"]
        self.desktop.keys = {MIDDLE, *sides}
        control = module["CONTROL_STATE"]["PhysicalControl"]()
        control.listening = True
        for key in sides:
            control.observe(key, 0, 1)
        return module, control

    def sequence_events(self):
        return [row for row in self.desktop.sent if isinstance(row[0], str)]

    def test_timing_limits_and_invalid_values_restore_all_three_defaults(self):
        parse = campaign_module("131072:4")["FLASK_SHORTCUT"]["shortcut_timing_ms"]
        self.assertEqual(parse("0:10:0"), (0, 10, 0))
        self.assertEqual(parse("10000:5000:30000"), (10000, 5000, 30000))
        for value in ("", "123:45", "1:100:500:3", "12:-20:3", "-1:200:100", "5:30:-1",
                      "10001:100:500", "2:9:5", "2:5001:3", "3:30:30001", "15:20.5:300", "15:x:300"):
            with self.subTest(value=value):
                self.assertEqual(parse(value), (150, 220, 2500))

    def test_tray_timings_are_measured_from_the_preceding_release(self):
        for setting, expected in (("351:456:789", (351, 456, 789)), ("0:10:0", (0, 10, 0)),
                                  ("22:broken:700", (150, 220, 2500))):
            with self.subTest(setting=setting):
                self.desktop = Desktop()
                module, control = self.held_mouse(LEFT_CTRL, timing=setting)
                receipt = {"inputEvents": 0, "shortcutSteps": []}

                def advance(seconds):
                    self.desktop.now += seconds

                module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                                       physical_control=control, clock=lambda: self.desktop.now, wait=advance)
                pressed = receipt["shortcutStepMs"]
                released = receipt["shortcutReleaseMs"]
                before, hold, after = expected
                self.assertEqual(pressed["t"] - released["right-click"], before + 75)
                self.assertEqual(released["t"] - pressed["t"], hold)
                self.assertEqual(pressed["left-click"] - released["t"], after)

    def test_completes_while_control_and_wheel_are_still_held(self):
        module, control = self.held_mouse(LEFT_CTRL)

        def advance(seconds):
            self.desktop.now += seconds

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                               physical_control=control, clock=lambda: self.desktop.now, wait=advance)
        events, times, keys = zip(*self.sequence_events())
        self.assertEqual(events, ("right-down", "right-up", "t-down", "t-up", "left-down", "left-up"))
        self.assertEqual(times[0], 0)
        self.assertAlmostEqual(times[2], .205 + module["T_CONTROL_SETTLE"])
        self.assertAlmostEqual(times[3] - times[2], .22)
        self.assertAlmostEqual(times[4] - times[3], 2.5)
        self.assertEqual(receipt["shortcutStepMs"], {"right-click": 0, "t": 280, "left-click": 3000})
        self.assertEqual(receipt["shortcutReleaseMs"], {"right-click": 55, "t": 500, "left-click": 3055})
        self.assertEqual(keys, ({MIDDLE},) * len(events))
        self.assertEqual(self.desktop.keys, {LEFT_CTRL, MIDDLE})
        self.assertEqual(receipt["shortcutSteps"], ["right-click", "t", "left-click"])
        self.assertTrue(receipt["triggerHeldAtStart"])
        ctrl_ups = [when for event, when, _ in self.desktop.sent if event == (LEFT_CTRL, "up")]
        ctrl_downs = [when for event, when, _ in self.desktop.sent if event == (LEFT_CTRL, "down")]
        self.assertAlmostEqual(times[2] - ctrl_ups[1], module["T_CONTROL_SETTLE"])
        self.assertAlmostEqual(ctrl_downs[1] - times[3], module["T_CONTROL_SETTLE"])

    def test_physical_release_during_t_does_not_leave_either_control_stuck(self):
        module, control = self.held_mouse(LEFT_CTRL, RIGHT_CTRL)

        def advance(seconds):
            self.desktop.now += seconds
            if self.desktop.now >= .35:
                control.observe(CTRL, 0x03, 1)
                self.desktop.keys.discard(RIGHT_CTRL)

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                               physical_control=control, clock=lambda: self.desktop.now, wait=advance)
        self.assertTrue(all(keys == {MIDDLE} for _, _, keys in self.sequence_events()))
        self.assertEqual(self.desktop.keys, {LEFT_CTRL, MIDDLE})

    def test_does_not_take_over_physical_t_pressed_during_neutral_delay(self):
        module, control = self.held_mouse(LEFT_CTRL)

        def advance(seconds):
            self.desktop.now += seconds
            if self.desktop.now >= .24:
                self.desktop.keys.add(ord("T"))

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        with self.assertRaisesRegex(ValueError, "flask-shortcut-input-held"):
            module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                                   physical_control=control, clock=lambda: self.desktop.now, wait=advance)
        self.assertEqual(receipt["shortcutSteps"], ["right-click"])
        self.assertEqual(receipt["shortcutDeferredKeys"], [ord("T")])
        self.assertEqual([entry[0] for entry in self.sequence_events()], ["right-down", "right-up"])
        self.assertEqual(self.desktop.keys, {LEFT_CTRL, MIDDLE, ord("T")})

    def test_retries_t_once_control_is_released_without_repeating_right_click(self):
        module, control = self.held_mouse(LEFT_CTRL)

        def advance(seconds):
            self.desktop.now += seconds
            if .255 <= self.desktop.now < .4:
                self.desktop.keys.add(LEFT_CTRL)
            elif self.desktop.now >= .4:
                self.desktop.keys.discard(LEFT_CTRL)
                control.observe(CTRL, 0x01, 1)

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                               physical_control=control, clock=lambda: self.desktop.now, wait=advance)
        events, times, keys = zip(*self.sequence_events())
        self.assertEqual(events, ("right-down", "right-up", "t-down", "t-up", "left-down", "left-up"))
        self.assertEqual(times[0], 0)
        self.assertGreaterEqual(times[2], .4)
        self.assertAlmostEqual(times[4] - times[3], 2.5)
        self.assertEqual(keys, ({MIDDLE},) * len(events))
        self.assertEqual(receipt["shortcutDeferredKeys"], [CTRL])

    def test_one_ctrl_reassertion_retries_plain_t_without_waiting_for_physical_release(self):
        module, control = self.held_mouse(LEFT_CTRL)
        reasserted = False

        def advance(seconds):
            nonlocal reasserted
            self.desktop.now += seconds
            if not reasserted and self.desktop.now >= .245:
                self.desktop.keys.add(LEFT_CTRL)
                reasserted = True

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                               physical_control=control, clock=lambda: self.desktop.now, wait=advance)
        events, times, keys = zip(*self.sequence_events())
        self.assertEqual(events, ("right-down", "right-up", "t-down", "t-up", "left-down", "left-up"))
        self.assertEqual(keys, ({MIDDLE},) * 6)
        self.assertEqual(receipt["shortcutDeferredKeys"], [CTRL])
        self.assertAlmostEqual(times[2], .355)
        self.assertAlmostEqual(times[4] - times[3], 2.5)
        self.assertEqual(self.desktop.keys, {MIDDLE, LEFT_CTRL})

    def test_repeated_ctrl_or_mixed_modifier_conflict_is_bounded(self):
        for extra, expected_ups in ((set(), 3), ({SHIFT}, 2)):
            with self.subTest(extra=extra):
                self.desktop = Desktop()
                module, control = self.held_mouse(LEFT_CTRL)

                def advance(seconds):
                    self.desktop.now += seconds
                    if self.desktop.now >= .245:
                        self.desktop.keys.update({LEFT_CTRL, *extra})

                receipt = {"inputEvents": 0, "shortcutSteps": []}
                with self.assertRaisesRegex(ValueError, "flask-shortcut-input-held"):
                    module["run_sequence"](self.desktop, TARGET[0], lambda: True, ValueError, receipt,
                                           physical_control=control, clock=lambda: self.desktop.now, wait=advance)
                self.assertAlmostEqual(self.desktop.now, .205 + .8)
                self.assertEqual(receipt["shortcutSteps"], ["right-click"])
                self.assertEqual(receipt["shortcutDeferredKeys"], [CTRL, *extra])
                self.assertEqual(sum(event == (LEFT_CTRL, "up") for event, _, _ in self.desktop.sent), expected_ups)

    def test_keydown_rechecks_modifiers_even_if_control_was_already_released(self):
        module, control = self.held_mouse()
        sampled_t = False

        def key_state(key):
            nonlocal sampled_t
            if key == ord("T"):
                sampled_t = True
            return self.desktop.key_state(key)

        def allowed():
            if sampled_t:
                self.desktop.keys.add(SHIFT)
            return True

        def advance(seconds):
            self.desktop.now += seconds

        self.desktop.win32api.GetAsyncKeyState = key_state
        receipt = {"inputEvents": 0, "shortcutSteps": []}
        with self.assertRaisesRegex(ValueError, "flask-shortcut-input-held"):
            module["run_sequence"](self.desktop, TARGET[0], allowed, ValueError, receipt,
                                   physical_control=control, clock=lambda: self.desktop.now, wait=advance)
        self.assertEqual(receipt["shortcutSteps"], ["right-click"])
        self.assertEqual(receipt["shortcutDeferredKeys"], [SHIFT])

    def test_focus_loss_during_t_only_releases_t_and_never_restores_ctrl_elsewhere(self):
        module, control = self.held_mouse(LEFT_CTRL)

        def advance(seconds):
            self.desktop.now += seconds

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        with self.assertRaisesRegex(ValueError, "flask-shortcut-context-changed"):
            module["run_sequence"](self.desktop, TARGET[0], lambda: self.desktop.now < .35, ValueError, receipt,
                                   physical_control=control, clock=lambda: self.desktop.now, wait=advance)
        self.assertEqual([event for event, _, _ in self.sequence_events()],
                         ["right-down", "right-up", "t-down", "t-up"])
        self.assertEqual(self.desktop.sent[-1][0], "t-up")
        self.assertEqual(self.desktop.keys, {MIDDLE})
        self.assertTrue(receipt["releaseSent"])

    def test_raw_keyboard_tracks_left_and_right_from_generic_virtual_key(self):
        _, control = self.held_mouse(LEFT_CTRL)
        control.observe(CTRL, 0x01, 0)
        control.observe(ord("T"), 0, 1)
        self.assertEqual(control.keys, {LEFT_CTRL})
        control.observe(CTRL, 0x02, 1)
        self.assertEqual(control.keys, {LEFT_CTRL, RIGHT_CTRL})
        control.observe(CTRL, 0x03, 1)
        self.assertEqual(control.keys, {LEFT_CTRL})
        control.observe(CTRL, 0x01, 1)
        self.assertFalse(control.keys)

    def test_native_background_registration_is_released_on_focus_change(self):
        module = campaign_module("131072:4")
        action, _, _ = module["load_runtime"]()
        desktop = action["Desktop"]()
        state = module["FLASK_SHORTCUT"]["CONTROL_STATE"]
        input_observer = state["FlaskEquipmentInput"]()
        control = state["PhysicalControl"]()
        with input_observer.listen(desktop, control):
            self.assertTrue(input_observer.attached)
            input_observer.follow(42)
            self.assertTrue(input_observer.listening)
            self.assertTrue(control.listening)
            input_observer.follow(None)
            self.assertFalse(input_observer.listening)
            self.assertFalse(control.listening)
            self.assertFalse(control.keys)

    def test_t_trigger_is_released_before_synthetic_t_and_focus_loss_releases_it(self):
        t_key = ord("T")
        module = campaign_module(f"0:{t_key}")["FLASK_SHORTCUT"]
        self.desktop.keys = {t_key}

        def advance(seconds):
            self.desktop.now += seconds
            if self.desktop.now >= .9:
                self.desktop.keys.clear()

        receipt = {"inputEvents": 0, "shortcutSteps": []}
        with self.assertRaisesRegex(ValueError, "flask-shortcut-context-changed"):
            module["run_sequence"](self.desktop, TARGET[0], lambda: self.desktop.now < 1, ValueError, receipt,
                                   clock=lambda: self.desktop.now, wait=advance)
        events, times, keys = zip(*self.desktop.sent)
        self.assertEqual(events, ("right-down", "right-up", "t-down", "t-up"))
        self.assertGreaterEqual(times[2], .9)
        self.assertNotIn(t_key, keys[2])
        self.assertTrue(receipt["releaseSent"])

    def test_campaign_reports_configured_trigger_and_can_disable_it(self):
        module = campaign_module("196608:119")
        session = module["run_support_session"]
        shortcut_class = module["FLASK_SHORTCUT"]["FlaskShortcut"]
        for enabled in ("1", "0"):
            receipts = []
            references = SimpleNamespace()
            with patch.dict(os.environ, POE_FLASK_SHORTCUT=enabled, POE_FLASK_STOP_FILE=""), patch.dict(
                    session.__globals__, emit_result=receipts.append, campaign_loop=lambda *_args, **_options: 0), patch.object(
                    shortcut_class, "start") as start, patch.object(shortcut_class, "close") as close:
                self.assertEqual(session(None, references, None, self.desktop, flasks_only=True), 0)
            start.assert_called_once()
            close.assert_called_once()
            self.assertTrue(callable(references.flask_input_snapshot))
            shortcuts = [receipt for receipt in receipts if receipt["reason"] == "flask-shortcut-ready"]
            if enabled == "1":
                self.assertEqual([(receipt["shortcut"], receipt["trigger"]) for receipt in shortcuts],
                                 [("Ctrl+Shift+F8", "key-down")])
            else:
                self.assertFalse(shortcuts)


if __name__ == "__main__":
    unittest.main()
