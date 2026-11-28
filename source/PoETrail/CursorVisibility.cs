using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class CursorVisibility : IDisposable
    {
        private readonly EventWaitHandle hidden;
        private readonly EventWaitHandle ready;
        private readonly Mutex gate;
        private readonly Process watcher;
        private readonly bool initialized;
        private bool enabled;

        internal CursorVisibility(IntPtr ownerWindow)
        {
            string key = @"Local\PoEPlasmaTrail.Cursor." + Guid.NewGuid().ToString("N");
            hidden = new EventWaitHandle(false, EventResetMode.ManualReset, key + ".hidden");
            ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + ".ready");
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

        internal bool Hide(IntPtr game)
        {
            if (!Available) return false;
            if (Hidden) return true;
            if (!Enter(gate)) return false;
            try
            {
                if (Win32.GetForegroundWindow() != game) return false;
                // Arm recovery before invoking the system-wide operation.
                hidden.Set();
                if (MagShowSystemCursor(false)) return true;
                hidden.Reset();
                enabled = false;
                return false;
            }
            finally { gate.ReleaseMutex(); }
        }

        internal void Restore()
        {
            Restore(gate, hidden);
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
                            if (!GameFocused() || !IsWindowVisible(window) || !OwnerResponsive(window))
                                Restore(gate, hidden, true);
                        }
                    }
                    finally
                    {
                        for (int attempt = 0; attempt < 5 && !Restore(gate, hidden, true); attempt++)
                            Thread.Sleep(100);
                        MagUninitialize();
                    }
                    if (hidden.WaitOne(0)) return 1;
                }
            }
            catch (ArgumentException) { return 1; }
            catch (WaitHandleCannotBeOpenedException) { return 1; }
            return 0;
        }

        private static bool GameFocused()
        {
            var name = new StringBuilder(32);
            Win32.GetClassName(Win32.GetForegroundWindow(), name, name.Capacity);
            return name.ToString() == "POEWindowClass";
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

        private static bool Restore(Mutex gate, EventWaitHandle hidden, bool force = false)
        {
            if (!hidden.WaitOne(0)) return true;
            bool ownsGate = Enter(gate);
            if (!ownsGate && !force) return false;
            try
            {
                if (!hidden.WaitOne(0)) return true;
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
            Restore();
            if (initialized) MagUninitialize();
            if (watcher != null) watcher.Dispose();
            ready.Dispose();
            hidden.Dispose();
            gate.Dispose();
        }

        [DllImport("Magnification.dll")] private static extern bool MagInitialize();
        [DllImport("Magnification.dll")] private static extern bool MagUninitialize();
        [DllImport("Magnification.dll")] private static extern bool MagShowSystemCursor(bool show);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam,
            IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
    }
}
