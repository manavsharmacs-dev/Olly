using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OllyCore;

namespace OllyWin
{
    internal static class Drawing
    {
        /// <summary>Nearest-neighbour scales 0xAARRGGBB pixels (row 0 = top) into `target`,
        /// creating/reusing a bitmap of the right size. Returns the bitmap.</summary>
        public static Bitmap ScalePixels(uint[] px, int w, int h, double scale, ref Bitmap target)
        {
            int outW = Math.Max(1, (int)Math.Round(w * scale));
            int outH = Math.Max(1, (int)Math.Round(h * scale));
            if (target == null || target.Width != outW || target.Height != outH)
            {
                target?.Dispose();
                target = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            }
            var rect = new Rectangle(0, 0, outW, outH);
            BitmapData data = target.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[outW];
                var srcX = new int[outW];
                for (int x = 0; x < outW; x++) srcX[x] = Math.Min(w - 1, (int)(x / scale));
                for (int y = 0; y < outH; y++)
                {
                    int sy = Math.Min(h - 1, (int)(y / scale));
                    int rowStart = sy * w;
                    for (int x = 0; x < outW; x++) row[x] = unchecked((int)px[rowStart + srcX[x]]);
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, outW);
                }
            }
            finally
            {
                target.UnlockBits(data);
            }
            return target;
        }

        /// <summary>A pixel-art sprite rotated by `angle` (radians, counter-clockwise like the
        /// core's y-up maths), drawn on a square canvas big enough for any rotation.</summary>
        public static Bitmap Rotated(Bitmap src, double angle)
        {
            int side = (int)Math.Ceiling(Math.Sqrt(src.Width * src.Width + src.Height * src.Height)) + 2;
            var bmp = new Bitmap(side, side, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.TranslateTransform(side / 2f, side / 2f);
                g.RotateTransform((float)(-angle * 180 / Math.PI));   // screen y is down, so negate
                g.DrawImage(src, -src.Width / 2f, -src.Height / 2f, src.Width, src.Height);
            }
            return bmp;
        }

        // ---------- Speech bubble ----------

        private static readonly Color Ink = Color.FromArgb(0x3B, 0x1A, 0x0A);

        public static Bitmap Bubble(string text, double dpi)
        {
            float px = (float)(13 * dpi);
            int maxText = (int)(250 * dpi);
            int pad = (int)Math.Round(10 * dpi);
            int border = Math.Max(2, (int)Math.Round(2.5 * dpi));
            int radius = (int)Math.Round(10 * dpi);
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter |
                                          TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

            using (var font = new Font("Segoe UI Semibold", px, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                Size textSize = TextRenderer.MeasureText(text, font, new Size(maxText, int.MaxValue), flags);
                int w = Math.Min(maxText, textSize.Width) + pad * 2 + border * 2;
                int h = textSize.Height + pad * 2 + border * 2;
                int shadow = (int)Math.Round(3 * dpi);
                var bmp = new Bitmap(w + shadow, h + shadow, PixelFormat.Format32bppArgb);
                var textRect = new Rectangle(border + pad, border + pad, w - 2 * (border + pad), textSize.Height);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath shadowPath = RoundRect(new RectangleF(shadow, shadow, w - 1, h - 1), radius))
                    using (var sb = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
                        g.FillPath(sb, shadowPath);
                    using (GraphicsPath path = RoundRect(new RectangleF(border / 2f, border / 2f, w - border, h - border), radius))
                    {
                        g.FillPath(Brushes.White, path);
                        using (var pen = new Pen(Ink, border)) g.DrawPath(pen, path);
                    }
                    // GDI text (TextRenderer) gets proper font fallback, so emoji show up.
                    TextRenderer.DrawText(g, text, font, textRect, Ink, Color.White, flags);
                }
                ForceOpaque(bmp, Rectangle.Inflate(textRect, 2, 2));   // GDI clears alpha where it draws
                return bmp;
            }
        }

        private static void ForceOpaque(Bitmap bmp, Rectangle r)
        {
            r.Intersect(new Rectangle(0, 0, bmp.Width, bmp.Height));
            if (r.Width <= 0 || r.Height <= 0) return;
            BitmapData data = bmp.LockBits(r, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[r.Width];
                for (int y = 0; y < r.Height; y++)
                {
                    IntPtr p = data.Scan0 + y * data.Stride;
                    Marshal.Copy(p, row, 0, r.Width);
                    for (int x = 0; x < r.Width; x++) row[x] |= unchecked((int)0xFF000000);
                    Marshal.Copy(row, 0, p, r.Width);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // ---------- Rope, hang spots and grab-spot debug lines ----------

        /// <summary>Draws the rope and spots (given in screen pixels). Returns null if there's
        /// nothing to draw; otherwise the bitmap and its top-left screen position.</summary>
        public static Bitmap Scene(List<PointF> rope, List<PointF[]> spots, List<PointF[]> debugSegments, double dpi, out Point origin)
        {
            origin = Point.Empty;
            var all = new List<PointF>();
            all.AddRange(rope);
            foreach (var s in spots) all.AddRange(s);
            foreach (var s in debugSegments) all.AddRange(s);
            if (all.Count == 0) return null;

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (PointF p in all)
            {
                minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
            }
            int pad = (int)Math.Ceiling(14 * dpi);
            origin = new Point((int)Math.Floor(minX) - pad, (int)Math.Floor(minY) - pad);
            int w = (int)Math.Ceiling(maxX - minX) + pad * 2;
            int h = (int)Math.Ceiling(maxY - minY) + pad * 2;
            if (w <= 0 || h <= 0 || (long)w * h > 40_000_000) return null;

            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(-origin.X, -origin.Y);
                float u = (float)dpi;

                Color wood = Color.FromArgb(140, 92, 46), woodDark = Color.FromArgb(69, 38, 15);
                if (rope.Count >= 2)
                {
                    PointF[] pts = rope.ToArray();
                    using (var shadow = new Pen(Color.FromArgb(80, 0, 0, 0), 7 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        g.TranslateTransform(0, 2 * u);
                        g.DrawLines(shadow, pts);
                        g.TranslateTransform(0, -2 * u);
                    }
                    using (var main = new Pen(Color.FromArgb(158, 107, 56), 7 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(main, pts);
                    using (var strands = new Pen(Color.FromArgb(102, 64, 31), 5 * u) { DashPattern = new[] { 0.6f, 1f }, LineJoin = LineJoin.Round })
                        g.DrawLines(strands, pts);
                    foreach (PointF end in new[] { pts[0], pts[pts.Length - 1] })
                    {
                        var r = new RectangleF(end.X - 6 * u, end.Y - 6 * u, 12 * u, 12 * u);
                        using (var b = new SolidBrush(Color.FromArgb(77, 77, 84))) g.FillEllipse(b, r);
                        using (var p = new Pen(Color.FromArgb(38, 38, 43), 2 * u)) g.DrawEllipse(p, r);
                    }
                }

                foreach (PointF[] s in spots)
                {
                    if (s.Length == 1 || Dist(s[0], s[1]) < 1)
                    {
                        var r = new RectangleF(s[0].X - 7 * u, s[0].Y - 7 * u, 14 * u, 14 * u);
                        using (var b = new SolidBrush(wood)) g.FillEllipse(b, r);
                        using (var p = new Pen(woodDark, 2.5f * u)) g.DrawEllipse(p, r);
                    }
                    else
                    {
                        using (var outline = new Pen(woodDark, 10 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(outline, s[0], s[1]);
                        using (var fill = new Pen(wood, 6 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(fill, s[0], s[1]);
                    }
                }

                if (debugSegments.Count > 0)
                {
                    using (var green = new Pen(Color.FromArgb(220, 52, 199, 89), 3 * u))
                        foreach (PointF[] s in debugSegments) g.DrawLine(green, s[0], s[1]);
                }
            }
            return bmp;
        }

        private static float Dist(PointF a, PointF b) => (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        /// <summary>Olly's face for the tray icon.</summary>
        public static Icon TrayIcon()
        {
            var tips = new Vec[4];
            foreach (Limb l in LimbInfo.All) tips[(int)l] = LimbInfo.JointPx(l) + new Vec(0, -8);
            uint[] px = OllySprite.Render(tips, new SpriteFace { Mouth = Mouth.Smile });
            // Crop to the head (x 18..46, y from top 9..37) and scale to 32x32.
            var head = new uint[28 * 28];
            for (int y = 0; y < 28; y++)
                for (int x = 0; x < 28; x++)
                    head[y * 28 + x] = px[(y + 9) * OllySprite.Size + (x + 18)];
            Bitmap bmp = null;
            ScalePixels(head, 28, 28, 32.0 / 28.0, ref bmp);
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using (Icon tmp = Icon.FromHandle(hIcon)) return (Icon)tmp.Clone();
            }
            finally
            {
                Native.DestroyIcon(hIcon);
                bmp.Dispose();
            }
        }
    }
}
