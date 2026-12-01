using System;

namespace OllyCore
{
    public enum Limb { LeftHand = 0, RightHand = 1, LeftFoot = 2, RightFoot = 3 }

    public static class LimbInfo
    {
        public static readonly Limb[] All = { Limb.LeftHand, Limb.RightHand, Limb.LeftFoot, Limb.RightFoot };

        public static bool IsHand(Limb l) => l == Limb.LeftHand || l == Limb.RightHand;
        public static double Side(Limb l) => (l == Limb.LeftHand || l == Limb.LeftFoot) ? -1 : 1;

        /// <summary>Shoulder / hip position in sprite pixels relative to the torso center.</summary>
        public static Vec JointPx(Limb l)
        {
            switch (l)
            {
                case Limb.LeftHand: return new Vec(-9, 4);
                case Limb.RightHand: return new Vec(9, 4);
                case Limb.LeftFoot: return new Vec(-5, -9);
                default: return new Vec(5, -9);
            }
        }

        /// <summary>How far the limb can stretch, in sprite pixels. Orangutan arms are long!</summary>
        public static double ReachPx(Limb l) => IsHand(l) ? 21 : 9;

        public static string Name(Limb l)
        {
            switch (l)
            {
                case Limb.LeftHand: return "left hand";
                case Limb.RightHand: return "right hand";
                case Limb.LeftFoot: return "left foot";
                default: return "right foot";
            }
        }
    }

    /// <summary>What a limb holds: the cursor, or a point on a solid (stored relative to its origin).</summary>
    public struct AnchorTarget : IEquatable<AnchorTarget>
    {
        public bool IsCursor;
        public string SolidId;
        public Vec Offset;

        public static AnchorTarget Cursor => new AnchorTarget { IsCursor = true };
        public static AnchorTarget OnSolid(string id, Vec offset) => new AnchorTarget { SolidId = id, Offset = offset };

        public bool Equals(AnchorTarget o) => IsCursor == o.IsCursor && SolidId == o.SolidId && Offset == o.Offset;
        public override bool Equals(object obj) => obj is AnchorTarget a && Equals(a);
        public override int GetHashCode() => IsCursor ? 1 : ((SolidId ?? "").GetHashCode() ^ Offset.GetHashCode());
    }

    public enum LimbMode { Free, Reaching, Anchored }

    public struct LimbState
    {
        public LimbMode Mode;
        public AnchorTarget Target;
        public Vec FromOffset;       // tip offset when the reach started
        public double T;             // reach progress 0..1
        public double Duration;

        public static LimbState Free => new LimbState { Mode = LimbMode.Free };
        public static LimbState Anchored(AnchorTarget t) => new LimbState { Mode = LimbMode.Anchored, Target = t };
        public bool HasTarget => Mode != LimbMode.Free;
        public bool IsSolidAnchored => Mode == LimbMode.Anchored && !Target.IsCursor;
    }

    public enum PoseMode { Carried, Hanging, Grounded, Falling }

    /// <summary>
    /// Olly's body: Verlet physics, limbs that grab the cursor, the rope, desktop
    /// icons and hang spots, idle behaviour and poop throwing.
    /// Port of the Mac Olly.swift. All units are points, y up.
    /// </summary>
    public sealed class OllyBody
    {
        public const double Gravity = 2200;            // pt/s²
        public const double FlickSpeed = 3500;         // fling the cursor this fast and he lets go
        private const double Windup = 0.38;
        private const double FollowThrough = 0.25;

        private readonly OllySettings settings;

        /// <summary>Screen points per sprite pixel — the Size setting.</summary>
        public double S => settings.Size;
        public double StandHeight => 17 * S;

        public bool Spawned { get; private set; }
        public Vec Pos { get; private set; }          // torso center
        private Vec prev;
        private readonly LimbState[] limbs = { LimbState.Free, LimbState.Free, LimbState.Free, LimbState.Free };
        private readonly Vec[] tipOffsets = new Vec[4];   // hand/foot positions relative to Pos
        private readonly double[] limbBlockedUntil = new double[4];
        public PoseMode Mode { get; private set; } = PoseMode.Falling;

        // Cursor interaction
        private bool cursorArmed = true;
        private double cursorBlockedUntil;
        private double pickupTime;
        private Vec pickupPos;
        private LimbState[] pickupLimbs = { LimbState.Free, LimbState.Free, LimbState.Free, LimbState.Free };
        private PoseMode pickupMode = PoseMode.Falling;
        private double solidGrabBlockedUntil;
        private Vec cursorVel;
        private Vec? lastCursor;
        private double lastNoGrabQuip = -100;

        // Idle behaviour
        private double idleTimer = 3;
        private double regripTimer = 0.5;
        private double walkTime;
        private double walkDir = 1;
        private double walkPhase;
        private int climbSteps;
        private double climbDir = 1;
        private bool climbLeadNext = true;
        private double climbCooldown;
        private double swayPhase;

        // Face
        private double blinkTimer = 3;
        private double blinkLeft;
        private double talkLeft;
        private int lookDX;
        private double time;

        // Poop throwing
        private double throwTimer = 20;
        private Limb? throwHand;
        private double throwT;
        private double throwDir = 1;
        private bool throwReleased;
        private bool forceThrow;

        /// <summary>Olly wants to say something (speech bubble).</summary>
        public event Action<string> Say;
        /// <summary>He lets go of a throw: (hand position, aim point).</summary>
        public event Action<Vec, Vec> Throw;

        public OllyBody(OllySettings settings)
        {
            this.settings = settings;
            foreach (Limb l in LimbInfo.All) tipOffsets[(int)l] = (LimbInfo.JointPx(l) + new Vec(0, -10)) * S;
        }

        // ---------- Helpers ----------

        private Vec JointWorld(Limb l) => Pos + LimbInfo.JointPx(l) * S;
        private double Swing => settings.Swing;

        private Vec? AnchorPoint(AnchorTarget t, Vec cursor, World world)
        {
            if (t.IsCursor) return cursor;
            return world.Resolve(t.SolidId, t.Offset);
        }

        private Vec? AnchoredPoint(Limb l, World world)
        {
            LimbState s = limbs[(int)l];
            if (s.Mode == LimbMode.Anchored && !s.Target.IsCursor) return world.Resolve(s.Target.SolidId, s.Target.Offset);
            return null;
        }

        private bool IsAnchoredOn(Limb l, string solidId)
        {
            LimbState s = limbs[(int)l];
            return s.Mode == LimbMode.Anchored && !s.Target.IsCursor && s.Target.SolidId == solidId;
        }

        private bool IsFree(Limb l) => limbs[(int)l].Mode == LimbMode.Free;

        public bool IsHeld
        {
            get
            {
                foreach (LimbState s in limbs) if (s.HasTarget && s.Target.IsCursor) return true;
                return false;
            }
        }

        private int SolidAnchorCount
        {
            get
            {
                int n = 0;
                foreach (LimbState s in limbs) if (s.IsSolidAnchored) n++;
                return n;
            }
        }

        private bool CanGrabSolids(double now)
        {
            if (IsHeld)
                // Must be carried a little way first, or he'd just re-grab what he was picked off.
                return now - pickupTime > 0.45 && Pos.DistanceTo(pickupPos) > 70;
            return now > solidGrabBlockedUntil;
        }

        private void Reach(Limb l, AnchorTarget t, double duration)
        {
            limbs[(int)l] = new LimbState
            {
                Mode = LimbMode.Reaching, Target = t, FromOffset = tipOffsets[(int)l], T = 0, Duration = duration,
            };
        }

        private void SayNow(string text)
        {
            talkLeft = Math.Min(2.0, text.Length * 0.06 + 0.4);
            Say?.Invoke(text);
        }

        /// <summary>Chat replies and warnings: always shown.</summary>
        public void Speak(string text) => SayNow(text);

        /// <summary>Little remarks, filtered by the "Talks to himself" setting.</summary>
        private void Quip(string[] options, bool idle = false)
        {
            double chance;
            switch (settings.Chattiness)
            {
                case 0: chance = 0; break;
                case 1: chance = idle ? 0.35 : 0.5; break;
                default: chance = 1; break;
            }
            if (Rng.Chance(chance)) SayNow(Rng.Pick(options));
        }

        // ---------- Queries for the app ----------

        /// <summary>Is the screen point p on Olly's body?</summary>
        public bool Contains(Vec p)
        {
            if (!Spawned) return false;
            Vec d = p - (Pos + new Vec(0, 3 * S));
            double rx = 17 * S, ry = 22 * S;
            return (d.X / rx) * (d.X / rx) + (d.Y / ry) * (d.Y / ry) < 1;
        }

        /// <summary>Cursor is close enough that a grab might happen soon.</summary>
        public bool IsNear(Vec p) => Spawned && p.DistanceTo(Pos) < 35 * S;

        // ---------- Spawning ----------

        /// <summary>Drops Olly from above onto the middle of the rope.</summary>
        public void Spawn(World world, double now, string greeting = "Hi! I'm Olly! 🧡")
        {
            if (!world.HasRope) return;
            Vec a = world.RopeA.Value, b = world.RopeB.Value;
            if (!world.RopePoint((a.X + b.X) / 2, out Vec mid, out _)) return;
            double top = world.ScreenFrame.MaxY;
            Pos = new Vec(mid.X, Math.Min(top + 60, mid.Y + 220));
            prev = Pos;
            for (int i = 0; i < 4; i++) { limbs[i] = LimbState.Free; limbBlockedUntil[i] = 0; }
            solidGrabBlockedUntil = 0;
            cursorArmed = false;
            climbSteps = 0;
            walkTime = 0;
            throwHand = null;
            Mode = PoseMode.Falling;
            Spawned = true;
            if (greeting != null) SayNow(greeting);
        }

        // ---------- Simulation step ----------

        /// <param name="allowCursorGrab">false when the cursor is over the chat window,
        /// or Olly is behind a window that covers him.</param>
        public void Step(double dt, Vec cursor, World world, double now, bool allowCursorGrab = true)
        {
            if (!Spawned) return;
            double s = S;
            time += dt;

            if (lastCursor.HasValue) cursorVel = MathUtil.Lerp(cursorVel, (cursor - lastCursor.Value) / dt, 0.35);
            lastCursor = cursor;

            // 1. Let go of things that disappeared (e.g. a file was deleted).
            foreach (Limb l in LimbInfo.All)
            {
                LimbState st = limbs[(int)l];
                if (st.HasTarget && AnchorPoint(st.Target, cursor, world) == null) limbs[(int)l] = LimbState.Free;
            }

            // 2. Cursor comes close → he grabs it.
            Vec grabCenter = Pos + new Vec(0, 3 * s);
            Vec dc = cursor - grabCenter;
            if (dc.Length > 47 * s) cursorArmed = true;
            double rx = 17 * s, ry = 22 * s;
            bool inRegion = (dc.X / rx) * (dc.X / rx) + (dc.Y / ry) * (dc.Y / ry) < 1;
            if (!IsHeld && cursorArmed && inRegion && now > cursorBlockedUntil && allowCursorGrab)
                GrabCursor(cursor, now);

            // 3. Fling the cursor hard and he lets go. Only once he's actually been holding on
            //    for a moment, so the speed of a cursor arriving fast doesn't count as a fling.
            if (IsHeld && now - pickupTime > 0.15 && cursorVel.Length > FlickSpeed) ReleaseCursor(now, true);

            // 4. Movement
            bool held = IsHeld;
            int anchored = SolidAnchorCount;
            if (Mode == PoseMode.Grounded && !held && anchored == 0)
            {
                GroundedUpdate(dt, world);
            }
            else
            {
                Vec vel = Pos - prev;
                // Swinginess: 0 → swings die out almost at once, 1 → long swings.
                double damp = held ? MathUtil.Lerp(0.86, 0.985, Swing)
                            : anchored > 0 ? MathUtil.Lerp(0.88, 0.99, Swing)
                            : 0.998;
                prev = Pos;
                Pos = Pos + vel * damp + new Vec(0, -Gravity * dt * dt);

                // Arms/legs can't stretch past their reach: pull the body toward each grip.
                for (int iter = 0; iter < 4; iter++)
                {
                    foreach (Limb l in LimbInfo.All)
                    {
                        LimbState st = limbs[(int)l];
                        if (st.Mode != LimbMode.Anchored) continue;
                        Vec? ap = AnchorPoint(st.Target, cursor, world);
                        if (ap == null) continue;
                        Vec d = JointWorld(l) - ap.Value;
                        double len = d.Length;
                        double r = LimbInfo.ReachPx(l) * s;
                        if (len > r) Pos = Pos - d * ((len - r) / len);
                    }
                }

                // Floor (top of the taskbar, or bottom of the screen)
                double groundY = world.FloorY + StandHeight;
                if (Pos.Y < groundY)
                {
                    Pos = new Vec(Pos.X, groundY);
                    prev = new Vec(MathUtil.Lerp(prev.X, Pos.X, 0.5), Pos.Y);
                    if (held)
                    {
                        if (CanGrabSolids(now))
                        {
                            ReleaseCursor(now, false);
                            Land();
                            Quip(new[] { "Home sweet taskbar!", "Nice and solid.", "Thanks for the ride!" });
                        }
                    }
                    else if (SolidAnchorCount == 0)
                    {
                        bool wasFalling = Mode == PoseMode.Falling;
                        Land();
                        if (wasFalling) Quip(new[] { "Oof! 🍌", "Made it!" });
                    }
                }

                // Screen edges
                RectD f = world.ScreenFrame;
                if (Pos.X < f.MinX + 40) { Pos = new Vec(f.MinX + 40, Pos.Y); prev = new Vec(Pos.X, prev.Y); }
                if (Pos.X > f.MaxX - 40) { Pos = new Vec(f.MaxX - 40, Pos.Y); prev = new Vec(Pos.X, prev.Y); }
                if (Pos.Y > f.MaxY - 20) { Pos = new Vec(Pos.X, f.MaxY - 20); prev = new Vec(prev.X, Math.Min(prev.Y, Pos.Y)); }
            }

            // 5. Pose mode
            if (IsHeld) Mode = PoseMode.Carried;
            else if (SolidAnchorCount > 0) Mode = PoseMode.Hanging;
            else if (Mode != PoseMode.Grounded) Mode = PoseMode.Falling;

            // 6. Limbs: dangle, reach, latch on.
            swayPhase += dt * 2.5;
            bool canGrab = CanGrabSolids(now);
            foreach (Limb l in LimbInfo.All)
            {
                int i = (int)l;
                LimbState st = limbs[i];
                switch (st.Mode)
                {
                    case LimbMode.Free:
                    {
                        Vec joint = JointWorld(l);
                        Vec restTip = joint + RestOffsetPx(l) * s;
                        tipOffsets[i] = MathUtil.Lerp(tipOffsets[i], restTip - Pos, Math.Min(1, dt * 14));
                        if (!canGrab || Mode == PoseMode.Grounded || now <= limbBlockedUntil[i]) break;
                        if (Mode == PoseMode.Carried && !settings.AutoGrab) break;
                        // Feet only latch on while carried. Falling onto the rope, he catches it
                        // with his hands and hangs (feet grabbing too would leave him perched
                        // on the rope, which breaks hand-over-hand climbing).
                        if (!LimbInfo.IsHand(l) && Mode != PoseMode.Carried) break;
                        double r = LimbInfo.ReachPx(l) * s;
                        GrabHit? hit = world.NearestGrab(restTip, r * 0.85);
                        if (hit.HasValue && hit.Value.Point.DistanceTo(joint) <= r * 1.1)
                            Reach(l, AnchorTarget.OnSolid(hit.Value.SolidId, hit.Value.Offset), 0.12);
                        break;
                    }
                    case LimbMode.Reaching:
                    {
                        Vec? ap = AnchorPoint(st.Target, cursor, world);
                        if (ap == null) { limbs[i] = LimbState.Free; break; }
                        double np = st.T + dt / st.Duration;
                        tipOffsets[i] = MathUtil.Lerp(st.FromOffset, ap.Value - Pos, MathUtil.Smoothstep(np));
                        if (np >= 1)
                        {
                            limbs[i] = LimbState.Anchored(st.Target);
                            DidAnchor(l, st.Target, now, world);
                        }
                        else
                        {
                            st.T = np;
                            limbs[i] = st;
                        }
                        break;
                    }
                    case LimbMode.Anchored:
                    {
                        Vec? ap = AnchorPoint(st.Target, cursor, world);
                        if (ap != null) tipOffsets[i] = ap.Value - Pos;
                        break;
                    }
                }
            }

            // 7. Idle behaviour (and the occasional poop)
            UpdateThrow(dt, cursor, now);
            Idle(dt, world, now);

            // 8. Face
            if (dc.X < -25) lookDX = -1; else if (dc.X > 25) lookDX = 1; else lookDX = 0;
            blinkTimer -= dt;
            if (blinkTimer <= 0) { blinkLeft = 0.13; blinkTimer = Rng.Range(2.5, 5.5); }
            blinkLeft -= dt;
            talkLeft -= dt;
        }

        // ---------- Events ----------

        private void GrabCursor(Vec cursor, double now)
        {
            Limb hand = cursor.X < Pos.X ? Limb.LeftHand : Limb.RightHand;
            throwHand = null;
            pickupLimbs = (LimbState[])limbs.Clone();       // remember where he was, for double-click
            pickupMode = Mode;
            for (int i = 0; i < 4; i++) limbs[i] = LimbState.Free;   // let go of everything else
            Reach(hand, AnchorTarget.Cursor, 0.08);
            pickupTime = now;
            pickupPos = Pos;
            cursorArmed = false;
            climbSteps = 0;
            walkTime = 0;
            Mode = PoseMode.Carried;
            Quip(new[] { "Ook!", "Wheee!", "Up we go!", "Hehe!", "Where are we going?" });
        }

        private void ReleaseCursor(double now, bool thrown)
        {
            foreach (Limb l in LimbInfo.All)
            {
                LimbState st = limbs[(int)l];
                if (st.HasTarget && st.Target.IsCursor)
                {
                    limbs[(int)l] = LimbState.Free;
                    limbBlockedUntil[(int)l] = now + (thrown ? 0.3 : 0.4);
                }
            }
            cursorBlockedUntil = now + 0.6;
            cursorArmed = false;
            if (thrown)
            {
                solidGrabBlockedUntil = now + 0.25;
                Mode = PoseMode.Falling;
                Quip(new[] { "Whoaaa!", "Aaaah!", "Weeeee!" });
            }
        }

        private void Land()
        {
            Mode = PoseMode.Grounded;
            prev = Pos;
            for (int i = 0; i < 4; i++) limbs[i] = LimbState.Free;
            idleTimer = Rng.Range(1.5, 3) / settings.Activity;
        }

        private void DidAnchor(Limb l, AnchorTarget t, double now, World world)
        {
            if (t.IsCursor) return;
            if (IsHeld)
            {
                // Found something solid while being carried → let go of the cursor.
                ReleaseCursor(now, false);
                SolidKind? kind = world.KindOf(t.SolidId);
                string thing = kind == SolidKind.Icon ? "this file" : (kind == SolidKind.Spot ? "this spot" : "the rope");
                Quip(new[] { "Got " + thing + " with my " + LimbInfo.Name(l) + "!", "Grabbed it! (" + LimbInfo.Name(l) + ")", "Mine now! 🧡" });
            }
            idleTimer = Math.Max(idleTimer, 1.5);
        }

        /// <summary>While carrying Olly, a click on the rope, a file or a hang spot drops him
        /// off there; a click near the taskbar drops him onto it.</summary>
        public void HandleClick(Vec p, World world, double now)
        {
            if (!IsHeld || !settings.ClickToDrop) return;
            Limb? hand = null;
            foreach (Limb l in LimbInfo.All)
            {
                LimbState st = limbs[(int)l];
                if (st.HasTarget && st.Target.IsCursor) { hand = l; break; }
            }
            if (hand == null) return;
            double s = S;

            GrabHit? hit = world.NearestGrab(p, 16 * s);
            if (hit.HasValue)
            {
                Reach(hand.Value, AnchorTarget.OnSolid(hit.Value.SolidId, hit.Value.Offset), 0.08);
                cursorBlockedUntil = now + 0.8;
                cursorArmed = false;
                solidGrabBlockedUntil = 0;
                idleTimer = Math.Max(idleTimer, 2);
                Quip(hit.Value.Kind == SolidKind.Icon ? new[] { "I'll hang on this file!", "Comfy spot 🧡" }
                                                      : new[] { "Thanks!", "Nice spot!" });
                return;
            }
            if (p.Y < world.FloorY + 25 * s)
            {
                ReleaseCursor(now, false);
                Mode = PoseMode.Falling;
                Quip(new[] { "Dropping off!", "Bye bye, cursor!" });
                return;
            }
            if (now - lastNoGrabQuip > 2)
            {
                lastNoGrabQuip = now;
                SayNow("Nothing to hold onto there 🙈");
            }
        }

        /// <summary>Double-click → chat. If he's being carried, he hops back to where
        /// you picked him up so he isn't stuck to the cursor while you type.</summary>
        public void SettleForChat(World world, double now)
        {
            try
            {
                if (!IsHeld) return;
                if (pickupMode == PoseMode.Hanging)
                {
                    var restored = new[] { LimbState.Free, LimbState.Free, LimbState.Free, LimbState.Free };
                    bool any = false;
                    for (int i = 0; i < 4; i++)
                    {
                        LimbState st = pickupLimbs[i];
                        if (st.IsSolidAnchored && world.Resolve(st.Target.SolidId, st.Target.Offset) != null)
                        {
                            restored[i] = st;
                            any = true;
                        }
                    }
                    if (any)
                    {
                        Array.Copy(restored, limbs, 4);
                        Pos = pickupPos;
                        prev = Pos;
                        Mode = PoseMode.Hanging;
                        return;
                    }
                }
                if (pickupMode == PoseMode.Grounded)
                {
                    for (int i = 0; i < 4; i++) limbs[i] = LimbState.Free;
                    Pos = new Vec(pickupPos.X, world.FloorY + StandHeight);
                    prev = Pos;
                    walkTime = 0;
                    Mode = PoseMode.Grounded;
                    return;
                }
                ReleaseCursor(now, false);
                Mode = PoseMode.Falling;
            }
            finally
            {
                cursorBlockedUntil = now + 1.5;
                cursorArmed = false;
            }
        }

        // ---------- Poop throwing ----------

        /// <summary>Throw one right now (menu item), if he's in a position to.</summary>
        public void ThrowNow() => forceThrow = true;

        public void ReactToPoop(bool hit)
        {
            if (hit) Quip(new[] { "Bullseye! 💩", "Got you! Hehehe", "Ook ook! Direct hit!", "Splat! 😆" });
            else if (Rng.Chance(0.4)) Quip(new[] { "Missed! 😤", "You're quick!", "Next time…" }, true);
        }

        private void ResetThrowTimer()
        {
            // Average gap between throws for Never / Rarely / Sometimes / Often
            double[] means = { 0, 120, 45, 15 };
            double m = means[MathUtil.Clamp(settings.PoopFrequency, 0, 3)];
            throwTimer = m * Rng.Range(0.5, 1.5);
        }

        private void UpdateThrow(double dt, Vec cursor, double now)
        {
            double s = S;
            if (throwHand == null)
            {
                // Waiting for the next throw
                if (!forceThrow)
                {
                    if (settings.PoopFrequency <= 0) return;
                    throwTimer -= dt;
                    if (throwTimer > 0) return;
                }
                ResetThrowTimer();
                forceThrow = false;

                // Only when settled (hanging or standing), not mid-climb, and the cursor is in range.
                if (!(Mode == PoseMode.Hanging || Mode == PoseMode.Grounded) || climbSteps != 0) return;
                Vec d = cursor - Pos;
                if (d.Length <= 30 * s || d.Length >= 1400) return;

                // Pick a hand on the target's side, without letting go of his last grip.
                throwDir = d.X >= 0 ? 1 : -1;
                Limb h = throwDir > 0 ? Limb.RightHand : Limb.LeftHand;
                Limb other = h == Limb.RightHand ? Limb.LeftHand : Limb.RightHand;
                if (Mode == PoseMode.Hanging && limbs[(int)h].IsSolidAnchored && SolidAnchorCount <= 1)
                {
                    if (!IsFree(other)) return;
                    h = other;
                }
                limbs[(int)h] = LimbState.Free;
                limbBlockedUntil[(int)h] = now + 1.6;
                throwHand = h;
                throwT = 0;
                throwReleased = false;
                Quip(new[] { "Incoming! 💩", "Heads up!", "Hehehe…", "Catch!" }, true);
                return;
            }

            Limb hand = throwHand.Value;
            throwT += dt;
            if (!throwReleased && throwT >= Windup)
            {
                throwReleased = true;
                // Lead the target a little if the cursor is moving.
                Vec lead = cursorVel * 0.25;
                Vec target = cursor + new Vec(MathUtil.Clamp(lead.X, -200, 200), MathUtil.Clamp(lead.Y, -200, 200));
                Throw?.Invoke(Pos + tipOffsets[(int)hand], target);
                prev = new Vec(prev.X - throwDir * 3 * Swing, prev.Y);   // recoil
            }
            if (throwT >= Windup + FollowThrough || IsHeld) throwHand = null;
        }

        // ---------- Poses ----------

        /// <summary>Where a free limb's tip rests, relative to its joint, in sprite pixels.</summary>
        private Vec RestOffsetPx(Limb l)
        {
            // Throwing arm: wind back over the shoulder, then fling toward the target.
            if (throwHand.HasValue && throwHand.Value == l)
            {
                if (throwT < Windup)
                {
                    double k = MathUtil.Smoothstep(throwT / Windup);
                    return MathUtil.Lerp(new Vec(LimbInfo.Side(l) * 2, -12), new Vec(-throwDir * 9, 16), k);
                }
                return new Vec(throwDir * 17, 5);
            }
            double side = LimbInfo.Side(l);
            bool hand = LimbInfo.IsHand(l);
            double sway = Math.Sin(swayPhase + (hand ? 0 : 1.3) + (side > 0 ? 0.7 : 0));
            switch (Mode)
            {
                case PoseMode.Falling:
                {
                    double flail = Math.Sin(time * 18 + (side > 0 ? 1.5 : 0));
                    return hand ? new Vec(side * 8 + flail * 2, 14) : new Vec(side * 4, -6 + flail);
                }
                case PoseMode.Grounded:
                {
                    bool walking = walkTime > 0;
                    double ph = walkPhase + (side > 0 ? Math.PI : 0);
                    if (hand) return new Vec(side * 3 + (walking ? -Math.Sin(ph) * 3 : 0), -17);
                    return walking ? new Vec(side * 1 + Math.Sin(ph) * 2.5, -8 + Math.Max(0, Math.Cos(ph)) * 2)
                                   : new Vec(side * 1, -8);
                }
                default: // Carried, Hanging: dangling limbs lag behind the swing.
                {
                    double lean = MathUtil.Clamp(-(Pos.X - prev.X) * 0.25, -4, 4);
                    return hand ? new Vec(side * 2 + sway * 1.5 + lean, -17)
                                : new Vec(side * 1 + sway * 0.8 + lean * 0.6, -8);
                }
            }
        }

        // ---------- Idle ----------

        private void GroundedUpdate(double dt, World world)
        {
            double y = world.FloorY + StandHeight;
            double x = Pos.X;
            if (walkTime > 0)
            {
                walkTime -= dt;
                x += walkDir * 18 * S * dt;
                walkPhase += dt * 9;
                RectD f = world.ScreenFrame;
                if (x < f.MinX + 60) walkDir = 1;
                if (x > f.MaxX - 60) walkDir = -1;
            }
            else
            {
                walkPhase = 0;
            }
            Pos = new Vec(x, y);
            prev = Pos;
        }

        private void Idle(double dt, World world, double now)
        {
            idleTimer -= dt;
            regripTimer -= dt;

            switch (Mode)
            {
                case PoseMode.Hanging:
                {
                    // Free hands look for something to hold.
                    if (regripTimer <= 0)
                    {
                        regripTimer = Rng.Range(0.4, 0.9);
                        foreach (Limb hand in new[] { Limb.LeftHand, Limb.RightHand })
                        {
                            if (!IsFree(hand) || now <= limbBlockedUntil[(int)hand]) continue;
                            Vec joint = JointWorld(hand);
                            double r = LimbInfo.ReachPx(hand) * S;
                            GrabHit? hit = world.NearestGrab(joint + new Vec(LimbInfo.Side(hand) * r * 0.3, r * 0.7), r);
                            if (hit.HasValue && hit.Value.Point.DistanceTo(joint) <= r * 1.1)
                            {
                                Reach(hand, AnchorTarget.OnSolid(hit.Value.SolidId, hit.Value.Offset), 0.25);
                                break;
                            }
                        }
                    }
                    ClimbUpdate(dt, world);

                    if (idleTimer <= 0 && climbSteps == 0)
                    {
                        idleTimer = Rng.Range(3, 7) / settings.Activity;
                        bool bothOnRope = IsAnchoredOn(Limb.LeftHand, "rope") && IsAnchoredOn(Limb.RightHand, "rope");
                        double roll = Rng.Source.NextDouble();
                        if (bothOnRope && roll < 0.45)
                        {
                            // Feet let go so he can swing along hand over hand.
                            foreach (Limb foot in new[] { Limb.LeftFoot, Limb.RightFoot })
                            {
                                if (limbs[(int)foot].Mode != LimbMode.Free)
                                {
                                    limbs[(int)foot] = LimbState.Free;
                                    limbBlockedUntil[(int)foot] = now + 3;
                                }
                            }
                            climbSteps = Rng.Int(2, 5) * 2;
                            climbLeadNext = true;
                            if (world.RopeA.HasValue && world.RopeB.HasValue)
                            {
                                // Head toward the middle if close to an end, otherwise random.
                                if (Pos.X - world.RopeA.Value.X < 120) climbDir = 1;
                                else if (world.RopeB.Value.X - Pos.X < 120) climbDir = -1;
                                else climbDir = Rng.Bool() ? 1 : -1;
                            }
                        }
                        else if (roll < 0.65 && SolidAnchorCount >= 2)
                        {
                            // Let go with one hand and swing for a bit.
                            Limb hand = Rng.Bool() ? Limb.LeftHand : Limb.RightHand;
                            if (limbs[(int)hand].IsSolidAnchored)
                            {
                                limbs[(int)hand] = LimbState.Free;
                                limbBlockedUntil[(int)hand] = now + 2.5;
                                prev = new Vec(prev.X - LimbInfo.Side(hand) * 4 * Swing, prev.Y);
                                Quip(new[] { "One-handed! 💪", "Look at me!", "Wheee~" }, true);
                            }
                        }
                        else if (roll < 0.85)
                        {
                            prev = new Vec(prev.X + Rng.Range(-6, 6) * Swing, prev.Y);   // a little swing
                        }
                        else
                        {
                            Quip(new[] { "Ook ook!", "Nice view up here.", "Hang in there! 🧡", "Got any bananas?" }, true);
                        }
                    }
                    break;
                }
                case PoseMode.Grounded:
                {
                    if (idleTimer <= 0)
                    {
                        idleTimer = Rng.Range(3, 7) / settings.Activity;
                        double roll = Rng.Source.NextDouble();
                        if (roll < 0.6)
                        {
                            walkTime = Rng.Range(1.5, 4);
                            walkDir = Rng.Bool() ? 1 : -1;
                        }
                        else if (roll < 0.75)
                        {
                            Quip(new[] { "*scratches head*", "Ook?", "Take me back up! (right-click my tray icon → Back to Rope)", "I miss my rope." }, true);
                        }
                    }
                    break;
                }
            }
        }

        /// <summary>Hand-over-hand movement along the rope.</summary>
        private void ClimbUpdate(double dt, World world)
        {
            if (climbSteps <= 0) return;
            climbCooldown -= dt;
            if (climbCooldown > 0) return;
            foreach (LimbState st in limbs) if (st.Mode == LimbMode.Reaching) return;

            Limb lead = climbDir > 0 ? Limb.RightHand : Limb.LeftHand;
            Limb trail = lead == Limb.RightHand ? Limb.LeftHand : Limb.RightHand;
            Vec? leadPt = AnchoredPoint(lead, world);
            if (leadPt == null || !IsAnchoredOn(lead, "rope") || !IsAnchoredOn(trail, "rope"))
            {
                climbSteps = 0;
                return;
            }

            if (climbLeadNext)
            {
                if (!world.RopePoint(leadPt.Value.X + climbDir * 34, out Vec target, out bool atEnd)) { climbSteps = 0; return; }
                if (atEnd && target.DistanceTo(leadPt.Value) < 8)
                {
                    climbDir *= -1;      // end of the rope: turn around next time
                    climbSteps = 0;
                    return;
                }
                Reach(lead, AnchorTarget.OnSolid("rope", target), 0.22);
            }
            else
            {
                if (!world.RopePoint(leadPt.Value.X - climbDir * 24, out Vec target, out _)) { climbSteps = 0; return; }
                Reach(trail, AnchorTarget.OnSolid("rope", target), 0.22);
            }
            prev = new Vec(prev.X - climbDir * 1.5 * Swing, prev.Y);   // body swings along
            climbLeadNext = !climbLeadNext;
            climbSteps -= 1;
            climbCooldown = 0.3;
        }

        // ---------- Rendering ----------

        /// <summary>The current 64x64 sprite (0xAARRGGBB, row 0 = top).</summary>
        public uint[] RenderSprite()
        {
            double s = S;
            var tips = new Vec[4];
            foreach (Limb l in LimbInfo.All)
            {
                Vec joint = LimbInfo.JointPx(l);
                Vec rel = tipOffsets[(int)l] / s - joint;            // joint → tip, in sprite px
                tips[(int)l] = joint + rel.ClampedTo(LimbInfo.ReachPx(l) * 1.1);
            }
            var face = new SpriteFace { LookDX = lookDX, Blink = blinkLeft > 0, Mouth = Mouth.Smile };
            if (throwHand.HasValue) face.Mouth = Mouth.Smile;
            else if (talkLeft > 0) face.Mouth = ((int)(time * 9)) % 2 == 0 ? Mouth.Oh : Mouth.Smile;
            else if (Mode == PoseMode.Falling) face.Mouth = Mouth.Oh;
            return OllySprite.Render(tips, face);
        }

        // ---------- Test hooks ----------

        public LimbState LimbStateOf(Limb l) => limbs[(int)l];
        public Vec TipOffset(Limb l) => tipOffsets[(int)l];
    }
}
