"""Track physical Ctrl separately from the shortcut's temporary key releases."""

from contextlib import contextmanager
import ctypes
from ctypes import wintypes
from time import monotonic


CONTROL_KEYS = (0xA2, 0xA3)
RI_KEY_BREAK = 0x01
RI_KEY_E0 = 0x02
WM_INPUT = 0x00FF
HWND_MESSAGE = -3
RIDEV_REMOVE = 0x0001
RIDEV_INPUTSINK = 0x0100
RID_INPUT = 0x10000003
MOUSE_BUTTON_CHANGES = 0x03FF
LEFT_BUTTON_CHANGES = 0x0003


class RawInputDevice(ctypes.Structure):
    _fields_ = (("usage_page", wintypes.USHORT), ("usage", wintypes.USHORT),
                ("flags", wintypes.DWORD), ("window", wintypes.HWND))


class RawInputHeader(ctypes.Structure):
    _fields_ = (("type", wintypes.DWORD), ("size", wintypes.DWORD),
                ("device", wintypes.HANDLE), ("param", wintypes.WPARAM))


class RawMouse(ctypes.Structure):
    _fields_ = (("flags", wintypes.USHORT), ("buttons", wintypes.ULONG), ("raw_buttons", wintypes.ULONG),
                ("delta_x", wintypes.LONG), ("delta_y", wintypes.LONG), ("extra", wintypes.ULONG))


class RawKeyboard(ctypes.Structure):
    _fields_ = (("scan", wintypes.USHORT), ("flags", wintypes.USHORT), ("reserved", wintypes.USHORT),
                ("key", wintypes.USHORT), ("message", wintypes.UINT), ("extra", wintypes.ULONG))


class RawInputData(ctypes.Union):
    _fields_ = (("mouse", RawMouse), ("keyboard", RawKeyboard))


class RawInput(ctypes.Structure):
    _fields_ = (("header", RawInputHeader), ("data", RawInputData))


class PhysicalControl:
    def __init__(self):
        self.keys = set()
        self.listening = False

    def reset(self, desktop, listening):
        self.keys = (
            {key for key in CONTROL_KEYS if desktop.win32api.GetAsyncKeyState(key) & 0x8000}
            if listening else set()
        )
        self.listening = listening

    def observe(self, key, flags, device):
        if not device:
            return
        if key == 0x11:
            key = CONTROL_KEYS[bool(flags & RI_KEY_E0)]
        if key in CONTROL_KEYS:
            if flags & RI_KEY_BREAK:
                self.keys.discard(key)
            else:
                self.keys.add(key)


class FlaskEquipmentInput:
    """Observe the foreground game's equipment clicks without intercepting mouse delivery."""

    def __init__(self, *, clock=monotonic):
        self.clock = clock
        self.attached = False
        self.listening = False
        self.stamp = (0, 0)
        self.target = None
        self.registration = None
        self.retry_at = None

    def observe(self, buttons, point):
        if not buttons & MOUSE_BUTTON_CHANGES:
            return
        x, y = point
        belt, inventory = self.stamp
        on_belt = 148 <= x <= 270 and 486 <= y < 540
        if on_belt and buttons & LEFT_BUTTON_CHANGES:
            self.stamp = belt + 1, inventory
        elif on_belt or (x >= 570 and y < 480):
            self.stamp = belt, inventory + 1

    def snapshot(self):
        return self.stamp if self.listening else None

    def follow(self, hwnd):
        if self.registration is None:
            return
        now = self.clock()
        same_target = hwnd == self.target
        if same_target and (self.retry_at is None or now < self.retry_at):
            return
        self.listening = False
        self.target = hwnd
        belt, inventory = self.stamp
        self.stamp = belt + int(same_target and hwnd is not None), inventory + 1
        registered = self.registration(hwnd)
        self.listening = registered and hwnd is not None
        self.retry_at = None if registered else now + 1

    @contextmanager
    def listen(self, desktop, physical=None):
        gui = desktop.win32gui
        user = desktop.user32
        user.RegisterRawInputDevices.argtypes = (ctypes.POINTER(RawInputDevice), wintypes.UINT, wintypes.UINT)
        user.RegisterRawInputDevices.restype = wintypes.BOOL
        user.GetRawInputData.argtypes = (wintypes.HANDLE, wintypes.UINT, wintypes.LPVOID,
                                         ctypes.POINTER(wintypes.UINT), wintypes.UINT)
        user.GetRawInputData.restype = wintypes.UINT
        user.GetMessagePos.restype = wintypes.DWORD
        packet = RawInput()
        packet_size = ctypes.sizeof(packet)
        size = wintypes.UINT(packet_size)
        header_size = ctypes.sizeof(RawInputHeader)
        mouse_size = header_size + ctypes.sizeof(RawMouse)
        keyboard_size = header_size + ctypes.sizeof(RawKeyboard)

        def receive(window, message, wparam, lparam):
            if message == WM_INPUT and self.listening:
                try:
                    size.value = packet_size
                    count = user.GetRawInputData(lparam, RID_INPUT, ctypes.byref(packet), ctypes.byref(size), header_size)
                    if not header_size <= count <= packet_size:
                        raise OSError("Unexpected Raw Input packet size")
                    mouse_click = (packet.header.type == 0 and count >= mouse_size
                                   and packet.data.mouse.buttons & MOUSE_BUTTON_CHANGES)
                    key_packet = physical is not None and packet.header.type == 1 and count >= keyboard_size
                    hwnd = self.target
                    if (mouse_click or key_packet) and hwnd is not None and gui.GetForegroundWindow() == hwnd:
                        if mouse_click:
                            pos = user.GetMessagePos()
                            point = ctypes.c_short(pos).value, ctypes.c_short(pos >> 16).value
                            x, y = gui.ScreenToClient(hwnd, point)
                            _, _, width, height = gui.GetClientRect(hwnd)
                            if 0 <= x < width and 0 <= y < height:
                                self.observe(packet.data.mouse.buttons, (960 * x / width, 540 * y / height))
                        else:
                            keyboard = packet.data.keyboard
                            physical.observe(keyboard.key, keyboard.flags, packet.header.device)
                except (OSError, *desktop.native_errors):
                    self.listening = False
                    if physical is not None:
                        physical.reset(desktop, False)
                    self.retry_at = self.clock() + 1
            return gui.DefWindowProc(window, message, wparam, lparam)

        window_class = gui.WNDCLASS()
        window_class.hInstance = desktop.win32api.GetModuleHandle(None)
        window_class.lpszClassName = "PoEFlaskEquipmentInput"
        window_class.lpfnWndProc = receive
        atom = window = None
        try:
            atom = gui.RegisterClass(window_class)
            window = gui.CreateWindowEx(0, atom, "", 0, 0, 0, 0, 0, HWND_MESSAGE, 0, window_class.hInstance, None)
        except desktop.native_errors:
            pass

        def register(hwnd):
            usages = (2, 6) if physical is not None else (2,)
            flags = RIDEV_INPUTSINK if hwnd is not None else RIDEV_REMOVE
            devices = (RawInputDevice * len(usages))(
                *(RawInputDevice(1, usage, flags, window if hwnd is not None else None) for usage in usages)
            )
            registered = bool(user.RegisterRawInputDevices(devices, len(devices), ctypes.sizeof(RawInputDevice)))
            if physical is not None:
                physical.reset(desktop, registered and hwnd is not None)
            return registered

        self.attached = bool(window)
        self.registration = register if window else None
        try:
            yield
        finally:
            self.follow(None)
            self.registration = None
            self.attached = False
            self.retry_at = None
            if window:
                gui.DestroyWindow(window)
            if atom:
                gui.UnregisterClass(atom, window_class.hInstance)


@contextmanager
def plain_control(desktop, physical, held, allowed, declined):
    if not held(desktop, 0x11):
        yield
        return

    sides = tuple(key for key in CONTROL_KEYS if held(desktop, key))
    if not sides or physical is None or not physical.listening or not all(key in physical.keys for key in sides):
        raise declined("flask-shortcut-control-state-unavailable")

    released = []
    try:
        for key in sides:
            if not allowed():
                raise declined("flask-shortcut-context-changed")
            _, down, up = desktop.key_events(key)
            if not desktop.send(up):
                raise declined("flask-shortcut-control-release-rejected")
            released.append((key, down, up))
        yield
    finally:
        restored_all = True
        for key, down, up in released:
            if not allowed() or key not in physical.keys:
                continue
            if not desktop.send(down):
                restored_all = False
            elif not allowed() or key not in physical.keys:
                # A physical release during the restore must win over our key-down.
                restored_all = desktop.send(up) and restored_all
        if not restored_all:
            raise declined("flask-shortcut-control-restore-rejected")
