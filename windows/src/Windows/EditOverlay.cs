using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OllyWin
{
    /// <summary>
    /// Full-screen dimmed overlay for drawing the rope (first run / Re-hang) and for
    /// adding hang spots. Coordinates handed back are screen pixels.
    /// </summary>
    internal sealed class EditOverlay : Form
    {
        public enum EditMode { Rope, Spots }

        public EditMode Mode { get; }
        /// <summary>Rope drawn: (start, end) in screen pixels.</summary>
        public event Action<Point, Point> RopeDrawn;
        /// <summary>Hang-spot edit: a click (a == b) or a dragged branch (a → b).</summary>
        public event Action<Point, Point> SpotEdited;
        public event Action Done;

        private readonly double dpi;
        private readonly bool canCancel;
        private string hint;
        private Point? dragStart;
        private Point dragNow;
        private List<PointF[]> spotsPreview = new List<PointF[]>();

        public EditOverlay(EditMode mode, Rectangle screen, double dpi, bool canCancel)
        {
            Mode = mode;
            this.dpi = dpi;
            this.canCancel = canCancel;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = screen;
            TopMost = true;
            BackColor = Color.Black;
            Opacity = mode == EditMode.Rope ? 0.6 : 0.45;
            DoubleBuffered = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            hint = mode == EditMode.Rope
                ? "Drag a line across the top of your screen to hang Olly's rope 🦧" + (canCancel ? "\n(Esc to cancel)" : "")
                : "Click to add a hang spot  •  Drag to add a branch  •  Click a spot to remove it\nPress Enter or Esc when you're done";
        }

        /// <summary>Spots to draw on the overlay (screen pixels), refreshed after each edit.</summary>
        public void SetSpots(List<PointF[]> spots)
        {
            spotsPreview = spots;
            Invalidate();
        }

        public void SetHint(string text)
        {
            hint = text;
            Invalidate();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Mode == EditMode.Spots && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Escape)) Done?.Invoke();
            else if (Mode == EditMode.Rope && e.KeyCode == Keys.Escape && canCancel) Done?.Invoke();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragStart = e.Location;
            dragNow = e.Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragStart == null) return;
            dragNow = e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragStart == null || e.Button != MouseButtons.Left) return;
            Point s = dragStart.Value;
            Point p = e.Location;
            dragStart = null;
            Capture = false;
            Invalidate();
            Point screenS = PointToScreen(s), screenP = PointToScreen(p);

            if (Mode == EditMode.Spots)
            {
                if (Distance(s, p) < 12 * dpi) SpotEdited?.Invoke(screenP, screenP);
                else SpotEdited?.Invoke(screenS, screenP);
                return;
            }

            double midY = (s.Y + p.Y) / 2.0;
            if (Distance(s, p) < 150 * dpi)
                SetHint("A bit longer! Drag a nice long rope for Olly 🦧");
            else if (midY > ClientSize.Height * 0.5)
                SetHint("Higher up! Olly's rope goes near the TOP of the screen ☝️");
            else
                RopeDrawn?.Invoke(screenS, screenP);
        }

        private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (double)(a.X - b.X) + (a.Y - b.Y) * (double)(a.Y - b.Y));

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float u = (float)dpi;

            using (var font = new Font("Segoe UI Semibold", (float)(22 * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var area = new Rectangle(0, (int)(ClientSize.Height * 0.38), ClientSize.Width, (int)(140 * dpi));
                TextRenderer.DrawText(g, hint, font, area, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }

            foreach (PointF[] s in spotsPreview)
            {
                PointF a = PointToClient(Point.Round(s[0])), b = PointToClient(Point.Round(s[s.Length - 1]));
                if (s.Length == 1 || (Math.Abs(a.X - b.X) < 1 && Math.Abs(a.Y - b.Y) < 1))
                    using (var br = new SolidBrush(Color.FromArgb(230, 200, 140))) g.FillEllipse(br, a.X - 7 * u, a.Y - 7 * u, 14 * u, 14 * u);
                else
                    using (var pen = new Pen(Color.FromArgb(230, 200, 140), 7 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, a, b);
            }

            if (dragStart != null)
            {
                using (var pen = new Pen(Color.White, 6 * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, DashStyle = DashStyle.Dash })
                {
                    if (Mode == EditMode.Rope)
                    {
                        // Preview the same sagging curve the real rope will have (screen y is down).
                        var pts = new List<PointF>();
                        Point s = dragStart.Value, p = dragNow;
                        double len = Distance(s, p);
                        double sag = Math.Min(45 * dpi, len * 0.07);
                        for (int i = 0; i <= 32; i++)
                        {
                            double t = i / 32.0;
                            pts.Add(new PointF((float)(s.X + (p.X - s.X) * t), (float)(s.Y + (p.Y - s.Y) * t + sag * 4 * t * (1 - t))));
                        }
                        g.DrawLines(pen, pts.ToArray());
                    }
                    else
                    {
                        g.DrawLine(pen, dragStart.Value, dragNow);
                    }
                }
            }
        }
    }
}
