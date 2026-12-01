using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OllyWin
{
    /// <summary>
    /// A borderless, per-pixel-transparent window that never takes focus and lets
    /// every click pass straight through. Olly, his rope, bubbles and poop each use one.
    /// Only small windows are redrawn each frame, which keeps CPU use low on older laptops.
    /// </summary>
    internal sealed class LayeredWindow : Form
    {
        private bool onTop = true;
        private bool shown;
        private Size lastSize;

        public LayeredWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, 1, 1);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                if (onTop) cp.ExStyle |= Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Native.WM_NCHITTEST:
                    m.Result = (IntPtr)Native.HTTRANSPARENT;   // clicks go to whatever is underneath
                    return;
                case Native.WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)Native.MA_NOACTIVATE;
                    return;
                case Native.WM_WINDOWPOSCHANGING:
                    // "Behind windows" mode: whenever Windows re-orders us, stay at the bottom
                    // (just above the desktop icons).
                    if (!onTop && m.LParam != IntPtr.Zero)
                    {
                        var wp = (Native.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(Native.WINDOWPOS));
                        if ((wp.flags & Native.SWP_NOZORDER) == 0)
                        {
                            wp.hwndInsertAfter = Native.HWND_BOTTOM;
                            Marshal.StructureToPtr(wp, m.LParam, false);
                        }
                    }
                    break;
            }
            base.WndProc(ref m);
        }

        /// <summary>true: above all windows. false: behind all windows, on the desktop.</summary>
        public void SetOnTop(bool value)
        {
            onTop = value;
            if (!IsHandleCreated) return;
            const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
            if (value)
            {
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, flags);
            }
            else
            {
                Native.SetWindowPos(Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0, flags);
            }
        }

        /// <summary>Re-asserts the z-order (other topmost apps can push us down).</summary>
        public void ReassertZOrder()
        {
            if (!IsHandleCreated || !Visible) return;
            const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
            Native.SetWindowPos(Handle, onTop ? Native.HWND_TOPMOST : Native.HWND_BOTTOM, 0, 0, 0, 0, flags);
        }

        /// <summary>Shows `bmp` (32bpp ARGB) at screen pixel position (x, y).</summary>
        public void SetContent(Bitmap bmp, int x, int y, byte opacity = 255)
        {
            if (bmp == null) return;
            EnsureShown();
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));   // premultiplied 32bpp DIB
                oldBitmap = Native.SelectObject(memDc, hBitmap);
                var size = new Native.SIZE(bmp.Width, bmp.Height);
                var src = new Native.POINT(0, 0);
                var dst = new Native.POINT(x, y);
                var blend = new Native.BLENDFUNCTION
                {
                    BlendOp = Native.AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = opacity,
                    AlphaFormat = Native.AC_SRC_ALPHA,
                };
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
                lastSize = bmp.Size;
            }
            finally
            {
                Native.ReleaseDC(IntPtr.Zero, screenDc);
                if (hBitmap != IntPtr.Zero)
                {
                    Native.SelectObject(memDc, oldBitmap);
                    Native.DeleteObject(hBitmap);
                }
                Native.DeleteDC(memDc);
            }
        }

        /// <summary>Moves without redrawing (cheap).</summary>
        public void MoveTo(int x, int y)
        {
            if (!IsHandleCreated || !shown) return;
            Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }

        public Size ContentSize => lastSize;

        private void EnsureShown()
        {
            if (shown) return;
            shown = true;
            Show();
            SetOnTop(onTop);
        }

        public void HideWindow()
        {
            if (shown && Visible) Hide();
            shown = false;
        }
    }
}
