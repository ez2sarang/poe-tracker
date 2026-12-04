"""Verify cropped frames against the packaged Windows HUD and input guards."""

import ctypes
from pathlib import Path
import runpy
import sys
from types import SimpleNamespace
from unittest.mock import patch

from PIL import Image, ImageChops


WORKER = Path(sys.executable).parent
CAPTURE = runpy.run_path(str(WORKER / "poe-flask-capture.py"))
REGIONS = CAPTURE["HUD_REGIONS"]
SIZE = CAPTURE["FRAME_SIZE"]


def check_detectors():
    campaign = runpy.run_path(str(WORKER / "poe-campaign.py"))
    action, references, _ = campaign["load_runtime"]()
    desktop = action["Desktop"]()
    required = (*action["PAUSE_REGIONS"], *action["RESPAWN_CHOICE_TEXT"].values(),
                action["CENTERED_RESPAWN_TEXT"], *campaign["FATE_PANEL_REGIONS"],
                (430, 139, 691, 160), (756, 29, 822, 44), (0, 393, 273, 540),
                (868, 405, 959, 539), (6, 7, 639, 31))
    for left, top, right, bottom in required:
        assert any(x1 <= left and y1 <= top and right <= x2 and bottom <= y2 for x1, y1, x2, y2 in REGIONS), (
            left, top, right, bottom)
    expected_scenes = {"poe-twilight-paused.jpg": "paused", "poe-coast-respawn-20261123.jpg": "respawn-visible",
                       "poe-twilight-club-equipped.jpg": "inventory-visible",
                       "poe-coast-fate-panel-20261123.png": "fate-panel-visible"}
    evidence = WORKER / "report" / "evidence"
    for path in evidence.iterdir():
        with Image.open(path) as image:
            if image.size != SIZE:
                continue
            with image.convert("RGB") as full, Image.new("RGB", SIZE) as partial:
                for region in REGIONS:
                    with full.crop(region) as tile:
                        partial.paste(tile, region[:2])
                scene = references.classify(full)
                assert references.classify(partial) == scene, path.name
                if path.name in expected_scenes:
                    assert scene == expected_scenes[path.name], (path.name, scene)
                assert desktop.paused(full) == desktop.paused(partial), path.name
                assert desktop.has_respawn_choices(full) == desktop.has_respawn_choices(partial), path.name
                assert desktop.respawn_point(full, *SIZE) == desktop.respawn_point(partial, *SIZE), path.name
                if scene == "hud-visible":
                    checks = [references.analyse(frame, *SIZE, references.hud, scene=scene, life_reservation=True)
                              for frame in (full, partial)]
                    for resource in ("life", "mana", "shield"):
                        assert checks[0][resource] == checks[1][resource], (path.name, resource)
    return desktop.gdi32, action["Declined"]


def check_windows_pixels(gdi):
    # Scale a textured non-desktop bitmap so the test requires no open game.
    # Use actual HALFTONE blits for both the old whole-frame and cropped paths.
    whole = CAPTURE["HudSurface"](gdi, None, regions=())
    cropped = CAPTURE["HudSurface"](gdi, None)
    screen = gdi.CreateCompatibleDC(None)
    pixels = ctypes.c_void_p()
    width, height = SIZE[0] * 2, SIZE[1] * 2
    header_type = CAPTURE["BitmapInfoHeader"]
    header = header_type(ctypes.sizeof(header_type), width, -height, 1, 32)
    bitmap = previous = None
    try:
        bitmap = gdi.CreateDIBSection(screen, ctypes.byref(header), 0, ctypes.byref(pixels), None, 0)
        assert bitmap and pixels
        previous = gdi.SelectObject(screen, bitmap)
        assert previous and previous != CAPTURE["HGDI_ERROR"]
        with Image.effect_noise((width, height), 45).convert("RGB") as source:
            data = source.tobytes("raw", "BGRX")
        ctypes.memmove(pixels, data, len(data))
        assert gdi.StretchBlt(whole.dc, 0, 0, *SIZE, screen, 0, 0, width, height, CAPTURE["SRCCOPY"])
        assert gdi.GdiFlush()
        raw = ctypes.string_at(whole.pixels, SIZE[0] * SIZE[1] * 4)
        with Image.frombytes("RGB", SIZE, raw, "raw", "BGRX") as expected:
            for _ in range(2):
                with patch.object(gdi, "StretchBlt", wraps=gdi.StretchBlt) as copy_screen:
                    raw = cropped.copy(screen, 0, 0, 2)
                copy_screen.assert_called_once()
                with Image.frombytes("RGB", SIZE, raw, "raw", "BGRX") as actual:
                    for region in REGIONS:
                        assert ImageChops.difference(expected.crop(region), actual.crop(region)).getbbox() is None, region
                    assert actual.getpixel((750, 280)) == (0, 0, 0)
    finally:
        if previous and previous != CAPTURE["HGDI_ERROR"]:
            gdi.SelectObject(screen, previous)
        if bitmap:
            gdi.DeleteObject(bitmap)
        if screen:
            gdi.DeleteDC(screen)
        cropped.close()
        whole.close()


def check_fallback(declined):
    desktop = SimpleNamespace(foreground=lambda hwnd: hwnd == 7,
                              win32gui=SimpleNamespace(GetClientRect=lambda _: (0, 0, 2560, 1440)),
                              foreground_frame=lambda hwnd: (hwnd, 2560, 1440))
    capture = CAPTURE["FlaskHudCapture"](desktop, declined)
    assert capture(7) == (7, 2560, 1440) and capture.source == "full-window"
    try:
        capture(8)
    except declined as error:
        assert str(error) == "poe-is-not-foreground"
    else:
        raise AssertionError("Background windows must not be captured")


if __name__ == "__main__":
    gdi, declined = check_detectors()
    check_windows_pixels(gdi)
    check_fallback(declined)
    print("Cropped GDI pixels, life/mana HUD, blocked scenes, and full-window fallback passed")
