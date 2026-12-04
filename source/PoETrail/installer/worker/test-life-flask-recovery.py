"""Check final life flask use through the installed recovery policy without input."""

from pathlib import Path
import runpy
import sys
import unittest

from PIL import Image


WORKER = Path(sys.executable).parent
Patterns = runpy.run_path(str(WORKER / "poe-play-patterns.py"))["PlayPatterns"]
LOW_LIFE = {"state": "low", "current": 1812, "max": 4435, "reserved": 1596, "verified": True}
FULL_LIFE = {**LOW_LIFE, "state": "visible", "current": 2839}


def flask_frame(height, width=9):
    frame = Image.new("RGB", (960, 540))
    if height:
        left = 164 - width // 2
        frame.paste((150, 34, 20), (left, 530 - height, left + width, 530))
    return frame


class FlaskLastChargeTests(unittest.TestCase):
    def setUp(self):
        self.patterns = Patterns()
        self.assertEqual(self.charged(13)["life"], [1])

    def charged(self, height, width=9):
        with flask_frame(height, width) as frame:
            return self.patterns.charged_flask_slots(frame)

    def recover(self, ready, life=LOW_LIFE, now_ms=5_000):
        return self.patterns.flask_only_recovery(ready, life, {}, now_ms=now_ms)

    def test_tries_a_stable_partial_fill_once_and_rearms_on_refill(self):
        self.assertIsNone(self.recover(self.charged(8)))
        ready = self.charged(8)
        self.assertEqual(ready["life"], [])
        pool, slot, surface = self.recover(ready)
        self.assertEqual((pool, slot), ("life", 1))
        self.patterns.record_flask_only(pool, surface, slot=slot, now_ms=5_000)
        self.assertIsNone(self.recover(self.charged(8), now_ms=8_000))
        self.assertIsNone(self.recover(self.charged(2), now_ms=8_100))
        self.assertIsNone(self.recover(self.charged(8), now_ms=8_200))
        self.assertEqual(self.recover(self.charged(8), now_ms=8_300)[:2], ("life", 1))

    def test_narrow_red_trim_and_an_empty_slot_do_not_trigger(self):
        for height, width in ((8, 5), (0, 9)):
            with self.subTest(height=height, width=width):
                self.charged(height, width)
                self.assertIsNone(self.recover(self.charged(height, width)))

    def test_partial_fill_respects_verified_usable_life(self):
        self.charged(8)
        for life in (FULL_LIFE, {**LOW_LIFE, "verified": False}):
            self.assertIsNone(self.recover(self.charged(8), life))


if __name__ == "__main__":
    unittest.main()
