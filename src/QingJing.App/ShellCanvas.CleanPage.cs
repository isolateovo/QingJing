using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using QingJing.Core;

namespace QingJing.App
{
    public partial class ShellCanvas
    {
        private void DrawCleanPage(UiPainter ui)
        {
            DrawHeader(ui, "垃圾清理", "只清理确定可再生的缓存与临时文件，每一步都由你确认");
            int step = _cleanPhase == CleanPhase.Result ? 2 : (_cleanPhase == CleanPhase.Preview || _cleanPhase == CleanPhase.Cleaning ? 1 : 0);
            DrawStepIndicator(ui, step);

            float hx = ContentX, hy = 148, hw = 316, hh = _h - 24 - hy;
            float rx = ContentX + hw + 16, rw = _w - 24 - rx;
            DrawCleanHero(ui, hx, hy, hw, hh);
            DrawCleanRight(ui, rx, hy, rw, _h - 24 - hy);
        }

        // ---------------- 左侧主卡片 ----------------

        private void DrawCleanHero(UiPainter ui, float hx, float hy, float hw, float hh)
        {
            ui.Shadow(hx, hy, hw, hh, 18, 9, 22);
            ui.FillRound(hx, hy, hw, hh, 18, _pal.Card);
            // 卡片内部的柔和光晕
            GraphicsState st = ui.G.Save();
            using (System.Drawing.Drawing2D.GraphicsPath clip = ui.RoundPath(hx, hy, hw, hh, 18))
                ui.G.SetClip(clip, System.Drawing.Drawing2D.CombineMode.Intersect);
            ui.Glow(hx + hw - 20, hy + 70, 150, _pal.Glow1);
            ui.Glow(hx + 30, hy + hh - 60, 130, _pal.Glow2);
            ui.G.Restore(st);
            ui.StrokeRound(hx, hy, hw, hh, 18, _pal.CardBorder, 1f);

            DrawPill(ui, "安全扫描", "shield", _pal.AccentSoft, _pal.Accent, hx + 20, hy + 18, 28, 11.5f, true);
            float lw = ui.TextWidth("仅本地", 11, false, false);
            Icons.Draw(ui.G, "lock", hx + hw - 20 - lw - 17, hy + 25, 13, _pal.TextTertiary, _s, 1.6f);
            ui.Text("仅本地", 11, false, _pal.TextTertiary, hx + hw - 20 - lw, hy + 21, lw + 2, 20, HAlign.Left, VAlign.Middle, false, false, false);

            bool compact = hh < 580;
            bool dense = hh < 430;
            float cx = hx + hw / 2f;
            float ringR = 86;
            if (compact) ringR = Math.Max(44, Math.Min(80, (hh - 326) / 2f));
            float cy = dense ? hy + 120 : (compact ? hy + 66 + ringR : hy + 190);
            float r = dense ? 0 : ringR;
            float thickness = 12;
            float textTop = dense ? hy + 62 : (compact ? cy + ringR + 14 : cy + r + 30);
            float tx = hx + 24, tw = hw - 48;

            double frac = 0;
            Color ringColor = _pal.Accent;
            bool orbiting = false;
            string headline = "", sub = "", sub2 = "";

            if (_cleanPhase == CleanPhase.Idle)
            {
                frac = 0;
                headline = "给电脑做一次轻柔清理";
                sub = "只扫描临时文件与缓存\n不触碰文档、桌面、程序与 Git 仓库";
            }
            else if (_cleanPhase == CleanPhase.Scanning)
            {
                frac = Math.Max(0.012, Math.Min(1.0, _scanFraction));
                orbiting = true;
                headline = "正在扫描 " + _scanCatName + "…";
                sub = string.IsNullOrEmpty(_scanPath) ? "只读取文件信息，不会修改任何内容" : _scanPath;
                sub2 = "已检查 " + Fmt.Count(_scanFiles) + " 个文件 · 找到 " + Fmt.Bytes(_scanBytes);
            }
            else if (_cleanPhase == CleanPhase.Preview)
            {
                frac = _ringCur;
                int sel = SelectedCategoryCount();
                headline = sel > 0 ? "已选 " + sel + " 类 · 约 " + Fmt.Bytes(SelectedBytes()) : "尚未勾选任何项目";
                if (_scanReport != null && _scanReport.TotalCount == 0) { headline = "当前很干净"; sub = "没有找到需要清理的缓存与临时文件"; }
                else if (sel == 0) sub = "点击右侧卡片勾选要清理的内容\n也可以稍后重新扫描";
                else if (HasSelectedHighRisk()) sub = "包含高风险项，确认时需要再次勾选确认\n低风险项可放心清理";
                else sub = "默认只勾选低风险项\n中高风险项需要你手动勾选";
            }
            else if (_cleanPhase == CleanPhase.Cleaning)
            {
                frac = Math.Max(0.012, Math.Min(1.0, _cleanFraction));
                orbiting = true;
                headline = _activeDryRun ? "正在生成模拟报告…" : "正在清理 " + _cleanCatName + "…";
                sub = string.IsNullOrEmpty(_cleanPath) ? "正在逐个复核文件安全性" : _cleanPath;
                sub2 = "已处理 " + Fmt.Count(_cleanDone) + " / " + Fmt.Count(Math.Max(_cleanTotal, _cleanDone)) + " 个文件" + (_cleanBytes > 0 ? " · " + Fmt.Bytes(_cleanBytes) : "");
            }
            else if (_cleanPhase == CleanPhase.Result && _lastClean != null)
            {
                frac = 1.0;
                ringColor = _activeDryRun ? _pal.Accent : _pal.Success;
                if (_activeDryRun)
                {
                    headline = "模拟报告已生成";
                    sub = "未删除任何文件\n可释放约 " + Fmt.Bytes(_lastClean.TotalCleanedBytes) + "，共 " + Fmt.Count(_lastClean.TotalCleanedCount) + " 个文件";
                }
                else
                {
                    if (_lastClean.QuarantinedCount > 0)
                    {
                        headline = "清理完成（含可还原项）";
                        sub = "共清理 " + Fmt.Count(_lastClean.TotalCleanedCount) + " 个文件，其中 " + Fmt.Count(_lastClean.QuarantinedCount) + " 个已进隔离区\n隔离区内 7 天可一键还原；另有 " + Fmt.Count(_lastClean.TotalSkippedCount) + " 项已保护跳过";
                    }
                    else
                    {
                        headline = "清理完成，空间已释放";
                        sub = "共清理 " + _lastClean.CleanedCategoryCount + " 类 · " + Fmt.Count(_lastClean.TotalCleanedCount) + " 个文件\n已保护跳过 " + Fmt.Count(_lastClean.TotalSkippedCount) + " 项，详情见右侧结果";
                    }
                }
            }

            // 圆环（矮视口隐藏装饰性圆环，保留结论文字与按钮，避免互相重叠）
            if (!dense)
            {
            DrawRing(ui, cx, cy, r, thickness, frac, ringColor, orbiting);

            // 圆环中心内容
            if (_cleanPhase == CleanPhase.Idle)
            {
                ui.FillRound(cx - 29, cy - 42, 58, 58, 20, _pal.AccentSoft);
                Icons.Draw(ui.G, "sparkle", cx - 15, cy - 28, 30, _pal.Accent, _s, 1.9f);
                ui.Text("准备就绪", 16, true, _pal.TextPrimary, cx - 82, cy + 24, 164, 24, HAlign.Center, VAlign.Middle, false, false, false);
                ui.Text("等待扫描", 11.5f, false, _pal.TextSecondary, cx - 70, cy + 48, 140, 18, HAlign.Center, VAlign.Middle, false, false, false);
            }
            else if (_cleanPhase == CleanPhase.Scanning || _cleanPhase == CleanPhase.Cleaning)
            {
                float pct = (float)(_cleanPhase == CleanPhase.Scanning ? _scanFraction : _cleanFraction) * 100f;
                ui.Text(((int)Math.Round(Math.Max(1, Math.Min(100, pct)))).ToString(), 36, true, _pal.TextPrimary, cx - 70, cy - 36, 140, 44, HAlign.Center, VAlign.Middle, false, false, true);
                ui.Text(_cleanPhase == CleanPhase.Scanning ? "正在扫描" : (_activeDryRun ? "模拟清理中" : "安全清理中"), 12, false, _pal.TextSecondary, cx - 70, cy + 12, 140, 20, HAlign.Center, VAlign.Middle, false, false, false);
            }
            else if (_cleanPhase == CleanPhase.Preview)
            {
                string totalTxt = _scanReport != null ? Fmt.Bytes(_scanReport.TotalBytes) : "0 B";
                float fpx = totalTxt.Length >= 9 ? 25 : 30;
                ui.Text(totalTxt, fpx, true, _pal.TextPrimary, cx - 94, cy - 32, 188, 40, HAlign.Center, VAlign.Middle, false, false, true);
                ui.Text("可清理空间（共 " + (_scanReport != null ? _scanReport.CleanableCategoryCount : 0) + " 类）", 11.5f, false, _pal.TextSecondary, cx - 100, cy + 10, 200, 20, HAlign.Center, VAlign.Middle, false, false, false);
            }
            else if (_cleanPhase == CleanPhase.Result && _lastClean != null)
            {
                string big = _activeDryRun ? "未删除" : Fmt.Bytes(_lastClean.TotalCleanedBytes);
                float fpx = big.Length >= 9 ? 24 : 28;
                ui.Text(big, fpx, true, _activeDryRun ? _pal.Accent : _pal.Success, cx - 90, cy - 32, 180, 40, HAlign.Center, VAlign.Middle, false, false, true);
                ui.Text(_activeDryRun ? "模拟模式" : (_lastClean.QuarantinedCount > 0 ? "已移出原位置" : "已释放空间"), 11.5f, false, _pal.TextSecondary, cx - 80, cy + 10, 160, 20, HAlign.Center, VAlign.Middle, false, false, false);
                // 小徽章
                ui.FillCircle(cx + r * 0.74f, cy - r * 0.72f, 13, _pal.Card);
                ui.FillCircle(cx + r * 0.74f, cy - r * 0.72f, 10, ringColor);
                Icons.Draw(ui.G, _activeDryRun ? "document" : "check", cx + r * 0.74f - 6, cy - r * 0.72f - 6, 12, Color.White, _s, 2.0f);
            }
            }

            // 标题与副文本
            if (dense && _cleanPhase == CleanPhase.Preview)
            {
                string totalDense = _scanReport != null ? Fmt.Bytes(_scanReport.TotalBytes) : "0 B";
                headline = "可清理约 " + totalDense + (SelectedCategoryCount() > 0 ? " · 已选 " + SelectedCategoryCount() + " 类" : " · 尚未勾选");
            }
            else if (dense && _cleanPhase == CleanPhase.Result && _lastClean != null && !_activeDryRun)
            {
                headline = (_lastClean.QuarantinedCount > 0 ? "已移出 " : "已释放 ") + Fmt.Bytes(_lastClean.TotalCleanedBytes) + " · 清理完成";
            }
            ui.Text(headline, 16, true, _pal.TextPrimary, tx, textTop, tw, 26, HAlign.Center, VAlign.Middle, true, false, false);
            if (!string.IsNullOrEmpty(sub))
                ui.Text(sub, _cleanPhase == CleanPhase.Scanning || _cleanPhase == CleanPhase.Cleaning ? 11.5f : 12.5f, false,
                    _cleanPhase == CleanPhase.Scanning || _cleanPhase == CleanPhase.Cleaning ? _pal.TextTertiary : _pal.TextSecondary,
                    tx, textTop + 30, tw, (_cleanPhase == CleanPhase.Idle || _cleanPhase == CleanPhase.Preview || _cleanPhase == CleanPhase.Result) ? 42 : 18,
                    HAlign.Center, _cleanPhase == CleanPhase.Scanning || _cleanPhase == CleanPhase.Cleaning ? VAlign.Middle : VAlign.Top,
                    _cleanPhase == CleanPhase.Scanning || _cleanPhase == CleanPhase.Cleaning, _cleanPhase != CleanPhase.Scanning && _cleanPhase != CleanPhase.Cleaning, false);
            if (!string.IsNullOrEmpty(sub2))
                ui.Text(sub2, 11.5f, false, _pal.TextTertiary, tx, textTop + 50, tw, 18, HAlign.Center, VAlign.Middle, true, false, false);

            // 主按钮
            float py = hy + hh - 168;
            if (_cleanPhase == CleanPhase.Idle)
            {
                DrawMainButton(ui, "hero-primary", tx, py, tw, 50, "开始扫描", "search", true, true, delegate { StartScan(); });
            }
            else if (_cleanPhase == CleanPhase.Scanning)
            {
                DrawMainButton(ui, "hero-primary", tx, py, tw, 50, "停止扫描", "stop", false, true, delegate { CancelScan(); });
            }
            else if (_cleanPhase == CleanPhase.Preview)
            {
                bool can = SelectedCategoryCount() > 0;
                string label = _settings.DryRun ? "模拟清理所选" : "清理所选";
                if (can) label += " · " + Fmt.BytesShort(SelectedBytes());
                else label = "请先勾选项目";
                DrawMainButton(ui, "hero-primary", tx, py, tw, 50, label, _settings.DryRun ? "document" : "trash", true, can, delegate { OpenConfirmClean(); });
            }
            else if (_cleanPhase == CleanPhase.Cleaning)
            {
                DrawMainButton(ui, "cancel-clean", tx, py, tw, 50, _cleanCancelRequested ? "正在安全停止…" : "停止清理", "stop", false, !_cleanCancelRequested, delegate { CancelClean(); });
            }
            else if (_cleanPhase == CleanPhase.Result)
            {
                DrawMainButton(ui, "hero-primary", tx, py, tw, 50, "再次扫描", "refresh", true, true, delegate { StartScan(); });
            }

            // 次按钮
            float sy = py + 58;
            if (_cleanPhase == CleanPhase.Idle)
            {
                DrawTextButton(ui, "hero-secondary", tx + 34, sy, tw - 68, 36, "保护规则说明 ›", _pal.Accent, 12.5f, delegate { OpenModal(ModalKind.SafetyInfo); });
            }
            else if (_cleanPhase == CleanPhase.Preview)
            {
                DrawTextButton(ui, "hero-secondary", tx + 34, sy, tw - 68, 36, "重新扫描", _pal.TextSecondary, 12.5f, delegate { StartScan(); });
            }
            else if (_cleanPhase == CleanPhase.Result)
            {
                float halfW = (tw - 8) / 2f;
                DrawTextButton(ui, "hero-secondary", tx, sy, halfW, 36, "查看记录", _pal.Accent, 12.5f, delegate { SwitchPage(Page.Records); });
                DrawTextButton(ui, "result-quarantine", tx + halfW + 8, sy, halfW, 36, "隔离区/还原", _pal.Accent, 12.5f, delegate { OpenQuarantineManager(); });
            }

            // 底部安全条
            float divY = hy + hh - 58;
            float safeY = hy + hh - 42;
            ui.Line(tx, divY, tx + tw, divY, _pal.Divider, 1f);
            string[] safeIcons = new string[] { "shield", "folder", "lock" };
            string[] safeTexts = new string[] { "7天保护", "排除目录", "不删文档" };
            float colW = tw / 3f;
            for (int i = 0; i < 3; i++)
            {
                float iw = 13, gap = 4;
                float textW = ui.TextWidth(safeTexts[i], 10.5f, false, false);
                float startX = tx + colW * i + (colW - (iw + gap + textW)) / 2f;
                Icons.Draw(ui.G, safeIcons[i], startX, safeY + 3, iw, _pal.TextTertiary, _s, 1.6f);
                ui.Text(safeTexts[i], 10.5f, false, _pal.TextSecondary, startX + iw + gap, safeY, textW + 6, 20, HAlign.Left, VAlign.Middle, false, false, false);
            }
        }

        private void DrawRing(UiPainter ui, float cx, float cy, float r, float thickness, double frac, Color color, bool orbiting)
        {
            ui.Arc(cx, cy, r, 0, 360, _pal.Track, thickness);
            if (frac < 0) frac = 0;
            if (frac > 1) frac = 1;
            float sweep = (float)(frac * 360.0);
            if (sweep > 0.8f)
            {
                ui.Arc(cx, cy, r, -90, sweep, UiPainter.Alpha(color, 34), thickness + 6);
                ui.Arc(cx, cy, r, -90, sweep, color, thickness);
            }
            if (orbiting)
            {
                double rad = (-90.0 + sweep) * Math.PI / 180.0;
                float px = cx + r * (float)Math.Cos(rad);
                float py = cy + r * (float)Math.Sin(rad);
                float pulse = (float)(0.5 + 0.5 * Math.Sin((_now - new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds * 5.5));
                ui.FillCircle(px, py, 9 + pulse * 3, UiPainter.Alpha(color, 38));
                ui.FillCircle(px, py, 5.5f, color);
                ui.FillCircle(px, py, 2.2f, Color.White);
            }
        }

        private void DrawMainButton(UiPainter ui, string id, float x, float y, float w, float h, string label, string icon,
            bool primary, bool enabled, Action onClick)
        {
            bool hover = enabled && _hoverId == id;
            Color textColor;
            float rad = primary ? h / 2f : 12f;
            if (!enabled)
            {
                ui.FillRound(x, y, w, h, rad, _pal.TrackSoft);
                ui.StrokeRound(x, y, w, h, rad, _pal.Divider, 1f);
                textColor = _pal.TextTertiary;
            }
            else if (primary)
            {
                if (!(_pressedId == id)) ui.Shadow(x, y, w, h, rad, 5, 26);
                Color c1 = hover ? _pal.AccentHover : _pal.Accent;
                Color c2 = UiPainter.Blend(c1, Color.White, _pal.IsDark ? 0.08f : 0.18f);
                ui.GradRound(x, y, w, h, rad, c1, c2, 90f);
                textColor = _pal.TextOnAccent;
            }
            else
            {
                ui.FillRound(x, y, w, h, rad, hover ? _pal.TrackSoft : _pal.CardAlt);
                ui.StrokeRound(x, y, w, h, rad, hover ? _pal.CardBorderHover : _pal.CardBorder, 1f);
                textColor = _pal.TextPrimary;
            }

            float px = 14.5f;
            float tw = ui.TextWidth(label, px, true, false);
            float iw = string.IsNullOrEmpty(icon) ? 0 : 16;
            float gap = string.IsNullOrEmpty(icon) ? 0 : 8;
            float total = tw + iw + gap;
            float sx = x + (w - total) / 2f;
            if (!string.IsNullOrEmpty(icon))
            {
                Color ic = !enabled ? _pal.TextTertiary : (primary ? _pal.TextOnAccent : _pal.TextPrimary);
                Icons.Draw(ui.G, icon, sx, y + (h - iw) / 2f, iw, ic, _s, primary ? 1.9f : 1.7f);
            }
            ui.Text(label, px, true, textColor, sx + iw + gap, y, tw + 6, h, HAlign.Left, VAlign.Middle, false, false, false);
            if (enabled && onClick != null) AddHit(id, x, y, w, h, onClick);
        }

        private void DrawTextButton(UiPainter ui, string id, float x, float y, float w, float h, string label, Color color, float px, Action onClick)
        {
            bool enabled = onClick != null;
            bool hover = enabled && _hoverId == id;
            if (hover) ui.FillRound(x, y, w, h, 10, _pal.TrackSoft);
            ui.Text(label, px, false, enabled ? color : _pal.TextTertiary, x, y, w, h, HAlign.Center, VAlign.Middle, true, false, false);
            if (enabled) AddHit(id, x, y, w, h, onClick);
        }

        private float DrawRiskChip(UiPainter ui, RiskLevel risk, float x, float y, float h)
        {
            string text = RiskText.Short(risk);
            Color bg, fg;
            if (risk == RiskLevel.Low) { bg = _pal.SuccessSoft; fg = _pal.Success; }
            else if (risk == RiskLevel.Medium) { bg = _pal.WarningSoft; fg = _pal.Warning; }
            else { bg = _pal.DangerSoft; fg = _pal.Danger; }
            float tw = ui.TextWidth(text, 11, true, false);
            float w = tw + 18;
            ui.FillRound(x, y, w, h, h / 2f, bg);
            ui.Text(text, 11, true, fg, x, y, w, h, HAlign.Center, VAlign.Middle, false, false, false);
            return w;
        }

        private void DrawCheckBox(UiPainter ui, float x, float y, float size, bool check, bool enabled)
        {
            if (check)
            {
                ui.FillRound(x, y, size, size, 6, enabled ? _pal.Accent : UiPainter.Alpha(_pal.Accent, _pal.IsDark ? 130 : 150));
                Icons.Draw(ui.G, "check", x + 3.5f, y + 3.5f, size - 7, Color.White, _s, 2.1f);
            }
            else
            {
                ui.FillRound(x, y, size, size, 6, _pal.Card);
                ui.StrokeRound(x + 0.75f, y + 0.75f, size - 1.5f, size - 1.5f, 6, enabled ? _pal.CardBorderHover : _pal.Divider, 1.6f);
            }
        }

        // ---------------- 右侧区域 ----------------

        private void DrawCleanRight(UiPainter ui, float rx, float top, float rw, float height)
        {
            if (_cleanPhase == CleanPhase.Result && _lastClean != null)
            {
                DrawCleanResultRight(ui, rx, top, rw, height);
                return;
            }
            float bottom = top + height;
            float footerY = bottom - 58;
            float cardsTop = top + 38;
            float cardsBottom = footerY - 10;
            float viewH = Math.Max(80, cardsBottom - cardsTop);

            // 顶部小标题行
            string leftText = "扫描范围";
            if (_cleanPhase == CleanPhase.Scanning) leftText = "正在扫描";
            else if (_cleanPhase == CleanPhase.Preview) leftText = "可清理项目";
            else if (_cleanPhase == CleanPhase.Cleaning) leftText = "正在清理";
            float lx = rx + 2;
            ui.Text(leftText, 14.5f, true, _pal.TextPrimary, lx, top, 110, 28, HAlign.Left, VAlign.Middle, false, false, false);
            float ltw = ui.TextWidth(leftText, 14.5f, true, false);

            if (_cleanPhase == CleanPhase.Idle)
            {
                DrawPill(ui, "7 类", null, _pal.TrackSoft, _pal.TextSecondary, lx + ltw + 14, top + 3, 22, 11, true);
                ui.Text("只读扫描 · 不会改动任何文件", 12, false, _pal.TextTertiary, rx + rw - 250, top, 250, 28, HAlign.Right, VAlign.Middle, false, false, false);
            }
            else if (_cleanPhase == CleanPhase.Scanning)
            {
                DrawPill(ui, _scanCatName, null, _pal.AccentSoft, _pal.Accent, lx + ltw + 14, top + 3, 22, 11, true);
                ui.Text("可随时停止，不会留下任何改动", 12, false, _pal.TextTertiary, rx + rw - 250, top, 250, 28, HAlign.Right, VAlign.Middle, false, false, false);
            }
            else if (_cleanPhase == CleanPhase.Preview && _scanReport != null)
            {
                int n = 0;
                foreach (CategoryScanResult c in _scanReport.Categories) if (c.HasCleanable) n++;
                DrawPill(ui, n + " 类有内容", null, _pal.TrackSoft, _pal.TextSecondary, lx + ltw + 14, top + 3, 22, 11, true);
                bool hover = _hoverId == "clean-reset";
                ui.Text("恢复默认选择", 12.5f, hover, _pal.Accent, rx + rw - 96, top, 96, 28, HAlign.Right, VAlign.Middle, false, false, false);
                AddHit("clean-reset", rx + rw - 104, top, 104, 28, delegate { ResetDefaultSelection(); });
            }
            else if (_cleanPhase == CleanPhase.Cleaning)
            {
                ui.Text(_activeDryRun ? "模拟模式 · 不会删除文件" : "逐个文件复核，被占用会自动跳过", 12, false, _pal.TextTertiary, rx + rw - 280, top, 280, 28, HAlign.Right, VAlign.Middle, false, false, false);
            }

            // 卡片列表（可滚动；窄宽度时自动切换单列，避免标题与风险标签挤压溢出）
            bool singleCol = rw < 520;
            int perRow = singleCol ? 1 : 2;
            int rows = (AllDefinitions.Count + perRow - 1) / perRow;
            float cardW = singleCol ? rw : (rw - 12) / 2f;
            float cardH = 116, gapY = singleCol ? 8 : 10, gapX = 12;
            float contentH = rows * cardH + Math.Max(0, rows - 1) * gapY;
            _cleanScrollMax = Math.Max(0, contentH - viewH);
            _cleanScroll = Clamp(_cleanScroll, 0, _cleanScrollMax);
            float scroll = (float)_cleanScroll;

            GraphicsState clipState = ui.G.Save();
            ui.G.SetClip(ui.Ri(rx, cardsTop, rw, viewH));
            RectangleF? oldCardsHitClip = PushHitClip(rx, cardsTop, rw, viewH);
            for (int i = 0; i < AllDefinitions.Count; i++)
            {
                int row = singleCol ? i : i / 2, col = singleCol ? 0 : i % 2;
                float x = rx + col * (cardW + gapX);
                float y = cardsTop + row * (cardH + gapY) - scroll;
                if (y + cardH < cardsTop - 2 || y > cardsTop + viewH + 2) continue;
                DrawCategoryCard(ui, AllDefinitions[i], i, x, y, cardW, cardH);
            }
            PopHitClip(oldCardsHitClip);
            ui.G.Restore(clipState);

            if (_cleanScrollMax > 0.5)
            {
                float trackX = rx + rw - 3;
                ui.FillRound(trackX, cardsTop + 4, 3, viewH - 8, 1.5f, _pal.Track);
                float thumbH = Math.Max(28, (float)(viewH * viewH / contentH));
                float thumbY = cardsTop + 4 + (float)(_cleanScroll / _cleanScrollMax) * (viewH - 8 - thumbH);
                ui.FillRound(trackX, thumbY, 3, thumbH, 1.5f, _pal.TextTertiary);
            }

            DrawCleanFooter(ui, rx, footerY, rw);
        }

        private string ScopeText(CategoryScanResult res)
        {
            if (res == null) return "";
            if (res.Targets.Count == 0) return res.IsRecycleBin ? "系统回收站（所有本地磁盘）" : "没有找到对应的目录";
            string first = res.Targets[0].Label;
            if (res.Targets.Count > 1) return first + " 等 " + res.Targets.Count + " 处";
            return first;
        }

        private void DrawCategoryCard(UiPainter ui, CategoryDefinition def, int index, float x, float y, float w, float h)
        {
            bool scanning = _cleanPhase == CleanPhase.Scanning;
            bool preview = _cleanPhase == CleanPhase.Preview;
            bool cleaning = _cleanPhase == CleanPhase.Cleaning;

            CategoryScanResult res = preview || cleaning ? FindScan(def.Kind) : null;
            LiveScanInfo live = null;
            if (scanning) _liveScan.TryGetValue(def.Kind, out live);
            CategoryScanResult liveRes = live != null ? live.Completed : null;

            bool dataReady = preview || cleaning || (scanning && liveRes != null);
            CategoryScanResult data = preview || cleaning ? res : liveRes;
            bool hasData = dataReady && data != null && data.HasCleanable && data.TotalCount > 0;
            bool selected = (preview || cleaning) && hasData && _selected.Contains(def.Kind);
            string cardId = "cat-card-" + def.Kind;
            string detailId = "cat-detail-" + def.Kind;
            bool hover = preview && hasData && _hoverId == cardId;
            bool isEmpty = dataReady && data != null && !hasData;

            Color bg = _pal.Card;
            Color border = _pal.CardBorder;
            if (isEmpty) { bg = _pal.CardAlt; border = _pal.CardBorder; }
            if (selected) { bg = UiPainter.Blend(_pal.Card, _pal.AccentSoft, _pal.IsDark ? 0.55f : 0.55f); border = _pal.Accent; }
            else if (hover) { bg = _pal.CardHover; border = _pal.CardBorderHover; }

            if (selected || hover) ui.Shadow(x, y, w, h, 16, 4, 16);
            ui.FillRound(x, y, w, h, 16, bg);
            ui.StrokeRound(x, y, w, h, 16, border, selected ? 1.6f : 1f);

            // 图标块
            ui.FillRound(x + 16, y + 15, 44, 44, 13, _pal.TileBgFor(index));
            Icons.Draw(ui.G, def.IconKey, x + 26, y + 25, 24, _pal.TileFgFor(index), _s, 1.9f);

            float tx = x + 72;
            float titleW = ui.TextWidth(def.Name, 14.5f, true, false);
            Color titleColor = (isEmpty || scanning && live == null) ? _pal.TextSecondary : _pal.TextPrimary;
            ui.Text(def.Name, 14.5f, true, titleColor, tx, y + 10, Math.Min(titleW + 4, w - 150), 22, HAlign.Left, VAlign.Middle, false, false, false);
            float chipW = DrawRiskChip(ui, def.Risk, tx + titleW + 12, y + 11, 20);

            // 大小与数量
            float sizeY = y + 33;
            if (preview || cleaning)
            {
                if (data == null) { ui.Text("暂时无法读取", 14, false, _pal.Warning, tx, sizeY + 2, w - 88, 26, HAlign.Left, VAlign.Middle, true, false, false); }
                else if (data.HasCleanable && data.TotalCount > 0)
                {
                    string sizeStr = Fmt.Bytes(data.TotalBytes);
                    ui.Text(sizeStr, 20, true, _pal.TextPrimary, tx, sizeY, 150, 28, HAlign.Left, VAlign.Middle, false, false, true);
                    float sw = ui.TextWidth(sizeStr, 20, true, true);
                    ui.Text(Fmt.Count(data.TotalCount) + " 个文件", 11.5f, false, _pal.TextSecondary, tx + sw + 8, sizeY + 4, w - 72 - sw - 54, 20, HAlign.Left, VAlign.Middle, true, false, false);
                }
                else
                {
                    string emptyStr = data.Error != null && def.IsRecycleBin ? "暂时无法读取" : "无需清理";
                    ui.Text(emptyStr, 14.5f, true, data.Error != null && def.IsRecycleBin ? _pal.Warning : _pal.TextSecondary, tx, sizeY + 2, 160, 24, HAlign.Left, VAlign.Middle, false, false, false);
                    if (data.Error != null && def.IsRecycleBin)
                        ui.Text(Fmt.Elide(data.Error, 20), 11, false, _pal.TextTertiary, tx + 92, sizeY + 5, w - 72 - 98, 20, HAlign.Left, VAlign.Middle, true, false, false);
                }
            }
            else if (scanning)
            {
                if (liveRes != null)
                {
                    if (liveRes.HasCleanable && liveRes.TotalCount > 0)
                    {
                        string s = Fmt.Bytes(liveRes.TotalBytes);
                        ui.Text(s, 20, true, _pal.TextPrimary, tx, sizeY, 150, 28, HAlign.Left, VAlign.Middle, false, false, true);
                        float sw = ui.TextWidth(s, 20, true, true);
                        ui.Text(Fmt.Count(liveRes.TotalCount) + " 个文件", 11.5f, false, _pal.TextSecondary, tx + sw + 8, sizeY + 4, w - 72 - sw - 26, 20, HAlign.Left, VAlign.Middle, true, false, false);
                    }
                    else
                    {
                        ui.Text("无需清理", 14.5f, true, _pal.TextSecondary, tx, sizeY + 2, 160, 24, HAlign.Left, VAlign.Middle, false, false, false);
                    }
                }
                else if (live != null)
                {
                    string s = Fmt.Bytes(live.BytesFound);
                    ui.Text(s, 20, true, _pal.TextPrimary, tx, sizeY, 150, 28, HAlign.Left, VAlign.Middle, false, false, true);
                    float sw = ui.TextWidth(s, 20, true, true);
                    ui.Text(Fmt.Count(live.FilesFound) + " 个文件", 11.5f, false, _pal.TextSecondary, tx + sw + 8, sizeY + 4, w - 72 - sw - 26, 20, HAlign.Left, VAlign.Middle, true, false, false);
                }
                else
                {
                    ui.Text("等待扫描", 14, false, _pal.TextTertiary, tx, sizeY + 2, 160, 24, HAlign.Left, VAlign.Middle, false, false, false);
                    if (string.Equals(_scanCatName, def.Name, StringComparison.Ordinal))
                        ui.Text("正在开始…", 11.5f, false, _pal.Accent, tx + 74, sizeY + 4, 120, 20, HAlign.Left, VAlign.Middle, true, false, false);
                }
            }
            else
            {
                ui.Text("待扫描", 14, false, _pal.TextTertiary, tx, sizeY + 2, 160, 24, HAlign.Left, VAlign.Middle, false, false, false);
            }

            // 路径范围
            string scope;
            if (preview || cleaning) scope = ScopeText(data);
            else if (scanning)
            {
                if (liveRes != null) scope = ScopeText(liveRes);
                else if (live != null && !string.IsNullOrEmpty(_scanPath)) scope = "正在检查：" + _scanPath;
                else scope = string.Equals(_scanCatName, def.Name, StringComparison.Ordinal) ? "正在定位允许扫描的目录…" : "等待扫描…";
            }
            else scope = "扫描后显示路径和占用大小";

            Icons.Draw(ui.G, "folder", tx, y + 66, 12.5f, _pal.TextTertiary, _s, 1.5f);
            ui.Text(scope, 11.5f, false, _pal.TextTertiary, tx + 17, y + 62, w - 72 - 17 - 14, 20, HAlign.Left, VAlign.Middle, true, false, false);

            // 底行：风险标签 + 跳过信息 + 详情
            float bottomY = y + 86;
            float infoX = tx;
            float infoW = preview ? (w - 72 - 58) : (w - 72 - 12);
            string skipText = "";
            Color skipColor = _pal.TextTertiary;
            if (preview && data != null)
            {
                if (data.TotalSkipped > 0) skipText = "已保护跳过 " + Fmt.Count(data.TotalSkipped) + " 项";
                else if (data.HasCleanable) skipText = "保护规则已生效";
                else if (data.Error != null && def.IsRecycleBin) skipText = "点击详情查看原因";
                else skipText = "没有需要清理的内容";
            }
            else if (cleaning && data != null)
            {
                skipText = selected ? "正在复核并清理…" : "本次未选择 · 不会改动";
                if (selected && data.TotalSkipped > 0) skipText = "正在清理 · 已保护跳过 " + Fmt.Count(data.TotalSkipped) + " 项";
            }
            else if (scanning)
            {
                if (liveRes != null) skipText = liveRes.TotalSkipped > 0 ? "已保护跳过 " + Fmt.Count(liveRes.TotalSkipped) + " 项" : (liveRes.HasCleanable ? "检查完成" : "没有可清理内容");
                else if (live != null) { skipText = "正在检查…"; skipColor = _pal.Accent; }
                else if (string.Equals(_scanCatName, def.Name, StringComparison.Ordinal)) { skipText = "正在检查…"; skipColor = _pal.Accent; }
                else skipText = "只读检查 · 不会改动文件";
            }
            else skipText = def.Risk == RiskLevel.Low ? "只清理可再生缓存，不动个人文件" : "需手动勾选并确认后才会处理";
            if (!string.IsNullOrEmpty(skipText))
                ui.Text(skipText, 11, false, skipColor, infoX, bottomY, Math.Max(20, infoW), 20, HAlign.Left, VAlign.Middle, true, false, false);

            if (preview && data != null)
            {
                bool dh = _hoverId == detailId;
                ui.Text("详情", 11.5f, true, dh ? _pal.AccentHover : _pal.Accent, x + w - 58, bottomY, 40, 20, HAlign.Right, VAlign.Middle, false, false, false);
            }

            // 复选框
            if ((preview || cleaning) && data != null && data.HasCleanable && data.TotalCount > 0)
            {
                DrawCheckBox(ui, x + w - 34, y + 15, 20, selected, preview);
            }
            else if (preview && data != null && !data.HasCleanable)
            {
                ui.FillRound(x + w - 34, y + 15, 20, 20, 6, _pal.TrackSoft);
                Icons.Draw(ui.G, "check", x + w - 30, y + 19, 12, _pal.TextDisabled, _s, 1.8f);
            }

            // 命中区域：先整卡，再“详情”
            if (preview)
            {
                if (hasData) AddHit(cardId, x, y, w, h, delegate { ToggleCategory(def.Kind); }, true, true);
                if (data != null)
                {
                    CategoryScanResult captured = data;
                    AddHit(detailId, x + w - 66, y + 80, 54, 30, delegate
                    {
                        _detailCat = captured;
                        OpenModal(ModalKind.CategoryDetail);
                    }, true, true);
                }
            }
        }

        private void DrawCleanFooter(UiPainter ui, float rx, float footerY, float rw)
        {
            float fh = 58;
            ui.FillRound(rx, footerY, rw, fh, 16, _pal.Card);
            ui.StrokeRound(rx, footerY, rw, fh, 16, _pal.CardBorder, 1f);

            if (_cleanPhase == CleanPhase.Result && _lastClean != null)
            {
                Icons.Draw(ui.G, "shield", rx + 18, footerY + 21, 16, _lastClean.AuditIncomplete ? _pal.Warning : _pal.Success, _s, 1.8f);
                string left;
                if (_lastClean.AuditIncomplete)
                    left = "审计日志写入中途失败：已停止后续清理，本次审计记录不完整";
                else
                    left = _activeDryRun ? "模拟报告已写入本地记录与审计日志" : "本次操作已写入本地记录与逐文件审计日志";
                ui.Text(left, 12.5f, false, _lastClean.AuditIncomplete ? _pal.Warning : _pal.TextSecondary, rx + 42, footerY, rw - 170, fh, HAlign.Left, VAlign.Middle, true, false, false);
                bool hover = _hoverId == "footer-records";
                ui.Text("查看记录 ›", 12.5f, true, hover ? _pal.AccentHover : _pal.Accent, rx + rw - 114, footerY, 96, fh, HAlign.Right, VAlign.Middle, false, false, false);
                AddHit("footer-records", rx + rw - 122, footerY, 122, fh, delegate { SwitchPage(Page.Records); });
                return;
            }

            // 左侧：试运行开关（窄宽度只显示短标签，避免与右侧汇总重叠）
            bool narrowFoot = rw < 470;
            bool enabled = _cleanPhase == CleanPhase.Idle || _cleanPhase == CleanPhase.Preview;
            DrawSwitch(ui, rx + 18, footerY + 19, 36, 20, _settings.DryRun, enabled);
            ui.Text(narrowFoot ? "试运行" : "试运行（只报告，不删除）", 12.5f, false, enabled ? _pal.TextPrimary : _pal.TextSecondary, rx + 62, footerY, narrowFoot ? 70 : 210, fh, HAlign.Left, VAlign.Middle, false, false, false);
            if (enabled) AddHit("footer-dryrun", rx + 14, footerY, narrowFoot ? 116 : 238, fh, delegate { ToggleDryRunSetting(); });

            if (_cleanPhase == CleanPhase.Idle)
            {
                if (!narrowFoot) ui.Text("扫描只读取文件信息，不会修改任何内容", 11.5f, false, _pal.TextTertiary, rx + rw - 292, footerY, 276, fh, HAlign.Right, VAlign.Middle, true, false, false);
            }
            else if (_cleanPhase == CleanPhase.Scanning)
            {
                if (!narrowFoot) ui.Text("扫描只读取文件信息，不会修改任何内容", 11.5f, false, _pal.TextTertiary, rx + rw - 292, footerY, 276, fh, HAlign.Right, VAlign.Middle, true, false, false);
            }
            else if (_cleanPhase == CleanPhase.Cleaning)
            {
                string t = _activeDryRun ? "正在模拟，不会删除任何文件" : "被占用的文件会自动跳过，不会强制删除";
                if (!narrowFoot) ui.Text(t, 11.5f, false, _pal.TextTertiary, rx + rw - 312, footerY, 296, fh, HAlign.Right, VAlign.Middle, true, false, false);
            }
            else if (_cleanPhase == CleanPhase.Preview && _scanReport != null)
            {
                string prefix = "已选 " + SelectedCategoryCount() + " 类 · 约 ";
                string amount = Fmt.Bytes(SelectedBytes());
                float aw = ui.TextWidth(amount, 13, true, false);
                float pw = ui.TextWidth(prefix, 12.5f, false, false);
                float total = pw + aw;
                float startX = rx + rw - 18 - total;
                if (HasSelectedHighRisk() && !narrowFoot)
                {
                    string warn = "含高风险项 · ";
                    float ww = ui.TextWidth(warn, 12, true, false);
                    startX -= (ww + 4);
                    ui.Text(warn, 12, true, _pal.DangerText, startX, footerY, ww + 4, fh, HAlign.Left, VAlign.Middle, false, false, false);
                }
                ui.Text(prefix, 12.5f, false, _pal.TextSecondary, startX, footerY, pw + 4, fh, HAlign.Left, VAlign.Middle, false, false, false);
                ui.Text(amount, 13, true, _pal.Accent, startX + pw + 2, footerY, aw + 6, fh, HAlign.Left, VAlign.Middle, false, false, false);
            }
        }

        private void DrawSwitch(UiPainter ui, float x, float y, float w, float h, bool on, bool enabled)
        {
            Color track = on ? (enabled ? _pal.Accent : UiPainter.Alpha(_pal.Accent, 130)) : (enabled ? _pal.SwitchOff : UiPainter.Alpha(_pal.SwitchOff, 120));
            ui.FillRound(x, y, w, h, h / 2f, track);
            float ks = h - 4;
            float kx = on ? x + w - ks - 2 : x + 2;
            ui.FillCircle(kx + ks / 2f, y + h / 2f, ks / 2f, Color.White);
        }

        // ---------------- 结果页右侧 ----------------

        private void DrawCleanResultRight(UiPainter ui, float rx, float top, float rw, float height)
        {
            if (_lastClean == null) return;
            CleanReport r = _lastClean;
            bool dry = r.DryRun;
            float bottom = top + height;
            float footerY = bottom - 58;

            // 三张摘要卡片
            float gap = 12;
            float sw = (rw - gap * 2) / 3f;
            float sh = 104;
            DrawResultStat(ui, rx, top, sw, sh, dry ? "将清理文件" : "已清理文件", Fmt.Count(r.TotalCleanedCount), "个", "共 " + r.CleanedCategoryCount + " 类项目", _pal.Accent, _pal.AccentSoft, "sparkle");
            DrawResultStat(ui, rx + sw + gap, top, sw, sh, dry ? "模拟可释放" : (r.QuarantinedCount > 0 ? "移出原位置" : "释放空间"), Fmt.Bytes(r.TotalCleanedBytes), "",
                dry ? "模拟模式 · 未实际删除" : (r.QuarantinedCount > 0 ? "隔离副本暂存 · 7天可还原" : "已真实释放 · 记录可查"), _pal.Success, _pal.SuccessSoft, dry ? "document" : "arrow_up");
            string topReason = "";
            if (r.SkippedReasons.Count > 0)
            {
                KeyValuePair<string, int> kv = r.SkippedReasons.OrderByDescending(x => x.Value).First();
                topReason = kv.Key + " " + Fmt.Count(kv.Value) + " 项";
            }
            else topReason = "没有跳过任何项目";
            DrawResultStat(ui, rx + (sw + gap) * 2, top, sw, sh, "安全跳过", Fmt.Count(r.TotalSkippedCount), "项", topReason, _pal.Warning, _pal.WarningSoft, "shield");

            // 分类结果
            float headerY = top + 118;
            ui.Text("分类结果", 14.5f, true, _pal.TextPrimary, rx + 2, headerY, 120, 24, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text(dry ? "模拟结果 · 没有删除任何文件" : "跳过项保持原样 · 未做任何改动", 11.5f, false, _pal.TextTertiary, rx + rw - 280, headerY, 278, 24, HAlign.Right, VAlign.Middle, true, false, false);

            float rowsTop = headerY + 30;
            float tipH = 30;
            float rowsAvail = footerY - 10 - rowsTop - (tipH + 8);
            int n = r.Categories.Count;
            float rowGap = 5;
            float desiredH = n > 0 ? (rowsAvail - rowGap * (n - 1)) / n : 40;
            // 矮视口下 7 个分类放不进右侧区域时启用独立滚动，避免行与底部按钮/窗口边缘重叠
            bool scrollMode = n > 0 && desiredH < 33;
            float rowH = scrollMode ? 38 : Math.Min(44, desiredH);
            float viewH = scrollMode ? Math.Max(40, footerY - 10 - rowsTop) : rowsAvail;
            float contentH = n > 0 ? n * rowH + (n - 1) * rowGap : 0;
            _cleanScrollMax = scrollMode ? Math.Max(0, contentH - viewH) : 0;
            _cleanScroll = Clamp(_cleanScroll, 0, _cleanScrollMax);
            float rowScroll = (float)_cleanScroll;
            if (n > 0)
            {
                GraphicsState rowState = ui.G.Save();
                ui.G.SetClip(ui.Ri(rx, rowsTop, rw - (scrollMode ? 8 : 0), viewH));
                float y = rowsTop - rowScroll;
                for (int i = 0; i < n; i++)
                {
                    CategoryCleanResult c = r.Categories[i];
                    DrawResultRow(ui, c, i, rx, y, rw - (scrollMode ? 10 : 0), rowH, dry);
                    y += rowH + rowGap;
                }
                ui.G.Restore(rowState);
                if (scrollMode && _cleanScrollMax > 0.5)
                {
                    float trackX = rx + rw - 3;
                    ui.FillRound(trackX, rowsTop + 2, 3, viewH - 4, 1.5f, _pal.Track);
                    float thumbH = Math.Max(24, viewH * viewH / contentH);
                    float thumbY = rowsTop + 2 + (float)(_cleanScroll / _cleanScrollMax) * Math.Max(0, viewH - 4 - thumbH);
                    ui.FillRound(trackX, thumbY, 3, thumbH, 1.5f, _pal.TextTertiary);
                }
            }

            // 底部提示条（滚动模式下由底部栏承担审计说明，避免挤占列表空间）
            if (!scrollMode)
            {
                float tipY = rowsTop + contentH + (n > 0 ? rowGap : 0) + 4;
                if (tipY + tipH <= footerY - 2)
                {
                    ui.FillRound(rx, tipY, rw, tipH, 10, _pal.TrackSoft);
                    Icons.Draw(ui.G, "info", rx + 11, tipY + 8, 14, _pal.TextTertiary, _s, 1.6f);
                    ui.Text("完整逐文件审计保存在数据目录的 audit.log，可随时查看。", 11.5f, false, _pal.TextSecondary, rx + 31, tipY, rw - 44, tipH, HAlign.Left, VAlign.Middle, true, false, false);
                }
            }

            DrawCleanFooter(ui, rx, footerY, rw);
        }

        private void DrawResultStat(UiPainter ui, float x, float y, float w, float h, string label, string value, string unit, string sub, Color accent, Color soft, string icon)
        {
            ui.FillRound(x, y, w, h, 18, _pal.Card);
            ui.StrokeRound(x, y, w, h, 18, _pal.CardBorder, 1f);
            // 窄视口隐藏图标块，把宽度让给标题与数值，避免“已清理文件/释放空间”被硬裁
            bool narrowStat = w < 150;
            if (!narrowStat)
            {
                ui.FillRound(x + w - 42, y + 14, 28, 28, 9, soft);
                Icons.Draw(ui.G, icon, x + w - 36, y + 20, 16, accent, _s, 1.8f);
            }
            ui.Text(label, 12, false, _pal.TextSecondary, x + 16, y + 12, narrowStat ? w - 28 : w - 62, 20, HAlign.Left, VAlign.Middle, false, false, false);
            float vpx = narrowStat ? (value.Length >= 6 ? 18 : 21) : 24;
            ui.Text(value, vpx, true, _pal.TextPrimary, x + 16, y + 34, w - (narrowStat ? 28 : 30), 34, HAlign.Left, VAlign.Middle, true, false, true);
            if (!string.IsNullOrEmpty(unit))
            {
                float vw = ui.TextWidth(value, vpx, true, true);
                ui.Text(unit, 12.5f, false, _pal.TextSecondary, x + 16 + vw + 5, y + 42, 40, 22, HAlign.Left, VAlign.Middle, false, false, false);
            }
            ui.Text(sub, 11.5f, false, _pal.TextTertiary, x + 16, y + 74, w - 28, 18, HAlign.Left, VAlign.Middle, true, false, false);
        }

        private void DrawResultRow(UiPainter ui, CategoryCleanResult c, int index, float x, float y, float w, float h, bool dry)
        {
            bool selected = c.Selected;
            bool cleaned = c.CleanedCount > 0;
            bool noContent = c.Definition.IsRecycleBin ? false : false;
            Color bg = selected ? _pal.Card : UiPainter.Blend(_pal.Card, _pal.CardAlt, 0.55f);
            Color border = _pal.CardBorder;
            ui.FillRound(x, y, w, h, 12, bg);
            ui.StrokeRound(x, y, w, h, 12, border, 1f);

            float tile = 28;
            ui.FillRound(x + 10, y + (h - tile) / 2f, tile, tile, 9, _pal.TileBgFor(index));
            Icons.Draw(ui.G, c.Definition.IconKey, x + 16, y + (h - 16) / 2f, 16, _pal.TileFgFor(index), _s, 1.7f);
            ui.Text(c.Definition.Name, 13, true, selected ? _pal.TextPrimary : _pal.TextSecondary, x + 48, y, 112, h, HAlign.Left, VAlign.Middle, true, false, false);

            string mid = "";
            Color midColor = _pal.TextSecondary;
            string rightText = "—";
            Color rightColor = _pal.TextTertiary;
            if (!selected)
            {
                mid = c.SkippedCount > 0 || cleaned ? "未选择 · 未改动" : "未选择 · 未改动";
                midColor = _pal.TextTertiary;
            }
            else if (cleaned)
            {
                mid = (dry ? "将清理 " : (c.QuarantinedCount > 0 ? "已隔离 " : "已清理 ")) + Fmt.Count(c.CleanedCount) + " 个";
                if (c.SkippedCount > 0) mid += " · 跳过 " + Fmt.Count(c.SkippedCount) + " 项";
                rightText = Fmt.Bytes(c.CleanedBytes);
                rightColor = dry ? _pal.Accent : _pal.Success;
            }
            else if (!string.IsNullOrEmpty(c.Error))
            {
                mid = c.Error;
                midColor = _pal.Warning;
                rightText = c.SkippedCount > 0 ? "跳过 " + Fmt.Count(c.SkippedCount) + " 项" : "未执行";
                rightColor = _pal.Warning;
            }
            else if (c.SkippedCount > 0)
            {
                mid = "已跳过 " + Fmt.Count(c.SkippedCount) + " 项";
                string reason = c.SkippedReasons.Count > 0 ? c.SkippedReasons.OrderByDescending(k => k.Value).First().Key : "";
                if (!string.IsNullOrEmpty(reason)) mid += "：" + reason;
                rightText = "跳过";
            }
            else
            {
                mid = "没有需要清理的内容";
                midColor = _pal.TextTertiary;
            }

            float rightW = 96;
            ui.Text(mid, 11.5f, false, midColor, x + 162, y, w - 162 - rightW - 8, h, HAlign.Left, VAlign.Middle, true, false, false);
            ui.Text(rightText, 12.5f, true, rightColor, x + w - rightW - 12, y, rightW, h, HAlign.Right, VAlign.Middle, true, false, false);
        }
    }
}