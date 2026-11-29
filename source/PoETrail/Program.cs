using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("PoE 커서·물약 도우미")]

namespace YoloMouse.PoETrail
{
    internal static class Program
    {
        internal const string ProductName = "PoE 커서·물약 도우미";
        internal const string StashAtlasUrl = "https://exile.kr/poe1/stash-atlas";
        private const string MutexName = @"Local\YoloMouse.PoETrail";
        private const string ExitEventPrefix = @"Local\YoloMouse.PoETrail.Exit.";

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--prepare-install") return PrepareInstall(args[1]);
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
                return 0;
            }
            finally { foreach (Process process in candidates) process.Dispose(); }
        }

        private static int SmokeTest(string reportPath)
        {
            TrailRenderer renderer = null;
            try
            {
                CheckCursorScopes();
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
                string summary = "PASS: scope combinations and legacy settings, motion and layer order, focus, hit test, cursor variants, particle fade and recovery.\r\n";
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

            for (int flags = 0; flags < 4; flags++)
            {
                options.UseInGame = (flags & 1) != 0;
                options.UseInWindows = (flags & 2) != 0;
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
                        if (reloaded.UseInGame != options.UseInGame || reloaded.UseInWindows != options.UseInWindows)
                            throw new InvalidOperationException("A scope checkbox did not survive settings serialization.");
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
                ShowFlaskShortcut, OpenStashAtlas, SyncStash, BeginUpdate, CloseTray);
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
                if (restartFlasks && flasks.WaitForStop(TimeSpan.Zero))
                {
                    restartFlasks = false;
                    RunFlaskAction(() => flasks.Start(flaskOptions));
                }
                updates.Poll();
                string updateError = updates.TakeError();
                if (updateError != null)
                    tray.ShowBalloonTip(4000, "업데이트", updateError, ToolTipIcon.Warning);
                RefreshTrayMenu();
            };
            if (flaskOptions.AutoStart || resumeFlasks) RunFlaskAction(() => flasks.Start(flaskOptions));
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
                RunFlaskAction(() => flasks.Start(flaskOptions));
            RefreshTrayMenu();
        }

        private void RefreshTrayMenu()
        {
            string status = restartFlasks ? "설정 적용 중" : flasks.Status;
            menu.UpdateState(enabled, options, status, flasks.OwnedRunning, flasks.CanToggle && !restartFlasks);
            menu.SetUpdate(updates.MenuText, updates.CanInstall);
            string tooltip = Program.ProductName + "\n" + menu.CursorSummary + " · " + menu.FlaskSummary;
            if (tray.Text != tooltip) tray.Text = tooltip;
        }

        private void BeginUpdate()
        {
            updates.BeginInstall(flasks.OwnedRunning);
            RefreshTrayMenu();
        }

        private void OpenStashAtlas()
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(Program.StashAtlasUrl) { UseShellExecute = true })) { }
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
                string result = await Task.Run(() => StashSync.Synchronize(report, cancellation.Token, progress));
                if (!disposed) tray.ShowBalloonTip(4500, "보관함 동기화", result, ToolTipIcon.Info);
            }
            catch (OperationCanceledException) { }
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
            if (!disposed) tray.ShowBalloonTip(4500, "보관함 동기화", message, ToolTipIcon.Warning);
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
                        || next.ShortcutModifiers != flaskOptions.ShortcutModifiers || next.SkipSlotsMask != flaskOptions.SkipSlotsMask;
                    flaskOptions = next;
                    if (changed && flasks.OwnedRunning && flasks.CanToggle)
                    {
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
                    form.ApplyRequested += (sender, args) => ApplyOptions(form.Options);
                    if (form.ShowDialog() == DialogResult.OK) ApplyOptions(form.Options);
                }
                finally { settingsDialog = null; }
            }
        }

        private void ApplyOptions(Settings updated)
        {
            try
            {
                var next = updated.Copy();
                next.Save();
                options = next;
                renderer.Configure(next);
                pointerFollower.Configure(next);
                Clear();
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
            if (!enabled || !options.TrailEnabled) return;
            CursorTarget target;
            if (!targetSelector.TryGet(options, out target))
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
                else overlay.Present(trail, graphics => renderer.Paint(graphics, trail, now),
                    pointerFollower.WindowHandle, keepOrder: target.Scope == CursorScope.Windows);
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
