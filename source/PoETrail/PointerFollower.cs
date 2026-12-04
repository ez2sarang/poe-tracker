using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace YoloMouse.PoETrail
{
    internal sealed class PointerFollower : IDisposable
    {
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly Thread thread;
        private volatile Settings settings;
        private volatile bool enabled = true;
        private IntPtr pointerWindow;

        internal PointerFollower(Settings initial)
        {
            settings = initial;
            thread = new Thread(() =>
            {
                try { Run(); }
                catch (Win32Exception)
                {
                    // Keep the native pointer available even if initialization fails.
                }
            })
            {
                Name = "PoE pointer",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        internal void Configure(Settings value) { settings = value; }
        internal void SetEnabled(bool value) { enabled = value; }
        internal IntPtr WindowHandle
        {
            get { return Interlocked.CompareExchange(ref pointerWindow, IntPtr.Zero, IntPtr.Zero); }
        }

        private void Run()
        {
            using (var overlay = new LayeredOverlay("PoE Plasma Pointer"))
            using (var visibility = new CursorVisibility(overlay.Handle))
            using (var clock = new PointerClock())
            {
                WaitHandle[] wake = clock.Available ? new WaitHandle[] { stop, clock } : null;
                Bitmap pointer = null;
                Point hotspot = Point.Empty;
                Point drawnOffset = Point.Empty;
                Rectangle presented = Rectangle.Empty;
                int asset = -1, size = 0;
                var selector = new CursorSelector();
                IntPtr previousForeground = IntPtr.Zero;
                CursorScope previousScope = CursorScope.None;
                Interlocked.Exchange(ref pointerWindow, overlay.Handle);
                try
                {
                    while (!stop.WaitOne(0))
                    {
                        Settings options = settings;
                        CursorTarget target = default(CursorTarget);
                        bool active = enabled && options.AnyPointer &&
                            (!options.SuppressNativeCursor || visibility.Available) &&
                            selector.TryGet(options, out target) && options.ShowsPointer(target.Scope);
                        if (active)
                        {
                            if (target.Scope != previousScope ||
                                (target.Scope == CursorScope.Game && target.Foreground != previousForeground))
                                visibility.Restore();
                            previousForeground = target.Foreground;
                            previousScope = target.Scope;
                            bool changed = asset != options.CursorAsset || size != options.CursorSize;
                            if (changed)
                            {
                                Bitmap replacement = LegacyPointer.Load(options.CursorAsset, options.CursorSize, out hotspot);
                                if (pointer != null) pointer.Dispose();
                                pointer = replacement;
                                asset = options.CursorAsset;
                                size = options.CursorSize;
                            }

                            var image = new Rectangle(target.Position.X - hotspot.X, target.Position.Y - hotspot.Y, size, size);
                            Rectangle clipped = Rectangle.Intersect(image, target.Bounds);
                            var offset = new Point(image.X - clipped.X, image.Y - clipped.Y);
                            if (changed || !overlay.Visible || clipped.Size != presented.Size ||
                                offset != drawnOffset)
                            {
                                overlay.Present(clipped, graphics =>
                                    graphics.DrawImageUnscaled(pointer, offset.X, offset.Y));
                            }
                            else if (clipped.Location != presented.Location)
                            {
                                // The pointer surface is already composited. Only move its window.
                                overlay.MoveTo(clipped.Location);
                            }
                            presented = clipped;
                            drawnOffset = offset;

                            bool coveringDesktop = target.Scope != CursorScope.Windows || overlay.EnsureAbove(target.Window);
                            if (!options.SuppressNativeCursor)
                                visibility.Restore();
                            else if (!coveringDesktop || !visibility.Hide(target))
                            {
                                visibility.Restore();
                                overlay.Hide();
                            }
                        }
                        else
                        {
                            previousForeground = IntPtr.Zero;
                            previousScope = CursorScope.None;
                            visibility.Restore();
                            overlay.Hide();
                        }

                        Application.DoEvents();
                        if (!active) stop.WaitOne(16);
                        else if (wake == null) stop.WaitOne(8);
                        else WaitHandle.WaitAny(wake, 30);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref pointerWindow, IntPtr.Zero);
                    visibility.Restore();
                    overlay.Hide();
                    if (pointer != null) pointer.Dispose();
                }
            }
        }

        private int disposeStarted;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposeStarted, 1) != 0) return;
            stop.Set();
            if (thread.Join(2000)) stop.Dispose();
        }

        internal static double MeasureTimer()
        {
            using (var clock = new PointerClock())
            {
                if (!clock.Available) return 0;
                if (!clock.WaitOne(100)) throw new InvalidOperationException("The pointer timer did not start.");
                var stopwatch = Stopwatch.StartNew();
                for (int sample = 0; sample < 25; sample++)
                    if (!clock.WaitOne(100)) throw new InvalidOperationException("The pointer timer stopped.");
                return stopwatch.Elapsed.TotalMilliseconds / 25.0;
            }
        }

        private sealed class PointerClock : WaitHandle
        {
            internal bool Available { get; private set; }

            internal PointerClock()
            {
                IntPtr timer = CreateWaitableTimerEx(IntPtr.Zero, null, 2, 0x100002);
                if (timer == IntPtr.Zero) return;
                SafeWaitHandle = new SafeWaitHandle(timer, true);
                long first = -40000; // 4 ms, expressed in 100 ns intervals.
                Available = SetWaitableTimer(timer, ref first, 4, IntPtr.Zero, IntPtr.Zero, false);
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            private static extern IntPtr CreateWaitableTimerEx(IntPtr attributes, string name, uint flags, uint access);

            [DllImport("kernel32.dll")]
            private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period,
                IntPtr completion, IntPtr argument, bool resume);
        }
    }
}
