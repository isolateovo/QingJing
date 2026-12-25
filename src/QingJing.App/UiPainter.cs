using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace QingJing.App
{
    public enum HAlign { Left, Center, Right }
    public enum VAlign { Top, Middle, Bottom }

    /// <summary>
    /// 所有绘制方法都接收“逻辑像素（96 DPI）”坐标，内部按 S 缩放到物理像素。
    /// 文本使用 TextRenderer（GDI ClearType），在中文与数字上比 GDI+ 更锐利。
    /// </summary>
    public class UiPainter
    {
        public Graphics G;
        public Palette Pal;
        public float S;
        private Dictionary<string, Font> _fonts = new Dictionary<string, Font>();
        private bool _ownsFonts = true;

        public UiPainter(Graphics g, Palette pal, float scale)
            : this(g, pal, scale, null)
        {
        }

        /// <summary>
        /// 支持传入跨帧共享的字体缓存字典：避免 33ms 动画帧反复创建/销毁上百个 GDI Font 句柄造成的卡顿与句柄抖动。
        /// 共享缓存的所有权归调用方，UiPainter.Dispose 只释放自己独占创建的字体。
        /// </summary>
        public UiPainter(Graphics g, Palette pal, float scale, Dictionary<string, Font> sharedFonts)
        {
            G = g;
            Pal = pal;
            S = scale <= 0 ? 1f : scale;
            if (sharedFonts != null) { _fonts = sharedFonts; _ownsFonts = false; }
            G.SmoothingMode = SmoothingMode.AntiAlias;
            G.PixelOffsetMode = PixelOffsetMode.HighQuality;
            G.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }

        public float Px(float v) { return v * S; }
        public RectangleF R(float x, float y, float w, float h) { return new RectangleF(x * S, y * S, w * S, h * S); }
        public Rectangle Ri(float x, float y, float w, float h) { return Rectangle.Round(R(x, y, w, h)); }

        public void Dispose()
        {
            if (_ownsFonts)
            {
                foreach (Font f in _fonts.Values) { try { f.Dispose(); } catch { } }
                _fonts.Clear();
            }
        }

        public bool ForceGdiPlus;

        public Font Font(float px, bool bold, bool segoe)
        {
            string family = segoe ? "Segoe UI" : "Microsoft YaHei UI";
            // 把「正文放大」改为连续函数：小字放大约 15%，大字放大逐渐收敛到 0，
            // 避免旧逻辑在 px=20 处出现 20px 比 21px 还大的非单调跳变。
            float boost = 1f + 0.15f * Math.Max(0f, Math.Min(1f, (30f - px) / 10f));
            float effPx = px * boost;
            // GDI(TextRenderer) 对小数像素字号会出现字距挤压/重叠，这里取整到整像素，保证 1.45× 等非整数缩放下清晰
            float devPx = (float)Math.Round((double)(effPx * S * UiMetrics.UserFontScale));
            // 缓存键必须包含最终物理像素字号 devPx（它已包含 DPI 缩放 S 与用户字号倍率），
            // 否则切换 DPI / 字号档位后共享缓存会错误复用旧像素字号的字体。
            string key = family + "|" + devPx.ToString("0.##") + "|" + (bold ? "b" : "r");
            Font f;
            if (_fonts.TryGetValue(key, out f)) return f;
            if (_fonts.Count >= 256)
            {
                foreach (Font old in _fonts.Values) { try { old.Dispose(); } catch { } }
                _fonts.Clear();
            }
            f = new Font(family, devPx, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            _fonts[key] = f;
            return f;
        }

        public static Color Alpha(Color c, int a)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c.R, c.G, c.B);
        }

        public static Color Blend(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public GraphicsPath RoundPath(float x, float y, float w, float h, float r)
        {
            RectangleF rr = R(x, y, w, h);
            float radius = r;
            float minDim = Math.Min(w, h);
            bool pill = r >= minDim / 2f - 0.01f;
            if (pill)
            {
                // 大尺寸胶囊按钮改为 Windows 11 风格的 6px 圆角；小开关 / 标签保持胶囊形。
                if (h >= 40f) radius = 6f;
            }
            else if (radius > 8f)
            {
                // 卡片、弹窗、图标块统一使用 8px 圆角，去掉 macOS 式大圆角。
                radius = 8f;
            }
            float rad = Math.Min(Px(radius), Math.Min(rr.Width, rr.Height) / 2f);
            GraphicsPath p = new GraphicsPath();
            if (rad <= 0.01f)
            {
                p.AddRectangle(rr);
                return p;
            }
            float d = rad * 2f;
            p.AddArc(rr.X, rr.Y, d, d, 180, 90);
            p.AddArc(rr.Right - d, rr.Y, d, d, 270, 90);
            p.AddArc(rr.Right - d, rr.Bottom - d, d, d, 0, 90);
            p.AddArc(rr.X, rr.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public void FillRound(float x, float y, float w, float h, float r, Color c)
        {
            if (w <= 0 || h <= 0) return;
            using (GraphicsPath p = RoundPath(x, y, w, h, r))
            using (SolidBrush b = new SolidBrush(c))
                G.FillPath(b, p);
        }

        public void GradRound(float x, float y, float w, float h, float r, Color c1, Color c2, float angle)
        {
            if (w <= 0 || h <= 0) return;
            using (GraphicsPath p = RoundPath(x, y, w, h, r))
            using (LinearGradientBrush b = new LinearGradientBrush(R(x, y, w, h), c1, c2, angle))
            {
                ColorBlend cb = new ColorBlend(3);
                cb.Colors = new Color[] { c1, Blend(c1, c2, 0.5f), c2 };
                cb.Positions = new float[] { 0f, 0.5f, 1f };
                b.InterpolationColors = cb;
                G.FillPath(b, p);
            }
        }

        public void StrokeRound(float x, float y, float w, float h, float r, Color c, float width)
        {
            if (w <= 0 || h <= 0) return;
            using (GraphicsPath p = RoundPath(x, y, w, h, r))
            using (Pen pen = new Pen(c, Math.Max(1f, Px(width))))
            {
                pen.LineJoin = LineJoin.Round;
                G.DrawPath(pen, p);
            }
        }

        public void Shadow(float x, float y, float w, float h, float r, float spread, int alpha)
        {
            Color baseC = Pal.Shadow;
            for (int k = 3; k >= 1; k--)
            {
                float e = spread * (k / 3f);
                int a = (int)(alpha * (0.55f + (3 - k) * 0.25f) * (baseC.A / 255f) * 3f);
                a = Math.Max(0, Math.Min(255, a));
                FillRound(x - e, y - e + 2.0f + k * 1.2f, w + e * 2f, h + e * 2f, r + e, Color.FromArgb(a, baseC.R, baseC.G, baseC.B));
            }
        }

        public void FillRect(float x, float y, float w, float h, Color c)
        {
            using (SolidBrush b = new SolidBrush(c)) G.FillRectangle(b, R(x, y, w, h));
        }

        public void FillCircle(float cx, float cy, float r, Color c)
        {
            using (SolidBrush b = new SolidBrush(c)) G.FillEllipse(b, R(cx - r, cy - r, r * 2f, r * 2f));
        }

        public void StrokeCircle(float cx, float cy, float r, Color c, float width)
        {
            using (Pen pen = new Pen(c, Math.Max(1f, Px(width))))
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(R(cx - r, cy - r, r * 2f, r * 2f));
                G.DrawPath(pen, p);
            }
        }

        public void Arc(float cx, float cy, float r, float startDeg, float sweepDeg, Color c, float width)
        {
            if (sweepDeg <= 0.01f) return;
            using (Pen pen = new Pen(c, Math.Max(1f, Px(width))))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (sweepDeg >= 359.5f)
                {
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        p.AddEllipse(R(cx - r, cy - r, r * 2f, r * 2f));
                        G.DrawPath(pen, p);
                    }
                }
                else
                {
                    G.DrawArc(pen, R(cx - r, cy - r, r * 2f, r * 2f), startDeg, sweepDeg);
                }
            }
        }

        public void Line(float x1, float y1, float x2, float y2, Color c, float width)
        {
            using (Pen pen = new Pen(c, Math.Max(1f, Px(width))))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                G.DrawLine(pen, Px(x1), Px(y1), Px(x2), Px(y2));
            }
        }

        public void FillPoly(float[] pts, Color c)
        {
            PointF[] p = new PointF[pts.Length / 2];
            for (int i = 0; i < p.Length; i++) p[i] = new PointF(Px(pts[i * 2]), Px(pts[i * 2 + 1]));
            using (SolidBrush b = new SolidBrush(c)) G.FillPolygon(b, p);
        }

        public void StrokePoly(float[] pts, Color c, float width, bool close)
        {
            PointF[] p = new PointF[pts.Length / 2];
            for (int i = 0; i < p.Length; i++) p[i] = new PointF(Px(pts[i * 2]), Px(pts[i * 2 + 1]));
            using (Pen pen = new Pen(c, Math.Max(1f, Px(width))))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (close) G.DrawPolygon(pen, p); else G.DrawLines(pen, p);
            }
        }

        public void Glow(float cx, float cy, float radius, Color center)
        {
            RectangleF rect = R(cx - radius, cy - radius, radius * 2f, radius * 2f);
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(rect);
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = center;
                    b.SurroundColors = new Color[] { Color.FromArgb(0, center.R, center.G, center.B) };
                    b.CenterPoint = new PointF(Px(cx), Px(cy));
                    G.FillPath(b, p);
                }
            }
        }

        // ---------------- 文本 ----------------

        private TextFormatFlags Flags(HAlign align, VAlign valign, bool ellipsis, bool wrap, bool singleLine)
        {
            TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
            if (align == HAlign.Center) f |= TextFormatFlags.HorizontalCenter;
            else if (align == HAlign.Right) f |= TextFormatFlags.Right;
            else f |= TextFormatFlags.Left;
            if (valign == VAlign.Middle) f |= TextFormatFlags.VerticalCenter;
            else if (valign == VAlign.Bottom) f |= TextFormatFlags.Bottom;
            else f |= TextFormatFlags.Top;
            if (singleLine)
            {
                f |= TextFormatFlags.SingleLine;
                if (ellipsis) f |= TextFormatFlags.EndEllipsis;
            }
            else if (wrap)
            {
                f |= TextFormatFlags.WordBreak;
            }
            return f;
        }

        public float TextWidth(string text, float px, bool bold, bool segoe)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            Font f = Font(px, bold, segoe);
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            Size sz = TextRenderer.MeasureText(G, text, f, new Size(10000, 10000), flags);
            float w = sz.Width / S;
            // 取 GDI 与 GDI+ 两种测量的较大值，避免中文粗体末字与右侧标签相碰。
            using (StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                SizeF gsz = G.MeasureString(text, f, new PointF(0, 0), sf);
                if (gsz.Width / S > w) w = gsz.Width / S;
            }
            return w + 2f;
        }

        public SizeF TextSize(string text, float px, bool bold, bool segoe, float maxWidth, bool wrap)
        {
            Font f = Font(px, bold, segoe);
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | (wrap ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine);
            Size sz = TextRenderer.MeasureText(G, text ?? "", f, new Size(Math.Max(1, (int)Px(maxWidth)), 10000), flags);
            return new SizeF(sz.Width / S, sz.Height / S);
        }

        public void Text(string text, float px, bool bold, Color color, float x, float y, float w, float h,
            HAlign align, VAlign valign, bool ellipsis, bool wrap, bool segoe)
        {
            if (string.IsNullOrEmpty(text) || w <= 0 || h <= 0) return;
            Font f = Font(px, bold, segoe);
            TextFormatFlags flags = Flags(align, valign, ellipsis, wrap, !wrap);
            Rectangle r = Ri(x, y, w, h);
            if (ForceGdiPlus)
            {
                // 小视口弹窗使用 GDI+ 缩放矩阵时，文字改走 GDI+ 绘制才会跟随变换矩阵
                using (SolidBrush br = new SolidBrush(color))
                using (StringFormat sf = new StringFormat(StringFormat.GenericDefault))
                {
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    if (align == HAlign.Center) sf.Alignment = StringAlignment.Center;
                    else if (align == HAlign.Right) sf.Alignment = StringAlignment.Far;
                    if (valign == VAlign.Middle) sf.LineAlignment = StringAlignment.Center;
                    else if (valign == VAlign.Bottom) sf.LineAlignment = StringAlignment.Far;
                    if (ellipsis) sf.Trimming = StringTrimming.EllipsisCharacter;
                    G.DrawString(text, f, br, new RectangleF((float)r.X, (float)r.Y, (float)r.Width, (float)r.Height), sf);
                }
                return;
            }
            // 为 ClearType 提供不透明背景提示；背景已由调用方绘制。
            TextRenderer.DrawText(G, text, f, r, color, flags);
        }

        public void Text(string text, float px, bool bold, Color color, float x, float y, float w, float h)
        {
            Text(text, px, bold, color, x, y, w, h, HAlign.Left, VAlign.Middle, false, false, false);
        }
    }
}