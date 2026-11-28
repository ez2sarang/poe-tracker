using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;

namespace YoloMouse.PoETrail
{
    internal sealed class TrailRenderer : IDisposable
    {
        private const int MaxParticles = 96;
        private const double ParticleSpacing = 6.0;
        private const double JumpDistance = 300.0;

        private static readonly Color[] Rainbow =
        {
            Color.FromArgb(255, 116, 121),
            Color.FromArgb(255, 192, 91),
            Color.FromArgb(160, 255, 113),
            Color.FromArgb(84, 237, 241),
            Color.FromArgb(111, 117, 255),
            Color.FromArgb(224, 109, 255),
        };

        private static readonly Color[] Cyberpunk = { Color.HotPink, Color.Cyan, Color.MediumSlateBlue };
        private static readonly Color[] Arcane = { Color.MediumPurple, Color.DeepSkyBlue, Color.Orchid };
        private static readonly Color[] Bloom = { Color.PaleVioletRed, Color.PeachPuff, Color.MediumAquamarine };

        private readonly List<Particle> particles = new List<Particle>(MaxParticles);
        private Bitmap glow = CreateGlow(43);
        private readonly ImageAttributes tint = new ImageAttributes();
        private readonly ColorMatrix matrix = new ColorMatrix();
        private Color[] palette = Rainbow;
        private double lifetimeSeconds = 0.35;
        private double cycleSeconds = 2.0;
        private int particleSize = 43;
        private int cursorOffset = 51;
        private Point previousCursor;
        private double previousTime;
        private bool tracking;

        internal void Configure(Settings settings)
        {
            switch (settings.Theme)
            {
                case "Cyberpunk": palette = Cyberpunk; break;
                case "Arcane": palette = Arcane; break;
                case "Bloom": palette = Bloom; break;
                default: palette = Rainbow; break;
            }

            lifetimeSeconds = settings.LifeMillis / 1000.0;
            cycleSeconds = palette.Length / settings.Cycle;
            cursorOffset = settings.Offset;
            int size = (int)Math.Round(settings.TrailSize * (128.0 / 96.0));
            if (size != particleSize)
            {
                Bitmap replacement = CreateGlow(size);
                glow.Dispose();
                glow = replacement;
                particleSize = size;
            }
            Reset();
        }

        internal void Reset()
        {
            particles.Clear();
            tracking = false;
        }

        internal Rectangle Update(Point cursor, Rectangle clip, double now)
        {
            if (!clip.Contains(cursor))
            {
                Reset();
                return Rectangle.Empty;
            }

            var from = previousCursor;
            double startTime = previousTime;
            double dx = cursor.X - (double)from.X;
            double dy = cursor.Y - (double)from.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            previousCursor = cursor;
            previousTime = now;
            if (!tracking || now < startTime || distance > JumpDistance)
            {
                particles.Clear();
                tracking = true;
                return Rectangle.Empty;
            }

            int expired = 0;
            while (expired < particles.Count && now - particles[expired].Time >= lifetimeSeconds)
                expired++;
            if (expired > 0) particles.RemoveRange(0, expired);

            if (distance > 0.1) Emit(from, dx, dy, distance, Math.Max(startTime, now - 0.05), now);
            if (particles.Count == 0) return Rectangle.Empty;

            Rectangle bounds = particles[0].Bounds;
            for (int i = 1; i < particles.Count; i++)
                bounds = Rectangle.Union(bounds, particles[i].Bounds);
            Rectangle visible = Rectangle.Intersect(bounds, clip);
            return visible.Width > 0 && visible.Height > 0 ? visible : Rectangle.Empty;
        }

        private void Emit(Point from, double dx, double dy, double distance, double start, double end)
        {
            int count = (int)Math.Ceiling(distance / ParticleSpacing);
            int overflow = particles.Count + count - MaxParticles;
            if (overflow > 0) particles.RemoveRange(0, overflow);
            Color color = GetRainbowColor(end);
            for (int i = 1; i <= count; i++)
            {
                double portion = i / (double)count;
                var center = new Point(
                    (int)Math.Round(from.X + dx * portion) + cursorOffset,
                    (int)Math.Round(from.Y + dy * portion) + cursorOffset);
                double time = start + (end - start) * portion;
                particles.Add(new Particle(center, time, color, particleSize));
            }
        }

        internal void Paint(Graphics graphics, Rectangle frame, double now)
        {
            foreach (Particle particle in particles)
            {
                double progress = (now - particle.Time) / lifetimeSeconds;
                if (progress >= 1.0) continue;
                Rectangle bounds = particle.Bounds;
                bounds.Offset(-frame.X, -frame.Y);
                matrix.Matrix00 = particle.Color.R / 255f;
                matrix.Matrix11 = particle.Color.G / 255f;
                matrix.Matrix22 = particle.Color.B / 255f;
                matrix.Matrix33 = (float)(1.0 - Math.Max(0, progress));
                tint.SetColorMatrix(matrix);
                graphics.DrawImage(glow, bounds, 0, 0, particleSize, particleSize, GraphicsUnit.Pixel, tint);
            }
        }

        private static Bitmap CreateGlow(int size)
        {
            var sprite = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            double radius = size / 2.0;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double dx = (x + 0.5 - radius) / radius;
                double dy = (y + 0.5 - radius) / radius;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                double edge = Math.Max(0, 1.0 - distance);
                int alpha = (int)(164 * edge * edge);
                sprite.SetPixel(x, y, Color.FromArgb(alpha, Color.White));
            }
            return sprite;
        }

        private Color GetRainbowColor(double time)
        {
            double phase = (time / cycleSeconds) % 1.0;
            double position = phase * palette.Length;
            int index = (int)position;
            Color first = palette[index];
            Color second = palette[(index + 1) % palette.Length];
            double amount = position - index;
            return Color.FromArgb(
                (int)(first.R + (second.R - first.R) * amount),
                (int)(first.G + (second.G - first.G) * amount),
                (int)(first.B + (second.B - first.B) * amount));
        }

        public void Dispose()
        {
            tint.Dispose();
            glow.Dispose();
        }

        private struct Particle
        {
            internal readonly Rectangle Bounds;
            internal readonly double Time;
            internal readonly Color Color;

            internal Particle(Point center, double time, Color color, int size)
            {
                Bounds = new Rectangle(center.X - size / 2, center.Y - size / 2, size, size);
                Time = time;
                Color = color;
            }
        }
    }
}
