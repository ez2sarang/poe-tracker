using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;

namespace YoloMouse.PoETrail
{
    internal sealed class TrailRenderer : IDisposable
    {
        private const double LifetimeSeconds = 0.35;
        private const double CycleSeconds = 2.0;
        private const int ParticleSize = 43;
        private const int CursorOffset = 51;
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

        private readonly List<Particle> particles = new List<Particle>(MaxParticles);
        private readonly Bitmap glow = CreateGlow();
        private readonly ImageAttributes tint = new ImageAttributes();
        private readonly ColorMatrix matrix = new ColorMatrix();
        private Point previousCursor;
        private double previousTime;
        private bool tracking;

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
            while (expired < particles.Count && now - particles[expired].Time >= LifetimeSeconds)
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
                    (int)Math.Round(from.X + dx * portion) + CursorOffset,
                    (int)Math.Round(from.Y + dy * portion) + CursorOffset);
                double time = start + (end - start) * portion;
                particles.Add(new Particle(center, time, color));
            }
        }

        internal void Paint(Graphics graphics, Rectangle frame, double now)
        {
            foreach (Particle particle in particles)
            {
                double progress = (now - particle.Time) / LifetimeSeconds;
                if (progress >= 1.0) continue;
                Rectangle bounds = particle.Bounds;
                bounds.Offset(-frame.X, -frame.Y);
                matrix.Matrix00 = particle.Color.R / 255f;
                matrix.Matrix11 = particle.Color.G / 255f;
                matrix.Matrix22 = particle.Color.B / 255f;
                matrix.Matrix33 = (float)(1.0 - Math.Max(0, progress));
                tint.SetColorMatrix(matrix);
                graphics.DrawImage(glow, bounds, 0, 0, ParticleSize, ParticleSize, GraphicsUnit.Pixel, tint);
            }
        }

        private static Bitmap CreateGlow()
        {
            var sprite = new Bitmap(ParticleSize, ParticleSize, PixelFormat.Format32bppArgb);
            double radius = ParticleSize / 2.0;
            for (int y = 0; y < ParticleSize; y++)
            for (int x = 0; x < ParticleSize; x++)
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

        private static Color GetRainbowColor(double time)
        {
            double phase = (time / CycleSeconds) % 1.0;
            double position = phase * Rainbow.Length;
            int index = (int)position;
            Color first = Rainbow[index];
            Color second = Rainbow[(index + 1) % Rainbow.Length];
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

            internal Particle(Point center, double time, Color color)
            {
                Bounds = new Rectangle(center.X - ParticleSize / 2, center.Y - ParticleSize / 2,
                    ParticleSize, ParticleSize);
                Time = time;
                Color = color;
            }
        }
    }
}
