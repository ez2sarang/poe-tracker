"""Recognize the low liquid level of a previously identified life flask."""


def is_red_liquid(pixel):
    red, green, blue = pixel
    return red >= 55 and red - green >= 24 and 2 * (red - green) >= 3 * (green - blue)


def life_liquid(frame, center):
    longest = run = wide_rows = 0
    for y in range(511, 531):
        row = [is_red_liquid(frame.getpixel((x, y))) for x in range(center - 5, center + 6)]
        if sum(row[4:7]) >= 2:
            run += 1
            longest = max(longest, run)
            wide_rows += sum(row) >= 7
        else:
            run = 0
    return longest, wide_rows


def with_partial_life_recovery(base, centers, usable_resource):
    class PlayPatterns(base):
        def __init__(self, *args, **kwargs):
            super().__init__(*args, **kwargs)
            self.known_life_slots = set()
            self.last_trial_fill = {}
            self.partial_life = {}
            self.partial_life_sample = {}
            self.pending_life_trial = None

        def charged_flask_slots(self, frame):
            ready = super().charged_flask_slots(frame)
            self.known_life_slots.update(ready["life"])
            self.known_life_slots.difference_update(ready["mana"])
            for slot in ready["life"] + ready["mana"]:
                self.last_trial_fill.pop(slot, None)
            self.partial_life = {}
            samples = {}
            if frame.size == (960, 540) and frame.mode == "RGB" and not ready["life"]:
                for slot in sorted(self.known_life_slots):
                    height, wide_rows = life_liquid(frame, centers[slot - 1])
                    previous_trial = self.last_trial_fill.get(slot, 0)
                    if height <= previous_trial - 2:
                        # A visible drop marks the next refill as a new charge cycle.
                        previous_trial = self.last_trial_fill[slot] = height + 1
                    if 6 <= height < 10 and wide_rows >= 2:
                        samples[slot] = height
                        if height > previous_trial and self.partial_life_sample.get(slot) == height:
                            self.partial_life[slot] = height
            self.partial_life_sample = samples
            return ready

        def flask_only_recovery(self, ready, life, mana, *, now_ms=None):
            self.pending_life_trial = None
            if not ready["life"] and self.partial_life and usable_resource(life) is not None:
                ready = {**ready, "life": list(self.partial_life)}
                proposal = super().flask_only_recovery(ready, life, mana, now_ms=now_ms)
                if proposal is not None and proposal[0] == "life":
                    slot = proposal[1]
                    self.pending_life_trial = slot, self.partial_life[slot]
                return proposal
            return super().flask_only_recovery(ready, life, mana, now_ms=now_ms)

        def record_flask_only(self, pool, surface, *, slot=None, now_ms=None):
            if pool == "life" and self.pending_life_trial is not None:
                attempted, height = self.pending_life_trial
                if slot is None or slot == attempted:
                    self.last_trial_fill[attempted] = height
            self.pending_life_trial = None
            super().record_flask_only(pool, surface, slot=slot, now_ms=now_ms)

    return PlayPatterns
