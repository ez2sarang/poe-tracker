using System;
using System.Drawing;

namespace YoloMouse.PoETrail
{
    internal enum CursorScope { None, Game, Windows }

    internal struct CursorTarget
    {
        internal IntPtr Foreground;
        internal IntPtr Window;
        internal CursorScope Scope;
        internal Point Position;
        internal Rectangle Bounds;
    }

    internal sealed class CursorSelector
    {
        private IntPtr hoveredWindow;
        private bool hoveredGame;

        internal static CursorScope Select(Settings options, bool overGame, bool gameFocused)
        {
            if (overGame)
                return options.UseInGame && gameFocused ? CursorScope.Game : CursorScope.None;
            return options.UseInWindows ? CursorScope.Windows : CursorScope.None;
        }

        internal bool TryGet(Settings options, out CursorTarget target)
        {
            target = new CursorTarget();
            if (!options.UseInGame && !options.UseInWindows) return false;
            IntPtr foreground = Win32.GetForegroundWindow();
            Win32.Point pointer;
            if (!Win32.GetCursorPos(out pointer)) return false;

            IntPtr hovered = options.UseInWindows ? WindowAt(pointer) : foreground;
            if (hovered == IntPtr.Zero) return false;
            if (hovered != hoveredWindow)
            {
                hoveredWindow = hovered;
                hoveredGame = TrailContext.IsPoeWindow(hovered);
            }
            CursorScope scope = Select(options, hoveredGame, hovered == foreground);
            var position = new Point(pointer.X, pointer.Y);
            Rectangle bounds;
            if (scope == CursorScope.Game)
            {
                if (!TrailContext.GetBounds(foreground, out bounds) || !bounds.Contains(position) ||
                    (!options.UseInWindows && WindowAt(pointer) != foreground)) return false;
            }
            else if (scope == CursorScope.Windows)
            {
                IntPtr monitor = Win32.MonitorFromPoint(pointer, 0);
                var info = new Win32.MonitorInfo { Size = 40 };
                if (monitor == IntPtr.Zero || !Win32.GetMonitorInfo(monitor, ref info)) return false;
                var area = info.Monitor;
                bounds = Rectangle.FromLTRB(area.Left, area.Top, area.Right, area.Bottom);
                if (!bounds.Contains(position)) return false;
            }
            else return false;

            target = new CursorTarget
            {
                Foreground = foreground, Window = hovered, Scope = scope, Position = position, Bounds = bounds
            };
            return true;
        }

        internal static bool CoversCursor(IntPtr foreground, CursorScope scope, IntPtr overlay)
        {
            Win32.Point pointer;
            if (scope == CursorScope.Game &&
                (foreground == IntPtr.Zero || Win32.GetForegroundWindow() != foreground)) return false;
            if (!Win32.GetCursorPos(out pointer)) return false;
            IntPtr hovered = WindowAt(pointer);
            if (hovered == IntPtr.Zero) return false;
            if (scope == CursorScope.Game)
            {
                Rectangle bounds;
                return hovered == foreground && TrailContext.IsPoeWindow(hovered) &&
                    TrailContext.GetBounds(hovered, out bounds) && bounds.Contains(pointer.X, pointer.Y);
            }
            return scope == CursorScope.Windows && !TrailContext.IsPoeWindow(hovered) &&
                LayeredOverlay.IsAbove(overlay, hovered);
        }

        internal static bool StillWithin(CursorTarget target)
        {
            Win32.Point pointer;
            return Win32.GetCursorPos(out pointer) && target.Bounds.Contains(pointer.X, pointer.Y) &&
                WindowAt(pointer) == target.Window;
        }

        private static IntPtr WindowAt(Win32.Point point)
        {
            const uint rootWindow = 2;
            IntPtr hit = Win32.WindowFromPoint(point);
            return hit == IntPtr.Zero ? IntPtr.Zero : Win32.GetAncestor(hit, rootWindow);
        }
    }
}
