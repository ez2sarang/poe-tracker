using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace YoloMouse.PoETrail
{
    [Serializable]
    public sealed class FlaskOptions
    {
        internal const int DefaultBeforeKeyMs = 150, DefaultKeyHoldMs = 220, DefaultAfterKeyMs = 2500;
        internal const int MaxBeforeKeyMs = 10000, MinKeyHoldMs = 10, MaxKeyHoldMs = 5000, MaxAfterKeyMs = 30000;
        public bool AutoStart = false;
        public bool Shortcut = true;
        public int ShortcutKey = (int)Keys.MButton;
        public int ShortcutModifiers = (int)Keys.Control;
        public int ShortcutBeforeKeyMs = DefaultBeforeKeyMs;
        public int ShortcutKeyHoldMs = DefaultKeyHoldMs;
        public int ShortcutAfterKeyMs = DefaultAfterKeyMs;
        public int SkipSlotsMask = 0;

        internal static string CampaignFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PoE-Campaign"); }
        }

        private static string SettingsFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PoEPlasmaTrail", "flasks.xml"); }
        }

        internal static FlaskOptions Load()
        {
            if (!File.Exists(SettingsFile))
            {
                var options = new FlaskOptions();
                for (int slot = 1; slot <= 5; slot++)
                    if (File.Exists(Path.Combine(CampaignFolder, "skip-quicksilver-slot-" + slot)))
                        options.SkipSlotsMask |= 1 << (slot - 1);
                return options;
            }
            try
            {
                var readerSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4096 };
                using (var reader = XmlReader.Create(SettingsFile, readerSettings))
                {
                    var result = (FlaskOptions)new XmlSerializer(typeof(FlaskOptions)).Deserialize(reader);
                    result.SkipSlotsMask &= 31;
                    if (!IsShortcutKey((Keys)result.ShortcutKey))
                        result.ShortcutKey = (int)Keys.MButton;
                    result.ShortcutModifiers &= (int)(Keys.Control | Keys.Shift | Keys.Alt);
                    if (!ValidTiming(result.ShortcutBeforeKeyMs, result.ShortcutKeyHoldMs, result.ShortcutAfterKeyMs))
                    {
                        result.ShortcutBeforeKeyMs = DefaultBeforeKeyMs;
                        result.ShortcutKeyHoldMs = DefaultKeyHoldMs;
                        result.ShortcutAfterKeyMs = DefaultAfterKeyMs;
                    }
                    return result;
                }
            }
            catch (InvalidOperationException) { return new FlaskOptions(); }
            catch (XmlException) { return new FlaskOptions(); }
            catch (IOException) { return new FlaskOptions(); }
            catch (UnauthorizedAccessException) { return new FlaskOptions(); }
        }

        internal void Save()
        {
            string path = SettingsFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new XmlSerializer(typeof(FlaskOptions)).Serialize(stream, this);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal string ExcludedSlots()
        {
            var slots = new List<string>();
            for (int i = 0; i < 5; i++)
                if ((SkipSlotsMask & (1 << i)) != 0) slots.Add((i + 1).ToString(CultureInfo.InvariantCulture));
            return String.Join(",", slots.ToArray());
        }

        internal FlaskOptions Copy()
        {
            return (FlaskOptions)MemberwiseClone();
        }

        internal string ShortcutTimingArgument()
        {
            return String.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}",
                ShortcutBeforeKeyMs, ShortcutKeyHoldMs, ShortcutAfterKeyMs);
        }

        internal bool TrySetShortcutTiming(string argument)
        {
            var parts = argument.Split(':');
            int before, hold, after;
            if (parts.Length != 3 ||
                !Int32.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out before) ||
                !Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out hold) ||
                !Int32.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out after) ||
                !ValidTiming(before, hold, after)) return false;
            ShortcutBeforeKeyMs = before;
            ShortcutKeyHoldMs = hold;
            ShortcutAfterKeyMs = after;
            return true;
        }

        private static bool ValidTiming(int before, int hold, int after)
        {
            return before >= 0 && before <= MaxBeforeKeyMs && hold >= MinKeyHoldMs && hold <= MaxKeyHoldMs &&
                after >= 0 && after <= MaxAfterKeyMs;
        }

        internal static bool IsShortcutKey(Keys key)
        {
            return key == Keys.MButton || key == Keys.XButton1 || key == Keys.XButton2 || key == Keys.Space
                || (key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9)
                || (key >= Keys.F1 && key <= Keys.F12);
        }
    }

    internal sealed class FlaskWorker : IDisposable
    {
        private const string MutexName = @"Local\PoE-Campaign.FlaskInput";
        private Run run;
        private string lastStatus = "중지됨";
        private volatile bool external;
        private volatile bool scanning;
        private DateTime nextScan;
        private bool disposed;

        internal bool OwnedRunning { get { return run != null && !run.Process.HasExited; } }
        internal bool ElevatedRun { get { return run != null && run.Elevated; } }
        internal bool CanToggle { get { return run == null ? !external : !run.Stopping && !run.Process.HasExited; } }
        internal string Status
        {
            get
            {
                if (run == null) return external ? "외부에서 실행 중" : lastStatus;
                return run.Stopping ? "중지 중" : run.Status;
            }
        }

        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CommandLineToArgvW(string command, out int count);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        private static bool IsFlaskCommand(string command)
        {
            if (String.IsNullOrEmpty(command)) return false;
            int count;
            IntPtr argv = CommandLineToArgvW(command, out count);
            if (argv == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                bool campaign = false;
                for (int i = 1; i < count; i++)
                {
                    var word = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                    if (campaign && (word == "--flasks-only" || word == "--support-only" || word == "--execute" ||
                        word == "--arm" || word == "--start-when-focused")) return true;
                    // Other interpreters may carry arbitrary Python text after -c.
                    // Only a script basename can identify an existing worker.
                    if (word == "-c" || word == "-m") return false;
                    string name = word.Substring(Math.Max(word.LastIndexOf('\\'), word.LastIndexOf('/')) + 1);
                    if (String.Equals(name, "poe-campaign.py", StringComparison.OrdinalIgnoreCase)) campaign = true;
                    if (String.Equals(name, "poe-helper-worker.py", StringComparison.OrdinalIgnoreCase))
                        return command.IndexOf("--stop-file", StringComparison.Ordinal) >= 0;
                }
                return false;
            }
            finally { LocalFree(argv); }
        }

        private static bool HasExternalWorker()
        {
            try { using (Mutex.OpenExisting(MutexName)) return true; }
            catch (WaitHandleCannotBeOpenedException) { }

            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            var query = "SELECT CommandLine FROM Win32_Process WHERE SessionId=" + session +
                " AND (Name='python.exe' OR Name='pythonw.exe' OR Name='python3.exe')";
            using (var search = new ManagementObjectSearcher(query))
            using (var rows = search.Get())
                foreach (ManagementObject item in rows)
                    using (item)
                        if (IsFlaskCommand(item["CommandLine"] as string)) return true;
            return false;
        }

        internal void Poll()
        {
            if (disposed) return;
            if (run != null)
            {
                if (run.Process.HasExited && run.StreamsEnded) CompleteRun();
                return;
            }
            if (scanning || DateTime.UtcNow < nextScan) return;
            nextScan = DateTime.UtcNow.AddSeconds(15);
            scanning = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { external = HasExternalWorker(); }
                catch (ManagementException) { }
                catch (UnauthorizedAccessException) { }
                catch (Win32Exception) { }
                catch (COMException) { }
                finally { scanning = false; }
            });
        }

        internal bool Start(FlaskOptions options, bool elevated)
        {
            if (disposed) throw new ObjectDisposedException("FlaskWorker");
            if (run != null)
            {
                if (run.Process.HasExited && run.StreamsEnded) CompleteRun();
                else throw new InvalidOperationException("자동 물약이 실행 중이거나 종료 중입니다.");
            }
            try { external = HasExternalWorker(); }
            catch (ManagementException ex) { throw new InvalidOperationException("기존 물약 프로그램의 실행 여부를 확인할 수 없습니다.", ex); }
            catch (COMException ex) { throw new InvalidOperationException("기존 물약 프로그램 조회에 실패했습니다.", ex); }
            catch (Win32Exception ex) { throw new InvalidOperationException("기존 물약 실행 명령을 확인할 수 없습니다.", ex); }
            if (external) throw new InvalidOperationException("이미 외부에서 물약 프로그램을 실행 중입니다.");

            string logs = Path.Combine(FlaskOptions.CampaignFolder, "run-logs",
                "tray-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
            int owner;
            using (var self = Process.GetCurrentProcess()) owner = self.Id;
            var info = WorkerStartInfo(Path.Combine(logs, "stop-requested"), owner, options);
            string runName = Path.GetFileName(logs);
            if (elevated)
            {
                info = FlaskElevation.Request(owner, runName, options);
                if (!File.Exists(info.FileName))
                    throw new FileNotFoundException("관리자 권한 요청 구성 요소를 찾지 못했습니다. 설치 프로그램을 다시 실행해 주세요.");
            }
            Directory.CreateDirectory(logs);
            var session = new Run(logs, elevated ? FlaskElevation.Listen(runName) : null);
            try
            {
                session.Process.StartInfo = info;
                if (!session.Process.Start()) throw new InvalidOperationException("물약 프로그램을 시작하지 못했습니다.");
                run = session;
                session.BeginReading();
                return true;
            }
            catch (Win32Exception ex)
            {
                if (run == null) session.Dispose(); else RequestStop();
                if (elevated && ex.NativeErrorCode == 1223) return false;
                throw new InvalidOperationException("물약 프로그램을 시작하지 못했습니다. " + ex.Message, ex);
            }
            catch
            {
                if (run == null) session.Dispose(); else RequestStop();
                throw;
            }
        }

        internal static ProcessStartInfo WorkerStartInfo(string stopFile, int owner, FlaskOptions options)
        {
            string folder = Path.Combine(Application.StartupPath, "worker");
            string python = Path.Combine(folder, "python.exe");
            if (!File.Exists(python) || !File.Exists(Path.Combine(folder, "poe-helper-worker.py")))
                throw new FileNotFoundException("설치된 자동 물약 구성 요소를 찾지 못했습니다. 설치 프로그램을 다시 실행해 주세요.");
            var info = new ProcessStartInfo(python) {
                Arguments = "-B -u -X utf8 poe-helper-worker.py --stop-file \"" + stopFile +
                    "\" --owner-pid " + owner.ToString(CultureInfo.InvariantCulture),
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            info.EnvironmentVariables["POE_FLASK_SKIP_SLOTS"] = options.ExcludedSlots();
            info.EnvironmentVariables["POE_FLASK_SHORTCUT"] = options.Shortcut ? "1" : "0";
            info.EnvironmentVariables["POE_FLASK_HOTKEY"] = options.ShortcutModifiers.ToString(CultureInfo.InvariantCulture)
                + ":" + options.ShortcutKey.ToString(CultureInfo.InvariantCulture);
            info.EnvironmentVariables["POE_FLASK_SHORTCUT_TIMING"] = options.ShortcutTimingArgument();
            return info;
        }

        internal void RequestStop()
        {
            if (run == null || run.Process.HasExited || run.Stopping) return;
            File.WriteAllText(run.StopFile, "stop", Encoding.ASCII);
            run.Stopping = true;
        }

        internal bool WaitForStop(TimeSpan timeout)
        {
            if (run == null) return true;
            int milliseconds = (int)Math.Max(0, Math.Min(Int32.MaxValue, timeout.TotalMilliseconds));
            var elapsed = Stopwatch.StartNew();
            if (!run.Process.WaitForExit(milliseconds)) return false;
            // A subprocess can keep a pipe open after the owner has exited.
            while (!run.StreamsEnded)
            {
                long left = milliseconds - elapsed.ElapsedMilliseconds;
                if (left <= 0) return false;
                Thread.Sleep((int)Math.Min(10L, left));
            }
            CompleteRun();
            return true;
        }

        private void CompleteRun()
        {
            var ended = run;
            run = null;
            if (ended.Process.ExitCode == 0) lastStatus = "중지됨";
            else lastStatus = "오류 (" + ended.Process.ExitCode + ") · " + (ended.Error ??
                (ended.Elevated && ended.Process.ExitCode == 3 ? "같은 Windows 계정으로 승인을 진행해 주세요." : "실행 로그를 확인해 주세요."));
            external = false;
            nextScan = DateTime.MinValue;
            ended.Dispose();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (run == null) return;
            try { RequestStop(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (WaitForStop(TimeSpan.FromSeconds(5))) return;
            var remaining = run;
            run = null;
            ThreadPool.QueueUserWorkItem(delegate { remaining.Process.WaitForExit(); remaining.Dispose(); });
        }

        private sealed class Run : IDisposable
        {
            internal readonly Process Process = new Process();
            internal readonly string StopFile;
            internal volatile string Status = "시작 중";
            internal volatile string Error;
            internal bool Stopping;
            private volatile bool stdoutDone, stderrDone;
            private readonly NamedPipeServerStream pipe;
            private volatile bool connected;
            internal bool Elevated { get { return pipe != null; } }
            internal bool StreamsEnded
            {
                get
                {
                    if (pipe != null && !connected && !(stdoutDone && stderrDone) && Process.HasExited) pipe.Dispose();
                    return stdoutDone && stderrDone;
                }
            }
            private readonly StreamWriter output;
            private readonly StreamWriter errors;
            private readonly JavaScriptSerializer json = new JavaScriptSerializer();

            internal Run(string folder, NamedPipeServerStream pipe)
            {
                this.pipe = pipe;
                StopFile = Path.Combine(folder, "stop-requested");
                try
                {
                    output = OpenLog(folder, "status.jsonl");
                    errors = OpenLog(folder, "stderr.log");
                }
                catch { Dispose(); throw; }
                Process.OutputDataReceived += OnOutput;
                Process.ErrorDataReceived += OnError;
            }

            internal void BeginReading()
            {
                if (pipe == null)
                {
                    Process.BeginOutputReadLine();
                    Process.BeginErrorReadLine();
                    return;
                }
                pipe.BeginWaitForConnection(result =>
                {
                    try
                    {
                        pipe.EndWaitForConnection(result);
                        connected = true;
                        if (!FlaskElevation.IsWorker(pipe, Process.Id)) { pipe.Dispose(); return; }
                        using (var reader = new StreamReader(pipe, Encoding.UTF8))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (line.Length == 0) continue;
                                if (line[0] == 'O') ParseOutput(line.Substring(1));
                                else if (line[0] == 'E') ParseError(line.Substring(1));
                            }
                        }
                    }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                    finally { stdoutDone = stderrDone = true; }
                }, null);
            }

            private static StreamWriter OpenLog(string folder, string name)
            {
                var stream = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                return new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            }

            private void Record(StreamWriter writer, string line)
            {
                try { writer.WriteLine(line); }
                catch (IOException) { Error = "물약 로그를 저장할 수 없습니다."; }
                catch (UnauthorizedAccessException) { Error = "물약 로그 저장 권한이 없습니다."; }
            }

            private void OnOutput(object sender, DataReceivedEventArgs args)
            {
                if (args.Data == null) { stdoutDone = true; return; }
                ParseOutput(args.Data);
            }

            private void ParseOutput(string line)
            {
                Record(output, line);
                try
                {
                    var row = json.DeserializeObject(line) as Dictionary<string, object>;
                    object value;
                    if (row == null || !row.TryGetValue("reason", out value)) return;
                    string reason = value as string;
                    if (reason == "waiting-for-game-window") Status = "게임 실행 대기";
                    else if (reason == "poe-is-not-foreground") Status = "게임 전환 대기";
                    else if (reason == "flask-shortcut-ready" || reason == "flask-worker-ready") Status = "준비됨";
                    else if (reason == "operator-stopped") Status = "중지 중";
                    else if (!String.IsNullOrEmpty(reason) && row.TryGetValue("ok", out value) && value is bool)
                    {
                        if ((bool)value) Status = "실행 중";
                        else { Error = reason; Status = "확인 필요 · " + reason; }
                    }
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }

            private void OnError(object sender, DataReceivedEventArgs args)
            {
                if (args.Data == null) { stderrDone = true; return; }
                ParseError(args.Data);
            }

            private void ParseError(string line)
            {
                Record(errors, line);
                line = line.Trim();
                if (line.Length != 0) Error = line.Length > 160 ? line.Substring(0, 160) : line;
            }

            public void Dispose()
            {
                Process.Dispose();
                if (pipe != null) pipe.Dispose();
                try { if (output != null) output.Dispose(); }
                finally { if (errors != null) errors.Dispose(); }
            }
        }
    }
}
