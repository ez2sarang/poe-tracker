using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace YoloMouse.PoETrail
{
    internal static class FlaskElevation
    {
        internal const string WorkerMode = "--elevated-flasks";
        internal const string WorkerFileName = "PoEFlaskElevator.exe";
        private const string GameFolder = @"C:\Daum Games\Path of Exile";
        private static readonly Regex RunName = new Regex(@"\Atray-[0-9]{8}-[0-9]{6}-[0-9a-f]{32}\z");
        private static readonly bool CurrentElevated = IsElevated(GetCurrentProcess());

        internal static bool ApprovalRequired()
        {
            if (CurrentElevated) return false;
            int candidates = 0;
            bool elevated = false;
            EnumWindows((window, ignored) =>
            {
                try
                {
                    if (!Win32.IsWindowVisible(window)) return true;
                    var title = new StringBuilder(48);
                    if (GetWindowText(window, title, title.Capacity) == 0 || title.ToString() != "Path of Exile")
                        return true;
                    uint pid;
                    Win32.GetWindowThreadProcessId(window, out pid);
                    using (var process = OpenProcess(0x1000, false, pid))
                    {
                        string path = ImagePath(process);
                        if (path == null || !String.Equals(Path.GetDirectoryName(path), GameFolder, StringComparison.OrdinalIgnoreCase))
                            return true;
                        string name = Path.GetFileName(path);
                        if (!String.Equals(name, "PathOfExile_KG.exe", StringComparison.OrdinalIgnoreCase) &&
                            !String.Equals(name, "PathOfExile_x64_KG.exe", StringComparison.OrdinalIgnoreCase)) return true;
                        candidates++;
                        elevated = IsElevated(process.DangerousGetHandle());
                        return candidates == 1;
                    }
                }
                catch (Win32Exception) { return true; }
            }, IntPtr.Zero);
            return candidates == 1 && elevated;
        }

        internal static ProcessStartInfo Request(int owner, string runName, FlaskOptions options)
        {
            return new ProcessStartInfo(Path.Combine(Application.StartupPath, WorkerFileName)) {
                Arguments = String.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3} {4} {5} {6} {7}",
                    WorkerMode, owner, runName, options.SkipSlotsMask, options.Shortcut ? 1 : 0,
                    options.ShortcutKey, options.ShortcutModifiers, options.ShortcutTimingArgument()),
                Verb = "runas", UseShellExecute = true, WorkingDirectory = Application.StartupPath
            };
        }

        private static string PipeName(string runName) { return "PoEPlasmaTrail.Flask." + runName; }

        internal static NamedPipeServerStream Listen(string runName)
        {
            var security = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                    AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            return new NamedPipeServerStream(PipeName(runName), PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 4096, 4096, security);
        }

        internal static bool IsWorker(NamedPipeServerStream pipe, int workerPid)
        {
            uint pid;
            return GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) && pid == (uint)workerPid;
        }

        internal static bool WaitForInstalledWorker(string trayPath, int session, Stopwatch elapsed)
        {
            string folder = Path.GetDirectoryName(trayPath);
            return WaitForExecutable(Path.Combine(folder, WorkerFileName), session, elapsed) &&
                WaitForExecutable(Path.Combine(folder, "worker", "python.exe"), session, elapsed);
        }

        private static bool WaitForExecutable(string executable, int session, Stopwatch elapsed)
        {
            var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            try
            {
                foreach (var candidate in candidates)
                {
                    try
                    {
                        if (candidate.SessionId != session) continue;
                        using (var query = OpenProcess(0x1000, false, (uint)candidate.Id))
                        {
                            if (!String.Equals(ImagePath(query), executable, StringComparison.OrdinalIgnoreCase)) continue;
                            using (var handle = OpenProcess(0x100000, false, (uint)candidate.Id))
                                if (handle.IsInvalid || WaitForSingleObject(handle,
                                        (uint)Math.Max(0, 10000 - elapsed.ElapsedMilliseconds)) != 0) return false;
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { return false; }
                }
                return true;
            }
            finally { foreach (var candidate in candidates) candidate.Dispose(); }
        }

        internal static int RunWorker(string[] args)
        {
            int owner, skipSlots, shortcut, key, modifiers;
            if (!CurrentElevated || !String.Equals(Path.GetFileName(Application.ExecutablePath), WorkerFileName,
                    StringComparison.OrdinalIgnoreCase) || args.Length != 8 ||
                !Int32.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out owner) || owner <= 0 ||
                !RunName.IsMatch(args[2]) ||
                !Int32.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out skipSlots) || skipSlots > 31 ||
                !Int32.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out shortcut) || shortcut > 1 ||
                !Int32.TryParse(args[5], NumberStyles.None, CultureInfo.InvariantCulture, out key) || !FlaskOptions.IsShortcutKey((Keys)key) ||
                !Int32.TryParse(args[6], NumberStyles.None, CultureInfo.InvariantCulture, out modifiers) ||
                (modifiers & ~(int)(Keys.Control | Keys.Shift | Keys.Alt)) != 0) return 2;

            var options = new FlaskOptions {
                SkipSlotsMask = skipSlots, Shortcut = shortcut == 1, ShortcutKey = key, ShortcutModifiers = modifiers
            };
            if (!options.TrySetShortcutTiming(args[7])) return 2;
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName(args[2]), PipeDirection.Out, PipeOptions.None,
                    TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(5000);
                    uint parent;
                    if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out parent) || parent != (uint)owner) return 2;
                    using (var process = OpenProcess(0x101000, false, parent))
                    {
                        if (!String.Equals(ImagePath(process), Path.Combine(Application.StartupPath, "PoEPlasmaTrail.exe"),
                            StringComparison.OrdinalIgnoreCase) || WaitForSingleObject(process, 0) != 258) return 2;
                        using (var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true })
                            return RelayWorker(writer, process, args[2], options);
                    }
                }
            }
            catch (IOException) { return 3; }
            catch (TimeoutException) { return 3; }
            catch (UnauthorizedAccessException) { return 3; }
        }

        private static int RelayWorker(StreamWriter writer, SafeProcessHandle tray, string runName, FlaskOptions options)
        {
            var gate = new object();
            bool pipeFailed = false;
            Action<char, string> relay = (kind, line) =>
            {
                if (line == null) return;
                lock (gate)
                {
                    if (pipeFailed) return;
                    try { writer.WriteLine(kind + line); }
                    catch (IOException) { pipeFailed = true; }
                    catch (ObjectDisposedException) { pipeFailed = true; }
                }
            };
            try
            {
                string stopFile = Path.Combine(FlaskOptions.CampaignFolder, "run-logs", runName, "stop-requested");
                int helper;
                using (var self = Process.GetCurrentProcess()) helper = self.Id;
                // The Python worker stops when this helper exits, and this helper in turn watches the tray.
                using (var process = new Process { StartInfo = FlaskWorker.WorkerStartInfo(stopFile, helper, options) })
                {
                    process.OutputDataReceived += (_, data) => relay('O', data.Data);
                    process.ErrorDataReceived += (_, data) => relay('E', data.Data);
                    if (!process.Start()) return 4;
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    while (!process.WaitForExit(250))
                        if (WaitForSingleObject(tray, 0) != 258 || Volatile.Read(ref pipeFailed)) return 3;
                    process.WaitForExit();
                    return process.ExitCode;
                }
            }
            catch (Win32Exception error) { relay('E', error.Message); return 4; }
            catch (IOException error) { relay('E', error.Message); return 4; }
            catch (InvalidOperationException error) { relay('E', error.Message); return 4; }
        }

        private static string ImagePath(SafeProcessHandle process)
        {
            if (process.IsInvalid) return null;
            var path = new StringBuilder(1024);
            int length = path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
        }

        private static bool IsElevated(IntPtr process)
        {
            using (SafeAccessTokenHandle token = OpenToken(process))
            {
                int value, length;
                return token != null && !token.IsInvalid && GetTokenInformation(token, 20, out value, sizeof(int), out length) && value != 0;
            }
        }

        private static SafeAccessTokenHandle OpenToken(IntPtr process)
        {
            SafeAccessTokenHandle token;
            OpenProcessToken(process, 8, out token);
            return token;
        }

        private delegate bool WindowEnumerator(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowEnumerator callback, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint waitMilliseconds);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref int length);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
        [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int size, out int length);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    }
}
