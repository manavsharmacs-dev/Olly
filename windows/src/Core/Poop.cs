using System;
using System.Collections.Generic;

namespace OllyCore
{
    public struct PoopBall
    {
        public Vec Pos;
        public Vec Vel;
        public double Angle;
        public double Spin;
        public int Bounces;
    }

    public struct Splat
    {
        public Vec Pos;
        public double Age;
        public double Life;
        public double Angle;

        /// <summary>1 → fully visible; fades out over the last 40% of its life.</summary>
        public double Opacity => MathUtil.Clamp((Life - Age) / (Life * 0.4), 0, 1);
    }

    /// <summary>
    /// 💩 Olly's poop: thrown in a ballistic arc at the cursor with gravity, linear
    /// air drag, spin, one bounce off the floor, and splats. All in y-up points.
    /// </summary>
    public sealed class PoopManager
    {
        public const double Gravity = 1600;       // pt/s²
        public const double Drag = 0.4;           // per second (linear)
        public const double Restitution = 0.35;   // floor bounciness
        public const int MaxBalls = 10;
        public const int MaxSplats = 12;

        private readonly OllySettings settings;
        public readonly List<PoopBall> Balls = new List<PoopBall>();
        public readonly List<Splat> Splats = new List<Splat>();

        /// <summary>A poop hit the cursor (true) or landed somewhere else (false).</summary>
        public event Action<bool> Landed;

        /// <summary>How much Olly's aim wobbles (0 = perfect). Tests set this to 0.</summary>
        public double AimError = 1;

        public PoopManager(OllySettings settings) { this.settings = settings; }

        private double S => settings.Size;
        public double HitRadius => 6 * S;

        /// <summary>
        /// Launch velocity that reaches `target` from `start` after time t, under
        /// gravity g and linear drag k (dv/dt = -g·ŷ - k·v). Exact solution:
        ///   x(t) = vx·(1-e^(-kt))/k
        ///   y(t) = (vy + g/k)·(1-e^(-kt))/k - g·t/k
        /// solved for vx, vy.
        /// </summary>
        public static Vec LaunchVelocity(Vec start, Vec target, double t, double g = Gravity, double k = Drag)
        {
            Vec d = target - start;
            double f = (1 - Math.Exp(-k * t)) / k;
            double vx = d.X / f;
            double vy = (d.Y + g * t / k) / f - g / k;
            return new Vec(vx, vy);
        }

        /// <summary>Flight time used for a throw of this distance.</summary>
        public static double FlightTime(double distance) => MathUtil.Clamp(distance / 750, 0.35, 1.0);

        /// <summary>Throws from start so it arrives at target. Olly's aim is good but not perfect.</summary>
        public void Launch(Vec start, Vec target)
        {
            double t = FlightTime(target.DistanceTo(start));
            Vec v = LaunchVelocity(start, target, t);
            if (AimError > 0)
            {
                v = v * (1 + Rng.Range(-0.07, 0.07) * AimError);
                v = new Vec(v.X + Rng.Range(-35, 35) * AimError, v.Y);
            }
            Balls.Add(new PoopBall { Pos = start, Vel = v, Spin = Rng.Range(-12, 12) });
            if (Balls.Count > MaxBalls) Balls.RemoveAt(0);
        }

        public void Step(double dt, Vec cursor, World world)
        {
            double s = S;
            double radius = 4 * s;
            RectD f = world.ScreenFrame;

            for (int i = Balls.Count - 1; i >= 0; i--)
            {
                PoopBall b = Balls[i];
                Vec oldPos = b.Pos;
                // Exact per-step integration of gravity + linear drag (stable at any frame rate).
                double decay = Math.Exp(-Drag * dt);
                double fk = (1 - decay) / Drag;
                Vec newVel = new Vec(b.Vel.X * decay, (b.Vel.Y + Gravity / Drag) * decay - Gravity / Drag);
                b.Pos = b.Pos + new Vec(b.Vel.X * fk, (b.Vel.Y + Gravity / Drag) * fk - Gravity * dt / Drag);
                b.Vel = newVel;
                b.Angle += b.Spin * dt;

                // Direct hit on the cursor. Swept test along this frame's path, so a fast
                // poop can't skip over the cursor between frames.
                if (MathUtil.NearestPointOnSegment(cursor, oldPos, b.Pos).DistanceTo(cursor) < HitRadius)
                {
                    AddSplat(cursor, 1.6, false);
                    Balls.RemoveAt(i);
                    Landed?.Invoke(true);
                    continue;
                }

                // Floor (top of the taskbar / bottom of the screen): bounce once, then splat
                if (b.Pos.Y - radius < world.FloorY)
                {
                    b.Pos = new Vec(b.Pos.X, world.FloorY + radius);
                    if (b.Bounces >= 1 || Math.Abs(b.Vel.Y) < 220)
                    {
                        AddSplat(new Vec(b.Pos.X, world.FloorY + 2 * s), 4, true);
                        Balls.RemoveAt(i);
                        Landed?.Invoke(false);
                        continue;
                    }
                    b.Vel = new Vec(b.Vel.X * 0.6, -b.Vel.Y * Restitution);
                    b.Spin *= -0.5;
                    b.Bounces += 1;
                }

                // Off the side of the screen
                if (b.Pos.X < f.MinX - 60 || b.Pos.X > f.MaxX + 60 || b.Pos.Y > f.MaxY + 800)
                {
                    Balls.RemoveAt(i);
                    continue;
                }
                Balls[i] = b;
            }

            for (int i = Splats.Count - 1; i >= 0; i--)
            {
                Splat sp = Splats[i];
                sp.Age += dt;
                if (sp.Age >= sp.Life) Splats.RemoveAt(i);
                else Splats[i] = sp;
            }
        }

        private void AddSplat(Vec p, double life, bool flat)
        {
            Splats.Add(new Splat { Pos = p, Life = life, Angle = flat ? 0 : Rng.Range(-0.5, 0.5) });
            if (Splats.Count > MaxSplats) Splats.RemoveAt(0);
        }

        public void Clear()
        {
            Balls.Clear();
            Splats.Clear();
        }
    }
}
