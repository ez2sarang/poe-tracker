"""Check the packaged flask worker against representative Eternal Labyrinth entries."""

import os
from pathlib import Path
import runpy
import sys
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import Mock, patch

from PIL import Image


def check_stationary_utility_dispatch(campaign, worker, action, references):
    observe = Mock(return_value=4)
    references.timed_flask = SimpleNamespace(observe=observe, status="quicksilver-ready", proposed_slots=(4,),
                                             excluded_slots=(), last_used_slot=0, record=Mock())
    references.classify = Mock(return_value="hud-visible")
    references.analyse = Mock(return_value={"life": {"state": "unavailable"}, "mana": {"state": "unavailable"}})
    desktop = SimpleNamespace(win32api=SimpleNamespace(GetCursorPos=lambda: (0, 0), GetAsyncKeyState=Mock(return_value=0)),
                              win32gui=SimpleNamespace(ScreenToClient=lambda _, point: point), native_errors=(),
                              frame=lambda _: (Image.new("RGB", (960, 540)), 960, 540), apply=Mock())
    run = campaign["run_support_only"]
    entry = {"region": "은신처", "enteredAt": "sample"}
    with patch.dict(run.__globals__, focused_target=lambda *_: True):
        result = run(action, references, desktop, 1, (1, 42), entry, lambda: entry, enable_timed_flask=True)
    assert result["decision"]["flaskPool"] == "utility"
    assert result["decision"]["timedFlaskArea"] == "hideout"
    assert desktop.apply.call_args.args[0] == {"action": "flask-slot-4"}
    desktop.win32api.GetAsyncKeyState.assert_not_called()
    assert observe.call_count == 1

    timed = runpy.run_path(str(worker / "poe-timed-flask.py"))["TimedFlask"](excluded_slots=())
    with Image.open(worker / "report" / "evidence" / "poe-quicksilver-before-hud.png") as crest:
        with Image.new("RGB", (960, 540)) as frame:
            frame.paste(crest.crop((225, 493, 242, 502)), (225, 493))
            frame.paste(crest.crop((228, 512, 239, 524)), (228, 512))
            assert timed.observe(frame, now=1) is None
            frame.paste((20, 120, 40), (231, 527, 234, 528))
            assert timed.observe(frame, now=2) == 4
            timed.record(2, slot=4)
            frame.paste(crest.crop((225, 493, 242, 502)), (248, 493))
            frame.paste(crest.crop((228, 512, 239, 524)), (251, 512))
            frame.paste((20, 120, 40), (255, 525, 258, 528))
            assert timed.observe(frame, now=3) is None
            assert timed.observe(frame, now=3.5) == 5
            frame.paste((220, 200, 130), (231, 536, 234, 537))
            assert timed.observe(frame, now=3.6, ignored_slots=(4,)) == 5
            with Image.open(worker / "utility-flask-emblems.png") as emblems:
                frame.paste(emblems.crop((22, 0, 33, 12)), (228, 512))
                frame.paste(emblems.crop((33, 0, 44, 12)), (251, 512))
            assert timed.observe(frame, now=4) is None


def check_flasks_recheck_without_waiting(campaign, worker, action, references):
    flask = runpy.run_path(str(worker / "poe-flask-profiles.py"))
    profiles = references.flask_profiles
    references.timed_flask = runpy.run_path(str(worker / "poe-timed-flask.py"))["TimedFlask"](excluded_slots=())
    for slot, effect in ((2, "chaos-resistance"), (3, "armour")):
        details = flask["FlaskDetails"](effect, "utility", effect, 30, 60, 60, 6.0)
        profiles.save(slot, details, b"profile", (0, 0, 0, 30))
        profiles.fills[slot] = 30
    profiles.observe = Mock()
    references.patterns.flask_only_recovery = Mock(side_effect=[("life", 1, 450), None, None, None, None])
    references.patterns.record_flask_only = Mock()
    steps = []
    outcomes = []
    entry = {"region": "은신처", "enteredAt": "sample"}
    run = campaign["run_support_only"]
    slept = Mock(side_effect=lambda _: steps.append("wait"))

    def capture(_):
        steps.append("capture")
        frame = Image.new("RGB", (960, 540))
        with Image.open(worker / "report/evidence/poe-quicksilver-before-hud.png") as source:
            with source.crop((225, 493, 242, 502)) as crest, source.crop((228, 512, 239, 524)) as emblem:
                for center in (233, 256):
                    frame.paste(crest, (center - 8, 493))
                    frame.paste(emblem, (center - 5, 512))
                    frame.paste((20, 120, 40), (center - 2, 525, center + 2, 526))
        return frame, 960, 540

    def apply(request, receipt, *, verified_flask):
        assert verified_flask[:2] == (1, (1, 42))
        steps.append(request["action"])
        receipt.update(inputEvents=1, releaseSent=True)

    desktop = SimpleNamespace(frame=capture, apply=apply, native_errors=())

    def tick(*_):
        if slept.called:
            return {"sessionEnded": True, "reason": "end-of-fixture"}
        return run(action, references, desktop, 1, (1, 42), entry, lambda: entry, enable_timed_flask=True)

    with patch.dict(run.__globals__, focused_target=lambda *_: True):
        campaign["campaign_loop"](tick, continuous=True, emit=outcomes.append, sleep=slept)
    assert steps == ["capture", "flask-slot-1", "capture", "flask-slot-2", "capture", "flask-slot-3",
                     "capture", "flask-slot-4", "capture", "wait"], steps
    assert outcomes[0]["reason"] == "flasks-only-input-delivered"
    assert outcomes[0]["decision"]["readyUtilitySlots"] == {"chaos-resistance": 2, "armour": 3, "speed": 4}
    assert [item["decision"]["flaskSlot"] for item in outcomes[1:4]] == [2, 3, 4]
    references.patterns.record_flask_only.assert_called_once_with("life", 450, slot=1)


def main():
    worker = Path(sys.executable).parent
    campaign = runpy.run_path(str(worker / "poe-campaign.py"))
    action, references, _ = campaign["load_runtime"]()
    regions = campaign["REGION_LOG"]
    cases = (
        ("교회당 통로", "EndGame_Labyrinth_RT_straight_bottleneck", "field"),
        ("사유지 교차로", "EndGame_Labyrinth_OH_quad_door_#", "field"),
        ("지망자의 광장", "Labyrinth_Airlock", None),
        ("지망자의 시험", "EndGame_Labyrinth_boss_2", "labyrinth-boss"),
        ("지망자의 시험", "3_Labyrinth_boss_2", "labyrinth-boss"),
    )
    with TemporaryDirectory() as directory:
        path = Path(directory) / "client.txt"
        with patch.dict(os.environ, {"POE_CAMPAIGN_LOG": str(path)}):
            for second, (name, area, expected) in enumerate(cases):
                prefix = f"2026/11/28 20:00:{second:02d}+0900 1234 ab "
                path.write_text(
                    f'{prefix}[DEBUG Client 42] Generating level 75 area "{area}" with seed 1\n'
                    f"{prefix}[INFO Client 42] : {name}에 진입했습니다.\n",
                    encoding="utf-8",
                )
                entry = regions["read_entry"]()
                if not entry or campaign["timed_flask_area_mode"](references, entry, 42) != expected:
                    raise RuntimeError(f"Packaged worker classified {area} incorrectly")
                if campaign["timed_flask_field"](references, entry, 42) != (expected == "field"):
                    raise RuntimeError(f"Packaged worker misclassified movement flask use in {area}")
                if campaign["timed_flask_area_mode"](references, entry, 43) is not None:
                    raise RuntimeError(f"Packaged worker accepted another client's area: {area}")
    check_stationary_utility_dispatch(campaign, worker, action, references)
    check_flasks_recheck_without_waiting(campaign, worker, action, references)
    print("Packaged flask area, stationary use, rotation, and immediate mixed-flask dispatch checks passed")


if __name__ == "__main__":
    main()
