"""Read the flask HUD and the screen regions that gate automatic flask input."""

import ctypes
from ctypes import wintypes


FRAME_SIZE = (960, 540)
WIDTH, HEIGHT = FRAME_SIZE
# Bounds are in the canonical HUD coordinates used by the shipped detectors.
HUD_REGIONS = (
    (0, 5, 824, 46),       # Utility buff icons and inventory title.
    (415, 95, 705, 166),   # Pause, respawn and the upper quest panel mark.
    (395, 338, 531, 367),  # Remaining quest panel controls.
    (0, 391, 273, 540),    # Life, energy shield and the five flask slots.
    (834, 403, 960, 540),  # Mana amount, reservation and orb.
)
SRCCOPY = 0x00CC0020
HALFTONE = 4
REGION_UNION = 2
HGDI_ERROR = ctypes.c_void_p(-1).value


class BitmapInfoHeader(ctypes.Structure):
    _fields_ = (
        ("size", wintypes.DWORD), ("width", wintypes.LONG), ("height", wintypes.LONG),
        ("planes", wintypes.WORD), ("bits", wintypes.WORD), ("compression", wintypes.DWORD),
        ("image_size", wintypes.DWORD), ("x_pels_per_meter", wintypes.LONG),
        ("y_pels_per_meter", wintypes.LONG), ("colors_used", wintypes.DWORD),
        ("colors_important", wintypes.DWORD),
    )


class HudSurface:
    """Reuse one top-down DIB; the unused pixels remain black."""

    def __init__(self, gdi, screen, regions=HUD_REGIONS):
        handle = ctypes.c_void_p
        gdi.CreateCompatibleDC.argtypes = (handle,)
        gdi.CreateCompatibleDC.restype = handle
        gdi.CreateDIBSection.argtypes = (handle, ctypes.POINTER(BitmapInfoHeader), wintypes.UINT,
                                       ctypes.POINTER(handle), handle, wintypes.DWORD)
        gdi.CreateDIBSection.restype = handle
        gdi.SelectObject.argtypes = (handle, handle)
        gdi.SelectObject.restype = handle
        gdi.DeleteObject.argtypes, gdi.DeleteObject.restype = (handle,), wintypes.BOOL
        gdi.DeleteDC.argtypes, gdi.DeleteDC.restype = (handle,), wintypes.BOOL
        gdi.GdiFlush.argtypes, gdi.GdiFlush.restype = (), wintypes.BOOL
        gdi.CreateRectRgn.argtypes = (ctypes.c_int,) * 4
        gdi.CreateRectRgn.restype = handle
        gdi.CombineRgn.argtypes = (handle, handle, handle, ctypes.c_int)
        gdi.CombineRgn.restype = ctypes.c_int
        gdi.SelectClipRgn.argtypes, gdi.SelectClipRgn.restype = (handle, handle), ctypes.c_int
        self.gdi = gdi
        self.dc = gdi.CreateCompatibleDC(screen)
        self.previous = self.bitmap = None
        self.pixels = handle()
        if not self.dc:
            raise OSError("flask-hud-dc-unavailable")
        try:
            header = BitmapInfoHeader(ctypes.sizeof(BitmapInfoHeader), WIDTH, -HEIGHT, 1, 32)
            self.bitmap = gdi.CreateDIBSection(screen, ctypes.byref(header), 0, ctypes.byref(self.pixels), None, 0)
            if not self.bitmap or not self.pixels:
                raise OSError("flask-hud-bitmap-unavailable")
            previous = gdi.SelectObject(self.dc, self.bitmap)
            if not previous or previous == HGDI_ERROR:
                raise OSError("flask-hud-bitmap-select-failed")
            self.previous = previous
            if not gdi.SetStretchBltMode(self.dc, HALFTONE):
                raise OSError("flask-hud-stretch-mode-unavailable")
            if regions:
                self.select_regions(regions)
            ctypes.memset(self.pixels, 0, WIDTH * HEIGHT * 4)
        except OSError:
            self.close()
            raise

    def select_regions(self, regions):
        combined = self.gdi.CreateRectRgn(0, 0, 0, 0)
        if not combined:
            raise OSError("flask-hud-clip-unavailable")
        try:
            for bounds in regions:
                region = self.gdi.CreateRectRgn(*bounds)
                if not region:
                    raise OSError("flask-hud-clip-unavailable")
                try:
                    if not self.gdi.CombineRgn(combined, combined, region, REGION_UNION):
                        raise OSError("flask-hud-clip-unavailable")
                finally:
                    self.gdi.DeleteObject(region)
            if not self.gdi.SelectClipRgn(self.dc, combined):
                raise OSError("flask-hud-clip-unavailable")
        finally:
            self.gdi.DeleteObject(combined)

    def copy(self, screen, x, y, scale):
        # Read the desktop once. The destination clip limits which HUD pixels are written.
        if not self.gdi.StretchBlt(self.dc, 0, 0, WIDTH, HEIGHT, screen,
                                   x, y, WIDTH * scale, HEIGHT * scale, SRCCOPY):
            raise OSError("flask-hud-copy-unavailable")
        if not self.gdi.GdiFlush():
            raise OSError("flask-hud-flush-failed")
        return ctypes.string_at(self.pixels, WIDTH * HEIGHT * 4)

    def close(self):
        if self.previous:
            self.gdi.SelectObject(self.dc, self.previous)
        if self.bitmap:
            self.gdi.DeleteObject(self.bitmap)
        if self.dc:
            self.gdi.DeleteDC(self.dc)
        self.previous = self.bitmap = self.dc = None


class FlaskHudCapture:
    def __init__(self, desktop, declined):
        self.desktop = desktop
        self.declined = declined
        self.surface = None
        self.source = "full-window"

    def __call__(self, hwnd):
        desktop = self.desktop
        gui = desktop.win32gui
        self.source = "full-window"
        if not desktop.foreground(hwnd):
            raise self.declined("poe-is-not-foreground")
        _, _, width, height = gui.GetClientRect(hwnd)
        scale = width // WIDTH
        # Full-window fallback keeps fractional DPI/resolution scaling calibrated.
        if not 1 <= scale <= 8 or (width, height) != (WIDTH * scale, HEIGHT * scale):
            return desktop.foreground_frame(hwnd)
        origin = desktop.screen_point(hwnd, (0, 0))
        for point in ((width - 1, 0), (0, height - 1), (width - 1, height - 1), (width // 2, height // 2)):
            desktop.screen_point(hwnd, point)
        try:
            screen = gui.GetDC(0)
            try:
                if self.surface is None:
                    self.surface = HudSurface(desktop.gdi32, screen)
                pixels = self.surface.copy(screen, *origin, scale)
            finally:
                gui.ReleaseDC(0, screen)
        except desktop.native_errors:
            self.close()
            return desktop.foreground_frame(hwnd)
        if (not desktop.foreground(hwnd) or gui.ClientToScreen(hwnd, (0, 0)) != origin
                or gui.GetClientRect(hwnd)[2:] != (width, height)):
            raise self.declined("game-window-context-changed")
        self.source = "hud-regions"
        return desktop.image.frombytes("RGB", FRAME_SIZE, pixels, "raw", "BGRX"), width, height

    def close(self):
        if self.surface is not None:
            self.surface.close()
            self.surface = None
