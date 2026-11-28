using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YoloMouse.PoETrail
{
    internal sealed class CursorPreview : Control
    {
        private readonly Timer timer = new Timer { Interval = 33 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly TrailRenderer trail = new TrailRenderer();
        private Settings options;
        private Bitmap pointer;
        private Point hotspot;
        private Point position;
        private Point? mousePosition;
        private double frameTime;

        internal CursorPreview()
        {
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "커서와 잔상의 실시간 미리보기";
            BackColor = Color.FromArgb(12, 17, 26);
            DoubleBuffered = true;
            ResizeRedraw = true;
            TabStop = false;
            timer.Tick += (sender, args) => UpdateFrame();
        }

        internal void Configure(Settings updated)
        {
            if (options == null || options.CursorAsset != updated.CursorAsset || options.CursorSize != updated.CursorSize)
            {
                Bitmap next = LegacyPointer.Load(updated.CursorAsset, updated.CursorSize, out hotspot);
                if (pointer != null) pointer.Dispose();
                pointer = next;
            }
            if (options == null || options.TrailEnabled != updated.TrailEnabled || options.Theme != updated.Theme ||
                options.TrailSize != updated.TrailSize || options.LifeMillis != updated.LifeMillis ||
                options.Cycle != updated.Cycle || options.Offset != updated.Offset)
                trail.Configure(updated);
            options = updated;
            UpdateFrame();
        }

        private void UpdateFrame()
        {
            if (options == null || ClientSize.Width == 0 || ClientSize.Height == 0) return;
            frameTime = clock.Elapsed.TotalSeconds;
            double phase = frameTime * 2.3;
            int horizontal = Math.Max(0, ClientSize.Width / 2 - 24);
            int vertical = Math.Max(0, ClientSize.Height / 2 - 50);
            position = mousePosition ?? new Point(
                ClientSize.Width / 2 + (int)(horizontal * 0.72 * Math.Cos(phase)),
                ClientSize.Height / 2 + (int)(vertical * 0.63 * Math.Sin(phase * 2)));
            if (options.TrailEnabled) trail.Update(position, ClientRectangle, frameTime);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            var area = ClientRectangle;
            if (area.Width < 2 || area.Height < 2) return;
            Graphics graphics = args.Graphics;
            using (var background = new LinearGradientBrush(area, BackColor,
                Color.FromArgb(26, 28, 44), LinearGradientMode.ForwardDiagonal))
                graphics.FillRectangle(background, area);
            int grid = Math.Max(20, (int)(graphics.DpiX / 3));
            using (var line = new Pen(Color.FromArgb(31, 170, 187, 219)))
            {
                for (int x = grid; x < area.Width; x += grid) graphics.DrawLine(line, x, 0, x, area.Height);
                for (int y = grid; y < area.Height; y += grid) graphics.DrawLine(line, 0, y, area.Width, y);
            }
            using (var edge = new Pen(Color.FromArgb(62, 75, 99)))
                graphics.DrawRectangle(edge, 0, 0, area.Width - 1, area.Height - 1);
            if (options == null) return;
            if (options.TrailEnabled) trail.Paint(graphics, area, frameTime);
            if (options.PointerEnabled)
                graphics.DrawImageUnscaled(pointer, position.X - hotspot.X, position.Y - hotspot.Y);
            else
                Cursors.Arrow.Draw(graphics, new Rectangle(
                    new Point(position.X - Cursors.Arrow.HotSpot.X, position.Y - Cursors.Arrow.HotSpot.Y),
                    Cursors.Arrow.Size));
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            if (!mousePosition.HasValue) trail.Reset();
            mousePosition = args.Location;
            UpdateFrame();
            base.OnMouseMove(args);
        }

        protected override void OnMouseLeave(EventArgs args)
        {
            mousePosition = null;
            trail.Reset();
            UpdateFrame();
            base.OnMouseLeave(args);
        }

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            timer.Enabled = Visible;
        }

        protected override void OnVisibleChanged(EventArgs args)
        {
            base.OnVisibleChanged(args);
            if (timer != null && IsHandleCreated && !Disposing) timer.Enabled = Visible;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                trail.Dispose();
                if (pointer != null) pointer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
