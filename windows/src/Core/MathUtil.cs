using System;

namespace OllyCore
{
    /// <summary>2D vector in "points". The core uses y-up coordinates
    /// (origin bottom-left of the primary screen), same as the Mac version.</summary>
    public struct Vec : IEquatable<Vec>
    {
        public double X;
        public double Y;

        public Vec(double x, double y) { X = x; Y = y; }

        public static readonly Vec Zero = new Vec(0, 0);

        public static Vec operator +(Vec a, Vec b) => new Vec(a.X + b.X, a.Y + b.Y);
        public static Vec operator -(Vec a, Vec b) => new Vec(a.X - b.X, a.Y - b.Y);
        public static Vec operator -(Vec a) => new Vec(-a.X, -a.Y);
        public static Vec operator *(Vec a, double s) => new Vec(a.X * s, a.Y * s);
        public static Vec operator /(Vec a, double s) => new Vec(a.X / s, a.Y / s);
        public static bool operator ==(Vec a, Vec b) => a.X == b.X && a.Y == b.Y;
        public static bool operator !=(Vec a, Vec b) => !(a == b);

        public double Length => Math.Sqrt(X * X + Y * Y);
        public double DistanceTo(Vec p) => (this - p).Length;

        /// <summary>This vector shortened to maxLen if it is longer.</summary>
        public Vec ClampedTo(double maxLen)
        {
            double l = Length;
            return l > maxLen && l > 0 ? this * (maxLen / l) : this;
        }

        public bool Equals(Vec other) => this == other;
        public override bool Equals(object obj) => obj is Vec v && this == v;
        public override int GetHashCode() => X.GetHashCode() * 31 + Y.GetHashCode();
        public override string ToString() => "(" + X.ToString("F1") + ", " + Y.ToString("F1") + ")";
    }

    /// <summary>Axis-aligned rectangle, y-up.</summary>
    public struct RectD
    {
        public double X, Y, Width, Height;
        public RectD(double x, double y, double w, double h) { X = x; Y = y; Width = w; Height = h; }
        public double MinX => X;
        public double MinY => Y;
        public double MaxX => X + Width;
        public double MaxY => Y + Height;
        public bool Contains(Vec p) => p.X >= MinX && p.X <= MaxX && p.Y >= MinY && p.Y <= MaxY;
        public RectD Inset(double d) => new RectD(X + d, Y + d, Width - 2 * d, Height - 2 * d);
    }

    public static class MathUtil
    {
        public static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
        public static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);
        public static double Lerp(double a, double b, double t) => a + (b - a) * t;
        public static Vec Lerp(Vec a, Vec b, double t) => new Vec(Lerp(a.X, b.X, t), Lerp(a.Y, b.Y, t));

        public static double Smoothstep(double t)
        {
            double c = Clamp(t, 0, 1);
            return c * c * (3 - 2 * c);
        }

        public static Vec NearestPointOnSegment(Vec p, Vec a, Vec b)
        {
            Vec ab = b - a;
            double len2 = ab.X * ab.X + ab.Y * ab.Y;
            if (len2 < 0.0001) return a;
            double t = ((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2;
            t = Clamp(t, 0, 1);
            return a + ab * t;
        }

        /// <summary>Round half away from zero (like Swift's .rounded()).</summary>
        public static int RoundInt(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
    }

    /// <summary>Shared random source. Tests can replace it with a seeded one.</summary>
    public static class Rng
    {
        public static Random Source = new Random();
        public static double Range(double lo, double hi) => lo + Source.NextDouble() * (hi - lo);
        public static int Int(int lo, int hiInclusive) => Source.Next(lo, hiInclusive + 1);
        public static bool Chance(double p) => Source.NextDouble() < p;
        public static bool Bool() => Source.Next(2) == 0;
        public static T Pick<T>(T[] items) => items[Source.Next(items.Length)];
    }
}
