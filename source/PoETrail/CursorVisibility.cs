using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class CursorVisibility : IDisposable
    {
        private readonly EventWaitHandle hidden;
        private readonly EventWaitHandle ready;
        private readonly EventWaitHandle windowsScope;
        private readonly Mutex gate;
        private readonly Process watcher;
        private readonly IntPtr overlayWindow;
        private readonly bool initialized;
        private IntPtr suppressedForeground;
        private bool suppressionArmed;
        private long recheckAt;
        private bool enabled;

        internal CursorVisibility(IntPtr ownerWindow)
        {
            overlayWindow = ownerWindow;
            string key = @"Local\PoEPlasmaTrail.Cursor." + Guid.NewGuid().ToString("N");
            hidden = new EventWaitHandle(false, EventResetMode.ManualReset, key + ".hidden");
            ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + ".ready");
            windowsScope = new EventWaitHandle(false, EventResetMode.ManualReset, key + ".windows");
            gate = new Mutex(false, key + ".gate");
            initialized = MagInitialize();
            if (!initialized) return;

            try
            {
                using (Process parent = Process.GetCurrentProcess())
                {
                    string args = String.Format(CultureInfo.InvariantCulture, "--watch-cursor {0} {1} {2}",
                        parent.Id, ownerWindow.ToInt64(), key);
                    watcher = Process.Start(new ProcessStartInfo(Application.ExecutablePath, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                enabled = watcher != null && ready.WaitOne(1500);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                enabled = false;
            }
        }

        internal bool Available { get { return enabled && !watcher.HasExited; } }
        internal bool Hidden { get { return hidden.WaitOne(0); } }

        internal bool Hide(CursorTarget target)
        {
            IntPtr foreground = target.Foreground;
            CursorScope scope = target.Scope;
            bool windows = scope == CursorScope.Windows;
            if (!Available || scope == CursorScope.None ||
                (!windows && (foreground == IntPtr.Zero || Win32.GetForegroundWindow() != foreground)) ||
                !CursorSelector.StillWithin(target)) return false;
            if (Hidden && windowsScope.WaitOne(0) == windows &&
                (windows || suppressedForeground == foreground))
                return true;
            if (!Enter(gate)) return false;
            try
            {
                if (!CursorSelector.CoversCursor(foreground, scope, overlayWindow)) return false;
                // Arm recovery before invoking the system-wide operation.
                suppressionArmed = true;
                suppressedForeground = foreground;
                if (windows) windowsScope.Set();
                else windowsScope.Reset();
                recheckAt = 0;
                hidden.Set();
                enabled = MagShowSystemCursor(false);
                return enabled && (windows || Win32.GetForegroundWindow() == foreground);
            }
            finally { gate.ReleaseMutex(); }
        }

        internal void Restore(bool finishing = false)
        {
            if (suppressionArmed)
            {
                suppressionArmed = false;
                // Reapply once after Windows finishes moving cursor ownership to the destination window.
                recheckAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 64 / 1000;
            }
            if (!Restore(gate, hidden) || recheckAt == 0) return;
            if ((finishing || Stopwatch.GetTimestamp() >= recheckAt) && Restore(gate, hidden, reapply: true))
                recheckAt = 0;
        }

        internal static int Watch(string[] args)
        {
            int pid;
            long windowId;
            if (!Int32.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid) ||
                !Int64.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out windowId))
                return 1;

            try
            {
                using (Process parent = Process.GetProcessById(pid))
                using (EventWaitHandle hidden = EventWaitHandle.OpenExisting(args[3] + ".hidden"))
                using (EventWaitHandle ready = EventWaitHandle.OpenExisting(args[3] + ".ready"))
                using (EventWaitHandle windowsScope = EventWaitHandle.OpenExisting(args[3] + ".windows"))
                using (Mutex gate = Mutex.OpenExisting(args[3] + ".gate"))
                {
                    IntPtr window = new IntPtr(windowId);
                    uint owner;
                    Win32.GetWindowThreadProcessId(window, out owner);
                    if (owner != pid || !MagInitialize()) return 1;

                    try
                    {
                        ready.Set();
                        while (!parent.WaitForExit(150))
                        {
                            if (!hidden.WaitOne(0)) continue;
                            if (!OverlayCoversPointer(window, windowsScope))
                                Restore(gate, hidden, true, ownerWindow: window, windowsScope: windowsScope);
                            else if (!OwnerResponsive(window))
                                Restore(gate, hidden, true);
                        }
                    }
                    finally
                    {
                        // A transition to the lock screen can temporarily reject a restore.
                        // Keep the recovery process alive until the cursor is available again.
                        while (hidden.WaitOne(0) && !Restore(gate, hidden, true))
                            Thread.Sleep(250);
                        MagUninitialize();
                    }
                    if (hidden.WaitOne(0)) return 1;
                }
            }
            catch (ArgumentException) { return 1; }
            catch (WaitHandleCannotBeOpenedException) { return 1; }
            return 0;
        }

        private static bool OverlayCoversPointer(IntPtr window, EventWaitHandle windowsScope)
        {
            bool windows = windowsScope.WaitOne(0);
            return Win32.IsWindowVisible(window) &&
                CursorSelector.CoversCursor(Win32.GetForegroundWindow(), windows ? CursorScope.Windows : CursorScope.Game, window);
        }

        private static bool OwnerResponsive(IntPtr window)
        {
            UIntPtr ignored;
            // Probe only our own overlay thread with WM_NULL.
            return SendMessageTimeout(window, 0, UIntPtr.Zero, IntPtr.Zero, 2, 500, out ignored) != IntPtr.Zero;
        }

        private static bool Enter(Mutex gate)
        {
            try { return gate.WaitOne(250); }
            catch (AbandonedMutexException) { return true; }
        }

        private static bool Restore(Mutex gate, EventWaitHandle hidden, bool force = false, bool reapply = false,
            IntPtr ownerWindow = default(IntPtr), EventWaitHandle windowsScope = null)
        {
            if (!reapply && !hidden.WaitOne(0)) return true;
            bool ownsGate = Enter(gate);
            if (!ownsGate && !force) return false;
            try
            {
                if (!reapply && !hidden.WaitOne(0)) return true;
                // Recheck after locking because the pointer can move while the watcher waits.
                if (ownerWindow != IntPtr.Zero && OverlayCoversPointer(ownerWindow, windowsScope)) return true;
                if (!MagShowSystemCursor(true)) return false;
                // A hung owner may still complete its hide after this emergency show.
                // Keep recovery armed unless we synchronized with that operation.
                if (ownsGate) hidden.Reset();
                return ownsGate;
            }
            finally { if (ownsGate) gate.ReleaseMutex(); }
        }

        public void Dispose()
        {
            Restore(finishing: true);
            if (initialized) MagUninitialize();
            if (watcher != null) watcher.Dispose();
            ready.Dispose();
            windowsScope.Dispose();
            hidden.Dispose();
            gate.Dispose();
        }

        [DllImport("Magnification.dll")] private static extern bool MagInitialize();
        [DllImport("Magnification.dll")] private static extern bool MagUninitialize();
        [DllImport("Magnification.dll")] private static extern bool MagShowSystemCursor(bool show);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam,
            IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
    }
}
