using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace QingJing.App
{
    /// <summary>
    /// 轻净自绘图标库：全部以 24x24 网格用 GDI+ 矢量绘制，无字体图标、无外部资源。
    /// </summary>
    public static class Icons
    {
        public static void Draw(Graphics g, string name, float x, float y, float size, Color color, float scale, float strokePx)
        {
            GraphicsState st = g.Save();
            try
            {
                g.TranslateTransform(x * scale, y * scale);
                g.ScaleTransform(size * scale / 24f, size * scale / 24f);
                float w = Math.Max(1.35f, strokePx * 24f / Math.Max(8f, size));
                using (Pen p = new Pen(color, w))
                using (SolidBrush b = new SolidBrush(color))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    DrawCore(g, name, p, b, color, w);
                }
            }
            finally { g.Restore(st); }
        }

        private static void DrawCore(Graphics g, string name, Pen p, SolidBrush b, Color color, float w)
        {
            switch (name)
            {
                case "sparkle":
                    FillSparkle(g, b, 9.6f, 9.6f, 6.8f);
                    FillSparkle(g, b, 18.1f, 17.2f, 3.0f);
                    g.FillEllipse(b, 4.1f, 17.1f, 2.5f, 2.5f);
                    break;

                case "gauge":
                    g.DrawArc(p, 3.6f, 4.4f, 16.8f, 16.8f, 145f, 250f);
                    g.DrawLine(p, 12f, 13.6f, 16.5f, 8.4f);
                    g.FillEllipse(b, 10.5f, 12.1f, 3.0f, 3.0f);
                    break;

                case "history":
                    g.DrawEllipse(p, 3.6f, 3.6f, 16.8f, 16.8f);
                    g.DrawLines(p, new PointF[] { new PointF(12f, 7.2f), new PointF(12f, 12.4f), new PointF(15.9f, 14.5f) });
                    break;

                case "shield":
                    using (GraphicsPath sp = new GraphicsPath())
                    {
                        sp.AddLine(12f, 2.7f, 19f, 5.6f);
                        sp.AddLine(19f, 5.6f, 19f, 11.2f);
                        sp.AddBezier(19f, 11.2f, 19f, 15.8f, 16.1f, 19.2f, 12f, 21.2f);
                        sp.AddBezier(12f, 21.2f, 7.9f, 19.2f, 5f, 15.8f, 5f, 11.2f);
                        sp.AddLine(5f, 11.2f, 5f, 5.6f);
                        sp.CloseFigure();
                        g.DrawPath(p, sp);
                    }
                    g.DrawLines(p, new PointF[] { new PointF(8.5f, 11.9f), new PointF(10.9f, 14.3f), new PointF(15.7f, 9.1f) });
                    break;

                case "lock":
                    using (GraphicsPath lp = RoundRectPath(5.2f, 10.4f, 13.6f, 9.8f, 2.4f))
                        g.DrawPath(p, lp);
                    g.DrawLines(p, new PointF[]
                    {
                        new PointF(8.3f, 10.4f), new PointF(8.3f, 8.2f)
                    });
                    g.DrawArc(p, 8.3f, 4.3f, 7.4f, 7.8f, 180f, 180f);
                    g.DrawLine(p, 15.7f, 8.2f, 15.7f, 10.4f);
                    g.FillEllipse(b, 10.9f, 14.0f, 2.2f, 2.2f);
                    g.DrawLine(p, 12f, 15.6f, 12f, 17.2f);
                    break;

                case "folder":
                    using (GraphicsPath fp = new GraphicsPath())
                    {
                        fp.AddLine(3.4f, 7.3f, 3.9f, 5.9f);
                        fp.AddBezier(3.9f, 5.9f, 4.3f, 5.2f, 5.2f, 5.2f, 5.8f, 5.2f);
                        fp.AddLine(5.8f, 5.2f, 9.2f, 5.2f);
                        fp.AddLine(9.2f, 5.2f, 11.3f, 7.5f);
                        fp.AddLine(11.3f, 7.5f, 18.4f, 7.5f);
                        fp.AddBezier(18.4f, 7.5f, 19.6f, 7.5f, 20.6f, 8.4f, 20.6f, 9.6f);
                        fp.AddLine(20.6f, 9.6f, 20.6f, 17.2f);
                        fp.AddBezier(20.6f, 17.2f, 20.6f, 18.3f, 19.7f, 19.1f, 18.6f, 19.1f);
                        fp.AddLine(18.6f, 19.1f, 5.4f, 19.1f);
                        fp.AddBezier(5.4f, 19.1f, 4.3f, 19.1f, 3.4f, 18.3f, 3.4f, 17.2f);
                        fp.CloseFigure();
                        g.DrawPath(p, fp);
                    }
                    break;

                case "sun":
                    g.DrawEllipse(p, 8.4f, 8.4f, 7.2f, 7.2f);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4.0;
                        g.DrawLine(p, 12f + (float)Math.Cos(a) * 6.4f, 12f + (float)Math.Sin(a) * 6.4f,
                            12f + (float)Math.Cos(a) * 9.0f, 12f + (float)Math.Sin(a) * 9.0f);
                    }
                    break;

                case "moon":
                    using (GraphicsPath mp = new GraphicsPath())
                    {
                        mp.AddBezier(19.8f, 14.9f, 18.5f, 15.4f, 17.2f, 15.7f, 15.8f, 15.7f);
                        mp.AddBezier(15.8f, 15.7f, 11.1f, 15.7f, 7.3f, 11.9f, 7.3f, 7.2f);
                        mp.AddBezier(7.3f, 7.2f, 7.3f, 6.2f, 7.5f, 5.2f, 7.9f, 4.3f);
                        mp.AddBezier(7.9f, 4.3f, 4.4f, 5.9f, 2.8f, 9.0f, 3.0f, 12.2f);
                        mp.AddBezier(3.0f, 12.2f, 3.4f, 17.4f, 7.7f, 21.2f, 12.7f, 21.2f);
                        mp.AddBezier(12.7f, 21.2f, 16.0f, 21.2f, 18.8f, 19.5f, 20.6f, 16.9f);
                        mp.AddBezier(20.6f, 16.9f, 20.3f, 16.2f, 20.1f, 15.5f, 19.8f, 14.9f);
                        mp.CloseFigure();
                        g.FillPath(b, mp);
                    }
                    break;

                case "close":
                    g.DrawLine(p, 6.2f, 6.2f, 17.8f, 17.8f);
                    g.DrawLine(p, 17.8f, 6.2f, 6.2f, 17.8f);
                    break;

                case "minimize":
                    g.DrawLine(p, 5.8f, 12f, 18.2f, 12f);
                    break;

                case "maximize":
                    using (GraphicsPath xp = RoundRectPath(5.6f, 5.6f, 12.8f, 12.8f, 1.6f))
                        g.DrawPath(p, xp);
                    break;

                case "restore":
                    using (GraphicsPath r1 = RoundRectPath(5.2f, 8.2f, 10.2f, 10.2f, 1.4f))
                        g.DrawPath(p, r1);
                    using (GraphicsPath r2 = new GraphicsPath())
                    {
                        r2.AddLine(8.8f, 8.2f, 8.8f, 7.0f);
                        r2.AddBezier(8.8f, 7.0f, 8.8f, 6.1f, 9.5f, 5.4f, 10.4f, 5.4f);
                        r2.AddLine(10.4f, 5.4f, 17.0f, 5.4f);
                        r2.AddBezier(17.0f, 5.4f, 17.9f, 5.4f, 18.6f, 6.1f, 18.6f, 7.0f);
                        r2.AddLine(18.6f, 7.0f, 18.6f, 13.6f);
                        r2.AddBezier(18.6f, 13.6f, 18.6f, 14.5f, 17.9f, 15.2f, 17.0f, 15.2f);
                        r2.AddLine(17.0f, 15.2f, 15.4f, 15.2f);
                        g.DrawPath(p, r2);
                    }
                    break;

                case "check":
                    g.DrawLines(p, new PointF[] { new PointF(5f, 12.4f), new PointF(10f, 17.4f), new PointF(19.2f, 7.0f) });
                    break;

                case "chevron_right":
                    g.DrawLines(p, new PointF[] { new PointF(9.2f, 5.2f), new PointF(16f, 12f), new PointF(9.2f, 18.8f) });
                    break;

                case "chevron_down":
                    g.DrawLines(p, new PointF[] { new PointF(5.2f, 9.2f), new PointF(12f, 16f), new PointF(18.8f, 9.2f) });
                    break;

                case "info":
                    g.DrawEllipse(p, 3.4f, 3.4f, 17.2f, 17.2f);
                    g.FillEllipse(b, 10.9f, 7.1f, 2.2f, 2.2f);
                    g.DrawLine(p, 12f, 10.8f, 12f, 16.6f);
                    break;

                case "warning":
                    g.DrawLines(p, new PointF[] { new PointF(12f, 3.8f), new PointF(20.8f, 19.4f), new PointF(3.2f, 19.4f), new PointF(12f, 3.8f) });
                    g.DrawLine(p, 12f, 9.4f, 12f, 13.8f);
                    g.FillEllipse(b, 10.9f, 15.8f, 2.2f, 2.2f);
                    break;

                case "lightning":
                    g.FillPolygon(b, new PointF[]
                    {
                        new PointF(13.2f, 2.2f), new PointF(5.2f, 13.6f), new PointF(10.8f, 13.6f),
                        new PointF(9.8f, 21.8f), new PointF(18.8f, 10.2f), new PointF(13.0f, 10.2f)
                    });
                    break;

                case "clock":
                    g.DrawEllipse(p, 3.6f, 3.6f, 16.8f, 16.8f);
                    g.DrawLines(p, new PointF[] { new PointF(12f, 7.4f), new PointF(12f, 12.3f), new PointF(15.6f, 14.3f) });
                    break;

                case "trash":
                    g.DrawLine(p, 4.2f, 7f, 19.8f, 7f);
                    g.DrawLines(p, new PointF[] { new PointF(9.2f, 7f), new PointF(9.2f, 5.3f), new PointF(14.8f, 5.3f), new PointF(14.8f, 7f) });
                    g.DrawLines(p, new PointF[] { new PointF(6.5f, 7f), new PointF(7.4f, 19.2f), new PointF(16.6f, 19.2f), new PointF(17.5f, 7f) });
                    g.DrawLine(p, 10.2f, 10.6f, 10.4f, 15.8f);
                    g.DrawLine(p, 13.8f, 10.6f, 13.6f, 15.8f);
                    break;

                case "refresh":
                    g.DrawArc(p, 4.0f, 4.0f, 16.0f, 16.0f, 25f, 295f);
                    g.DrawLines(p, new PointF[] { new PointF(15.0f, 3.6f), new PointF(19.2f, 6.9f), new PointF(15.5f, 10.5f) });
                    break;

                case "plus":
                    g.DrawLine(p, 12f, 5.2f, 12f, 18.8f);
                    g.DrawLine(p, 5.2f, 12f, 18.8f, 12f);
                    break;

                case "document":
                    g.DrawLines(p, new PointF[] { new PointF(6f, 3.4f), new PointF(13.4f, 3.4f), new PointF(18.4f, 8.4f), new PointF(18.4f, 20.6f), new PointF(6f, 20.6f), new PointF(6f, 3.4f) });
                    g.DrawLines(p, new PointF[] { new PointF(13.4f, 3.4f), new PointF(13.4f, 8.4f), new PointF(18.4f, 8.4f) });
                    g.DrawLine(p, 9f, 13f, 15.4f, 13f);
                    g.DrawLine(p, 9f, 16.5f, 15.4f, 16.5f);
                    break;

                case "chip":
                    using (GraphicsPath cp = RoundRectPath(6.4f, 6.4f, 11.2f, 11.2f, 2.2f))
                        g.DrawPath(p, cp);
                    g.DrawRectangle(p, 10f, 10f, 4f, 4f);
                    foreach (float v in new float[] { 9f, 15f })
                    {
                        g.DrawLine(p, v, 3.3f, v, 6.4f);
                        g.DrawLine(p, v, 17.6f, v, 20.7f);
                        g.DrawLine(p, 3.3f, v, 6.4f, v);
                        g.DrawLine(p, 17.6f, v, 20.7f, v);
                    }
                    break;

                case "user":
                    g.DrawEllipse(p, 8.3f, 4.4f, 7.4f, 7.4f);
                    using (GraphicsPath up = new GraphicsPath())
                    {
                        up.AddBezier(4.8f, 20.4f, 4.8f, 16.6f, 8.0f, 14.3f, 12f, 14.3f);
                        up.AddBezier(12f, 14.3f, 16.0f, 14.3f, 19.2f, 16.6f, 19.2f, 20.4f);
                        g.DrawPath(p, up);
                    }
                    break;

                case "browser":
                    g.DrawEllipse(p, 3.4f, 3.4f, 17.2f, 17.2f);
                    using (GraphicsPath bp = new GraphicsPath())
                    {
                        bp.AddEllipse(8.2f, 3.4f, 7.6f, 17.2f);
                        g.DrawPath(p, bp);
                    }
                    g.DrawLine(p, 3.6f, 12f, 20.4f, 12f);
                    break;

                case "thumb":
                    using (GraphicsPath tp = RoundRectPath(3.4f, 4.8f, 17.2f, 14.4f, 2.6f))
                        g.DrawPath(p, tp);
                    g.DrawEllipse(p, 7.0f, 8.0f, 2.8f, 2.8f);
                    g.DrawLines(p, new PointF[] { new PointF(5.2f, 17.2f), new PointF(9.4f, 12.8f), new PointF(12.4f, 15.8f), new PointF(14.8f, 13.4f), new PointF(18.8f, 17.2f) });
                    break;

                case "update":
                    g.DrawLine(p, 5f, 8.6f, 17.2f, 8.6f);
                    g.DrawLines(p, new PointF[] { new PointF(13.8f, 5.2f), new PointF(17.4f, 8.6f), new PointF(13.8f, 12.0f) });
                    g.DrawLine(p, 19f, 15.4f, 6.8f, 15.4f);
                    g.DrawLines(p, new PointF[] { new PointF(10.2f, 12.0f), new PointF(6.6f, 15.4f), new PointF(10.2f, 18.8f) });
                    break;

                case "search":
                    g.DrawEllipse(p, 4f, 4f, 11.6f, 11.6f);
                    g.DrawLine(p, 14.4f, 14.4f, 20f, 20f);
                    break;

                case "stop":
                    using (GraphicsPath stp = RoundRectPath(6.4f, 6.4f, 11.2f, 11.2f, 2.2f))
                        g.FillPath(b, stp);
                    break;

                case "arrow_up":
                    g.DrawLine(p, 12f, 19f, 12f, 5.2f);
                    g.DrawLines(p, new PointF[] { new PointF(6.2f, 11f), new PointF(12f, 5.2f), new PointF(17.8f, 11f) });
                    break;

                case "arrow_down":
                    g.DrawLine(p, 12f, 5f, 12f, 18.8f);
                    g.DrawLines(p, new PointF[] { new PointF(6.2f, 13f), new PointF(12f, 18.8f), new PointF(17.8f, 13f) });
                    break;

                case "folder_add":
                    g.DrawLines(p, new PointF[] { new PointF(3.4f, 7.2f), new PointF(3.4f, 5.6f), new PointF(9.2f, 5.6f), new PointF(11.2f, 7.8f), new PointF(18.4f, 7.8f), new PointF(20.6f, 7.8f), new PointF(20.6f, 19f), new PointF(3.4f, 19f), new PointF(3.4f, 7.2f) });
                    g.DrawLine(p, 12f, 11f, 12f, 16.6f);
                    g.DrawLine(p, 9.2f, 13.8f, 14.8f, 13.8f);
                    break;

                default:
                    g.DrawEllipse(p, 5f, 5f, 14f, 14f);
                    break;
            }
        }

        private static void FillSparkle(Graphics g, SolidBrush b, float cx, float cy, float r)
        {
            using (GraphicsPath p = new GraphicsPath())
            {
                float k = r * 0.18f;
                p.AddBezier(cx, cy - r, cx + k, cy - k, cx + k, cy - k, cx + r, cy);
                p.AddBezier(cx + r, cy, cx + k, cy + k, cx + k, cy + k, cx, cy + r);
                p.AddBezier(cx, cy + r, cx - k, cy + k, cx - k, cy + k, cx - r, cy);
                p.AddBezier(cx - r, cy, cx - k, cy - k, cx - k, cy - k, cx, cy - r);
                p.CloseFigure();
                g.FillPath(b, p);
            }
        }

        private static GraphicsPath RoundRectPath(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            float d = r * 2f;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>轻净标志：蓝青渐变圆角方块 + 手绘叶片与星芒。</summary>
        public static void DrawLogo(Graphics g, float x, float y, float size, float scale, Color c1, Color c2)
        {
            GraphicsState st = g.Save();
            try
            {
                g.TranslateTransform(x * scale, y * scale);
                g.ScaleTransform(size * scale / 48f, size * scale / 48f);
                using (GraphicsPath bg = RoundRectPath(0, 0, 48, 48, 14))
                using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(0, 0, 48, 48), c1, c2, 55f))
                {
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new Color[] { c1, Color.FromArgb(255, (c1.R + c2.R) / 2, (c1.G + c2.G) / 2, (c1.B + c2.B) / 2), c2 };
                    cb.Positions = new float[] { 0f, 0.55f, 1f };
                    lb.InterpolationColors = cb;
                    g.FillPath(lb, bg);
                    // 高光层：裁剪在圆角方块内部，避免溢出成灰色圆斑
                    g.SetClip(bg);
                    using (GraphicsPath gloss = new GraphicsPath())
                    {
                        gloss.AddEllipse(-8, -22, 52, 40);
                        using (SolidBrush gb = new SolidBrush(Color.FromArgb(26, 255, 255, 255)))
                            g.FillPath(gb, gloss);
                    }
                    g.ResetClip();
                }
                // 叶片
                using (GraphicsPath leaf = new GraphicsPath())
                {
                    leaf.AddBezier(13.5f, 34.5f, 12.8f, 23.5f, 20.0f, 14.2f, 35.0f, 12.8f);
                    leaf.AddBezier(35.0f, 12.8f, 34.4f, 26.8f, 26.2f, 35.0f, 15.4f, 35.0f);
                    leaf.AddBezier(15.4f, 35.0f, 14.6f, 35.0f, 13.9f, 34.9f, 13.5f, 34.5f);
                    leaf.CloseFigure();
                    using (SolidBrush wb = new SolidBrush(Color.FromArgb(246, 255, 255, 255))) g.FillPath(wb, leaf);
                }
                using (Pen vein = new Pen(Color.FromArgb(220, c1), 2.3f))
                {
                    vein.StartCap = LineCap.Round;
                    vein.EndCap = LineCap.Round;
                    using (GraphicsPath vp = new GraphicsPath())
                    {
                        vp.AddBezier(15.5f, 34.2f, 19.0f, 27.2f, 23.8f, 21.8f, 30.4f, 17.4f);
                        g.DrawPath(vein, vp);
                    }
                }
                // 星芒
                using (SolidBrush wb = new SolidBrush(Color.FromArgb(250, 255, 255, 255)))
                using (GraphicsPath sp = new GraphicsPath())
                {
                    float cx = 35.2f, cy = 33.8f, r = 4.3f, k = 0.8f;
                    sp.AddBezier(cx, cy - r, cx + k, cy - k, cx + k, cy - k, cx + r, cy);
                    sp.AddBezier(cx + r, cy, cx + k, cy + k, cx + k, cy + k, cx, cy + r);
                    sp.AddBezier(cx, cy + r, cx - k, cy + k, cx - k, cy + k, cx - r, cy);
                    sp.AddBezier(cx - r, cy, cx - k, cy - k, cx - k, cy - k, cx, cy - r);
                    sp.CloseFigure();
                    g.FillPath(wb, sp);
                }
            }
            finally { g.Restore(st); }
        }
    }
}