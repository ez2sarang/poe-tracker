using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("PoE 플라즈마 잔상")]
[assembly: AssemblyVersion("0.11.3.1")]

namespace YoloMouse.PoETrail
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try { Win32.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { Win32.SetProcessDPIAware(); }
            Application.EnableVisualStyles();

            if (args.Length == 2 && args[0] == "--self-test") return SmokeTest(args[1]);
            using (var singleton = new Mutex(false, @"Local\YoloMouse.PoETrail"))
            {
                if (!singleton.WaitOne(0)) return 0;
                try
                {
                    using (var context = new TrailContext()) Application.Run(context);
                    return 0;
                }
                finally { singleton.ReleaseMutex(); }
            }
        }

        internal static Icon MakeTrayIcon()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LegacyCursor"))
            using (var cursor = new Cursor(stream))
            using (var image = new Bitmap(32, 32))
            {
                using (Graphics graphics = Graphics.FromImage(image))
                    cursor.DrawStretched(graphics, new Rectangle(1, 1, 30, 30));

                IntPtr handle = image.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { Win32.DestroyIcon(handle); }
            }
        }

        private static int SmokeTest(string reportPath)
        {
            try
            {
                var clip = new Rectangle(-200, -100, 300, 120);
                var renderer = new TrailRenderer();
                Rectangle frame = renderer.Update(new Point(-150, -50), clip, 0);
                if (!frame.IsEmpty) throw new InvalidOperationException("First point should be hidden.");
                for (int i = 1; i <= 9; i++)
                    frame = renderer.Update(new Point(-150 + 12 * i, -50 + 2 * i), clip, i * 0.020);
                if (frame.IsEmpty || !clip.Contains(frame))
                    throw new InvalidOperationException("The visible trail was not clipped to the target.");

                using (var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics graphics = Graphics.FromImage(bitmap)) renderer.Paint(graphics, frame, 0.18);
                    bool clearPixel = false, colorPixel = false;
                    for (int y = 0; y < bitmap.Height; y++)
                    for (int x = 0; x < bitmap.Width; x++)
                    {
                        Color pixel = bitmap.GetPixel(x, y);
                        clearPixel |= pixel.A == 0;
                        colorPixel |= pixel.A > 0 && (pixel.R != pixel.G || pixel.G != pixel.B);
                    }
                    if (!clearPixel || !colorPixel) throw new InvalidOperationException("Expected color and alpha.");
                    bitmap.Save(Path.ChangeExtension(reportPath, ".png"), ImageFormat.Png);
                }

                var workArea = Screen.PrimaryScreen.WorkingArea;
                var bounds = new Rectangle(workArea.Left + 20, workArea.Top + 20, 56, 32);
                var point = new Win32.Point(bounds.Left + 15, bounds.Top + 15);
                IntPtr foreground = Win32.GetForegroundWindow();
                IntPtr underlying = Win32.WindowFromPoint(point);
                using (var overlay = new LayeredOverlay())
                {
                    overlay.Present(bounds, g => g.FillEllipse(Brushes.Fuchsia, 5, 5, 22, 22));
                    if (!overlay.Visible || Win32.GetForegroundWindow() != foreground)
                        throw new InvalidOperationException("Showing the overlay changed focus.");
                    if (Win32.WindowFromPoint(point) != underlying)
                        throw new InvalidOperationException("The overlay intercepted pointer targeting.");
                    overlay.Hide();
                    if (overlay.Visible) throw new InvalidOperationException("The overlay stayed open.");
                }
                if (!renderer.Update(new Point(-42, -32), clip, 0.65).IsEmpty)
                    throw new InvalidOperationException("The trail did not expire while idle.");
                using (var trayIcon = MakeTrayIcon()) { }
                File.WriteAllText(reportPath, "PASS: alpha, negative coordinates, layered compositor, focus, hit test, expiration and icon.\r\n", Encoding.UTF8);
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(reportPath, ex.ToString(), Encoding.UTF8);
                return 1;
            }
        }
    }

    internal sealed class TrailContext : ApplicationContext
    {
        private readonly LayeredOverlay overlay = new LayeredOverlay();
        private readonly TrailRenderer renderer = new TrailRenderer();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 12 };
        private readonly Icon icon = Program.MakeTrayIcon();
        private readonly NotifyIcon tray;
        private IntPtr checkedWindow;
        private IntPtr activeGame;
        private bool insideGame;
        private bool enabled = true;

        internal TrailContext()
        {
            var toggle = new MenuItem("PoE 잔상 켜기") { Checked = true };
            toggle.Click += (sender, args) =>
            {
                enabled = !enabled;
                toggle.Checked = enabled;
                if (!enabled)
                {
                    timer.Stop();
                    Clear();
                }
                else timer.Start();
            };
            var menu = new ContextMenu(new[] { toggle, new MenuItem("종료", (sender, args) => ExitThread()) });
            tray = new NotifyIcon { Icon = icon, Text = "PoE 플라즈마 잔상", ContextMenu = menu, Visible = true };
            timer.Tick += Tick;
            timer.Start();
        }

        private void Tick(object sender, EventArgs args)
        {
            if (!enabled) return;
            IntPtr foreground = Win32.GetForegroundWindow();
            if (foreground != checkedWindow)
            {
                checkedWindow = foreground;
                activeGame = IsPoeWindow(foreground) ? foreground : IntPtr.Zero;
                Clear();
            }

            Rectangle bounds;
            Win32.Point pointer;
            if (activeGame == IntPtr.Zero || !GetBounds(activeGame, out bounds) ||
                !Win32.GetCursorPos(out pointer) || !bounds.Contains(pointer.X, pointer.Y))
            {
                if (insideGame) Clear();
                return;
            }
            insideGame = true;

            try
            {
                double now = clock.Elapsed.TotalSeconds;
                Rectangle frame = renderer.Update(new Point(pointer.X, pointer.Y), bounds, now);
                if (frame.IsEmpty) overlay.Hide();
                else overlay.Present(frame, graphics => renderer.Paint(graphics, frame, now));
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                Clear();
                timer.Stop();
                tray.ShowBalloonTip(3000, "PoE 잔상 표시 오류", error.Message, ToolTipIcon.Error);
            }
        }

        private static bool IsPoeWindow(IntPtr window)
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
        }

        private static bool GetBounds(IntPtr window, out Rectangle bounds)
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
            insideGame = false;
            renderer.Reset();
            overlay.Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                tray.Visible = false;
                tray.ContextMenu.Dispose();
                tray.Dispose();
                icon.Dispose();
                overlay.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
