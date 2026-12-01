using System;
using System.Collections.Generic;

namespace OllyCore
{
    public enum SolidKind { Rope, Icon, Spot }

    public struct Segment
    {
        public Vec A, B;
        public Segment(Vec a, Vec b) { A = a; B = b; }
    }

    public sealed class Solid
    {
        public string Id;
        public SolidKind Kind;
        public Vec Origin;                 // grips are stored relative to this, so they follow if it moves
        public List<Segment> Segments = new List<Segment>();
    }

    public struct GrabHit
    {
        public string SolidId;
        public SolidKind Kind;
        public Vec Point;
        public Vec Offset;                 // Point - solid.Origin
    }

    /// <summary>A custom hang spot: a peg when A == B, otherwise a branch from A to B.</summary>
    public struct Spot
    {
        public Vec A, B;
        public Spot(Vec a, Vec b) { A = a; B = b; }
        public bool IsPeg => A.DistanceTo(B) < 1;
    }

    public struct DesktopIcon
    {
        public string Id;
        public RectD Bounds;               // y-up points
    }

    /// <summary>Everything Olly can hold on to, in y-up points
    /// (origin bottom-left of the primary screen).</summary>
    public sealed class World
    {
        public RectD ScreenFrame { get; private set; } = new RectD(0, 0, 1440, 900);
        /// <summary>Top of the taskbar (or bottom of the screen) — Olly can stand on it.</summary>
        public double FloorY { get; private set; }
        public Vec? RopeA { get; private set; }
        public Vec? RopeB { get; private set; }
        public List<Vec> RopePoints { get; private set; } = new List<Vec>();
        public List<Spot> Spots { get; } = new List<Spot>();
        public Dictionary<string, Solid> Solids { get; } = new Dictionary<string, Solid>();

        public bool HasRope => RopeA.HasValue && RopeB.HasValue;

        public void SetScreen(RectD frame, double floorY)
        {
            ScreenFrame = frame;
            FloorY = floorY;
        }

        // ---------- Rope ----------

        public void SetRope(Vec a, Vec b)
        {
            Vec l = a.X <= b.X ? a : b;
            Vec r = a.X <= b.X ? b : a;
            RopeA = l;
            RopeB = r;
            RopePoints = RopeCurve(l, r);
            var solid = new Solid { Id = "rope", Kind = SolidKind.Rope, Origin = Vec.Zero };
            for (int i = 0; i < RopePoints.Count - 1; i++) solid.Segments.Add(new Segment(RopePoints[i], RopePoints[i + 1]));
            Solids["rope"] = solid;
        }

        public void ClearRope()
        {
            RopeA = null;
            RopeB = null;
            RopePoints = new List<Vec>();
            Solids.Remove("rope");
        }

        /// <summary>A gently sagging rope between two points.</summary>
        public static List<Vec> RopeCurve(Vec a, Vec b)
        {
            const int n = 32;
            double sag = Math.Min(45, a.DistanceTo(b) * 0.07);
            var pts = new List<Vec>(n + 1);
            for (int i = 0; i <= n; i++)
            {
                double t = (double)i / n;
                pts.Add(MathUtil.Lerp(a, b, t) - new Vec(0, sag * 4 * t * (1 - t)));
            }
            return pts;
        }

        /// <summary>Point on the rope at horizontal position x, clamped to the rope's ends.
        /// atEnd is true if x was past either end. Returns false if there is no rope.</summary>
        public bool RopePoint(double x, out Vec point, out bool atEnd)
        {
            point = Vec.Zero;
            atEnd = false;
            if (RopePoints.Count == 0) return false;
            Vec first = RopePoints[0], last = RopePoints[RopePoints.Count - 1];
            if (x <= first.X) { point = first; atEnd = true; return true; }
            if (x >= last.X) { point = last; atEnd = true; return true; }
            for (int i = 0; i < RopePoints.Count - 1; i++)
            {
                Vec p = RopePoints[i], q = RopePoints[i + 1];
                if (x >= p.X && x <= q.X)
                {
                    double t = q.X - p.X > 0.001 ? (x - p.X) / (q.X - p.X) : 0;
                    point = MathUtil.Lerp(p, q, t);
                    return true;
                }
            }
            point = last;
            atEnd = true;
            return true;
        }

        // ---------- Hang spots ----------

        public void SetSpots(IEnumerable<Spot> spots)
        {
            Spots.Clear();
            Spots.AddRange(spots);
            RebuildSpotSolids();
        }

        public void AddSpot(Vec a, Vec b)
        {
            Spots.Add(new Spot(a, b));
            RebuildSpotSolids();
        }

        /// <summary>Removes the spot closest to p if one is within radius.</summary>
        public bool RemoveSpot(Vec p, double radius = 18)
        {
            int best = -1;
            double bestD = radius;
            for (int i = 0; i < Spots.Count; i++)
            {
                double d = MathUtil.NearestPointOnSegment(p, Spots[i].A, Spots[i].B).DistanceTo(p);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best < 0) return false;
            Spots.RemoveAt(best);
            RebuildSpotSolids();
            return true;
        }

        public void ClearSpots()
        {
            Spots.Clear();
            RebuildSpotSolids();
        }

        public static string SpotId(Spot s) =>
            "spot:" + (int)s.A.X + "," + (int)s.A.Y + "," + (int)s.B.X + "," + (int)s.B.Y;

        private void RebuildSpotSolids()
        {
            RemoveWithPrefix("spot:");
            foreach (Spot s in Spots)
            {
                string id = SpotId(s);
                Segment seg = s.IsPeg
                    ? new Segment(new Vec(s.A.X - 10, s.A.Y), new Vec(s.A.X + 10, s.A.Y))   // peg: short bar
                    : new Segment(s.A, s.B);                                                // branch
                var solid = new Solid { Id = id, Kind = SolidKind.Spot, Origin = Vec.Zero };
                solid.Segments.Add(seg);
                Solids[id] = solid;
            }
        }

        // ---------- Desktop icons ----------

        public void SetIcons(IEnumerable<DesktopIcon> icons)
        {
            RemoveWithPrefix("icon:");
            foreach (DesktopIcon icon in icons)
            {
                RectD r = icon.Bounds;
                if (r.Width <= 0 || r.Height <= 0) continue;
                var c = new Vec(r.X + r.Width / 2, r.Y + r.Height / 2);
                var tl = new Vec(r.MinX, r.MaxY);
                var tr = new Vec(r.MaxX, r.MaxY);
                var bl = new Vec(r.MinX, r.MinY);
                var br = new Vec(r.MaxX, r.MinY);
                string id = "icon:" + icon.Id;
                var solid = new Solid { Id = id, Kind = SolidKind.Icon, Origin = c };
                solid.Segments.Add(new Segment(tl, tr));
                solid.Segments.Add(new Segment(tl, bl));
                solid.Segments.Add(new Segment(tr, br));
                solid.Segments.Add(new Segment(bl, br));
                Solids[id] = solid;
            }
        }

        private void RemoveWithPrefix(string prefix)
        {
            var remove = new List<string>();
            foreach (string k in Solids.Keys) if (k.StartsWith(prefix, StringComparison.Ordinal)) remove.Add(k);
            foreach (string k in remove) Solids.Remove(k);
        }

        // ---------- Queries ----------

        public Vec? Resolve(string solidId, Vec offset)
        {
            return Solids.TryGetValue(solidId, out Solid s) ? s.Origin + offset : (Vec?)null;
        }

        public SolidKind? KindOf(string solidId)
        {
            return Solids.TryGetValue(solidId, out Solid s) ? s.Kind : (SolidKind?)null;
        }

        /// <summary>Closest grabbable point to p within radius.</summary>
        public GrabHit? NearestGrab(Vec p, double radius)
        {
            GrabHit? best = null;
            double bestD = radius;
            foreach (Solid s in Solids.Values)
            {
                foreach (Segment seg in s.Segments)
                {
                    Vec q = MathUtil.NearestPointOnSegment(p, seg.A, seg.B);
                    double d = q.DistanceTo(p);
                    if (d < bestD)
                    {
                        bestD = d;
                        best = new GrabHit { SolidId = s.Id, Kind = s.Kind, Point = q, Offset = q - s.Origin };
                    }
                }
            }
            return best;
        }

        public IEnumerable<Segment> AllSegments()
        {
            foreach (Solid s in Solids.Values)
                foreach (Segment seg in s.Segments)
                    yield return seg;
        }
    }
}
