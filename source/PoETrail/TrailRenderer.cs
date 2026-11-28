using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace YoloMouse.PoETrail
{
    internal sealed class TrailRenderer
    {
        private const double LifetimeSeconds = 0.35;
        private const int MaxSamples = 36;
        private const int MinimumStepSquared = 9;
        private const int TeleportDistanceSquared = 300 * 300;
        private const int GlowMargin = 21;
        private const float HeadGap = 9.0f;

        private static readonly Color[] PlasmaColors =
        {
            Color.FromArgb(101, 233, 255),
            Color.FromArgb(74, 129, 255),
            Color.FromArgb(153, 83, 255),
            Color.FromArgb(248, 83, 220),
            Color.FromArgb(255, 139, 125),
            Color.FromArgb(247, 227, 124),
            Color.FromArgb(126, 250, 191)
        };

        private readonly List<Sample> samples = new List<Sample>(MaxSamples);
        private Point previousCursor;
        private double previousTime;
        private bool tracking;
        private int sequence;

        internal void Reset()
        {
            samples.Clear();
            tracking = false;
            sequence = 0;
        }

        internal Rectangle Update(Point cursor, Rectangle clip, double elapsedSeconds)
        {
            if (!clip.Contains(cursor))
            {
                Reset();
                return Rectangle.Empty;
            }

            if (!tracking || elapsedSeconds < previousTime ||
                DistanceSquared(previousCursor, cursor) > TeleportDistanceSquared)
            {
                Reset();
                tracking = true;
                previousCursor = cursor;
                previousTime = elapsedSeconds;
                return Rectangle.Empty;
            }

            int expired = 0;
            while (expired < samples.Count &&
                   elapsedSeconds - samples[expired].Time >= LifetimeSeconds)
            {
                expired++;
            }

            if (expired > 0)
            {
                samples.RemoveRange(0, expired);
            }

            if (cursor != previousCursor)
            {
                if (samples.Count == 0)
                {
                    AddSample(previousCursor, Math.Max(previousTime, elapsedSeconds - 0.017));
                }

                if (DistanceSquared(samples[samples.Count - 1].Position, cursor) >= MinimumStepSquared)
                {
                    AddSample(cursor, elapsedSeconds);
                }
            }

            previousCursor = cursor;
            previousTime = elapsedSeconds;

            if (samples.Count < 2)
            {
                return Rectangle.Empty;
            }

            Rectangle bounds = new Rectangle(samples[0].Position, new Size(1, 1));
            for (int i = 1; i < samples.Count; i++)
            {
                bounds = Rectangle.Union(bounds, new Rectangle(samples[i].Position, new Size(1, 1)));
            }

            bounds.Inflate(GlowMargin, GlowMargin);
            Rectangle frame = Rectangle.Intersect(bounds, clip);
            return frame.Width > 0 && frame.Height > 0 ? frame : Rectangle.Empty;
        }

        internal void Paint(Graphics graphics, Rectangle frame, double elapsedSeconds)
        {
            if (samples.Count < 2 || frame.Width <= 0 || frame.Height <= 0)
            {
                return;
            }

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color.Transparent))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                PaintRibbon(graphics, pen, frame, elapsedSeconds, 32.0f, 34, 0.0);
                PaintRibbon(graphics, pen, frame, elapsedSeconds, 12.5f, 69, 0.25);
                PaintRibbon(graphics, pen, frame, elapsedSeconds, 4.2f, 149, 0.66);
            }

            PaintParticles(graphics, frame, elapsedSeconds);
        }

        private void AddSample(Point position, double time)
        {
            if (samples.Count == MaxSamples)
            {
                samples.RemoveAt(0);
            }

            samples.Add(new Sample(position, time, sequence++));
        }

        private void PaintRibbon(
            Graphics graphics, Pen pen, Rectangle frame, double now,
            float maxWidth, int maxAlpha, double whiteMix)
        {
            int endIndex = samples.Count - 1;
            for (int i = 1; i <= endIndex; i++)
            {
                Sample start = samples[i - 1];
                Sample end = samples[i];
                double time = (start.Time + end.Time) / 2.0;
                double remaining = 1.0 - (now - time) / LifetimeSeconds;
                if (remaining <= 0)
                {
                    continue;
                }

                PointF from = new PointF(start.Position.X - frame.X, start.Position.Y - frame.Y);
                PointF to = new PointF(end.Position.X - frame.X, end.Position.Y - frame.Y);
                double length = Math.Sqrt(DistanceSquared(start.Position, end.Position));
                if (i == endIndex)
                {
                    double trim = Math.Min(HeadGap, length * 0.45) / length;
                    to.X -= (float)((to.X - from.X) * trim);
                    to.Y -= (float)((to.Y - from.Y) * trim);
                }

                double strength = remaining * remaining;
                pen.Width = Math.Max(0.7f, maxWidth * (float)Math.Sqrt(remaining));
                double coverage = Math.Min(1.0, length / Math.Max(4.0, pen.Width * 0.42));
                int opacity = (int)(maxAlpha * strength * coverage);
                if (opacity == 0)
                {
                    continue;
                }

                Color hue = GetPlasmaColor(time, remaining);
                pen.Color = Color.FromArgb(opacity, Mix(hue, Color.White, whiteMix));
                graphics.DrawLine(pen, from, to);
            }
        }

        private void PaintParticles(Graphics graphics, Rectangle frame, double now)
        {
            using (var brush = new SolidBrush(Color.Transparent))
            {
                for (int i = 1; i < samples.Count - 1; i++)
                {
                    Sample sample = samples[i];
                    if (sample.Sequence % 5 != 0)
                    {
                        continue;
                    }

                    double age = now - sample.Time;
                    double remaining = 1.0 - age / 0.22;
                    if (remaining <= 0)
                    {
                        continue;
                    }

                    Point previous = samples[i - 1].Position;
                    double dx = sample.Position.X - previous.X;
                    double dy = sample.Position.Y - previous.Y;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    double drift = (sample.Sequence % 2 == 0 ? 1 : -1) * (3 + age * 43);
                    float x = (float)(sample.Position.X - frame.X - dy / distance * drift);
                    float y = (float)(sample.Position.Y - frame.Y + dx / distance * drift);
                    float size = (float)(1.2 + remaining * 2.2);
                    brush.Color = Color.FromArgb(
                        (int)(122 * remaining * remaining),
                        Mix(GetPlasmaColor(sample.Time, remaining), Color.White, 0.48));
                    graphics.FillEllipse(brush, x - size / 2, y - size / 2, size, size);
                }
            }
        }

        private static Color GetPlasmaColor(double time, double remaining)
        {
            double phase = time * 0.72 + remaining * 0.43;
            double palettePosition = (phase - Math.Floor(phase)) * PlasmaColors.Length;
            int index = (int)palettePosition;
            return Mix(
                PlasmaColors[index],
                PlasmaColors[(index + 1) % PlasmaColors.Length],
                palettePosition - index);
        }

        private static Color Mix(Color start, Color end, double amount)
        {
            return Color.FromArgb(
                (int)(start.R + (end.R - start.R) * amount),
                (int)(start.G + (end.G - start.G) * amount),
                (int)(start.B + (end.B - start.B) * amount));
        }

        private static double DistanceSquared(Point first, Point second)
        {
            double dx = first.X - (double)second.X;
            double dy = first.Y - (double)second.Y;
            return dx * dx + dy * dy;
        }

        private struct Sample
        {
            internal readonly Point Position;
            internal readonly double Time;
            internal readonly int Sequence;

            internal Sample(Point position, double time, int sequence)
            {
                Position = position;
                Time = time;
                Sequence = sequence;
            }
        }
    }
}
