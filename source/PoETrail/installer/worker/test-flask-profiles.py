"""Check tooltip-based recognition in the staged Windows flask worker."""

from concurrent.futures import Future
from dataclasses import replace
from pathlib import Path
from random import Random
import runpy
import sys
from types import SimpleNamespace
import unittest

from PIL import Image


WORKER = Path(sys.executable).parent
PROFILES = runpy.run_path(str(WORKER / "poe-flask-profiles.py"))
PATTERNS = runpy.run_path(str(WORKER / "poe-play-patterns.py"))
HYBRID = "거룩한 하이브리드 플라스크\n5초 동안 1740 생명력 회복\n5초 동안 480 마나 회복\n사용 시 충전 40 중 20 소모\n현재 충전량: 40"
CHAOS = "자수정 플라스크\n6.5초 지속\n사용 시 충전 60 중 35 소모\n현재 충전량: 60\n카오스 저항 +35%"
SPEED = "Quicksilver Flask\nLasts 5.50 Seconds\nConsumes 18 of 60 Charges on use\nCurrently has 60 Charges\n40% increased Movement Speed"
LIFE = {"state": "low", "current": 1812, "max": 4435, "reserved": 1596, "verified": True}


class ReplacementTests(unittest.TestCase):
    def setUp(self):
        self.equipped = PROFILES["FlaskProfiles"]()
        self.addCleanup(self.equipped.executor.shutdown)
        self.frame = Image.new("RGB", (960, 540))
        self.addCleanup(self.frame.close)
        self.ready = {"life": [], "mana": [3]}
        self.desktop = SimpleNamespace(win32gui=SimpleNamespace(ScreenToClient=lambda _, point: point),
                                       win32api=SimpleNamespace(GetCursorPos=lambda: (0, 0)))

    def equip_emblem(self, slot, index, offset=0):
        center = PROFILES["CENTERS"][slot - 1]
        with Image.open(WORKER / "utility-flask-emblems.png") as strip:
            with strip.crop((11 * index, 0, 11 * (index + 1), 12)) as emblem:
                self.frame.paste(emblem, (center - 5 + offset, 512))
        self.frame.paste((20, 120, 40), (center - 3, 525, center + 4, 529))

    def observe(self, now):
        self.equipped.observe(self.frame, self.desktop, None, 960, 540, now)
        return self.equipped.utility_slots(now, (), False)

    def assign(self, slot, text, *, charges=None):
        if charges is not None:
            text = text.replace("현재 충전량: 40", f"현재 충전량: {charges}")
        detail = PROFILES["read_details"](text)
        self.equipped.save(slot, detail, b"icon", (30, 0, 0, 0))
        self.equipped.fills[slot] = 30

    def test_recognizes_real_tooltip_layout_and_hybrid_on_no_mana_character(self):
        details = PROFILES["read_details"](HYBRID)
        self.assertEqual((details.kind, details.cost, details.maximum, details.charges), ("hybrid", 20, 40, 40))
        self.assign(3, HYBRID)
        recognized = self.equipped.recovery_slots(self.ready, self.frame)
        self.assertEqual(recognized, {"life": [3], "mana": [3]})
        patterns = PATTERNS["PlayPatterns"]()
        self.assertEqual(patterns.flask_only_recovery(recognized, LIFE, {"current": 0, "max": 0})[:2], ("life", 3))

    def test_replaced_slot_discards_hybrid_and_reads_distinct_utility(self):
        self.assign(3, HYBRID)
        self.equipped.clear()
        self.assign(3, CHAOS)
        self.assertEqual(self.equipped.recovery_slots(self.ready, self.frame), {"life": [], "mana": []})
        self.assertEqual(self.equipped.utility_slots(10, (), False), {"chaos-resistance": 3})

    def test_blocks_low_charge_estimates_and_rearms_after_refill(self):
        self.assign(3, HYBRID, charges=19)
        self.assertFalse(self.equipped.slots[3].ready(30))
        self.assign(3, HYBRID)
        item = self.equipped.slots[3]
        self.equipped.record(3, 10)
        self.assertFalse(item.ready(30))
        item.update(19, 10.2)
        self.assertEqual(item.charge_floor, 20)
        self.assertTrue(item.ready(19))
        self.equipped.fills[3] = 19
        self.equipped.record(3, 11)
        item.update(0, 11.2)
        self.assertFalse(item.ready(0))
        item.update(19, 12)
        self.assertTrue(item.ready(19))

    def test_same_effect_does_not_overlap_and_next_slot_rotates(self):
        self.assign(4, SPEED)
        self.assign(5, SPEED)
        self.assertEqual(self.equipped.utility_slots(10, (), True), {})
        self.assertEqual(self.equipped.utility_slots(10, (4,), False), {"speed": 5})
        self.equipped.record(4, 10)
        self.assertEqual(self.equipped.utility_slots(11, (), False), {})
        self.equipped.slots[4].update(0, 11)
        self.equipped.last_use["speed"] = 15.5
        self.assertEqual(self.equipped.utility_slots(15, (), False), {})
        self.assertEqual(self.equipped.utility_slots(16, (), False), {"speed": 5})

    def test_distinct_effects_can_run_concurrently_and_recovery_is_excluded(self):
        self.assign(4, SPEED)
        self.assign(2, HYBRID)
        self.assign(3, "은 플라스크\n4초 지속\n사용 시 충전 74 중 40 소모\n현재 충전량: 74\n맹공 획득\n이동 속도 증가")
        self.assign(5, CHAOS)
        self.assertEqual(self.equipped.slots[3].details.effect, "onslaught")
        self.assertEqual(self.equipped.utility_slots(10, (), False), {"onslaught": 3, "speed": 4, "chaos-resistance": 5})
        self.equipped.active.add(4)
        self.equipped.record(3, 10)
        self.equipped.fills[5] = 0
        self.assertEqual(self.equipped.utility_slots(10.1, (), True), {})
        self.equipped.fills[5] = 5
        self.assertEqual(self.equipped.utility_slots(10.2, (), True), {"chaos-resistance": 5})

    def test_retries_same_hover_and_rechecks_same_artwork_after_inventory(self):
        self.assign(3, HYBRID)
        self.equipped.set_inventory(True)
        self.assertNotIn(3, self.equipped.slots)
        cursor = SimpleNamespace(win32gui=SimpleNamespace(ScreenToClient=lambda *args: (210, 515)),
                                 win32api=SimpleNamespace(GetCursorPos=lambda: (210, 515)))
        self.frame.paste((95, 20, 130), (204, 520, 216, 531))
        self.equipped.capture = lambda *_: self.frame.copy()
        reads = iter((None, PROFILES["read_details"](CHAOS), PROFILES["read_details"](CHAOS)))

        def finish_read(reader, image):
            future = Future()
            image.close()
            future.set_result(next(reads))
            return future

        self.equipped.executor.submit = finish_read
        self.equipped.observe(self.frame, cursor, None, 960, 540, 10)
        self.assertIsNone(self.equipped.job)
        self.equipped.set_inventory(True)
        self.equipped.observe(self.frame, cursor, None, 960, 540, 11)
        self.equipped.observe(self.frame, cursor, None, 960, 540, 12)
        self.assertEqual(self.equipped.tooltip_status, {"slot": 3, "state": "retrying"})
        self.equipped.observe(self.frame, cursor, None, 960, 540, 13)
        self.equipped.set_inventory(True)
        self.equipped.observe(self.frame, cursor, None, 960, 540, 14)
        self.assertEqual(self.equipped.tooltip_status["state"], "recognized")
        self.equipped.set_inventory(False)
        self.assertNotIn(3, self.equipped.slots)
        self.equipped.observe(self.frame, cursor, None, 960, 540, 15)
        self.equipped.observe(self.frame, cursor, None, 960, 540, 16)
        self.equipped.observe(self.frame, cursor, None, 960, 540, 17)
        self.assertEqual(self.equipped.slots[3].details.kind, "utility")
        self.assertTrue(self.equipped.slots[3].ready(self.equipped.fills[3]))

    def test_inventory_browsing_keeps_slot_and_cooldown(self):
        self.equipped.set_inventory(False, (4, 8))
        self.assign(3, CHAOS)
        self.equipped.record(3, 10)
        changes = ((True, (4, 8)), (True, (4, 8)), (False, (4, 8)), (False, (4, 9)))
        for is_open, stamp in changes:
            self.equipped.set_inventory(is_open, stamp)
            self.assertIn(3, self.equipped.slots)
        self.assertIn("chaos-resistance", self.equipped.last_attempt)

    def test_repeated_failed_tooltips_back_off_and_a_new_hover_retries_promptly(self):
        pointer = [210, 515]
        self.desktop.win32api.GetCursorPos = lambda: tuple(pointer)
        self.equipped.capture = lambda *_: self.frame.copy()
        captures = []

        def fail_read(reader, image):
            image.close()
            captures.append(None)
            future = Future()
            future.set_result(None)
            return future

        self.equipped.executor.submit = fail_read
        self.observe(0)
        now = 0.5
        for attempt, delay in enumerate((.75, 1.5, 3, 6, 6), 1):
            self.observe(now)
            self.observe(now + .1)
            now += .1 + delay
            self.observe(now - .01)
            self.assertEqual(len(captures), attempt)
        pointer[0] = 187
        self.observe(now - .005)
        self.observe(now + .5)
        self.assertEqual(len(captures), 6)
        self.observe(now + .6)
        self.observe(now + 1.36)
        self.assertEqual(len(captures), 7)

    def test_inventory_edits_invalidate_same_artwork_and_pending_tooltips(self):
        for transitions in (
            ((True, (5, 8)),),
            ((True, (4, 9)),),
            ((True, (4, 8)), (False, (4, 9))),
            ((False, (5, 8)),),
            ((False, None), (False, (5, 9))),
            ((True, (4, 8)), (True, None)),
        ):
            with self.subTest(transitions=transitions):
                equipped = PROFILES["FlaskProfiles"]()
                self.addCleanup(equipped.executor.shutdown)
                equipped.set_inventory(False, (4, 8))
                equipped.save(3, PROFILES["read_details"](CHAOS), b"icon", (0, 0, 0, 90))
                generation = equipped.generation
                for is_open, stamp in transitions:
                    equipped.set_inventory(is_open, stamp)
                self.assertNotIn(3, equipped.slots)
                self.assertGreater(equipped.generation, generation)

    def test_utility_can_use_partial_refill_after_spending_only_full_charge(self):
        details = PROFILES["read_details"](CHAOS)
        self.equipped.save(3, details, b"icon", (0, 0, 0, 130))
        item = self.equipped.slots[3]
        self.equipped.fills[3] = 130
        self.assertEqual(self.equipped.utility_slots(10, (), False), {"chaos-resistance": 3})
        self.equipped.record(3, 10)
        item.update(35, 11.5)
        self.equipped.fills[3] = 35
        self.assertEqual(self.equipped.utility_slots(17, (), False), {"chaos-resistance": 3})
        self.equipped.record(3, 18)
        item.update(35, 21)
        self.assertEqual(self.equipped.utility_slots(21, (), False), {})
        item.update(36, 22)
        self.equipped.fills[3] = 36
        self.assertEqual(self.equipped.utility_slots(22, (), False), {"chaos-resistance": 3})

    def test_utility_attempts_even_below_the_tooltip_cost(self):
        details = PROFILES["read_details"](CHAOS)
        self.equipped.save(3, replace(details, charges=1), b"icon", (0, 0, 0, 2))
        self.equipped.fills[3] = 2
        self.assertEqual(self.equipped.utility_slots(10, (), False), {"chaos-resistance": 3})
        self.equipped.record(3, 10)
        self.equipped.slots[3].update(0, 11)
        self.equipped.fills[3] = 0
        self.assertEqual(self.equipped.utility_slots(18, (), False), {})

    def test_insufficient_tooltip_can_recover_and_failed_trial_waits_for_recharge(self):
        self.assign(3, HYBRID, charges=19)
        item = self.equipped.slots[3]
        item.update(30, 10)
        self.assertFalse(item.ready(30))
        item.update(40, 11)
        self.assertTrue(item.ready(40))
        self.equipped.fills[3] = 40
        self.equipped.record(3, 11)
        item.update(40, 14)
        item.update(40, 30)
        self.assertFalse(item.ready(40))
        self.assertFalse(item.ready(48))
        item.update(49, 31)
        self.assertTrue(item.ready(49))
        self.equipped.fills[3] = 49
        self.equipped.record(3, 31)
        item.update(49, 32, active=True)
        self.assertEqual(item.usable_fill, 49)

    def test_verified_fill_recovers_from_unconfirmed_input_after_delay(self):
        self.assign(3, HYBRID)
        item = self.equipped.slots[3]
        self.equipped.active.add(3)
        self.equipped.record(3, 10)
        item.update(30, 11, active=True)
        self.assertFalse(item.ready(30))
        item.update(30, 13)
        self.assertFalse(item.ready(30))
        item.update(30, 18)
        self.assertTrue(item.ready(30))

    def test_empty_profile_defers_color_selection_until_liquid_appears(self):
        self.frame.paste((143, 90, 25), (204, 506, 216, 531))
        fills = PROFILES["liquid_pixels"](self.frame, 3)
        self.assertIsNone(PROFILES["liquid_color"](fills))
        details = PROFILES["read_details"](CHAOS)
        self.equipped.save(3, details, b"icon", fills)
        self.assertIsNone(self.equipped.slots[3].color)
        self.assertFalse(self.equipped.slots[3].ready(0))
        self.frame.paste((95, 20, 130), (204, 520, 216, 531))
        desktop = SimpleNamespace(win32gui=SimpleNamespace(ScreenToClient=lambda *args: (0, 0)),
                                  win32api=SimpleNamespace(GetCursorPos=lambda: (0, 0)))
        self.equipped.slots[3].icon = PROFILES["stable_icon"](self.frame, 3)
        self.equipped.observe(self.frame, desktop, None, 960, 540, 10)
        self.assertEqual(self.equipped.slots[3].color, 3)
        self.assertTrue(self.equipped.slots[3].ready(self.equipped.fills[3]))

    def test_self_damage_or_game_enchant_and_incomplete_tooltip(self):
        for suffix in ("\nUsed when Charges reach full", "\nLose 80% of Life on use"):
            self.assertEqual(PROFILES["read_details"](SPEED + suffix).kind, "manual")
        self.assertIsNone(PROFILES["read_details"](SPEED.split("Currently")[0]))
        self.assertIsNone(PROFILES["read_details"](SPEED.replace("18 of 60", "68 of 60")))

    def test_keeps_unidentified_purple_bottle_out_of_mana_pool(self):
        self.frame.paste((95, 20, 130), (204, 506, 216, 531))
        self.assertEqual(self.equipped.recovery_slots(self.ready, self.frame)["mana"], [])
        self.frame.paste((25, 65, 150), (204, 506, 216, 531))
        self.assertEqual(self.equipped.recovery_slots(self.ready, self.frame)["mana"], [3])

    def test_silver_is_recognized_without_hover_and_reuses_after_effect(self):
        desktop = SimpleNamespace(win32gui=SimpleNamespace(ScreenToClient=lambda _, point: point),
                                  win32api=SimpleNamespace(GetCursorPos=lambda: (0, 0)))
        with Image.open(WORKER / "silver-flask-neck.png") as silver:
            self.frame.paste(silver.convert("RGB"), (202, 490))
            self.frame.paste(silver.convert("RGB"), (248, 490))
        with Image.open(WORKER / "report/evidence/poe-quicksilver-before-hud.png") as quicksilver:
            self.frame.paste(quicksilver.crop((225, 493, 242, 502)), (225, 493))
        self.frame.paste((95, 20, 130), (204, 528, 208, 530))
        self.frame.paste((95, 20, 130), (250, 523, 260, 530))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 10)
        self.assertEqual(set(self.equipped.slots), {3, 5})
        self.assertEqual(self.equipped.hud_flasks(10)[3], {"name": "은 플라스크", "state": "ready"})
        self.assertEqual(self.equipped.recovery_slots(self.ready, self.frame), {"life": [], "mana": []})
        self.assertEqual(self.equipped.utility_slots(10, (), True), {"onslaught": 3})
        self.equipped.record(3, 10)
        self.frame.paste((245, 210, 90), (205, 536, 210, 537))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 11)
        self.assertEqual(self.equipped.hud_flasks(11)[3]["state"], "effect-active")
        self.assertEqual(self.equipped.utility_slots(11, (), False), {})
        self.frame.paste((0, 0, 0), (202, 536, 219, 537))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 12)
        self.assertEqual(self.equipped.utility_slots(12, (), False), {})
        self.equipped.observe(self.frame, desktop, None, 960, 540, 16)
        self.assertEqual(self.equipped.utility_slots(16, (), False), {"onslaught": 5})

    def test_utility_emblems_work_without_hover_in_any_belt_position(self):
        self.equipped.reader = lambda *_: self.fail("HUD recognition must not require OCR")
        desktop = SimpleNamespace(win32gui=SimpleNamespace(ScreenToClient=lambda _, point: point),
                                  win32api=SimpleNamespace(GetCursorPos=lambda: (0, 0)))
        expected = {"chaos-resistance": 2, "armour": 3, "fire-resistance": 4, "cold-resistance": 5}
        with Image.open(WORKER / "utility-flask-emblems.png") as emblems:
            for index, center in enumerate((187, 210, 233, 255)):
                x = 11 * index
                self.frame.paste(emblems.crop((x, 0, x + 11, 12)), (center - 4, 512))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 10)
        self.assertEqual(self.equipped.utility_slots(10, (), False), {})
        for center in (187, 210, 233, 255):
            self.frame.paste((20, 120, 40), (center - 3, 525, center + 4, 529))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 11)
        self.assertEqual(self.equipped.utility_slots(11, (), False), expected)
        self.frame.paste((245, 210, 90), (183, 536, 190, 537))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 12)
        del expected["chaos-resistance"]
        self.assertEqual(self.equipped.utility_slots(12, (), False), expected)
        self.frame.paste((0, 0, 0), (183, 536, 190, 537))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 12.05)
        self.assertEqual(self.equipped.utility_slots(12.05, (), False), expected)
        self.equipped.observe(self.frame, desktop, None, 960, 540, 12.3)
        self.assertEqual(self.equipped.utility_slots(12.3, (), False)["chaos-resistance"], 2)

    def test_spent_charge_without_visible_bar_blocks_only_the_same_effect(self):
        _, _, duration = PROFILES["HUD_UTILITIES"][0]
        details = self.equipped.utility_icons[0]
        self.equipped.save(2, details, b"icon", (0, 0, 60, 0), hud_color=2)
        self.equipped.fills[2] = 60
        self.assign(3, SPEED)
        self.equipped.record(2, 10)
        self.equipped.fills[2] = 30
        confirmed = self.equipped.slots[2].update(30, 10.1)
        self.assertTrue(confirmed)
        self.equipped.observe_effect(details.effect, False, details, 10.1)
        self.assertEqual(self.equipped.utility_slots(11, (), False), {"speed": 3})
        self.assertFalse(self.equipped.effect_blocked(details.effect, 10 + duration))
        self.equipped.observe_effect(details.effect, True, None, 11.5)
        self.equipped.clear(keep_effects=True)
        self.assertTrue(self.equipped.effect_blocked(details.effect, 11.6))
        self.assertTrue(self.equipped.effect_blocked(details.effect, 11.8))
        self.assertFalse(self.equipped.effect_blocked(details.effect, 10 + duration))

    def test_emblem_scores_match_scalar_rgb_distances_for_shifts_noise_and_replacements(self):
        rng = Random(519)
        with Image.open(WORKER / "utility-flask-emblems.png") as strip:
            tiles = [strip.crop((i * 11, 0, (i + 1) * 11, 12)) for i in range(len(PROFILES["HUD_UTILITIES"]))]
        for tile in tiles:
            self.addCleanup(tile.close)
        references = [tile.tobytes() for tile in tiles]
        samples = [*tiles, Image.blend(tiles[0], tiles[1], .5), Image.new("RGB", (11, 12))]
        for amplitude in (14, 17, 33, 40, 100):
            noisy = bytes(max(0, min(255, b + rng.randint(-amplitude, amplitude))) for b in references[0])
            samples.append(Image.frombytes("RGB", (11, 12), noisy))
        for image in samples[len(tiles):]:
            self.addCleanup(image.close)
        for sample in samples:
            for shift in (-1, 0, 1):
                self.frame.paste((0, 0, 0), (181, 512, 194, 524))
                self.frame.paste(sample, (182 + shift, 512))
                windows = [self.frame.crop((182 + j, 512, 193 + j, 524)).tobytes() for j in (-1, 0, 1)]
                scores = sorted((min(sum(abs(a - b) for a, b in zip(ref, patch)) for patch in windows), i)
                                for i, ref in enumerate(references))
                (best, index), (second, _) = scores[:2]
                expected = None
                if best <= 16 * len(windows[0]) and second - best >= 8 * len(windows[0]):
                    expected = PROFILES["HUD_UTILITIES"][index][1]
                found = self.equipped.match_utility(self.frame, 2)
                self.assertEqual(found.effect if found else None, expected)

    def test_same_effect_across_slots_needs_continuous_bar_end_after_capture_gap(self):
        for slot, index in ((2, 0), (3, 1), (4, 2), (5, 0)):
            self.equip_emblem(slot, index)
        others = {"armour": 3, "fire-resistance": 4}
        self.assertEqual(self.observe(10), {**others, "chaos-resistance": 2})
        self.equipped.record(2, 10)
        self.frame.paste((245, 210, 90), (183, 536, 190, 537))
        self.assertEqual(self.observe(10.1), others)
        self.frame.paste((0, 0, 0), (183, 536, 190, 537))
        for now in (11, 11.125, 11.375):
            self.assertEqual(self.observe(now), others)
        # Either slot can carry the visible effect. A brief miss starts no new use.
        self.frame.paste((245, 210, 90), (253, 536, 258, 537))
        self.assertEqual(self.observe(12), others)
        self.frame.paste((0, 0, 0), (253, 536, 258, 537))
        self.assertEqual(self.observe(12.125), others)
        self.frame.paste((245, 210, 90), (253, 536, 258, 537))
        self.assertEqual(self.observe(12.35), others)
        self.frame.paste((0, 0, 0), (253, 536, 258, 537))
        self.assertEqual(self.observe(12.5), others)
        self.assertEqual(self.observe(12.75), {**others, "chaos-resistance": 5})

    def test_missed_confirmation_window_waits_for_base_duration_and_rotates(self):
        for slot, index in ((2, 0), (3, 1), (5, 0)):
            self.equip_emblem(slot, index)
        self.observe(10)
        self.equipped.record(2, 10)
        self.assertEqual(self.observe(12.375), {"armour": 3})
        self.assertEqual(self.observe(13), {"armour": 3})
        self.assertEqual(self.observe(16.49), {"armour": 3})
        self.assertEqual(self.observe(16.5), {"chaos-resistance": 5, "armour": 3})

    def test_inventory_edit_before_confirmation_preserves_the_used_flasks_duration(self):
        for tooltip_duration in (None, 4.0, 9.0):
            with self.subTest(tooltip_duration=tooltip_duration):
                self.equipped.clear()
                self.frame.paste((0, 0, 0), (0, 0, 960, 540))
                self.equip_emblem(2, 0)
                self.equipped.set_inventory(False, (1, 1))
                self.observe(10)
                if tooltip_duration is not None:
                    details = replace(PROFILES["read_details"](CHAOS), duration=tooltip_duration)
                    self.equipped.save(2, details, PROFILES["stable_icon"](self.frame, 2), (0, 0, 28, 0))
                self.equipped.record(2, 10)
                self.equipped.set_inventory(True, (2, 2))
                self.frame.paste((0, 0, 0), (179, 490, 196, 540))
                self.equip_emblem(3, 0)
                self.equip_emblem(4, 2)
                self.equipped.set_inventory(False, (2, 2))
                expires = 10 + (tooltip_duration or 6.5)
                self.assertEqual(self.observe(13), {"fire-resistance": 4})
                self.assertEqual(self.observe(expires - .01), {"fire-resistance": 4})
                self.assertEqual(self.observe(expires), {"chaos-resistance": 3, "fire-resistance": 4})

    def test_read_tooltip_duration_remains_a_lower_bound_after_visible_bar_ends(self):
        self.equip_emblem(2, 0)
        self.equip_emblem(5, 0)
        self.observe(10)
        details = replace(PROFILES["read_details"](CHAOS), duration=4.0)
        self.equipped.save(2, details, PROFILES["stable_icon"](self.frame, 2), (0, 0, 28, 0))
        self.equipped.record(2, 10)
        self.frame.paste((245, 210, 90), (183, 536, 190, 537))
        self.assertEqual(self.observe(10.1), {})
        self.frame.paste((0, 0, 0), (183, 536, 190, 537))
        for now in (10.25, 10.5, 13.99):
            self.assertEqual(self.observe(now), {})
        self.assertEqual(self.observe(14), {"chaos-resistance": 5})

    def test_hud_fallback_defers_to_tooltip_and_clears_after_bottle_replacement(self):
        desktop = SimpleNamespace(win32gui=SimpleNamespace(ScreenToClient=lambda _, point: point),
                                  win32api=SimpleNamespace(GetCursorPos=lambda: (0, 0)))
        with Image.open(WORKER / "silver-flask-neck.png") as silver:
            self.frame.paste(silver.convert("RGB"), (202, 490))
        self.frame.paste((95, 20, 130), (204, 520, 214, 530))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 10)
        text = "은 플라스크\n4초 지속\n사용 시 충전 74 중 40 소모\n현재 충전량: 74\nUsed when Charges reach full"
        self.equipped.save(3, PROFILES["read_details"](text), PROFILES["stable_icon"](self.frame, 3),
                          PROFILES["liquid_pixels"](self.frame, 3))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 11)
        self.assertEqual(self.equipped.slots[3].details.kind, "manual")
        self.assertEqual(self.equipped.utility_slots(11, (), False), {})
        self.frame.paste((0, 0, 0), (202, 490, 219, 504))
        self.equipped.observe(self.frame, desktop, None, 960, 540, 12)
        self.assertNotIn(3, self.equipped.slots)

    def test_tooltip_read_with_no_visible_liquid_keeps_pending_silver_use(self):
        icon = PROFILES["stable_icon"](self.frame, 3)
        self.equipped.save(3, PROFILES["SILVER_FROM_HUD"], icon, (0, 0, 0, 4))
        self.equipped.fills[3] = 4
        self.equipped.record(3, 10)
        pending = self.equipped.slots[3].attempted
        details = PROFILES["read_details"](
            "은 플라스크\n4초 지속\n사용 시 충전 74 중 40 소모\n현재 충전량: 0"
        )
        self.equipped.save(3, details, icon, (0, 0, 0, 0))
        self.assertEqual(self.equipped.slots[3].attempted, pending)
        self.assertEqual(self.equipped.slots[3].color, 3)


if __name__ == "__main__":
    unittest.main()
