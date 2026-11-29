"""Check the packaged flask worker against representative Eternal Labyrinth entries."""

import os
from pathlib import Path
import runpy
import sys
from tempfile import TemporaryDirectory
from unittest.mock import patch


def main():
    worker = Path(sys.executable).parent
    campaign = runpy.run_path(str(worker / "poe-campaign.py"))
    _, references, _ = campaign["load_runtime"]()
    regions = campaign["REGION_LOG"]
    cases = (
        ("교회당 통로", "EndGame_Labyrinth_RT_straight_bottleneck", True),
        ("사유지 교차로", "EndGame_Labyrinth_OH_quad_door_#", True),
        ("지망자의 광장", "Labyrinth_Airlock", False),
        ("지망자의 시험", "EndGame_Labyrinth_boss_2", False),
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
                if not entry or campaign["timed_flask_field"](references, entry, 42) != expected:
                    raise RuntimeError(f"Packaged worker classified {area} incorrectly")
                if campaign["timed_flask_field"](references, entry, 43):
                    raise RuntimeError(f"Packaged worker accepted another client's area: {area}")
    print("Packaged Eternal Labyrinth flask checks passed")


if __name__ == "__main__":
    main()
