using System;
using System.Collections.Generic;
using OllyCore;

namespace OllyTests
{
    /// <summary>Drives Olly frame by frame like the app does, checking he stays sane every frame.</summary>
    public sealed class Sim
    {
        public const double Dt = 1.0 / 60.0;
        public readonly World World = WorldTests.MakeWorld();
        public readonly OllySettings Settings = new OllySettings { PoopFrequency = 0, Chattiness = 2 };
        public readonly OllyBody Body;
        public readonly PoopManager Poop;
        public double Now = 100;
        public Vec Cursor = new Vec(1400, 880);
        public readonly List<string> Said = new List<string>();
        public readonly List<Vec[]> Throws = new List<Vec[]>();
        public readonly List<bool> Landings = new List<bool>();

        public Sim(Action<OllySettings> configure = null)
        {
            configure?.Invoke(Settings);
            Body = new OllyBody(Settings);
            Poop = new PoopManager(Settings);
            Body.Say += t => Said.Add(t);
            Body.Throw += (start, target) => { Throws.Add(new[] { start, target }); Poop.Launch(start, target); };
            Poop.Landed += hit => Landings.Add(hit);
        }

        public void Frame()
        {
            Now += Dt;
            Body.Step(Dt, Cursor, World, Now);
            Poop.Step(Dt, Cursor, World);
            CheckSane();
        }

        public void Run(double seconds)
        {
            int n = (int)Math.Round(seconds / Dt);
            for (int i = 0; i < n; i++) Frame();
        }

        /// <summary>Moves the cursor smoothly to `to` over `seconds`.</summary>
        public void MoveCursor(Vec to, double seconds)
        {
            Vec from = Cursor;
            int n = Math.Max(1, (int)Math.Round(seconds / Dt));
            for (int i = 1; i <= n; i++)
            {
                Cursor = MathUtil.Lerp(from, to, (double)i / n);
                Frame();
            }
        }

        public void CheckSane()
        {
            Vec p = Body.Pos;
            Assert.False(double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y), "position is finite");
            RectD f = World.ScreenFrame;
            Assert.True(p.X >= f.MinX + 39 && p.X <= f.MaxX - 39, "x inside the screen: " + p);
            Assert.True(p.Y >= World.FloorY + Body.StandHeight - 1e-6, "not below the floor: " + p);
            Assert.True(p.Y <= f.MaxY - 20 + 1e-6, "not above the top: " + p);
            uint[] px = Body.RenderSprite();
            Assert.Equal(64 * 64, px.Length);
        }

        public bool Anchored(Limb l, string solidPrefix)
        {
            LimbState s = Body.LimbStateOf(l);
            return s.Mode == LimbMode.Anchored && !s.Target.IsCursor && s.Target.SolidId.StartsWith(solidPrefix, StringComparison.Ordinal);
        }

        public int AnchoredCount(string solidPrefix)
        {
            int n = 0;
            foreach (Limb l in LimbInfo.All) if (Anchored(l, solidPrefix)) n++;
            return n;
        }

        /// <summary>Spawn and let him settle on the rope.</summary>
        public Sim Hanging()
        {
            Body.Spawn(World, Now);
            Run(6);
            return this;
        }

        /// <summary>Grab him off the rope with the cursor.</summary>
        public Sim Held()
        {
            Cursor = Body.Pos + new Vec(0, 3 * Settings.Size);
            Run(0.3);
            Assert.True(Body.IsHeld, "he grabbed the cursor");
            return this;
        }
    }

    public static class PhysicsTests
    {
        [Test]
        public static void NothingHappensBeforeSpawn()
        {
            var sim = new Sim();
            sim.Body.Step(Sim.Dt, sim.Cursor, sim.World, 1);
            Assert.False(sim.Body.Spawned);
            var noRope = new World();
            sim.Body.Spawn(noRope, 1);
            Assert.False(sim.Body.Spawned, "can't spawn without a rope");
        }

        [Test]
        public static void SpawnsAndCatchesTheRopeWithBothHands()
        {
            var sim = new Sim().Hanging();
            Assert.Equal(PoseMode.Hanging, sim.Body.Mode);
            Assert.True(sim.Anchored(Limb.LeftHand, "rope") && sim.Anchored(Limb.RightHand, "rope"), "both hands on the rope");
            sim.World.RopePoint(sim.Body.Pos.X, out Vec ropeAbove, out _);
            Assert.True(sim.Body.Pos.Y < ropeAbove.Y - 30, "hangs below the rope");
            Assert.True(sim.Body.Pos.Y > ropeAbove.Y - 120, "but not far below it (arm length)");
            Assert.True(sim.Said.Contains("Hi! I'm Olly! 🧡"));
        }

        [Test]
        public static void SettlesInsteadOfSwingingForever()
        {
            var sim = new Sim(s => s.Activity = 0.3).Hanging();
            Vec a = sim.Body.Pos;
            sim.Frame();
            Vec b = sim.Body.Pos;
            Assert.True(a.DistanceTo(b) < 3, "nearly still after settling, moved " + a.DistanceTo(b));
        }

        [Test]
        public static void GrabsTheCursorWhenItComesClose()
        {
            var sim = new Sim().Hanging().Held();
            Assert.Equal(PoseMode.Carried, sim.Body.Mode);
            Assert.Equal(0, sim.AnchoredCount("rope"), "let go of the rope");
        }

        [Test]
        public static void DoesNotGrabWhenNotAllowed()
        {
            var sim = new Sim().Hanging();
            sim.Cursor = sim.Body.Pos;
            for (int i = 0; i < 30; i++) { sim.Now += Sim.Dt; sim.Body.Step(Sim.Dt, sim.Cursor, sim.World, sim.Now, false); }
            Assert.False(sim.Body.IsHeld, "covered / over chat → no grab");
        }

        [Test]
        public static void HangsBelowTheCursorWhileCarried()
        {
            var sim = new Sim().Hanging().Held();
            sim.MoveCursor(new Vec(700, 500), 2);
            sim.Run(1);
            double maxReach = (21 + 9.85) * sim.Settings.Size + 2;
            Assert.True(sim.Body.Pos.DistanceTo(sim.Cursor) <= maxReach, "within arm's reach of the cursor");
            Assert.True(sim.Body.Pos.Y < sim.Cursor.Y, "hangs below it");
        }

        [Test]
        public static void GrabsAnIconWhenCarriedOverIt()
        {
            var sim = new Sim();
            sim.World.SetIcons(new[] { new DesktopIcon { Id = "a", Bounds = new RectD(900, 400, 60, 60) } });
            sim.Hanging().Held();
            sim.MoveCursor(new Vec(930, 700), 1.5);
            sim.MoveCursor(new Vec(930, 430), 2.5);
            sim.Run(0.5);
            Assert.False(sim.Body.IsHeld, "let go of the cursor");
            Assert.True(sim.AnchoredCount("icon:a") >= 1, "holding the icon");
            Assert.Equal(PoseMode.Hanging, sim.Body.Mode);
        }

        [Test]
        public static void AutoGrabOffKeepsHoldingTheCursor()
        {
            var sim = new Sim(s => s.AutoGrab = false);
            sim.World.SetIcons(new[] { new DesktopIcon { Id = "a", Bounds = new RectD(900, 400, 60, 60) } });
            sim.Hanging().Held();
            sim.MoveCursor(new Vec(930, 700), 1.5);
            sim.MoveCursor(new Vec(930, 430), 2.5);
            Assert.True(sim.Body.IsHeld, "still on the cursor");
        }

        [Test]
        public static void FlingingReleasesAndHeLandsOnTheFloor()
        {
            var sim = new Sim().Hanging().Held();
            sim.MoveCursor(new Vec(500, 500), 1.5);
            sim.MoveCursor(new Vec(1300, 500), 0.12);     // ~6600 pt/s
            Assert.False(sim.Body.IsHeld, "flick released him");
            sim.Cursor = new Vec(1400, 880);
            sim.Run(4);
            Assert.Equal(PoseMode.Grounded, sim.Body.Mode);
            Assert.Near(sim.World.FloorY + sim.Body.StandHeight, sim.Body.Pos.Y, 1e-6);
        }

        [Test]
        public static void ClickDropsHimOntoAHangSpot()
        {
            var sim = new Sim(s => s.AutoGrab = false);
            sim.World.AddSpot(new Vec(500, 450), new Vec(500, 450));
            sim.Hanging().Held();
            sim.MoveCursor(new Vec(500, 450), 2);
            sim.Body.HandleClick(sim.Cursor, sim.World, sim.Now);
            sim.Run(1);
            Assert.False(sim.Body.IsHeld);
            Assert.True(sim.AnchoredCount("spot:") >= 1, "hanging on the spot");
        }

        [Test]
        public static void ClickDoesNothingWhenTurnedOff()
        {
            var sim = new Sim(s => { s.AutoGrab = false; s.ClickToDrop = false; });
            sim.World.AddSpot(new Vec(500, 450), new Vec(500, 450));
            sim.Hanging().Held();
            sim.MoveCursor(new Vec(500, 450), 2);
            sim.Body.HandleClick(sim.Cursor, sim.World, sim.Now);
            sim.Run(0.5);
            Assert.True(sim.Body.IsHeld);
        }

        [Test]
        public static void ClickOnNothingKeepsHoldingAndSaysSo()
        {
            var sim = new Sim(s => s.AutoGrab = false).Hanging().Held();
            sim.MoveCursor(new Vec(900, 500), 1.5);
            sim.Body.HandleClick(sim.Cursor, sim.World, sim.Now);
            sim.Run(0.2);
            Assert.True(sim.Body.IsHeld);
            Assert.True(sim.Said.Contains("Nothing to hold onto there 🙈"));
        }

        [Test]
        public static void ClickNearTheTaskbarDropsHimThere()
        {
            var sim = new Sim(s => s.AutoGrab = false).Hanging().Held();
            sim.MoveCursor(new Vec(900, 300), 1.5);
            sim.MoveCursor(new Vec(900, sim.World.FloorY + 20 * sim.Settings.Size), 1.0);
            if (sim.Body.IsHeld) sim.Body.HandleClick(sim.Cursor, sim.World, sim.Now);
            sim.Cursor = new Vec(100, 880);
            sim.Run(2);
            Assert.False(sim.Body.IsHeld);
            Assert.Equal(PoseMode.Grounded, sim.Body.Mode);
        }

        [Test]
        public static void SettleForChatPutsHimBackWhereHeWas()
        {
            var sim = new Sim(s => s.AutoGrab = false).Hanging();
            sim.Cursor = sim.Body.Pos + new Vec(0, 3 * sim.Settings.Size);
            sim.Frame();                      // the frame he grabs on
            Vec pickup = sim.Body.Pos;
            sim.Run(0.3);
            sim.MoveCursor(new Vec(900, 450), 1.5);
            sim.Body.SettleForChat(sim.World, sim.Now);
            Assert.False(sim.Body.IsHeld);
            Assert.Equal(PoseMode.Hanging, sim.Body.Mode);
            Assert.True(sim.Body.Pos.DistanceTo(pickup) < 15, "back where he was picked up");
            sim.Run(1);
            Assert.False(sim.Body.IsHeld, "doesn't instantly re-grab the cursor");
            Assert.True(sim.AnchoredCount("rope") >= 1);
        }

        [Test]
        public static void SizeChangesAreSafe()
        {
            var sim = new Sim().Hanging();
            foreach (double size in new[] { 4.0, 1.5, 3.0, 2.0 })
            {
                sim.Settings.Size = size;
                sim.Run(1.5);
            }
            Assert.True(sim.Body.Mode == PoseMode.Hanging || sim.Body.Mode == PoseMode.Falling || sim.Body.Mode == PoseMode.Grounded);
        }

        [Test]
        public static void QuietModeSaysNothingOnItsOwn()
        {
            var sim = new Sim(s => { s.Chattiness = 0; s.Activity = 2; }).Hanging();
            int before = sim.Said.Count;    // the spawn greeting is always shown
            sim.Run(30);
            Assert.Equal(before, sim.Said.Count);
        }

        [Test]
        public static void ThrowNowThrowsAtTheCursor()
        {
            var sim = new Sim().Hanging();
            sim.Cursor = new Vec(1300, 300);
            sim.Run(0.5);
            sim.Body.ThrowNow();
            sim.Run(1.0);
            Assert.Equal(1, sim.Throws.Count);
            Vec start = sim.Throws[0][0], target = sim.Throws[0][1];
            Assert.True(start.DistanceTo(sim.Body.Pos) < 25 * sim.Settings.Size, "thrown from his hand");
            Assert.True(target.DistanceTo(sim.Cursor) < 1, "aimed at the (still) cursor");
            Assert.True(sim.AnchoredCount("rope") >= 1, "kept hold of the rope while throwing");
        }

        [Test]
        public static void OftenThrowsSeveralTimes()
        {
            var sim = new Sim(s => s.PoopFrequency = 3).Hanging();
            sim.Cursor = new Vec(1300, 300);
            sim.Run(150);
            Assert.True(sim.Throws.Count >= 4, "threw " + sim.Throws.Count + " times in 150s");
        }

        [Test]
        public static void NeverMeansNever()
        {
            var sim = new Sim(s => s.PoopFrequency = 0).Hanging();
            sim.Cursor = new Vec(1300, 300);
            sim.Run(150);
            Assert.Equal(0, sim.Throws.Count);
        }

        [Test]
        public static void DisappearingIconDropsHim()
        {
            var sim = new Sim();
            sim.World.SetIcons(new[] { new DesktopIcon { Id = "a", Bounds = new RectD(900, 400, 60, 60) } });
            sim.Hanging().Held();
            sim.MoveCursor(new Vec(930, 700), 1.5);
            sim.MoveCursor(new Vec(930, 430), 2.5);
            sim.Run(0.5);
            Assert.True(sim.AnchoredCount("icon:a") >= 1);
            sim.Cursor = new Vec(100, 880);
            sim.World.SetIcons(new DesktopIcon[0]);       // file deleted
            sim.Run(3);
            Assert.Equal(0, sim.AnchoredCount("icon:"));
            Assert.Equal(PoseMode.Grounded, sim.Body.Mode);
        }

        /// <summary>Random cursor chaos, clicks, throws, settings changes and icon churn.
        /// Every frame must stay finite and on screen, with no exceptions.</summary>
        [Test]
        public static void FuzzNeverBreaks()
        {
            for (int seed = 1; seed <= 6; seed++)
            {
                Rng.Source = new Random(seed);
                var r = new Random(seed * 7919);
                var sim = new Sim(s => { s.PoopFrequency = 3; s.Swing = r.NextDouble(); s.Activity = 0.3 + r.NextDouble() * 1.7; });
                sim.World.AddSpot(new Vec(400, 500), new Vec(400, 500));
                sim.World.AddSpot(new Vec(900, 300), new Vec(1100, 340));
                sim.Body.Spawn(sim.World, sim.Now);
                Vec vel = Vec.Zero;
                for (int frame = 0; frame < 60 * 60; frame++)
                {
                    // Wandering cursor with occasional jumps and flicks
                    vel = vel * 0.95 + new Vec(r.NextDouble() - 0.5, r.NextDouble() - 0.5) * 120;
                    Vec c = sim.Cursor + vel * Sim.Dt;
                    if (r.NextDouble() < 0.004) c = new Vec(r.NextDouble() * 1440, r.NextDouble() * 900);
                    if (r.NextDouble() < 0.01) c = sim.Body.Pos + new Vec(0, 6);
                    sim.Cursor = new Vec(MathUtil.Clamp(c.X, 0, 1440), MathUtil.Clamp(c.Y, 0, 900));

                    double roll = r.NextDouble();
                    if (roll < 0.01) sim.Body.HandleClick(sim.Cursor, sim.World, sim.Now);
                    else if (roll < 0.012) sim.Body.SettleForChat(sim.World, sim.Now);
                    else if (roll < 0.014) sim.Body.ThrowNow();
                    else if (roll < 0.015) sim.Settings.Size = 1.5 + r.NextDouble() * 2.5;
                    else if (roll < 0.02)
                    {
                        var icons = new List<DesktopIcon>();
                        int n = r.Next(4);
                        for (int i = 0; i < n; i++)
                            icons.Add(new DesktopIcon { Id = "i" + r.Next(3), Bounds = new RectD(100 + r.NextDouble() * 1200, 150 + r.NextDouble() * 600, 60, 70) });
                        sim.World.SetIcons(icons);
                    }
                    sim.Frame();
                }
            }
        }
    }

    public static class PoopTests
    {
        private static World W() => WorldTests.MakeWorld();

        [Test]
        public static void LaunchVelocityIsExact()
        {
            Vec start = new Vec(100, 200), target = new Vec(900, 650);
            double t = 0.8, g = PoopManager.Gravity, k = PoopManager.Drag;
            Vec v = PoopManager.LaunchVelocity(start, target, t);
            double f = (1 - Math.Exp(-k * t)) / k;
            double x = start.X + v.X * f;
            double y = start.Y + (v.Y + g / k) * f - g * t / k;
            Assert.Near(target.X, x, 1e-6);
            Assert.Near(target.Y, y, 1e-6);
        }

        [Test]
        public static void PerfectAimHitsAStillCursor()
        {
            var targets = new[] { new Vec(1000, 800), new Vec(200, 300), new Vec(1300, 600), new Vec(500, 850), new Vec(1400, 150), new Vec(750, 700), new Vec(720, 610) };
            foreach (Vec target in targets)
            {
                var settings = new OllySettings();
                var poop = new PoopManager(settings) { AimError = 0 };
                var hits = new List<bool>();
                poop.Landed += h => hits.Add(h);
                poop.Launch(new Vec(700, 600), target);
                for (int i = 0; i < 240 && hits.Count == 0; i++) poop.Step(1.0 / 60, target, W());
                Assert.True(hits.Count == 1 && hits[0], "should hit " + target);
            }
        }

        [Test]
        public static void FastThrowsDoNotTunnelThroughTheCursor()
        {
            var poop = new PoopManager(new OllySettings { Size = 1.5 }) { AimError = 0 };   // smallest hit zone
            var hits = new List<bool>();
            poop.Landed += h => hits.Add(h);
            Vec target = new Vec(1430, 120);
            poop.Launch(new Vec(10, 880), target);                // ~1.0 s flight, fast
            for (int i = 0; i < 240 && hits.Count == 0; i++) poop.Step(1.0 / 60, target, W());
            Assert.True(hits.Count == 1 && hits[0]);
        }

        [Test]
        public static void MissesBounceSplatAndFade()
        {
            var poop = new PoopManager(new OllySettings()) { AimError = 0 };
            var hits = new List<bool>();
            poop.Landed += h => hits.Add(h);
            poop.Launch(new Vec(700, 600), new Vec(1000, 400));
            Vec cursorElsewhere = new Vec(100, 850);
            for (int i = 0; i < 600 && hits.Count == 0; i++) poop.Step(1.0 / 60, cursorElsewhere, W());
            Assert.Equal(1, hits.Count);
            Assert.False(hits[0]);
            Assert.Equal(1, poop.Splats.Count);
            Assert.Equal(0, poop.Balls.Count);
            Assert.Near(70 + 2 * 2, poop.Splats[0].Pos.Y, 1e-6, "splat sits on the floor");
            Assert.Near(1.0, poop.Splats[0].Opacity, 1e-6);
            for (int i = 0; i < 60 * 5; i++) poop.Step(1.0 / 60, cursorElsewhere, W());
            Assert.Equal(0, poop.Splats.Count, "splat faded away");
        }

        [Test]
        public static void OffScreenPoopIsRemovedQuietly()
        {
            var poop = new PoopManager(new OllySettings()) { AimError = 0 };
            int landed = 0;
            poop.Landed += h => landed++;
            poop.Launch(new Vec(100, 600), new Vec(-600, 800));
            for (int i = 0; i < 240; i++) poop.Step(1.0 / 60, new Vec(1400, 880), W());
            Assert.Equal(0, poop.Balls.Count);
            Assert.Equal(0, landed);
        }

        [Test]
        public static void CapsHowManyExistAtOnce()
        {
            var poop = new PoopManager(new OllySettings());
            for (int i = 0; i < 25; i++) poop.Launch(new Vec(700, 600), new Vec(1000, 800));
            Assert.Equal(PoopManager.MaxBalls, poop.Balls.Count);
        }
    }
}
