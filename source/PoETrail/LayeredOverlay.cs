using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class LayeredOverlay : NativeWindow, IDisposable
    {
        private static readonly IntPtr Topmost = new IntPtr(-1);
        private const uint PreviousWindow = 3;
        private IntPtr surfaceDc;
        private IntPtr surfaceHandle;
        private IntPtr previousBitmap;
        private Bitmap surface;
        private bool visible;

        internal LayeredOverlay(string caption = "YoloMouse PoE Plasma Trail")
        {
            CreateHandle(new CreateParams
            {
                Caption = caption,
                Style = unchecked((int)0x80000000), // WS_POPUP
                ExStyle = 0x00080000 | 0x00000020 | 0x08000000 | 0x00000080 | 0x00000008,
                Width = 1,
                Height = 1
            });
            surfaceDc = Win32.CreateCompatibleDC(IntPtr.Zero);
            if (surfaceDc == IntPtr.Zero)
            {
                DestroyHandle();
                throw new Win32Exception();
            }
        }

        internal bool Visible { get { return visible; } }

        internal void Present(Rectangle bounds, Action<Graphics> paint, IntPtr behind = default(IntPtr), bool keepOrder = false)
        {
            EnsureSurface(bounds.Size);
            using (Graphics graphics = Graphics.FromImage(surface))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.FillRectangle(Brushes.Transparent, 0, 0, bounds.Width, bounds.Height);
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.SetClip(new Rectangle(Point.Empty, bounds.Size));
                paint(graphics);
            }

            var position = new Win32.Point(bounds.X, bounds.Y);
            var size = new Win32.Size(bounds.Width, bounds.Height);
            var origin = new Win32.Point(0, 0);
            var blend = new Win32.Blend { ConstantAlpha = 255, AlphaFormat = 1 };
            if (!Win32.UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size,
                surfaceDc, ref origin, 0, ref blend, 2))
                throw new Win32Exception();

            if (!visible || keepOrder)
            {
                IntPtr anchor = behind != IntPtr.Zero && Win32.IsWindowVisible(behind) ? behind : Topmost;
                IntPtr previous = anchor == Topmost ? IntPtr.Zero : anchor;
                if (!visible || Win32.GetWindow(Handle, PreviousWindow) != previous)
                {
                    // Show without taking focus from the underlying application.
                    const uint show = 0x0010 | 0x0040 | 0x0001 | 0x0002;
                    if (!Win32.SetWindowPos(Handle, anchor, 0, 0, 0, 0, show) &&
                        (anchor == Topmost || !Win32.SetWindowPos(Handle, Topmost, 0, 0, 0, 0, show)))
                        throw new Win32Exception();
                }
                visible = true;
            }
        }

        internal static bool IsAbove(IntPtr window, IntPtr target)
        {
            if (target == IntPtr.Zero || window == target || !Win32.IsWindowVisible(window)) return false;
            IntPtr previous = Win32.GetWindow(window, PreviousWindow);
            // Walk only the windows above the overlay. Do not let an unrelated topmost
            // window on another monitor prevent us from covering the pointer's target.
            for (int check = 0; previous != IntPtr.Zero && check < 256; check++)
            {
                if (previous == target) return false;
                previous = Win32.GetWindow(previous, PreviousWindow);
            }
            return previous == IntPtr.Zero;
        }

        internal bool EnsureAbove(IntPtr target)
        {
            if (IsAbove(Handle, target)) return true;
            const uint noActivateMoveOrSize = 0x0010 | 0x0002 | 0x0001;
            return Win32.SetWindowPos(Handle, Topmost, 0, 0, 0, 0, noActivateMoveOrSize) &&
                IsAbove(Handle, target);
        }

        internal void Hide()
        {
            if (!visible) return;
            Win32.ShowWindow(Handle, 0);
            visible = false;
        }

        internal void MoveTo(Point point)
        {
            const uint noZOrder = 0x0004;
            if (!Win32.SetWindowPos(Handle, IntPtr.Zero, point.X, point.Y, 0, 0, 0x0010 | 0x0001 | noZOrder))
                throw new Win32Exception();
        }

        private void EnsureSurface(Size size)
        {
            if (surface != null && surface.Width >= size.Width && surface.Height >= size.Height) return;
            int width = RoundUp(Math.Max(size.Width, surface == null ? 0 : surface.Width));
            int height = RoundUp(Math.Max(size.Height, surface == null ? 0 : surface.Height));
            ReleaseSurface();

            var info = new Win32.BitmapInfo
            {
                HeaderSize = 40, Width = width, Height = -height, Planes = 1, Bits = 32
            };
            IntPtr data;
            surfaceHandle = Win32.CreateDIBSection(surfaceDc, ref info, 0, out data, IntPtr.Zero, 0);
            if (surfaceHandle == IntPtr.Zero) throw new Win32Exception();
            previousBitmap = Win32.SelectObject(surfaceDc, surfaceHandle);
            if (previousBitmap == IntPtr.Zero || previousBitmap == new IntPtr(-1))
            {
                previousBitmap = IntPtr.Zero;
                ReleaseSurface();
                throw new Win32Exception();
            }
            try
            {
                surface = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, data);
            }
            catch
            {
                ReleaseSurface();
                throw;
            }
        }

        private static int RoundUp(int size)
        {
            return ((size + 127) / 128) * 128;
        }

        private void ReleaseSurface()
        {
            if (surface != null) surface.Dispose();
            if (previousBitmap != IntPtr.Zero) Win32.SelectObject(surfaceDc, previousBitmap);
            if (surfaceHandle != IntPtr.Zero) Win32.DeleteObject(surfaceHandle);
            surface = null;
            surfaceHandle = IntPtr.Zero;
            previousBitmap = IntPtr.Zero;
        }

        public void Dispose()
        {
            Hide();
            ReleaseSurface();
            if (surfaceDc != IntPtr.Zero)
            {
                Win32.DeleteDC(surfaceDc);
                surfaceDc = IntPtr.Zero;
            }
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    internal static class Win32
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Point
        {
            internal int X, Y;
            internal Point(int x, int y) { X = x; Y = y; }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Size
        {
            internal int Width, Height;
            internal Size(int width, int height) { Width = width; Height = height; }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { internal int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MonitorInfo { internal uint Size; internal Rect Monitor, Work; internal uint Flags; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct Blend { internal byte Operation, Flags, ConstantAlpha, AlphaFormat; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BitmapInfo
        {
            internal uint HeaderSize;
            internal int Width, Height;
            internal ushort Planes, Bits;
            internal uint Compression, ImageSize;
            internal int XPixelsPerMeter, YPixelsPerMeter;
            internal uint ColorsUsed, ImportantColors, ColorTable;
        }

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screenDc,
            ref Point position, ref Size size, IntPtr imageDc, ref Point source, uint key,
            ref Blend blend, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
            int width, int height, uint flags);

        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr window, uint relation);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] internal static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);

        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage,
            out IntPtr data, IntPtr section, uint offset);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr SelectObject(IntPtr dc, IntPtr objectHandle);

        [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr objectHandle);
        [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr dc);
    }
}
