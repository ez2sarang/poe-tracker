"""Identify equipped flasks from the HUD and read exact properties from tooltips."""

from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
import os
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory

import numpy as np
from PIL import Image, ImageGrab


ROOT = Path(__file__).resolve().parent
CENTERS = (164, 187, 210, 233, 255)
SILVER_ICON_ERROR = 10
SILVER_LIQUID = 3
UTILITY_LIQUID = 2
EMBLEM_WIDTH = 11
EMBLEM_ERROR = 16
EMBLEM_MARGIN = 8
EFFECT_BAR_SETTLE_SECONDS = .25
EFFECT_BAR_MAX_GAP = .35
FILL_CHANGE = 9
USE_CONFIRMATION_SECONDS = 2.5
CONFIRMED_FILL_RETRY_SECONDS = 5.0
TOOLTIP_SETTLE_SECONDS = 0.4
TOOLTIP_RETRY_SECONDS = 0.75
TOOLTIP_MAX_RETRY_SECONDS = 6.0
KOREAN_COST = re.compile(r"^사용\s*시[^\d\n]{0,9}(\d+)[^\d\n]{1,5}(\d+)[^\d\n]{0,5}$", re.M)
ENGLISH_COST = re.compile(r"Consumes\s+(\d+)\s+of\s+(\d+)\s+Charges\s+on\s+use", re.I)
CHARGES = re.compile(r"^(?:현재[^\d\n]{1,10}|Currently\s+has\s+)(\d+)", re.I | re.M)
DURATION = re.compile(r"(?:^(\d+(?:[.,]\d+)?)\s*초\s*지속|^Lasts\s+(\d+(?:[.,]\d+)?)\s+Seconds?)", re.I | re.M)
LIFE = re.compile(r"생명력\s*회복|^Recovers\s+[\d,.]+\s+Life\b", re.I | re.M)
MANA = re.compile(r"마나\s*회복|^Recovers\s+[\d,.]+\s+Mana\b", re.I | re.M)
EFFECTS = (
    ("chaos-resistance", r"카오스\s*저항|chaos resistance"),
    ("fire-resistance", r"화염\s*저항|fire resistance"),
    ("cold-resistance", r"냉기\s*저항|cold resistance"),
    ("lightning-resistance", r"번개\s*저항|lightning resistance"),
    ("elemental-resistance", r"원소\s*저항|elemental resistances?"),
    ("armour", r"방어도|armour"),
    ("evasion", r"회피|evasion"),
    ("ward", r"수호|\bward\b"),
    ("phasing", r"차원능력|phasing"),
    ("ailments", r"상태\s*이상.*(?:면역|제거)|(?:immune|immunity|removes).*(?:ailments|bleeding|poison|freeze|curse)"),
    ("onslaught", r"맹공|onslaught"),
    ("critical", r"치명타|critical strike"),
    ("damage", r"피해|damage"),
    ("loot", r"희귀도|item rarity"),
)
BASE_EFFECTS = (
    ("speed", r"수은\s*플라스크|quicksilver flask"),
    ("onslaught", r"은\s*플라스크|silver flask"),
    ("critical", r"다이아몬드\s*플라스크|diamond flask"),
    ("damage", r"유황\s*플라스크|sulphur flask"),
    ("chaos-resistance", r"자수정\s*플라스크|amethyst flask"),
    ("fire-resistance", r"루비\s*플라스크|ruby flask"),
    ("cold-resistance", r"사파이어\s*플라스크|sapphire flask"),
    ("lightning-resistance", r"토파즈\s*플라스크|topaz flask"),
    ("elemental-resistance", r"비스무트\s*플라스크|bismuth flask"),
    ("armour", r"화강암\s*플라스크|granite flask"),
    ("basalt", r"현무암\s*플라스크|basalt flask"),
    ("evasion", r"비취\s*플라스크|jade flask"),
    ("stibnite", r"연막\s*플라스크|stibnite flask"),
    ("phasing", r"석영\s*플라스크|quartz flask"),
    ("loot", r"황금\s*플라스크|gold flask"),
)
CONDITIONAL = re.compile(
    r"사용\s*시.*(?:상실|희생|피해를\s*받)|(?:lose|sacrifice|remove)\s+.*(?:life|energy shield)"
    r"|\btake\s+[^\n]*damage\s+on\s+use"
    r"|피격\s*시.*사용|충전.*도달.*사용|used\s+(?:when|on)|reused\s+at"
    r"|생명력.*1로|워스의|몸부림치는 벌레|writhing worms|doedre.s elixir|coruscating elixir", re.I,
)


@dataclass(frozen=True)
class FlaskDetails:
    name: str
    kind: str
    effect: str
    cost: int | None
    maximum: int | None
    charges: int | None
    duration: float | None


SILVER_FROM_HUD = FlaskDetails("은 플라스크", "utility", "onslaught", None, None, None, None)
# Reference strip order and fallback durations for interrupted HUD readings.
HUD_UTILITIES = (
    ("자수정 플라스크", "chaos-resistance", 6.5),
    ("화강암 플라스크", "armour", 6.0),
    ("루비 플라스크", "fire-resistance", 8.0),
    ("사파이어 플라스크", "cold-resistance", 8.0),
    ("수은 플라스크", "speed", 6.0),
)
HUD_BASE_DURATION = {effect: duration for _, effect, duration in HUD_UTILITIES} | {"onslaught": 6.0}


def read_details(text):
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    text = "\n".join(lines)
    charge = CHARGES.search(text)
    cost = KOREAN_COST.search(text)
    if cost:
        maximum, used = map(int, cost.groups())
    elif cost := ENGLISH_COST.search(text):
        used, maximum = map(int, cost.groups())
    else:
        return None
    if not charge or not 0 < used <= maximum <= 999 or int(charge[1]) > maximum:
        return None
    titles = [line for line in lines if re.search(r"플라스크|\bflask\b", line, re.I)]
    if not titles:
        titles = lines[:lines.index(cost[0])] if cost[0] in lines else lines[:4]
    titles = [line for line in titles if not re.search(r"^(?:Item Class|Rarity|아이템 종류|희귀도|[- ]+$)", line, re.I)]
    name = titles[0] if titles else ""
    if not name or len(name) > 90:
        return None
    life = bool(LIFE.search(text) or re.search(r"생명력\s*플라스크|life flask", name, re.I))
    mana = bool(MANA.search(text) or re.search(r"마나\s*플라스크|mana flask", name, re.I))
    hybrid = re.search(r"하이브리드\s*플라스크|hybrid flask", text, re.I)
    duration = DURATION.search(text)
    seconds = float(next(x for x in duration.groups() if x).replace(",", ".")) if duration else 0.0
    if CONDITIONAL.search(text):
        kind, effect = "manual", "conditional"
    elif hybrid or (life and mana):
        kind, effect = "hybrid", "recovery"
    elif life or mana:
        kind, effect = ("life" if life else "mana"), "recovery"
    elif seconds > 0:
        base = next((key for key, expression in BASE_EFFECTS if re.search(expression, name, re.I)), None)
        effect = base or next((key for key, expression in EFFECTS if re.search(expression, text, re.I)), name.casefold())
        kind = "utility"
    else:
        return None
    return FlaskDetails(name, kind, effect, used, maximum, int(charge[1]), seconds)


def scan_tooltip(image):
    with image, TemporaryDirectory(prefix="poe-flask-tooltip-") as directory:
        path = Path(directory) / "flask.png"
        image.save(path)
        command = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        result = subprocess.run([str(command), "-NoProfile", "-NonInteractive", "-File",
                                 str(ROOT / "poe-flask-tooltip.ps1"), "-ImagePath", str(path)],
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, encoding="utf-8",
                                timeout=5, creationflags=subprocess.CREATE_NO_WINDOW, check=False)
        return read_details(result.stdout) if result.returncode == 0 else None


def liquid_pixels(frame, slot, *, exclude_emblem=False):
    center = CENTERS[slot - 1]
    colors = []
    for y in range(506, 531):
        for x in range(center - 6, center + 7):
            red, green, blue = frame.getpixel((x, y))
            purple = min(red, blue) - green >= 19 and blue >= red
            colors.append((red - green >= 25 and red - blue >= 24 and 2 * (red - green) >= 3 * (green - blue),
                           blue - green >= 23 and blue - red >= 18 and not purple,
                           green - red >= 24 and green - blue >= 18 and not (exclude_emblem and 512 <= y < 524),
                           purple))
    return tuple(map(sum, zip(*colors)))


def liquid_color(fills, minimum=FILL_CHANGE):
    color = max(range(len(fills)), key=fills.__getitem__)
    return color if fills[color] >= minimum else None


def stable_icon(frame, slot, offset=0):
    center = CENTERS[slot - 1] + offset
    with frame.crop((center - 8, 490, center + 9, 504)) as crop, crop.convert("L") as grayscale:
        return grayscale.tobytes()


def same_icon(first, second, tolerance=13):
    return len(first) == len(second) and sum(abs(a - b) for a, b in zip(first, second)) <= tolerance * len(first)


def effect_bar(frame, slot):
    center = CENTERS[slot - 1]
    return sum(r >= 200 and g >= 175 and r - b >= 35 and g - b >= 25
               for r, g, b in (frame.getpixel((x, 536)) for x in range(center - 8, center + 9))) >= 2


@dataclass
class Slot:
    details: FlaskDetails
    icon: bytes
    color: int | None
    usable_fill: int | None
    charge_floor: int
    trial_fill: int
    attempted: tuple[int, float, bool] | None = None
    retry_at: float = 0.0

    def ready(self, fill):
        if self.attempted is not None or fill < FILL_CHANGE:
            return False
        if self.usable_fill is not None and fill >= self.usable_fill - 2:
            return not self.retry_at
        # The HUD gives a visual fill, not a numeric charge count. Try once
        # at a meaningfully higher fill and let the game enforce the cost.
        return fill >= self.trial_fill + FILL_CHANGE

    def utility_ready(self, fill):
        # The colored liquid is an observation, not a precise charge count.
        # Let the game decide whether the remaining liquid funds another use.
        return self.attempted is None and fill > 0 and (not self.retry_at or fill > self.trial_fill)

    def update(self, fill, now, active=False):
        cost = self.details.cost or 0
        if now >= self.retry_at:
            self.retry_at = 0.0
        if self.attempted is None:
            if self.usable_fill is None or fill < self.usable_fill - 2:
                self.charge_floor = 0
            else:
                self.charge_floor = max(self.charge_floor, cost)
            return False
        before, until, was_active = self.attempted
        spent = fill <= before - FILL_CHANGE or (self.details.kind == "utility" and before > 0 and fill == 0)
        confirmed = now <= until and (spent or (active and not was_active))
        if confirmed or (spent and self.details.kind == "utility"):
            self.charge_floor = max(0, self.charge_floor - cost)
            usable = before
            if spent and cost and self.charge_floor >= cost and fill >= FILL_CHANGE:
                usable = fill
            self.usable_fill = usable if self.usable_fill is None else min(usable, self.usable_fill)
            self.trial_fill = min(fill, before) if spent else max(self.trial_fill, before)
            self.retry_at = 0.0
            self.attempted = None
            return True
        elif now > until:
            self.trial_fill = before if self.details.kind == "utility" else max(self.trial_fill, before)
            self.retry_at = now + CONFIRMED_FILL_RETRY_SECONDS
            self.attempted = None
        return False


@dataclass
class EffectBar:
    until: float
    last_read: float | None = None
    absent_since: float | None = None


class FlaskProfiles:
    def __init__(self, *, reader=scan_tooltip):
        with Image.open(ROOT / "silver-flask-neck.png") as reference:
            self.silver_icon = reference.tobytes()
        self.utility_icons = []
        with Image.open(ROOT / "utility-flask-emblems.png") as reference:
            for index, (name, effect, _) in enumerate(HUD_UTILITIES):
                left = index * EMBLEM_WIDTH
                with reference.crop((left, 0, left + EMBLEM_WIDTH, 12)) as tile:
                    details = FlaskDetails(name, "utility", effect, None, None, None, None)
                    self.utility_icons.append(details)
            pixels = np.asarray(reference).reshape(12, len(self.utility_icons), EMBLEM_WIDTH, 3)
            # Signed differences preserve the full 0..255 error in either direction.
            self.utility_pixels = pixels.transpose(1, 0, 2, 3).astype(np.int16)
        self.reader = reader
        self.executor = ThreadPoolExecutor(max_workers=1, thread_name_prefix="flask-tooltip")
        self.slots = {}
        self.hover = None
        self.next_tooltip_at = 0.0
        self.tooltip_retry_delay = TOOLTIP_RETRY_SECONDS
        self.tooltip_status = None
        self.inventory_open = False
        self.equipment_stamp = None
        self.job = None
        self.generation = 0
        self.fills = {}
        self.active = set()
        self.last_use = {}
        self.last_attempt = {}
        self.effect_bars = {}
        self.last_frame_at = None

    def clear(self, *, keep_effects=False):
        if self.slots or self.job is not None:
            self.generation += 1
        if keep_effects:
            for bar in self.effect_bars.values():
                bar.last_read = bar.absent_since = None
            for item in self.slots.values():
                if item.details.kind == "utility" and item.attempted is not None:
                    self.guard_unobserved_use(item.details)
        else:
            self.last_use.clear()
            self.last_attempt.clear()
            self.effect_bars.clear()
        self.slots.clear()
        self.fills.clear()
        self.active.clear()
        self.hover = None
        self.tooltip_status = None
        self.last_frame_at = None

    def set_inventory(self, is_open, equipment_stamp=None):
        previous = self.equipment_stamp
        inventory_involved = is_open or self.inventory_open
        if equipment_stamp is not None or inventory_involved:
            self.equipment_stamp = equipment_stamp
        # Same-base flasks can have different modifiers. Keep a profile only
        # if the interaction history covers the period when an edit was possible.
        if previous is None or equipment_stamp is None:
            changed = (is_open != self.inventory_open or
                       (inventory_involved and previous != equipment_stamp))
        else:
            belt, inventory = equipment_stamp
            changed = belt != previous[0] or (inventory_involved and inventory != previous[1])
        if changed:
            self.clear(keep_effects=True)
        self.inventory_open = is_open

    def save(self, slot, details, icon, fills, *, hud_color=None):
        previous = self.slots.get(slot)
        refining = (previous is not None and previous.details.kind == details.kind == "utility"
                    and previous.details.effect == details.effect)
        color = (SILVER_LIQUID if details is SILVER_FROM_HUD else hud_color if hud_color is not None
                 else previous.color if refining and previous.color is not None
                 else liquid_color(fills, minimum=1 if details.kind == "utility" else FILL_CHANGE))
        fill = fills[color] if color is not None else 0
        charges = details.charges or 0
        usable_fill = fill if color is not None and details.cost is not None and charges >= details.cost else None
        item = Slot(details, icon, color, usable_fill, charges, trial_fill=fill if usable_fill is None else 0)
        if refining:
            item.attempted, item.retry_at, item.trial_fill = previous.attempted, previous.retry_at, previous.trial_fill
        self.slots[slot] = item

    def match_utility(self, frame, slot):
        # The bottle silhouettes and green liquid can be identical across bases.
        # Compare the RGB crest with a margin over the second-closest base.
        center = CENTERS[slot - 1]
        with frame.crop((center - 6, 512, center + 7, 524)) as crop:
            band = np.asarray(crop)
        emblems = np.stack([band[:, i:i + EMBLEM_WIDTH] for i in range(3)])
        scores = np.abs(self.utility_pixels[:, None] - emblems).sum(axis=(2, 3, 4), dtype=np.int32).min(axis=1)
        index, runner_up = scores.argsort()[:2]
        best, second = scores[index], scores[runner_up]
        pixels = emblems[0].size
        if best <= EMBLEM_ERROR * pixels and second - best >= EMBLEM_MARGIN * pixels:
            return self.utility_icons[index]
        return None

    def match_silver(self, frame, slot, icon):
        # Only compare the neck of the bottle, above the charge liquid and effect bar.
        return same_icon(self.silver_icon, icon, SILVER_ICON_ERROR) or any(
            same_icon(self.silver_icon, stable_icon(frame, slot, offset), SILVER_ICON_ERROR) for offset in (-1, 1)
        )

    def capture(self, desktop, hwnd, width, height, slot):
        center = CENTERS[slot - 1]
        origin = desktop.win32gui.ClientToScreen(hwnd, (0, 0))
        left = max(0, center - 188) * width // 960
        right = (center + 188) * width // 960
        top, bottom = height * 205 // 540, height * 490 // 540
        desktop.screen_point(hwnd, (left, top))
        desktop.screen_point(hwnd, (right - 1, bottom - 1))
        image = ImageGrab.grab(bbox=(origin[0] + left, origin[1] + top,
                                    origin[0] + right, origin[1] + bottom), all_screens=True)
        if not desktop.foreground(hwnd) or desktop.win32gui.ClientToScreen(hwnd, (0, 0)) != origin:
            image.close()
            return None
        if image.width >= 920:
            return image
        with image:
            return image.resize((image.width * 2, image.height * 2), Image.Resampling.LANCZOS)

    def observe(self, frame, desktop, hwnd, width, height, now):
        if self.job is not None and self.job[0].done():
            job, generation, slot, icon, fills = self.job
            self.job = None
            try:
                details = job.result()
            except (OSError, subprocess.SubprocessError, UnicodeError):
                details = None
            if generation == self.generation:
                if details is not None and same_icon(icon, stable_icon(frame, slot)):
                    self.save(slot, details, icon, fills)
                    self.tooltip_status = {"slot": slot, "state": "recognized", "name": details.name,
                                           "current": details.charges, "cost": details.cost, "maximum": details.maximum}
                else:
                    if self.hover == slot:
                        self.next_tooltip_at = now + self.tooltip_retry_delay
                        self.tooltip_retry_delay = min(TOOLTIP_MAX_RETRY_SECONDS, 2 * self.tooltip_retry_delay)
                    self.tooltip_status = {"slot": slot, "state": "retrying"}
        self.active = set()
        self.fills = {}
        if frame.mode != "RGB" or frame.size != (960, 540):
            return
        effect_samples = {}
        for slot in range(1, len(CENTERS) + 1):
            icon = stable_icon(frame, slot)
            visual = self.match_utility(frame, slot)
            item = self.slots.get(slot)
            if item is not None and (not same_icon(item.icon, icon) or (
                    visual is not None and item.details.kind == "utility" and item.details.effect != visual.effect)):
                del self.slots[slot]
                item = None
            if item is None:
                details = visual or (SILVER_FROM_HUD if self.match_silver(frame, slot, icon) else None)
                if details is None:
                    continue
                fills = liquid_pixels(frame, slot, exclude_emblem=visual is not None)
                self.save(slot, details, icon, fills, hud_color=UTILITY_LIQUID if visual else None)
                item = self.slots[slot]
            else:
                if visual is not None and item.details.kind == "utility":
                    item.color = UTILITY_LIQUID
                fills = liquid_pixels(frame, slot, exclude_emblem=(visual is not None or (
                    item.details.kind == "utility" and item.color == UTILITY_LIQUID
                    and item.details.effect in HUD_BASE_DURATION)))
            if item.color is None:
                item.color = liquid_color(fills, minimum=1 if item.details.kind == "utility" else FILL_CHANGE)
            fill = fills[item.color] if item.color is not None else 0
            self.fills[slot] = fill
            active = effect_bar(frame, slot)
            details = item.details
            if (details.kind == "utility" and item.attempted is not None and now > item.attempted[1]
                    and (self.last_frame_at is None or now - self.last_frame_at > EFFECT_BAR_MAX_GAP)):
                # The confirmation window elapsed without a reliable final sample.
                self.guard_unobserved_use(details)
            confirmed = item.update(fill, now, active)
            if details.kind == "utility":
                other_active, other_confirmation = effect_samples.get(details.effect, (False, None))
                effect_samples[details.effect] = active or other_active, details if confirmed else other_confirmation
            if active:
                self.active.add(slot)
        for effect, (active, confirmation) in effect_samples.items():
            self.observe_effect(effect, active, confirmation, now)
        self.last_frame_at = now

        x, y = desktop.win32gui.ScreenToClient(hwnd, desktop.win32api.GetCursorPos())
        x, y = x * 960 / width, y * 540 / height
        slot = next((i for i, center in enumerate(CENTERS, 1) if abs(x - center) <= 9 and 490 <= y < 536), None)
        if slot is None:
            self.hover = None
            return
        if self.hover != slot:
            self.hover = slot
            self.tooltip_retry_delay = TOOLTIP_RETRY_SECONDS
            self.next_tooltip_at = now + TOOLTIP_SETTLE_SECONDS
        if self.job is not None or now < self.next_tooltip_at:
            return
        image = self.capture(desktop, hwnd, width, height, slot)
        if image is not None:
            self.job = (self.executor.submit(self.reader, image), self.generation, slot,
                        stable_icon(frame, slot), liquid_pixels(frame, slot,
                                                              exclude_emblem=self.match_utility(frame, slot) is not None))
            self.next_tooltip_at = float("inf")

    def guard_unobserved_use(self, details):
        effect = details.effect
        started_at, _ = self.last_attempt[effect]
        if details.duration is not None:
            self.last_use[effect] = max(self.last_use.get(effect, 0), started_at + details.duration)
        else:
            until = started_at + HUD_BASE_DURATION.get(effect, USE_CONFIRMATION_SECONDS)
            bar = self.effect_bars.get(effect)
            if bar is None or bar.until < until:
                self.effect_bars[effect] = EffectBar(until)

    def observe_effect(self, effect, active, confirmation, now):
        bar = self.effect_bars.get(effect)
        base_duration = HUD_BASE_DURATION.get(effect, EFFECT_BAR_SETTLE_SECONDS)
        if confirmation is not None:
            started_at, _ = self.last_attempt[effect]
            if confirmation.duration is not None:
                self.last_use[effect] = started_at + confirmation.duration
            bar = self.effect_bars[effect] = EffectBar(started_at + (confirmation.duration or base_duration))
        if active:
            if bar is None or (bar.last_read is None and now >= bar.until):
                bar = self.effect_bars[effect] = EffectBar(now + base_duration)
            bar.until = max(bar.until, now + EFFECT_BAR_SETTLE_SECONDS)
            bar.last_read, bar.absent_since = now, None
        elif bar is not None and bar.last_read is not None:
            if now - bar.last_read > EFFECT_BAR_MAX_GAP:
                # A capture gap cannot establish an early end to the effect.
                bar.until = max(bar.until, now + EFFECT_BAR_SETTLE_SECONDS)
                bar.last_read = bar.absent_since = None
            else:
                if bar.absent_since is None:
                    bar.absent_since = now
                if now >= bar.absent_since + EFFECT_BAR_SETTLE_SECONDS:
                    del self.effect_bars[effect]
                else:
                    bar.until = max(bar.until, bar.absent_since + EFFECT_BAR_SETTLE_SECONDS)
                    bar.last_read = now

    def recovery_slots(self, ready, frame):
        result = {"life": [], "mana": []}
        for pool in result:
            for slot in ready[pool]:
                if slot in self.slots:
                    continue
                if pool == "mana":
                    _, blue, _, purple = liquid_pixels(frame, slot)
                    if purple >= 12 and purple >= blue * .45:
                        continue
                result[pool].append(slot)
        for slot, item in self.slots.items():
            if not item.ready(self.fills.get(slot, 0)):
                continue
            for pool in result:
                if item.details.kind in (pool, "hybrid"):
                    result[pool].append(slot)
        return result

    def effect_blocked(self, effect, now):
        bar = self.effect_bars.get(effect)
        return (bar is not None and now < bar.until) or now < self.last_use.get(effect, 0) or any(
            item.details.effect == effect and (slot in self.active or item.attempted is not None)
            for slot, item in self.slots.items()
        )

    def hud_flasks(self, now):
        observations = {}
        for slot, item in self.slots.items():
            if item.details.kind != "utility":
                continue
            fill = self.fills.get(slot, 0)
            if slot in self.active:
                state = "effect-active"
            elif item.attempted is not None:
                state = "awaiting-effect"
            elif not fill:
                state = "empty"
            elif self.effect_blocked(item.details.effect, now) or not item.utility_ready(fill):
                state = "waiting"
            else:
                state = "ready"
            observations[slot] = {"name": item.details.name, "state": state}
        return observations

    def utility_slots(self, now, excluded, speed_active, last_speed_slot=0):
        candidates = {}
        for slot, item in sorted(self.slots.items()):
            if item.details.kind != "utility" or not item.utility_ready(self.fills.get(slot, 0)):
                continue
            effect = item.details.effect
            if effect == "speed" and (slot in excluded or speed_active):
                continue
            if not self.effect_blocked(effect, now):
                candidates.setdefault(effect, []).append(slot)
        selected = {}
        for effect, slots in candidates.items():
            _, last_slot = self.last_attempt.get(effect, (0, 0))
            if effect == "speed" and last_speed_slot:
                last_slot = last_speed_slot
            selected[effect] = next((slot for slot in slots if slot > last_slot), slots[0])
        return selected

    def is_speed(self, slot):
        return slot in self.slots and self.slots[slot].details.effect == "speed"

    def record(self, slot, now):
        item = self.slots.get(slot)
        if item is not None:
            item.attempted = self.fills.get(slot, 0), now + USE_CONFIRMATION_SECONDS, slot in self.active
            if item.details.kind == "utility":
                self.last_attempt[item.details.effect] = now, slot
