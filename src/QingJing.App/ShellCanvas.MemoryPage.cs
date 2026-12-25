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
        private void DrawMemoryPage(UiPainter ui)
        {
            DrawHeader(ui, "内存释放", "安全回收可释放的内存，不结束进程，不改虚拟内存");

            bool admin = MemoryReleaser.IsElevated();
            string chipText = admin ? "管理员深度模式" : "普通模式 · 安全释放";
            float cw = PillWidth(ui, chipText, "shield", 28, 11.5f, true);
            DrawPill(ui, chipText, "shield", admin ? _pal.AccentSoft : _pal.TrackSoft, admin ? _pal.Accent : _pal.TextSecondary,
                _w - 28 - cw, 66, 28, 11.5f, true);

            float hx = ContentX, hy = 148, hw = 316, hh = _h - 24 - hy;
            float rx = ContentX + hw + 16, rw = _w - 24 - rx;
            DrawMemoryHero(ui, hx, hy, hw, hh);
            // 右栏内容不足时允许滚动，保证“上次记录”不被压扁
            float span = Math.Max(hh, 584);
            _memScrollMax = Math.Max(0, span - hh);
            _memScroll = Clamp(_memScroll, 0, _memScrollMax);
            GraphicsState st = ui.G.Save();
            ui.G.SetClip(ui.Ri(rx, hy, rw, hh));
            RectangleF? oldHitClip = PushHitClip(rx, hy, rw, hh);
            DrawMemoryRight(ui, rx, hy - (float)_memScroll, rw, span);
            PopHitClip(oldHitClip);
            ui.G.Restore(st);
        }

        private void DrawMemoryHero(UiPainter ui, float hx, float hy, float hw, float hh)
        {
            bool admin = MemoryReleaser.IsElevated();
            ui.Shadow(hx, hy, hw, hh, 18, 9, 22);
            ui.FillRound(hx, hy, hw, hh, 18, _pal.Card);
            GraphicsState st = ui.G.Save();
            using (System.Drawing.Drawing2D.GraphicsPath clip = ui.RoundPath(hx, hy, hw, hh, 18))
                ui.G.SetClip(clip, System.Drawing.Drawing2D.CombineMode.Intersect);
            ui.Glow(hx + hw - 20, hy + 70, 150, _pal.Glow1);
            ui.Glow(hx + 30, hy + hh - 60, 130, _pal.Glow2);
            ui.G.Restore(st);
            ui.StrokeRound(hx, hy, hw, hh, 18, _pal.CardBorder, 1f);

            DrawPill(ui, "内存状态", "gauge", _pal.AccentSoft, _pal.Accent, hx + 20, hy + 18, 28, 11.5f, true);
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
            float textTop = dense ? hy + 58 : (compact ? cy + ringR + 14 : cy + r + 30);
            float tx = hx + 24, tw = hw - 48;

            MemorySnapshot snap = _memSnap;
            double ratio = snap != null ? snap.UsedPercent / 100.0 : 0;
            bool busy = _memBusy || _memPhase == MemoryPhase.Releasing;
            string pct = snap != null ? Fmt.Percent(ratio) : "--";
            if (!dense)
            {
                DrawRing(ui, cx, cy, r, thickness, _ringCur, _pal.Accent, busy);
                ui.Text(pct, 34, true, _pal.TextPrimary, cx - 82, cy - 36, 164, 44, HAlign.Center, VAlign.Middle, false, false, true);
                ui.Text("内存使用中", 12, false, _pal.TextSecondary, cx - 80, cy + 12, 160, 20, HAlign.Center, VAlign.Middle, false, false, false);
            }

            string headline, sub, sub2;
            if (busy)
            {
                headline = "正在安全释放…";
                sub = snap != null ? "已用 " + Fmt.Bytes(snap.UsedBytes) + " / 共 " + Fmt.Bytes(snap.TotalBytes) : "";
                sub2 = "正在整理可回收的进程工作集";
            }
            else if (_memPhase == MemoryPhase.Done && _lastMem != null)
            {
                if (_lastMem.FreedBytes > 0) headline = "已释放 " + Fmt.Bytes(_lastMem.FreedBytes) + " 可用内存";
                else headline = "整理完成，暂无净释放";
                sub = "已用 " + Fmt.Bytes(_lastMem.After.UsedBytes) + " / 共 " + Fmt.Bytes(_lastMem.After.TotalBytes);
                sub2 = (_lastMem.AdminMode ? "管理员深度模式" : "普通模式") + " · 整理 " + _lastMem.TrimmedProcesses + " 个进程";
            }
            else
            {
                if (ratio >= 0.9) headline = "内存占用较高，可以整理一下";
                else if (ratio >= 0.75) headline = "内存使用略高";
                else headline = "内存状态良好";
                sub = snap != null ? "已用 " + Fmt.Bytes(snap.UsedBytes) + " / 共 " + Fmt.Bytes(snap.TotalBytes) : "正在读取内存状态…";
                sub2 = "只整理后台进程工作集，不结束任何进程";
            }
            if (dense) headline = (snap != null ? "内存已用 " + pct + " · " : "") + headline;
            ui.Text(headline, 16.5f, true, _pal.TextPrimary, tx, textTop, tw, 26, HAlign.Center, VAlign.Middle, true, false, false);
            ui.Text(sub, 12.5f, false, _pal.TextSecondary, tx, textTop + 30, tw, 20, HAlign.Center, VAlign.Middle, true, false, false);
            ui.Text(sub2, 11.5f, false, _pal.TextTertiary, tx, textTop + 50, tw, 18, HAlign.Center, VAlign.Middle, true, false, false);

            float py = hy + hh - 168;
            if (busy) DrawMainButton(ui, "mem-cancel", tx, py, tw, 50, _memCancelRequested ? "正在停止…" : "停止剩余整理", "stop", false, !_memCancelRequested, delegate { CancelMemoryRelease(); });
            else if (_memPhase == MemoryPhase.Done) DrawMainButton(ui, "mem-primary", tx, py, tw, 50, "再次释放内存", "lightning", true, true, delegate { StartMemoryRelease(); });
            else DrawMainButton(ui, "mem-primary", tx, py, tw, 50, "释放可回收内存", "lightning", true, true, delegate { StartMemoryRelease(); });

            float sy = py + 58;
            if (busy)
            {
                ui.Text("整理进行中，可随时点击上方按钮停止剩余部分", 12, false, _pal.TextTertiary, tx + 20, sy, tw - 40, 36, HAlign.Center, VAlign.Middle, true, false, false);
            }
            else if (admin)
            {
                ui.Text("管理员深度模式已启用", 12.5f, true, _pal.Success, tx + 20, sy, tw - 40, 36, HAlign.Center, VAlign.Middle, false, false, false);
            }
            else
            {
                DrawTextButton(ui, "open-admin-info", tx + 18, sy, tw - 36, 36, "需要更多释放？管理员模式 ›", _pal.Accent, 12.5f, delegate { OpenModal(ModalKind.AdminInfo); });
            }

            float divY = hy + hh - 58;
            float safeY = hy + hh - 42;
            ui.Line(tx, divY, tx + tw, divY, _pal.Divider, 1f);
            string[] safeIcons = new string[] { "shield", "lock", "clock" };
            string[] safeTexts = new string[] { "不结束进程", "不改虚拟内存", "无后台常驻" };
            float colW = tw / 3f;
            float safePx = 10.5f, safeIcon = 13f, safeGap = 4f;
            // 字号放大时自动收紧底部安全说明，保证三列都不与图标相碰或被截断。
            for (int pass = 0; pass < 5; pass++)
            {
                bool fits = true;
                for (int j = 0; j < safeTexts.Length; j++)
                    if (ui.TextWidth(safeTexts[j], safePx, false, false) + safeIcon + safeGap > colW - 4) { fits = false; break; }
                if (fits) break;
                safePx -= 0.5f;
                safeIcon -= 0.5f;
                safeGap = 3f;
            }
            for (int i = 0; i < 3; i++)
            {
                float iw = safeIcon, gap = safeGap;
                float textW = ui.TextWidth(safeTexts[i], safePx, false, false);
                float startX = tx + colW * i + (colW - (iw + gap + textW)) / 2f;
                Icons.Draw(ui.G, safeIcons[i], startX, safeY + 3, iw, _pal.TextTertiary, _s, 1.6f);
                ui.Text(safeTexts[i], safePx, false, _pal.TextSecondary, startX + iw + gap, safeY, textW + 6, 20, HAlign.Left, VAlign.Middle, false, false, false);
            }
        }

        private void DrawMemoryRight(UiPainter ui, float rx, float top, float rw, float height)
        {
            bool admin = MemoryReleaser.IsElevated();
            float bottom = top + height;
            MemorySnapshot snap = _memSnap;
            bool busy = _memBusy || _memPhase == MemoryPhase.Releasing;
            // 三张指标卡（窄宽度时紧凑显示，隐藏图标块避免遮挡数值）
            float gap = rw < 470 ? 8 : 12;
            float sw = (rw - gap * 2) / 3f;
            float sh = 112;

            string availVal = snap != null ? Fmt.Bytes(snap.AvailableBytes) : "--";
            string availSub = snap != null && snap.TotalBytes > 0 ? "占总内存 " + Fmt.Percent((double)snap.AvailableBytes / snap.TotalBytes) : "正在读取";
            if (rw < 470 && snap != null && snap.TotalBytes > 0) availSub = "占比 " + Fmt.Percent((double)snap.AvailableBytes / snap.TotalBytes);
            DrawMemStat(ui, rx, top, sw, sh, "可用内存", availVal, availSub, _pal.Success, _pal.SuccessSoft, "arrow_up");

            string usedVal = snap != null ? Fmt.Bytes(snap.UsedBytes) : "--";
            string usedSub = snap != null ? "共 " + Fmt.Bytes(snap.TotalBytes) + " · 已用 " + Fmt.Percent(snap.UsedPercent / 100.0) : "正在读取";
            if (rw < 470 && snap != null) usedSub = "共 " + Fmt.Bytes(snap.TotalBytes);
            DrawMemStat(ui, rx + sw + gap, top, sw, sh, "已用内存", usedVal, usedSub, _pal.Accent, _pal.AccentSoft, "gauge");

            string freedVal, freedSub;
            Color freedColor = _pal.TextPrimary;
            Color freedAccent = _pal.Success;
            Color freedSoft = _pal.SuccessSoft;
            string freedIcon = "lightning";
            if (busy)
            {
                freedVal = "释放中…";
                freedSub = "正在整理可回收工作集";
                freedColor = _pal.Accent;
                freedAccent = _pal.Accent;
                freedSoft = _pal.AccentSoft;
                freedIcon = "refresh";
            }
            else if (_lastMem != null)
            {
                long f = _lastMem.FreedBytes;
                freedVal = f > 0 ? "+" + Fmt.Bytes(f) : (f < 0 ? "-" + Fmt.Bytes(-f) : "0 B");
                if (f > 0) freedColor = _pal.Success;
                else if (f < 0) freedColor = _pal.TextSecondary;
                freedSub = (_lastMem.AdminMode ? "管理员" : "普通") + " · 整理 " + _lastMem.TrimmedProcesses + " 个进程";
            }
            else
            {
                freedVal = "—";
                freedColor = _pal.TextTertiary;
                freedSub = "点击左侧按钮开始";
                freedAccent = _pal.TextTertiary;
                freedSoft = _pal.TrackSoft;
            }
            if (rw < 470 && !busy && _lastMem == null) freedSub = "点击左侧释放";
                if (rw < 470 && !busy && _lastMem != null) freedSub = (_lastMem.AdminMode ? "管理员模式" : "普通模式") + " · " + _lastMem.TrimmedProcesses + " 个进程";
                DrawMemStat(ui, rx + (sw + gap) * 2, top, sw, sh, "本次释放", freedVal, freedSub, freedAccent, freedSoft, freedIcon, freedColor);

            // 内存使用情况 / 前后对比
            float cy = top + sh + 14;
            float ch = 200;
            ui.FillRound(rx, cy, rw, ch, 18, _pal.Card);
            ui.StrokeRound(rx, cy, rw, ch, 18, _pal.CardBorder, 1f);
            ui.Text("内存使用情况", 15, true, _pal.TextPrimary, rx + 18, cy + 12, 160, 26, HAlign.Left, VAlign.Middle, false, false, false);

            string liveText = busy ? "正在整理" : "实时 · 每 4 秒更新";
            float lw = ui.TextWidth(liveText, 11, false, false);
            float pillW = lw + 34;
            ui.FillRound(rx + rw - 18 - pillW, cy + 14, pillW, 24, 12, busy ? _pal.AccentSoft : _pal.TrackSoft);
            float pulse = 0.55f + 0.45f * (float)Math.Sin((_now - new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds * 3.0);
            ui.FillCircle(rx + rw - 18 - pillW + 12, cy + 26, 3.2f, busy ? _pal.Accent : UiPainter.Alpha(_pal.Success, (int)(150 + 100 * pulse)));
            ui.Text(liveText, 11, false, busy ? _pal.Accent : _pal.TextSecondary, rx + rw - 18 - pillW + 20, cy + 14, lw + 6, 24, HAlign.Left, VAlign.Middle, false, false, false);

            double usedRatio = snap != null ? snap.UsedPercent / 100.0 : 0;
            if (usedRatio < 0) usedRatio = 0;
            if (usedRatio > 1) usedRatio = 1;
            float barX = rx + 18, barY = cy + 56, barW = rw - 36, barH = 16;
            ui.FillRound(barX, barY, barW, barH, 8, _pal.Track);
            if (usedRatio > 0.001 && snap != null)
            {
                float usedW = Math.Max(12, barW * (float)usedRatio);
                usedW = Math.Min(barW, usedW);
                ui.GradRound(barX, barY, usedW, barH, 8, _pal.Accent, UiPainter.Blend(_pal.Accent, Color.White, 0.28f), 0f);
            }

            float ly = cy + 82;
            bool narrowRow = rw < 470;
            ui.FillCircle(barX + 4, ly + 10, 4, _pal.Accent);
            string usedLbl = snap != null ? "已用 " + Fmt.Bytes(snap.UsedBytes) + "（" + Fmt.Percent(snap.UsedPercent / 100.0) + "）" : "已用 --";
            ui.Text(usedLbl, narrowRow ? 11 : 12, false, _pal.TextSecondary, barX + 14, ly, narrowRow ? rw / 2 - 20 : 210, 20, HAlign.Left, VAlign.Middle, false, false, false);
            if (snap != null)
            {
                if (!narrowRow) ui.Text("总计 " + Fmt.Bytes(snap.TotalBytes), 11.5f, false, _pal.TextTertiary, rx + rw / 2 - 70, ly, 140, 20, HAlign.Center, VAlign.Middle, false, false, false);
                string availLbl = (narrowRow ? "可用 " : "可用 ") + Fmt.Bytes(snap.AvailableBytes) + "（" + Fmt.Percent(1.0 - usedRatio) + "）";
                ui.Text(availLbl, narrowRow ? 11 : 12, false, _pal.TextSecondary, rx + rw - 18 - (narrowRow ? rw / 2 : 200), ly, narrowRow ? rw / 2 : 200, 20, HAlign.Right, VAlign.Middle, false, false, false);
            }

            ui.Line(rx + 18, cy + 112, rx + rw - 18, cy + 112, _pal.Divider, 1f);

            if (_lastMem != null && !busy)
            {
                MemoryReleaseResult m = _lastMem;
                ui.Text("本次前后对比", 11.5f, true, _pal.TextSecondary, rx + 18, cy + 120, 120, 18, HAlign.Left, VAlign.Middle, false, false, false);
                ui.Text("可用内存", 11, false, _pal.TextTertiary, rx + rw - 18 - 96, cy + 120, 96, 18, HAlign.Right, VAlign.Middle, false, false, false);
                DrawCompareRow(ui, rx + 18, cy + 144, rw - 36, "释放前", m.Before.AvailableBytes, m.Before.TotalBytes, _pal.TextSecondary, UiPainter.Alpha(_pal.Accent, 120));
                DrawCompareRow(ui, rx + 18, cy + 168, rw - 36, "释放后", m.After.AvailableBytes, m.After.TotalBytes, _pal.TextPrimary, _pal.Success);
            }
            else if (busy)
            {
                ui.FillRound(rx + 18, cy + 124, rw - 36, 58, 12, _pal.TrackSoft);
                Icons.Draw(ui.G, "refresh", rx + 32, cy + 146, 16, _pal.Accent, _s, 1.8f);
                ui.Text("正在回收可访问进程的工作集，稍等片刻…", 12, false, _pal.TextSecondary, rx + 56, cy + 124, rw - 92, 58, HAlign.Left, VAlign.Middle, true, false, false);
            }
            else
            {
                // 释放前候选对象与预计释放量（仅列出没有可见窗口的后台进程）
                bool boxHover = _memPlan != null && _hoverId == "mem-candidates";
                ui.FillRound(rx + 18, cy + 124, rw - 36, 58, 12, boxHover ? _pal.AccentSoft : _pal.TrackSoft);
                if (_memPlan == null)
                {
                    Icons.Draw(ui.G, "refresh", rx + 32, cy + 145, 16, _pal.TextTertiary, _s, 1.7f);
                    ui.Text("正在分析可整理的后台进程…", 12, false, _pal.TextSecondary, rx + 56, cy + 124, rw - 90, 58, HAlign.Left, VAlign.Middle, false, false, false);
                }
                else
                {
                    MemoryPlan p = _memPlan;
                    Icons.Draw(ui.G, "shield", rx + 32, cy + 137, 16, _pal.Accent, _s, 1.7f);
                    string est = "预计可释放约 " + Fmt.Bytes(p.EstimatedBytes);
                    float ew = ui.TextWidth(est, 13, true, false);
                    ui.Text(est, 13, true, _pal.Accent, rx + 56, cy + 131, ew + 6, 22, HAlign.Left, VAlign.Middle, true, false, false);
                    // 右侧“全部候选”链接先量宽度并预留空间，第一行候选说明只使用链接左侧区域，避免文字与链接重叠。
                    float linkW = narrowRow ? 0 : ui.TextWidth("全部候选 ›", 11.5f, true, false);
                    float linkX = rx + rw - 18 - linkW - 2;
                    if (!narrowRow) ui.Text("全部候选 ›", 11.5f, true, _pal.Accent, linkX, cy + 132, linkW + 8, 22, HAlign.Right, VAlign.Middle, false, false, true);
                    float rightLimit = narrowRow ? rx + rw - 18 : linkX - 12;
                    string cnt = (narrowRow ? "候选 " + p.CandidateCount + " 个进程" : "候选 " + p.CandidateCount + " 个 · 工作集 " + Fmt.Bytes(p.CandidateWorkingSetBytes));
                    float cntX = rx + 56 + ew + 12;
                    float cntW = rightLimit - cntX;
                    if (cntW > 48)
                        ui.Text(cnt, 11.5f, false, _pal.TextSecondary, cntX, cy + 131, cntW, 22, HAlign.Left, VAlign.Middle, true, false, false);
                    string protectedLine = "已保护 " + p.TotalProtected + " 个：前台 " + p.ForegroundProtected + " · 带窗口程序 " + p.VisibleWindowProtected +
                                           " · 关键进程 " + p.CriticalProtected + " · 保护名单 " + p.WhitelistProtected;
                    ui.Text(protectedLine, 11.5f, false, _pal.TextTertiary, rx + 56, cy + 152, rw - 36 - 56, 20, HAlign.Left, VAlign.Middle, true, false, false);
                    AddHit("mem-candidates", rx + 18, cy + 124, rw - 36, 58, delegate { OpenModal(ModalKind.MemoryPlan); }, true, true);
                }
            }

            // 安全说明
            float sy = cy + ch + 12;
            float sh2 = 142;
            ui.FillRound(rx, sy, rw, sh2, 18, _pal.Card);
            ui.StrokeRound(rx, sy, rw, sh2, 18, _pal.CardBorder, 1f);
            ui.Text("安全释放说明", 15, true, _pal.TextPrimary, rx + 18, sy + 12, 140, 26, HAlign.Left, VAlign.Middle, false, false, false);
            string badge = "不结束任何进程";
            float bw = PillWidth(ui, badge, "shield", 24, 11, true);
            DrawPill(ui, badge, "shield", _pal.SuccessSoft, _pal.Success, rx + rw - 18 - bw, sy + 13, 24, 11, true);

            string[] notes = new string[]
            {
                "只整理无顶层窗口的后台进程，游戏/托盘/反作弊自动保护",
                "不修改虚拟内存（页面文件）、启动项或系统服务",
                admin ? "管理员能力已启用：额外回收备用列表与文件缓存" : "普通模式无需管理员权限；管理员模式才会额外回收备用列表与文件缓存"
            };
            for (int i = 0; i < notes.Length; i++)
            {
                float ny = sy + 48 + i * 28;
                ui.FillCircle(rx + 26, ny + 14, 8, _pal.SuccessSoft);
                Icons.Draw(ui.G, "check", rx + 22, ny + 10, 9, _pal.Success, _s, 2.4f);
                ui.Text(notes[i], 12.5f, false, _pal.TextSecondary, rx + 42, ny, rw - 60, 28, HAlign.Left, VAlign.Middle, true, false, false);
            }

            // 上次记录
            float lastY = sy + sh2 + 12;
            float lastH = bottom - lastY;
            ui.FillRound(rx, lastY, rw, lastH, 18, _pal.Card);
            ui.StrokeRound(rx, lastY, rw, lastH, 18, _pal.CardBorder, 1f);
            HistoryEntry last = null;
            for (int i = 0; i < _history.Count; i++)
            {
                if (_history[i].Type == "memory") { last = _history[i]; break; }
            }
            float tile = 38;
            float tileY = lastY + (lastH - tile) / 2f;
            ui.FillRound(rx + 16, tileY, tile, tile, 12, last != null ? _pal.SuccessSoft : _pal.TrackSoft);
            Icons.Draw(ui.G, last != null ? "lightning" : "clock", rx + 26, tileY + 10, 18, last != null ? _pal.Success : _pal.TextTertiary, _s, 1.8f);

            if (last != null)
            {
                string summary = last.FreedBytes > 0 ? "释放 " + Fmt.Bytes(last.FreedBytes) : (last.FreedBytes < 0 ? "净变化 -" + Fmt.Bytes(-last.FreedBytes) : "整理完成");
                ui.Text("上次内存释放", 11.5f, false, _pal.TextSecondary, rx + 66, lastY + 9, rw - 180, 18, HAlign.Left, VAlign.Middle, false, false, false);
                string main = Fmt.FriendlyTime(last.Time) + " · " + summary + " · " + (string.IsNullOrEmpty(last.Mode) ? (last.AdminMode ? "管理员深度模式" : "普通模式") : last.Mode);
                ui.Text(main, 13.5f, true, _pal.TextPrimary, rx + 66, lastY + 26, rw - 180, 22, HAlign.Left, VAlign.Middle, true, false, false);
                if (lastH >= 86 && !string.IsNullOrEmpty(last.Note))
                    ui.Text(last.Note, 11, false, _pal.TextTertiary, rx + 66, lastY + 49, rw - 180, 34, HAlign.Left, VAlign.Top, true, true, false);
            }
            else
            {
                ui.Text("暂无内存释放记录", 13.5f, true, _pal.TextPrimary, rx + 66, lastY + lastH / 2f - 20, rw - 180, 20, HAlign.Left, VAlign.Middle, false, false, false);
                ui.Text("完成一次释放后，前后对比会自动记录在这里。", 11.5f, false, _pal.TextTertiary, rx + 66, lastY + lastH / 2f + 1, rw - 180, 18, HAlign.Left, VAlign.Middle, true, false, false);
            }
            bool rh = _hoverId == "mem-last-records";
            ui.Text("全部记录 ›", 12.5f, true, rh ? _pal.AccentHover : _pal.Accent, rx + rw - 106, lastY, 90, lastH, HAlign.Right, VAlign.Middle, false, false, false);
            AddHit("mem-last-records", rx + rw - 112, lastY, 112, lastH, delegate { SwitchPage(Page.Records); });
        }

        private void DrawMemStat(UiPainter ui, float x, float y, float w, float h, string label, string value, string sub,
            Color accent, Color soft, string icon)
        {
            DrawMemStat(ui, x, y, w, h, label, value, sub, accent, soft, icon, _pal.TextPrimary);
        }

        private void DrawMemStat(UiPainter ui, float x, float y, float w, float h, string label, string value, string sub,
            Color accent, Color soft, string icon, Color valueColor)
        {
            ui.FillRound(x, y, w, h, 18, _pal.Card);
            ui.StrokeRound(x, y, w, h, 18, _pal.CardBorder, 1f);
            bool narrowStat = w < 150;
            if (!narrowStat)
            {
                ui.FillRound(x + w - 42, y + 14, 28, 28, 9, soft);
                Icons.Draw(ui.G, icon, x + w - 36, y + 20, 16, accent, _s, 1.8f);
            }
            ui.Text(label, 12, false, _pal.TextSecondary, x + 16, y + 12, narrowStat ? w - 28 : w - 62, 20, HAlign.Left, VAlign.Middle, false, false, false);
            float fpx = value.Length >= 10 ? 21 : 24;
            if (narrowStat) fpx = value.Length >= 10 ? 16 : 19;
            ui.Text(value, fpx, true, valueColor, x + 16, y + 34, w - 28, 34, HAlign.Left, VAlign.Middle, true, false, true);
            ui.Text(sub, 11.5f, false, _pal.TextTertiary, x + 16, y + 78, w - 28, 18, HAlign.Left, VAlign.Middle, true, false, false);
        }

        private void DrawCompareRow(UiPainter ui, float x, float y, float w, string label, long available, long total, Color labelColor, Color fill)
        {
            ui.Text(label, 11.5f, false, labelColor, x, y, 50, 18, HAlign.Left, VAlign.Middle, false, false, false);
            float bx = x + 52, bw = w - 52 - 108, by = y + 5, bh = 8;
            ui.FillRound(bx, by, bw, bh, 4, _pal.TrackSoft);
            double ratio = total > 0 ? (double)available / total : 0;
            double clamped = Math.Max(0, Math.Min(1, ratio));
            if (clamped > 0.002)
            {
                float fw = Math.Max(8, bw * (float)clamped);
                ui.FillRound(bx, by, Math.Min(bw, fw), bh, 4, fill);
            }
            ui.Text(Fmt.Bytes(available), 12.5f, true, labelColor, x + w - 100, y, 100, 18, HAlign.Right, VAlign.Middle, false, false, true);
        }
    }
}