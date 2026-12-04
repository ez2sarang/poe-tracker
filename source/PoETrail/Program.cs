using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Serialization;

[assembly: AssemblyTitle("PoE 커서·물약 도우미")]

namespace YoloMouse.PoETrail
{
    internal static class Program
    {
        internal const string ProductName = "PoE 커서·물약 도우미";
        internal const string HostedStashUrl = "https://poe.pineai.dev/stash";
        internal const string StashAtlasUrl = "https://exile.kr/poe1/stash-atlas";
        private const string MutexName = @"Local\YoloMouse.PoETrail";
        private const string ExitEventPrefix = @"Local\YoloMouse.PoETrail.Exit.";

        [STAThread]
        private static int Main(string[] args)
        {
            bool helper = String.Equals(Path.GetFileName(Application.ExecutablePath), FlaskElevation.WorkerFileName,
                StringComparison.OrdinalIgnoreCase);
            if (helper) return args.Length > 0 && args[0] == FlaskElevation.WorkerMode ? FlaskElevation.RunWorker(args) : 2;
            if (args.Length == 2 && args[0] == "--prepare-install") return PrepareInstall(args[1]);
            if (args.Length > 0 && args[0] == FlaskElevation.WorkerMode) return 2;
            try { Win32.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { Win32.SetProcessDPIAware(); }
            if (args.Length == 4 && args[0] == "--watch-cursor") return CursorVisibility.Watch(args);
            Application.EnableVisualStyles();

            if (args.Length == 2 && args[0] == "--self-test") return SmokeTest(args[1]);
            using (var singleton = new Mutex(false, MutexName))
            {
                try { if (!singleton.WaitOne(0)) return 0; }
                catch (AbandonedMutexException) { }
                try
                {
                    using (var process = Process.GetCurrentProcess())
                    using (var request = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventPrefix + process.Id))
                    using (var context = new TrailContext(request, args.Length == 1 && args[0] == "--resume-flasks"))
                        Application.Run(context);
                    return 0;
                }
                finally { singleton.ReleaseMutex(); }
            }
        }

        private static int PrepareInstall(string targetPath)
        {
            string target = Path.GetFullPath(targetPath);
            int callerId;
            int sessionId;
            using (var self = Process.GetCurrentProcess())
            {
                callerId = self.Id;
                sessionId = self.SessionId;
            }
            var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target));
            var installed = new List<Process>();
            try
            {
                foreach (Process process in candidates)
                {
                    try
                    {
                        if (process.Id == callerId || process.SessionId != sessionId || process.HasExited) continue;
                        if (!String.Equals(process.MainModule.FileName, target, StringComparison.OrdinalIgnoreCase)) continue;
                        installed.Add(process);
                        EventWaitHandle request;
                        if (EventWaitHandle.TryOpenExisting(ExitEventPrefix + process.Id, out request))
                            using (request) request.Set();
                    }
                    catch (InvalidOperationException)
                    {
                        if (!process.HasExited) return 1;
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        if (!process.HasExited) return 1;
                    }
                }
                var wait = Stopwatch.StartNew();
                foreach (Process process in installed)
                    if (!process.WaitForExit((int)Math.Max(0, 10000 - wait.ElapsedMilliseconds)))
                        return 1;
                return FlaskElevation.WaitForInstalledWorker(target, sessionId, wait) ? 0 : 1;
            }
            finally { foreach (Process process in candidates) process.Dispose(); }
        }

        private static void CheckTrayStartupAndFlaskApproval()
        {
            string executable = Path.GetFullPath(Path.Combine(Application.StartupPath, "PoE Test", "PoEPlasmaTrail.exe"));
            if (StartupRegistration.CommandFor(executable) != "\"" + executable + "\"")
                throw new InvalidOperationException("The Windows startup command must quote the executable path.");

            int pid;
            using (var process = Process.GetCurrentProcess()) pid = process.Id;
            string runName = "tray-20000101-000000-" + Guid.NewGuid().ToString("N");
            var request = FlaskElevation.Request(pid, runName, new FlaskOptions());
            if (!request.UseShellExecute || request.Verb != "runas" ||
                Path.GetFileName(request.FileName) != FlaskElevation.WorkerFileName)
                throw new InvalidOperationException("The flask permission prompt must run the dedicated helper through Windows UAC.");

            using (var server = FlaskElevation.Listen(runName))
            using (var client = new NamedPipeClientStream(".", "PoEPlasmaTrail.Flask." + runName,
                PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification))
            {
                var pending = server.BeginWaitForConnection(null, null);
                client.Connect(2000);
                if (!pending.AsyncWaitHandle.WaitOne(2000))
                    throw new TimeoutException("The flask status pipe did not connect.");
                server.EndWaitForConnection(pending);
                if (!FlaskElevation.IsWorker(server, pid) || FlaskElevation.IsWorker(server, 0))
                    throw new InvalidOperationException("The flask status pipe did not verify the worker's process ID.");
                client.WriteByte(42);
                client.Flush();
                if (server.ReadByte() != 42) throw new IOException("The flask status pipe did not deliver data.");
            }
        }

        private static void CheckShortcutTiming()
        {
            var serializer = new XmlSerializer(typeof(FlaskOptions));
            FlaskOptions original;
            using (var legacy = new StringReader("<FlaskOptions><ShortcutKey>119</ShortcutKey><SkipSlotsMask>2</SkipSlotsMask></FlaskOptions>"))
                original = (FlaskOptions)serializer.Deserialize(legacy);
            if (original.ShortcutTimingArgument() != "150:220:2500")
                throw new InvalidOperationException("Legacy settings must load the default macro timing.");

            FlaskOptions edited;
            using (var form = new FlaskShortcutForm(original))
            {
                var before = (NumericUpDown)form.Controls.Find("ShortcutBeforeKeyMs", true)[0];
                var hold = (NumericUpDown)form.Controls.Find("ShortcutKeyHoldMs", true)[0];
                var after = (NumericUpDown)form.Controls.Find("ShortcutAfterKeyMs", true)[0];
                if (before.Value != .15m || hold.Value != .22m || after.Value != 2.5m)
                    throw new InvalidOperationException("The macro editor did not show saved timing in seconds.");
                before.Value = .1m;
                hold.Value = .3m;
                after.Value = 3.25m;
                edited = form.Options;
            }
            using (var saved = new MemoryStream())
            {
                serializer.Serialize(saved, edited);
                saved.Position = 0;
                edited = (FlaskOptions)serializer.Deserialize(saved);
            }
            if (edited.ShortcutTimingArgument() != "100:300:3250" || edited.ShortcutKey != (int)Keys.F8 || edited.SkipSlotsMask != 2)
                throw new InvalidOperationException("Saving macro timing lost a value or modified unrelated settings.");

            var request = FlaskElevation.Request(1, "tray-20000101-000000-00000000000000000000000000000000", edited);
            var received = new FlaskOptions();
            string argument = request.Arguments.Substring(request.Arguments.LastIndexOf(' ') + 1);
            if (!received.TrySetShortcutTiming(argument) || received.ShortcutTimingArgument() != "100:300:3250" ||
                received.TrySetShortcutTiming("0:0:30000") || received.TrySetShortcutTiming("0:220:30001") ||
                received.ShortcutTimingArgument() != "100:300:3250")
                throw new InvalidOperationException("The elevated macro timing contract did not validate the transmitted values.");
        }

        private static int SmokeTest(string reportPath)
        {
            TrailRenderer renderer = null;
            try
            {
                CheckCursorScopes();
                CheckTrayStartupAndFlaskApproval();
                CheckShortcutTiming();
                var clip = new Rectangle(-200, -100, 300, 220);
                renderer = new TrailRenderer();
                Rectangle frame = renderer.Update(new Point(-150, -50), clip, 0);
                if (!frame.IsEmpty) throw new InvalidOperationException("First point should be hidden.");
                frame = renderer.Update(new Point(-138, -48), clip, 0.020);
                if (!frame.Contains(new Point(-87, 3)) || frame.Contains(new Point(-138, -48)))
                    throw new InvalidOperationException("Expected particles 51px right and below the click point.");
                for (int i = 2; i <= 9; i++)
                    frame = renderer.Update(new Point(-150 + 12 * i, -50 + 2 * i), clip, i * 0.020);
                if (frame.IsEmpty || !clip.Contains(frame))
                    throw new InvalidOperationException("The visible trail was not clipped to the target.");

                var cursor = new Point(-42, -32);
                Point hotspot;
                using (Bitmap pointer = LegacyPointer.Load(7, 64, out hotspot))
                using (Icon trayIcon = LegacyPointer.MakeTrayIcon(pointer))
                {
                    Color purple = pointer.GetPixel(28, 24);
                    if (pointer.Size != new Size(64, 64) || hotspot != Point.Empty ||
                        purple.A < 240 || purple.B <= purple.R || purple.R <= purple.G ||
                        pointer.GetPixel(4, 60).A != 0)
                        throw new InvalidOperationException("Expected the legacy purple cursor and transparent edges.");

                    Rectangle composite = Rectangle.Union(frame, new Rectangle(cursor, pointer.Size));
                    using (var bitmap = new Bitmap(composite.Width, composite.Height, PixelFormat.Format32bppPArgb))
                    {
                        using (Graphics graphics = Graphics.FromImage(bitmap))
                        {
                            renderer.Paint(graphics, composite, 0.18);
                            graphics.DrawImageUnscaled(pointer, cursor.X - composite.X, cursor.Y - composite.Y);
                        }
                        Color renderedCursor = bitmap.GetPixel(cursor.X - composite.X + 28, cursor.Y - composite.Y + 24);
                        Color renderedTrail = bitmap.GetPixel(-69 - composite.X, 6 - composite.Y);
                        if (bitmap.GetPixel(0, 0).A != 0 || renderedCursor.ToArgb() != purple.ToArgb() ||
                            renderedTrail.A == 0 || renderedTrail.R == renderedTrail.G)
                            throw new InvalidOperationException("Expected separate purple pointer, trail and transparent pixels.");
                        bitmap.Save(Path.ChangeExtension(reportPath, ".png"), ImageFormat.Png);
                    }
                }
                for (int asset = 0; asset < 40; asset++)
                {
                    using (Bitmap small = LegacyPointer.Load(asset, 16, out hotspot))
                    using (Bitmap large = LegacyPointer.Load(asset, 128, out hotspot))
                        if (small.Width != 16 || large.Width != 128)
                            throw new InvalidOperationException("A bundled cursor size did not load.");
                }

                var workArea = Screen.PrimaryScreen.WorkingArea;
                var bounds = new Rectangle(workArea.Left + 20, workArea.Top + 20, 56, 32);
                var point = new Win32.Point(bounds.Left + 15, bounds.Top + 15);
                IntPtr foreground = Win32.GetForegroundWindow();
                IntPtr underlying = Win32.WindowFromPoint(point);
                using (var overlay = new LayeredOverlay())
                using (var visibility = new CursorVisibility(overlay.Handle))
                {
                    if (!visibility.Available || visibility.Hidden)
                        throw new InvalidOperationException("The cursor recovery process did not start.");
                    overlay.Present(bounds, g => g.FillEllipse(Brushes.Fuchsia, 5, 5, 22, 22));
                    if (!overlay.Visible || Win32.GetForegroundWindow() != foreground)
                        throw new InvalidOperationException("Showing the overlay changed focus.");
                    if (Win32.WindowFromPoint(point) != underlying)
                        throw new InvalidOperationException("The overlay intercepted pointer targeting.");
                    if (visibility.Hide(new CursorTarget
                        { Foreground = overlay.Handle, Window = overlay.Handle, Scope = CursorScope.Game, Bounds = bounds })
                        || visibility.Hidden)
                        throw new InvalidOperationException("A background overlay hid the system cursor.");
                    var moved = new Point(bounds.Left + 7, bounds.Top + 11);
                    overlay.MoveTo(moved);
                    Win32.Rect actual;
                    if (!Win32.GetWindowRect(overlay.Handle, out actual) || actual.Left != moved.X ||
                        actual.Top != moved.Y || actual.Right - actual.Left != bounds.Width)
                        throw new InvalidOperationException("Moving the cached surface changed its size or position.");
                    using (var trailOverlay = new LayeredOverlay("PoE ordering smoke test"))
                    {
                        const uint nextWindow = 2;
                        trailOverlay.Present(bounds, g => g.FillEllipse(Brushes.Blue, 5, 5, 22, 22), overlay.Handle);
                        if (Win32.GetWindow(overlay.Handle, nextWindow) != trailOverlay.Handle)
                            throw new InvalidOperationException("The trail appeared above the pointer.");
                        trailOverlay.MoveTo(moved);
                        if (Win32.GetWindow(overlay.Handle, nextWindow) != trailOverlay.Handle)
                            throw new InvalidOperationException("Movement changed the layer order.");
                        trailOverlay.Present(bounds, g => g.FillEllipse(Brushes.Blue, 5, 5, 22, 22), keepOrder: true);
                        if (LayeredOverlay.IsAbove(overlay.Handle, trailOverlay.Handle) ||
                            !overlay.EnsureAbove(trailOverlay.Handle) || Win32.GetForegroundWindow() != foreground)
                            throw new InvalidOperationException("The Windows cursor overlay did not recover its layer order.");
                    }
                    overlay.Hide();
                    if (overlay.Visible) throw new InvalidOperationException("The overlay stayed open.");
                }
                if (!renderer.Update(new Point(-42, -32), clip, 0.65).IsEmpty)
                    throw new InvalidOperationException("The trail did not expire while idle.");
                var jumpClip = new Rectangle(0, 0, 840, 200);
                renderer.Reset();
                renderer.Update(new Point(20, 20), jumpClip, 1);
                if (renderer.Update(new Point(320, 20), jumpClip, 1.02).IsEmpty ||
                    !renderer.Update(new Point(621, 20), jumpClip, 1.04).IsEmpty)
                    throw new InvalidOperationException("Unexpected behavior at the 300px jump boundary.");
                double interval = PointerFollower.MeasureTimer();
                string summary = "PASS: independent game and Windows effects, legacy settings, motion and layer order, focus, hit test, cursor variants, particle fade and recovery.\r\n";
                summary += "PASS: quoted Windows startup command, native UAC request and authenticated flask status pipe.\r\n";
                summary += "PASS: macro editor, legacy timing defaults, settings round-trip and elevated timing handoff.\r\n";
                summary += interval == 0 ? "Pointer timer: fallback.\r\n" :
                    String.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "Pointer timer: {0:F2} ms average.\r\n", interval);
                File.WriteAllText(reportPath, summary, Encoding.UTF8);
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(reportPath, ex.ToString(), Encoding.UTF8);
                return 1;
            }
            finally
            {
                if (renderer != null) renderer.Dispose();
            }
        }

        private static void CheckCursorScopes()
        {
            var serializer = new System.Xml.Serialization.XmlSerializer(typeof(Settings));
            Settings options;
            using (var legacy = new StringReader("<Settings><CursorSize>48</CursorSize></Settings>"))
                options = (Settings)serializer.Deserialize(legacy);
            if (options.CursorSize != 48 || !options.UseInGame || options.UseInWindows)
                throw new InvalidOperationException("Older settings did not retain the game-only default.");

            using (var legacy = new StringReader("<Settings><UseInWindows>true</UseInWindows>" +
                "<PointerEnabled>false</PointerEnabled><TrailEnabled>true</TrailEnabled></Settings>"))
                options = (Settings)serializer.Deserialize(legacy);
            if (options.ShowsPointer(CursorScope.Windows) || !options.ShowsTrail(CursorScope.Windows))
                throw new InvalidOperationException("Existing Windows effects did not inherit the saved values.");

            for (int flags = 0; flags < 64; flags++)
            {
                options.UseInGame = (flags & 1) != 0;
                options.UseInWindows = (flags & 2) != 0;
                options.PointerEnabled = (flags & 4) != 0;
                options.TrailEnabled = (flags & 8) != 0;
                options.WindowsPointerEnabled = (flags & 16) != 0;
                options.WindowsTrailEnabled = (flags & 32) != 0;
                if (CursorSelector.Select(options, true, true) !=
                    (options.UseInGame ? CursorScope.Game : CursorScope.None) ||
                    CursorSelector.Select(options, false, false) !=
                    (options.UseInWindows ? CursorScope.Windows : CursorScope.None) ||
                    CursorSelector.Select(options, true, false) != CursorScope.None)
                    throw new InvalidOperationException("The game and Windows scopes are not independent.");
                using (var serialized = new StringWriter())
                {
                    serializer.Serialize(serialized, options);
                    using (var saved = new StringReader(serialized.ToString()))
                    {
                        var reloaded = (Settings)serializer.Deserialize(saved);
                        bool gamePointer = options.UseInGame && options.PointerEnabled;
                        bool gameTrail = options.UseInGame && options.TrailEnabled;
                        bool windowsPointer = options.UseInWindows && options.WindowsPointerEnabled.Value;
                        bool windowsTrail = options.UseInWindows && options.WindowsTrailEnabled.Value;
                        if (reloaded.UseInGame != options.UseInGame || reloaded.UseInWindows != options.UseInWindows ||
                            reloaded.PointerEnabled != options.PointerEnabled || reloaded.TrailEnabled != options.TrailEnabled ||
                            reloaded.WindowsPointerEnabled != options.WindowsPointerEnabled ||
                            reloaded.WindowsTrailEnabled != options.WindowsTrailEnabled ||
                            reloaded.ShowsPointer(CursorScope.Game) != gamePointer ||
                            reloaded.ShowsTrail(CursorScope.Game) != gameTrail ||
                            reloaded.ShowsPointer(CursorScope.Windows) != windowsPointer ||
                            reloaded.ShowsTrail(CursorScope.Windows) != windowsTrail ||
                            reloaded.AnyPointer != (gamePointer || windowsPointer) ||
                            reloaded.AnyTrail != (gameTrail || windowsTrail) ||
                            reloaded.ShowsPointer(CursorScope.None) || reloaded.ShowsTrail(CursorScope.None))
                            throw new InvalidOperationException("A cursor or trail setting leaked across scopes or serialization.");
                    }
                }
            }
        }
    }

    internal sealed class TrailContext : ApplicationContext
    {
        private readonly LayeredOverlay overlay = new LayeredOverlay();
        private readonly TrailRenderer renderer = new TrailRenderer();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 12 };
        private readonly System.Windows.Forms.Timer serviceTimer = new System.Windows.Forms.Timer { Interval = 350 };
        private readonly EventWaitHandle exitRequest;
        private readonly FlaskWorker flasks = new FlaskWorker();
        private readonly UpdateManager updates = new UpdateManager(Assembly.GetExecutingAssembly().GetName().Version);
        private readonly TrayMenu menu;
        private readonly PointerFollower pointerFollower;
        private readonly Icon icon;
        private readonly NotifyIcon tray;
        private readonly CursorSelector targetSelector = new CursorSelector();
        private CursorScope trailScope;
        private IntPtr trailGame;
        private bool enabled = true;
        private bool restartFlasks;
        private bool restartWithApproval;
        private bool approvalRequired;
        private bool requestingApproval;
        private TimeSpan checkApprovalAt;
        private CancellationTokenSource stashSyncCancellation;
        private bool disposed;
        private Form settingsDialog;
        private Settings options = Settings.Load();
        private FlaskOptions flaskOptions = FlaskOptions.Load();

        internal TrailContext(EventWaitHandle exitRequest, bool resumeFlasks)
        {
            this.exitRequest = exitRequest;
            icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            renderer.Configure(options);
            pointerFollower = new PointerFollower(options);
            menu = new TrayMenu(ShowSettings, ToggleCursor, ToggleFlasks, ShowFlaskSettings,
                ShowFlaskShortcut, SyncStash, () => OpenStashPage(Program.HostedStashUrl),
                () => OpenStashPage(Program.StashAtlasUrl), BeginUpdate, CloseTray);
            menu.Opening += (sender, args) => RefreshTrayMenu();
            tray = new NotifyIcon { Icon = icon, Text = Program.ProductName, ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (sender, args) => ShowSettings();
            serviceTimer.Tick += (sender, args) =>
            {
                if (exitRequest.WaitOne(0))
                {
                    CloseTray();
                    return;
                }
                flasks.Poll();
                RefreshFlaskPermission();
                if (restartFlasks && flasks.WaitForStop(TimeSpan.Zero))
                {
                    restartFlasks = false;
                    bool prompt = restartWithApproval;
                    restartWithApproval = false;
                    RunFlaskAction(() => StartFlasks(prompt));
                }
                updates.Poll();
                string updateError = updates.TakeError();
                if (updateError != null)
                    tray.ShowBalloonTip(4000, "업데이트", updateError, ToolTipIcon.Warning);
                RefreshTrayMenu();
            };
            if (flaskOptions.AutoStart || resumeFlasks) RunFlaskAction(() => StartFlasks(false));
            else RefreshFlaskPermission();
            RefreshTrayMenu();
            serviceTimer.Start();
            timer.Tick += Tick;
            timer.Start();
        }

        private void ToggleCursor()
        {
            enabled = !enabled;
            pointerFollower.SetEnabled(enabled);
            if (enabled) timer.Start();
            else
            {
                timer.Stop();
                Clear();
            }
            RefreshTrayMenu();
        }

        private void ToggleFlasks()
        {
            if (flasks.OwnedRunning)
                RunFlaskAction(() => flasks.RequestStop());
            else
                RunFlaskAction(() => StartFlasks(true));
            RefreshTrayMenu();
        }

        private void StartFlasks(bool prompt)
        {
            if (requestingApproval) return;
            RefreshFlaskPermission(true);
            if (approvalRequired)
            {
                if (!prompt) return;
                requestingApproval = true;
                RefreshTrayMenu();
                try
                {
                    var reply = MessageBox.Show(
                        "게임이 관리자 권한으로 실행 중입니다. 자동 물약과 단축키의 입력을 보내려면 물약 도우미를 관리자 권한으로 시작해야 합니다.\n\nWindows 승인 창을 열까요?",
                        "자동 물약 관리자 권한", MessageBoxButtons.YesNo, MessageBoxIcon.Information,
                        MessageBoxDefaultButton.Button2);
                    if (reply != DialogResult.Yes) return;
                    RefreshFlaskPermission(true);
                    if (!flasks.Start(flaskOptions, approvalRequired))
                        tray.ShowBalloonTip(3500, "자동 물약", "관리자 승인을 취소했습니다. 트레이 메뉴에서 다시 요청할 수 있습니다.", ToolTipIcon.Info);
                }
                finally { requestingApproval = false; }
                return;
            }
            flasks.Start(flaskOptions, false);
        }

        private void RefreshFlaskPermission(bool force = false)
        {
            if (!force && clock.Elapsed < checkApprovalAt) return;
            checkApprovalAt = clock.Elapsed + TimeSpan.FromSeconds(2);
            approvalRequired = FlaskElevation.ApprovalRequired();
            if (approvalRequired && flasks.OwnedRunning && !flasks.ElevatedRun && flasks.CanToggle)
                RunFlaskAction(() => flasks.RequestStop());
        }

        private void RefreshTrayMenu()
        {
            bool needsApproval = approvalRequired && !flasks.OwnedRunning;
            string status = requestingApproval ? "관리자 승인 대기" : restartFlasks ? "설정 적용 중" : flasks.Status;
            if (needsApproval && flasks.CanToggle && status == "중지됨") status = "관리자 승인 필요";
            menu.UpdateState(enabled, options, status, flasks.OwnedRunning,
                flasks.CanToggle && !restartFlasks && !requestingApproval, needsApproval);
            menu.SetUpdate(updates.MenuText, updates.CanInstall);
            string tooltip = Program.ProductName + "\n" + menu.CursorSummary + " · " + menu.FlaskSummary;
            if (tray.Text != tooltip) tray.Text = tooltip;
        }

        private void BeginUpdate()
        {
            updates.BeginInstall(flasks.OwnedRunning);
            RefreshTrayMenu();
        }

        private void OpenStashPage(string url)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                tray.ShowBalloonTip(4000, "보관함 읽기", "기본 브라우저를 열 수 없습니다.", ToolTipIcon.Warning);
            }
        }

        private async void SyncStash()
        {
            if (stashSyncCancellation != null)
            {
                stashSyncCancellation.Cancel();
                menu.SetStashSyncStatus("보관함 동기화를 취소하는 중입니다.");
                return;
            }
            var cancellation = new CancellationTokenSource();
            stashSyncCancellation = cancellation;
            menu.SetStashSyncing(true);
            try
            {
                string report = StashSync.SelectReportDirectory();
                if (report == null) return;
                var progress = new Progress<string>(status =>
                {
                    if (!disposed && stashSyncCancellation == cancellation && !cancellation.IsCancellationRequested)
                        menu.SetStashSyncStatus(status);
                });
                Func<string, string, bool> confirm = (kind, value) =>
                {
                    if (cancellation.IsCancellationRequested || menu.IsDisposed) return false;
                    return (bool)menu.Invoke(new Func<bool>(() =>
                    {
                        if (cancellation.IsCancellationRequested) return false;
                        if (kind == "login")
                            return MessageBox.Show(value, "카카오 PoE 로그인",
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
                        return MessageBox.Show("로그인된 카카오 PoE 계정은 " + value + "입니다.\n\n"
                            + "이 계정을 현재 로컬 보관함 목록에 연결하시겠습니까?",
                            "카카오 보관함 계정 연결", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    }));
                };
                string result = await Task.Run(() => StashSync.Synchronize(report, cancellation.Token, progress, confirm));
                if (!disposed)
                {
                    menu.SetStashSyncStatus(result);
                    tray.ShowBalloonTip(4500, "보관함 동기화", result, ToolTipIcon.Info);
                }
            }
            catch (OperationCanceledException)
            {
                if (!disposed) menu.SetStashSyncStatus("보관함 동기화를 취소했습니다.");
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ShowStashError("보관함 동기화를 위해 Node.js 22 이상을 실행할 수 있는지 확인해 주세요.");
            }
            catch (IOException error) { ShowStashError(error.Message); }
            catch (UnauthorizedAccessException error) { ShowStashError(error.Message); }
            catch (InvalidOperationException error) { ShowStashError(error.Message); }
            catch (ArgumentException error) { ShowStashError(error.Message); }
            finally
            {
                stashSyncCancellation = null;
                cancellation.Dispose();
                if (!disposed) menu.SetStashSyncing(false);
            }
        }

        private void ShowStashError(string message)
        {
            if (!disposed)
            {
                menu.SetStashSyncStatus(message);
                tray.ShowBalloonTip(4500, "보관함 동기화", message, ToolTipIcon.Warning);
            }
        }

        private void RunFlaskAction(Action action)
        {
            try { action(); }
            catch (IOException error) { ShowFlaskError(error); }
            catch (UnauthorizedAccessException error) { ShowFlaskError(error); }
            catch (InvalidOperationException error) { ShowFlaskError(error); }
        }

        private void ShowFlaskError(Exception error)
        {
            tray.ShowBalloonTip(4000, "자동 물약", error.Message, ToolTipIcon.Warning);
        }

        private void ShowFlaskSettings()
        {
            if (settingsDialog != null) return;
            using (var form = new FlaskSettingsForm(flaskOptions))
                ApplyFlaskSettings(form, () => form.Options);
        }

        private void ShowFlaskShortcut()
        {
            if (settingsDialog != null) return;
            using (var form = new FlaskShortcutForm(flaskOptions))
                ApplyFlaskSettings(form, () => form.Options);
        }

        private void ApplyFlaskSettings(Form form, Func<FlaskOptions> readOptions)
        {
            settingsDialog = form;
            try
            {
                if (form.ShowDialog() != DialogResult.OK) return;
                RunFlaskAction(() =>
                {
                    var next = readOptions();
                    next.Save();
                    bool changed = next.Shortcut != flaskOptions.Shortcut || next.ShortcutKey != flaskOptions.ShortcutKey
                        || next.ShortcutModifiers != flaskOptions.ShortcutModifiers || next.SkipSlotsMask != flaskOptions.SkipSlotsMask
                        || next.ShortcutTimingArgument() != flaskOptions.ShortcutTimingArgument();
                    flaskOptions = next;
                    if (changed && flasks.OwnedRunning && flasks.CanToggle)
                    {
                        restartWithApproval = flasks.ElevatedRun;
                        flasks.RequestStop();
                        restartFlasks = true;
                    }
                });
                RefreshTrayMenu();
            }
            finally { settingsDialog = null; }
        }

        private void CloseTray()
        {
            serviceTimer.Stop();
            if (stashSyncCancellation != null) stashSyncCancellation.Cancel();
            if (settingsDialog != null) settingsDialog.Close();
            ExitThread();
        }

        private void ShowSettings()
        {
            if (settingsDialog != null) return;
            using (var form = new SettingsForm(options))
            {
                settingsDialog = form;
                try
                {
                    form.ApplyRequested += (sender, args) => ApplyOptions(form);
                    if (form.ShowDialog() == DialogResult.OK) ApplyOptions(form);
                }
                finally { settingsDialog = null; }
            }
        }

        private void ApplyOptions(SettingsForm form)
        {
            try
            {
                var next = form.Options.Copy();
                next.Save();
                options = next;
                renderer.Configure(next);
                pointerFollower.Configure(next);
                Clear();
                form.ApplyStartupRegistration();
                RefreshTrayMenu();
            }
            catch (IOException error)
            {
                tray.ShowBalloonTip(3500, "설정을 저장하지 못했습니다", error.Message, ToolTipIcon.Warning);
            }
            catch (UnauthorizedAccessException error)
            {
                tray.ShowBalloonTip(3500, "설정을 저장하지 못했습니다", error.Message, ToolTipIcon.Warning);
            }
        }

        private void Tick(object sender, EventArgs args)
        {
            if (!enabled || !options.AnyTrail) return;
            CursorTarget target;
            if (!targetSelector.TryGet(options, out target) || !options.ShowsTrail(target.Scope))
            {
                if (trailScope != CursorScope.None) Clear();
                return;
            }

            if (trailScope != target.Scope || (target.Scope == CursorScope.Game && trailGame != target.Foreground))
                Clear();
            trailScope = target.Scope;
            if (trailScope == CursorScope.Game) trailGame = target.Foreground;

            try
            {
                double now = clock.Elapsed.TotalSeconds;
                Rectangle trail = renderer.Update(target.Position, target.Bounds, now);
                if (trail.IsEmpty) overlay.Hide();
                else
                {
                    IntPtr pointer = options.ShowsPointer(target.Scope) ? pointerFollower.WindowHandle : IntPtr.Zero;
                    overlay.Present(trail, graphics => renderer.Paint(graphics, trail, now),
                        pointer, keepOrder: target.Scope == CursorScope.Windows);
                }
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                Clear();
                timer.Stop();
                tray.ShowBalloonTip(3000, "PoE 잔상 표시 오류", error.Message, ToolTipIcon.Error);
            }
        }

        internal static bool IsPoeWindow(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            var className = new StringBuilder(64);
            if (Win32.GetClassName(window, className, className.Capacity) == 0 ||
                !String.Equals(className.ToString(), "POEWindowClass", StringComparison.Ordinal)) return false;
            uint pid;
            Win32.GetWindowThreadProcessId(window, out pid);
            try
            {
                using (Process process = Process.GetProcessById((int)pid))
                    return process.ProcessName.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase) &&
                        !process.ProcessName.StartsWith("PathOfExile2", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        internal static bool GetBounds(IntPtr window, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            Win32.Rect client;
            var origin = new Win32.Point(0, 0);
            if (Win32.IsIconic(window) || !Win32.GetClientRect(window, out client) ||
                !Win32.ClientToScreen(window, ref origin)) return false;
            bounds = new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
            return bounds.Width > 0 && bounds.Height > 0;
        }

        private void Clear()
        {
            trailScope = CursorScope.None;
            trailGame = IntPtr.Zero;
            renderer.Reset();
            overlay.Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                serviceTimer.Dispose();
                timer.Dispose();
                pointerFollower.Dispose();
                tray.Visible = false;
                updates.Dispose();
                flasks.Dispose();
                tray.ContextMenuStrip = null;
                menu.Dispose();
                tray.Dispose();
                icon.Dispose();
                renderer.Dispose();
                overlay.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
