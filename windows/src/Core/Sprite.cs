using System;

namespace OllyCore
{
    public enum Mouth { Smile, Flat, Oh }

    public struct SpriteFace
    {
        public int LookDX;      // -1, 0, 1: where the eye shine sits
        public bool Blink;
        public Mouth Mouth;
    }

    /// <summary>
    /// Draws Olly procedurally into a 64x64 pixel buffer so his arms and legs can
    /// reach wherever he's holding on. Pixels are 0xAARRGGBB, row 0 is the TOP row.
    /// (Pixel-for-pixel port of the Mac OllySprite.swift.)
    /// </summary>
    public static class OllySprite
    {
        public const int Size = 64;
        public const int OriginX = 32;   // torso center inside the canvas
        public const int OriginY = 30;   // measured upward from the bottom row

        public const uint Outline = 0xFF3B1A0A;
        public const uint FurDark = 0xFF803010;
        public const uint Fur = 0xFFB04C1A;
        public const uint FurLight = 0xFFD66C2C;
        public const uint Belly = 0xFFDE8C50;
        public const uint Face = 0xFFF0BE8A;
        public const uint Muzzle = 0xFFE2A670;
        public const uint MuzzleShade = 0xFFC48254;
        public const uint Nostril = 0xFF784628;
        public const uint Lip = 0xFF8C5030;
        public const uint Brow = 0xFF96603E;
        public const uint Eye = 0xFF1E100A;
        public const uint White = 0xFFFFFFFF;
        public const uint EyeGlint = 0xFF5A4646;
        public const uint Palm = 0xFF60341E;

        private sealed class Canvas
        {
            public readonly uint[] Px = new uint[Size * Size];

            public void Set(int x, int y, uint c)
            {
                int cx = OriginX + x;
                int cy = OriginY + y;
                if (cx < 0 || cx >= Size || cy < 0 || cy >= Size) return;
                Px[(Size - 1 - cy) * Size + cx] = c;
            }

            public void Ellipse(int ox, int oy, int rx, int ry, uint color, bool shade)
            {
                for (int y = -ry; y <= ry; y++)
                {
                    for (int x = -rx; x <= rx; x++)
                    {
                        double nx = x / (rx + 0.5);
                        double ny = y / (ry + 0.5);
                        if (nx * nx + ny * ny > 1.0) continue;
                        uint c = color;
                        if (shade)
                        {
                            if (nx < -0.3 && ny > 0.2) c = FurLight;
                            else if (nx > 0.5 || ny < -0.65) c = FurDark;
                            else if ((x * 3 + y * 5) % 11 == 0) c = FurDark;
                        }
                        Set(ox + x, oy + y, c);
                    }
                }
            }

            public void Stamp(int x, int y, int r, uint c)
            {
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                        if (dx * dx + dy * dy <= r * r + 1) Set(x + dx, y + dy, c);
            }

            /// <summary>Thick line; with shaggy, hair strands stick out both sides (orangutan arms).</summary>
            public void Line(Vec a, Vec b, int r, uint c, bool shaggy = false)
            {
                int n = (int)Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)) + 1;
                double len = Math.Max(a.DistanceTo(b), 0.001);
                var perp = new Vec(-(b.Y - a.Y) / len, (b.X - a.X) / len);
                for (int i = 0; i <= n; i++)
                {
                    double t = (double)i / n;
                    int x = MathUtil.RoundInt(a.X + (b.X - a.X) * t);
                    int y = MathUtil.RoundInt(a.Y + (b.Y - a.Y) * t);
                    Stamp(x, y, r, c);
                    if (shaggy && t > 0.15 && t < 0.85 && i % 2 == 0)
                    {
                        double strand = i % 4 == 0 ? 3 : 2;
                        foreach (double sgn in new[] { 1.0, -1.0 })
                        {
                            Vec far = perp * (sgn * (r + strand - 1));
                            Vec near = perp * (sgn * (r + 1));
                            Set(x + MathUtil.RoundInt(far.X), y + MathUtil.RoundInt(far.Y) - 1, i % 4 == 0 ? c : FurDark);
                            Set(x + MathUtil.RoundInt(near.X), y + MathUtil.RoundInt(near.Y), c);
                        }
                    }
                }
            }

            public void OutlinePass()
            {
                var add = new System.Collections.Generic.List<int>();
                for (int y = 0; y < Size; y++)
                {
                    for (int x = 0; x < Size; x++)
                    {
                        if (Px[y * Size + x] != 0) continue;
                        if (IsBody(x + 1, y) || IsBody(x - 1, y) || IsBody(x, y + 1) || IsBody(x, y - 1))
                            add.Add(y * Size + x);
                    }
                }
                foreach (int i in add) Px[i] = Outline;
            }

            private bool IsBody(int x, int y)
            {
                if (x < 0 || x >= Size || y < 0 || y >= Size) return false;
                uint v = Px[y * Size + x];
                return v != 0 && v != Outline;
            }
        }

        /// <summary>`tips` are limb end points in sprite pixels relative to the torso
        /// center (y up), indexed by Limb.</summary>
        public static uint[] Render(Vec[] inputTips, SpriteFace f)
        {
            var cv = new Canvas();

            // Defensive: keep every limb tip finite and within the canvas reach.
            var tips = new Vec[4];
            for (int l = 0; l < 4; l++)
            {
                Vec joint = LimbInfo.JointPx((Limb)l);
                Vec t = inputTips != null && l < inputTips.Length ? inputTips[l] : joint;
                if (double.IsNaN(t.X) || double.IsNaN(t.Y) || double.IsInfinity(t.X) || double.IsInfinity(t.Y)) t = joint;
                tips[l] = joint + (t - joint).ClampedTo(40);
            }

            // Limbs first so the body overlaps their roots. Short legs, long shaggy arms.
            cv.Line(LimbInfo.JointPx(Limb.LeftFoot), tips[(int)Limb.LeftFoot], 2, Fur);
            cv.Line(LimbInfo.JointPx(Limb.RightFoot), tips[(int)Limb.RightFoot], 2, Fur);
            cv.Line(LimbInfo.JointPx(Limb.LeftHand), tips[(int)Limb.LeftHand], 2, Fur, true);
            cv.Line(LimbInfo.JointPx(Limb.RightHand), tips[(int)Limb.RightHand], 2, Fur, true);

            // Wide, hunched, pear-shaped body with shaggy edges
            cv.Ellipse(0, -2, 10, 9, Fur, true);
            int[,] shag = { { -11, -4 }, { -11, -7 }, { 11, -4 }, { 11, -7 }, { -10, -10 }, { 10, -10 }, { -3, -12 }, { 3, -12 }, { 0, -12 } };
            for (int i = 0; i < shag.GetLength(0); i++) cv.Set(shag[i, 0], shag[i, 1], FurDark);
            cv.Ellipse(0, -3, 6, 6, Belly, false);

            // Head sits low into the shoulders, spiky red hair on top and sides
            cv.Ellipse(0, 10, 9, 8, Fur, true);
            int[,] tufts = { { -10, 12 }, { -11, 10 }, { -10, 8 }, { 10, 12 }, { 11, 10 }, { 10, 8 }, { -12, 9 }, { 12, 9 },
                             { -4, 18 }, { -3, 19 }, { -1, 19 }, { 0, 20 }, { 1, 19 }, { 3, 19 }, { 4, 18 }, { -2, 18 }, { 2, 18 }, { -5, 17 }, { 5, 17 } };
            for (int i = 0; i < tufts.GetLength(0); i++) cv.Set(tufts[i, 0], tufts[i, 1], Fur);
            cv.Set(0, 21, FurLight); cv.Set(-3, 20, FurLight); cv.Set(3, 20, FurLight);

            // Big round bare face
            cv.Ellipse(0, 10, 7, 6, Face, false);

            // Heavy brow ridge
            for (int x = -6; x <= 6; x++) if (x != 0) cv.Set(x, 16, Brow);
            cv.Set(-7, 15, Brow); cv.Set(7, 15, Brow);

            // Big round shiny eyes (4x4 with rounded corners)
            foreach (int ex in new[] { -6, 2 })
            {
                if (f.Blink)
                {
                    for (int dx = 0; dx <= 3; dx++) cv.Set(ex + dx, 12, Eye);
                }
                else
                {
                    for (int dx = 0; dx <= 3; dx++)
                        for (int dy = 0; dy <= 3; dy++)
                            if (!((dx == 0 || dx == 3) && (dy == 0 || dy == 3))) cv.Set(ex + dx, 11 + dy, Eye);
                    int look = MathUtil.Clamp(f.LookDX, -1, 1);
                    cv.Set(ex + 1 + look, 13, White);
                    cv.Set(ex + 2 + look, 12, EyeGlint);
                }
            }

            // Big protruding orangutan muzzle
            cv.Ellipse(0, 5, 6, 4, Muzzle, false);
            for (int x = -5; x <= 5; x++) cv.Set(x, 1, MuzzleShade);
            cv.Set(-6, 3, MuzzleShade); cv.Set(6, 3, MuzzleShade);
            cv.Set(-2, 8, Nostril); cv.Set(2, 8, Nostril);

            // Mouth
            switch (f.Mouth)
            {
                case Mouth.Smile:
                    int[,] smile = { { -4, 4 }, { -3, 3 }, { -2, 3 }, { -1, 3 }, { 0, 3 }, { 1, 3 }, { 2, 3 }, { 3, 3 }, { 4, 4 } };
                    for (int i = 0; i < smile.GetLength(0); i++) cv.Set(smile[i, 0], smile[i, 1], Lip);
                    break;
                case Mouth.Oh:
                    for (int x = -1; x <= 1; x++) for (int y = 2; y <= 4; y++) cv.Set(x, y, Eye);
                    break;
                case Mouth.Flat:
                    for (int x = -3; x <= 3; x++) cv.Set(x, 3, Lip);
                    break;
            }

            // Hands and feet drawn last so grips are always visible.
            for (int l = 0; l < 4; l++)
            {
                int tx = MathUtil.RoundInt(tips[l].X), ty = MathUtil.RoundInt(tips[l].Y);
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) cv.Set(tx + dx, ty + dy, Palm);
            }

            cv.OutlinePass();
            return cv.Px;
        }

        /// <summary>Builds pixels from rows of characters (row 0 = top).
        /// Each character maps to a color; anything else is transparent.</summary>
        public static uint[] PixelArt(string[] rows, Func<char, uint> palette, out int width, out int height)
        {
            width = 0;
            foreach (string r in rows) width = Math.Max(width, r.Length);
            height = rows.Length;
            var px = new uint[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < rows[y].Length; x++)
                    px[y * width + x] = palette(rows[y][x]);
            return px;
        }
    }

    public static class PoopSprite
    {
        private static uint Palette(char c)
        {
            switch (c)
            {
                case 'o': return 0xFF3A2410;
                case 'b': return 0xFF7A4A22;
                case 'l': return 0xFFA56A36;
                case 'd': return 0xFF603818;
                default: return 0;
            }
        }

        public static readonly string[] BallRows =
        {
            "....oo....",
            "...obbo...",
            "..oblbbo..",
            "..odddbo..",
            ".oblbbbbo.",
            ".obbddddo.",
            "oblbbbbbbo",
            "obbbbbbbdo",
            ".oddddddo.",
            "..oooooo..",
        };

        public static readonly string[] SplatRows =
        {
            "...o.....o...",
            "..obo...obo..",
            ".obbbo.obbbo.",
            "obblbbobbbbbo",
            "obbbbbbbblbbo",
            ".ooobbbbbooo.",
            "....ooooo....",
        };

        public static uint[] Ball(out int w, out int h) => OllySprite.PixelArt(BallRows, Palette, out w, out h);
        public static uint[] Splat(out int w, out int h) => OllySprite.PixelArt(SplatRows, Palette, out w, out h);
    }
}
