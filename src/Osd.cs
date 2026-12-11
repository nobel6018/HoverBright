using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace HoverBright
{
    /// <summary>
    /// 포커스를 빼앗지 않고 클릭도 통과하는 반투명 밝기 표시창 (per-pixel alpha layered window).
    /// </summary>
    class Osd : NativeWindow, IDisposable
    {
        readonly Timer timer = new Timer();
        int hideAt;
        int alpha;

        public Osd()
        {
            var cp = new CreateParams();
            cp.Caption = "HoverBright OSD";
            cp.Style = unchecked((int)0x80000000); // WS_POPUP
            // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT
            cp.ExStyle = 0x80000 | 0x80 | 0x8000000 | 0x8 | 0x20;
            CreateHandle(cp);
            timer.Interval = 15;
            timer.Tick += OnTick;
        }

        static float ScaleFor(IntPtr hmon)
        {
            uint dx, dy;
            try { if (Native.GetDpiForMonitor(hmon, 0, out dx, out dy) == 0 && dx > 0) return dx / 96f; }
            catch { }
            return 1f;
        }

        /// <param name="value">0..100, 메시지만 보여줄 때는 -1</param>
        public void Show(Mon m, int value, string message, int durationMs)
        {
            float s = ScaleFor(m.HMon);
            int w = (int)(300 * s), h = (int)(58 * s);
            int x = m.Work.Left + (m.Work.Width - w) / 2;
            int y = m.Work.Bottom - h - (int)(72 * s);

            using (var bmp = Render(w, h, s, m.Name, value, message))
                Present(bmp, x, y);

            alpha = 255;
            Native.SetWindowPos(Handle, new IntPtr(-1) /*HWND_TOPMOST*/, 0, 0, 0, 0,
                0x0001 | 0x0002 | 0x0010 | 0x0040 /*NOSIZE|NOMOVE|NOACTIVATE|SHOWWINDOW*/);
            hideAt = Environment.TickCount + durationMs;
            timer.Start();
        }

        void OnTick(object sender, EventArgs e)
        {
            if (unchecked(Environment.TickCount - hideAt) < 0) return;
            alpha -= 22;
            if (alpha <= 0)
            {
                alpha = 0;
                timer.Stop();
                Native.ShowWindow(Handle, 0); // SW_HIDE
                return;
            }
            var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = (byte)alpha, AlphaFormat = 1 };
            Native.UpdateLayeredWindowAlpha(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, 2);
        }

        void Present(Bitmap bmp, int x, int y)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            IntPtr mem = Native.CreateCompatibleDC(screen);
            IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = Native.SelectObject(mem, hbmp);
            try
            {
                var size = new Native.SIZE(bmp.Width, bmp.Height);
                var src = new Native.POINT(0, 0);
                var dst = new Native.POINT(x, y);
                var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
            }
            finally
            {
                Native.SelectObject(mem, old);
                Native.DeleteObject(hbmp);
                Native.DeleteDC(mem);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2;
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Bitmap Render(int w, int h, float s, string name, int value, string message)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                using (var path = Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 14 * s))
                using (var bg = new SolidBrush(Color.FromArgb(232, 32, 32, 34)))
                using (var border = new Pen(Color.FromArgb(45, 255, 255, 255), Math.Max(1f, s)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(border, path);
                }

                // 해 아이콘
                float cx = 26 * s, cy = h / 2f, r = 5.5f * s;
                using (var sun = new SolidBrush(Color.White))
                using (var ray = new Pen(Color.White, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.FillEllipse(sun, cx - r, cy - r, r * 2, r * 2);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4;
                        float c = (float)Math.Cos(a), sn = (float)Math.Sin(a);
                        g.DrawLine(ray, cx + c * 8.5f * s, cy + sn * 8.5f * s, cx + c * 11.5f * s, cy + sn * 11.5f * s);
                    }
                }

                float left = 48 * s, right = w - 60 * s;
                using (var nameFont = new Font("Segoe UI", 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var dim = new SolidBrush(Color.FromArgb(190, 255, 255, 255)))
                using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                {
                    g.DrawString(name, nameFont, dim, new RectangleF(left, 9 * s, right - left, 18 * s), fmt);
                }

                if (value >= 0)
                {
                    var track = new RectangleF(left, h - 21 * s, right - left, 5 * s);
                    using (var tp = Rounded(track, track.Height / 2))
                    using (var tb = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
                        g.FillPath(tb, tp);
                    if (value > 0)
                    {
                        var fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * value / 100f), track.Height);
                        using (var fp = Rounded(fill, track.Height / 2))
                        using (var fb = new SolidBrush(Color.White))
                            g.FillPath(fb, fp);
                    }
                    using (var pctFont = new Font("Segoe UI Semibold", 16f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (var white = new SolidBrush(Color.White))
                    using (var fmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                        g.DrawString(value.ToString(), pctFont, white, new RectangleF(right, 0, w - right - 16 * s, h), fmt);
                }
                else if (!string.IsNullOrEmpty(message))
                {
                    using (var f = new Font("Segoe UI", 12f * s, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (var white = new SolidBrush(Color.White))
                    using (var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(message, f, white, new RectangleF(left, h - 27 * s, w - left - 14 * s, 18 * s), fmt);
                }
            }
            return bmp;
        }

        public void Dispose()
        {
            timer.Dispose();
            DestroyHandle();
        }
    }
}
