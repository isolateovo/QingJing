using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using QingJing.Core;

namespace QingJing.App
{
    public partial class ShellCanvas
    {
        private void DrawRecordsPage(UiPainter ui)
        {
            DrawHeader(ui, "记录与设置", "清理记录、排除目录与偏好设置，都只保存在这台电脑上");
            float cw = PillWidth(ui, "数据仅保存在本机", "lock", 28, 11.5f, true);
            DrawPill(ui, "数据仅保存在本机", "lock", _pal.SuccessSoft, _pal.Success, _w - 24 - cw, 62, 28, 11.5f, true);

            float top = 148, bottom = _h - 24, totalH = bottom - top;
            float leftX = ContentX, gap = 16, rightW = 372;
            float leftW = _w - 24 - leftX - gap - rightW;
            float rightX = _w - 24 - rightW;

            DrawRecordsListCard(ui, leftX, top, leftW, totalH);
            // 右栏可独立滚动：窗口较矮或字号放大时仍能完整看到全部设置卡片
            float whiteNoteH = WhitelistNoteHeight(ui, rightW);
            float whiteH = Math.Max(232, 203 + whiteNoteH);
            float prefH = 258;
            float quarH = 188;
            float minSpan = whiteH + 12 + prefH + 12 + quarH + 12 + 168;
            float span = Math.Max(totalH, minSpan);
            _settingsScrollMax = Math.Max(0, span - totalH);
            _settingsScroll = Clamp(_settingsScroll, 0, _settingsScrollMax);
            float st = top - (float)_settingsScroll;
            GraphicsState state = ui.G.Save();
            ui.G.SetClip(ui.Ri(rightX - 6, top - 4, rightW + 20, totalH + 8));
            RectangleF? oldRightHitClip = PushHitClip(rightX - 6, top, rightW + 20, totalH);
            float whiteY = st;
            DrawWhitelistCard(ui, rightX, whiteY, rightW, whiteH);
            float prefY = whiteY + whiteH + 12;
            DrawPrefsCard(ui, rightX, prefY, rightW, prefH);
            float quarY = prefY + prefH + 12;
            DrawQuarantineCard(ui, rightX, quarY, rightW, quarH);
            float dataY = quarY + quarH + 12;
            DrawDataCard(ui, rightX, dataY, rightW, Math.Max(168, st + span - dataY));
            PopHitClip(oldRightHitClip);
            ui.G.Restore(state);

            // 右栏滚动指示条，提示下方还有“数据与隐私”卡片
            if (_settingsScrollMax > 0.5)
            {
                float trackX = Math.Min(_w - 12, rightX + rightW + 5), trackY = top + 4, trackH = Math.Max(40, totalH - 8);
                ui.FillRound(trackX, trackY, 3, trackH, 1.5f, _pal.Track);
                float thumbH = Math.Max(30, trackH * totalH / span);
                float thumbY = trackY + (float)(_settingsScroll / _settingsScrollMax) * Math.Max(0, trackH - thumbH);
                ui.FillRound(trackX, thumbY, 3, thumbH, 1.5f, _pal.TextTertiary);
            }
        }

        private string WhitelistNoteText()
        {
            return _whiteTab == 0
                ? "桌面、文档、下载、图片、视频、音乐、程序目录、Git 仓库、云同步目录、7 天内修改与正在占用的文件。"
                : "前台程序、所有带顶层窗口的程序（含最小化到托盘的软件与游戏）、系统关键进程、游戏平台/反作弊/通讯软件及联想管家默认跳过；这里可再补充。";
        }

        private float WhitelistNoteHeight(UiPainter ui, float cardW)
        {
            string dir = "桌面、文档、下载、图片、视频、音乐、程序目录、Git 仓库、云同步目录、7 天内修改与正在占用的文件。";
            string proc = "前台程序、所有带顶层窗口的程序（含最小化到托盘的软件与游戏）、系统关键进程、游戏平台/反作弊/通讯软件及联想管家默认跳过；这里可再补充。";
            float h1 = (float)Math.Ceiling(ui.TextSize(dir, 11, false, false, cardW - 36, true).Height);
            float h2 = (float)Math.Ceiling(ui.TextSize(proc, 11, false, false, cardW - 36, true).Height);
            return Math.Max(28f, Math.Max(h1, h2) + 2f);
        }

        private List<HistoryEntry> FilteredHistory()
        {
            List<HistoryEntry> list = new List<HistoryEntry>();
            for (int i = 0; i < _history.Count; i++)
            {
                HistoryEntry e = _history[i];
                if (_recordFilter == "all" || (_recordFilter == "clean" && e.Type == "clean") || (_recordFilter == "memory" && e.Type == "memory"))
                    list.Add(e);
            }
            return list;
        }

        private void DrawRecordsListCard(UiPainter ui, float x, float y, float w, float h)
        {
            ui.Shadow(x, y, w, h, 20, 8, 20);
            ui.FillRound(x, y, w, h, 20, _pal.Card);
            ui.StrokeRound(x, y, w, h, 20, _pal.CardBorder, 1f);

            ui.Text("操作记录", 17, true, _pal.TextPrimary, x + 22, y + 14, 110, 30, HAlign.Left, VAlign.Middle, false, false, false);
            float titleW = ui.TextWidth("操作记录", 17, true, false);
            string cnt = _history.Count + " 条";
            float cntW = ui.TextWidth(cnt, 11, true, false) + 18;
            ui.FillRound(x + 22 + titleW + 10, y + 20, cntW, 22, 11, _pal.TrackSoft);
            ui.Text(cnt, 11, true, _pal.TextSecondary, x + 22 + titleW + 10, y + 20, cntW, 22, HAlign.Center, VAlign.Middle, false, false, false);

            // 筛选分段控件
            string[] fkeys = new string[] { "all", "clean", "memory" };
            string[] flabels = new string[] { "全部", "清理", "内存" };
            float segW = 54, contW = segW * 3 + 6, contH = 32;
            float contX = x + w - 20 - contW, contY = y + 17;
            ui.FillRound(contX, contY, contW, contH, 10, _pal.TrackSoft);
            for (int i = 0; i < 3; i++)
            {
                bool active = _recordFilter == fkeys[i];
                string id = "filter-" + fkeys[i];
                bool hover = _hoverId == id;
                float sx = contX + 3 + i * segW, sy = contY + 2;
                if (active)
                {
                    ui.FillRound(sx, sy, segW, contH - 4, 8, _pal.Card);
                    ui.StrokeRound(sx, sy, segW, contH - 4, 8, _pal.AccentBorder, 1f);
                }
                else if (hover)
                {
                    ui.FillRound(sx, sy, segW, contH - 4, 8, UiPainter.Alpha(_pal.Card, 120));
                }
                ui.Text(flabels[i], 12, active, active ? _pal.Accent : _pal.TextSecondary, sx, sy, segW, contH - 4, HAlign.Center, VAlign.Middle, false, false, false);
                string key = fkeys[i];
                AddHit(id, sx, sy, segW, contH - 4, delegate { _recordFilter = key; _recordsScroll = 0; Invalidate(); });
            }

            ui.Line(x + 16, y + 64, x + w - 16, y + 64, _pal.Divider, 1f);

            List<HistoryEntry> entries = FilteredHistory();
            float listTop = y + 72;
            float listBottom = y + h - 12;
            float viewH = Math.Max(60, listBottom - listTop);
            float rowH = 78;
            float contentH = entries.Count * rowH;
            _recordsScrollMax = Math.Max(0, contentH - viewH);
            _recordsScroll = Clamp(_recordsScroll, 0, _recordsScrollMax);
            float scroll = (float)_recordsScroll;

            if (entries.Count == 0)
            {
                float cx = x + w / 2f, cy = listTop + viewH / 2f - 34;
                ui.FillCircle(cx, cy - 8, 34, _pal.TrackSoft);
                Icons.Draw(ui.G, _history.Count == 0 ? "history" : "search", cx - 14, cy - 22, 28, _pal.TextTertiary, _s, 1.7f);
                string t = _history.Count == 0 ? "还没有操作记录" : "没有符合筛选的记录";
                string s = _history.Count == 0 ? "完成一次扫描清理或内存释放后，记录会显示在这里。" : "换一个筛选条件，或查看全部记录。";
                ui.Text(t, 15.5f, true, _pal.TextPrimary, x + 20, cy + 38, w - 40, 24, HAlign.Center, VAlign.Middle, false, false, false);
                ui.Text(s, 12, false, _pal.TextSecondary, x + 40, cy + 64, w - 80, 22, HAlign.Center, VAlign.Middle, true, false, false);
                if (_history.Count == 0)
                {
                    bool hover = _hoverId == "empty-go-clean";
                    ui.Text("去清理 ›", 12.5f, true, hover ? _pal.AccentHover : _pal.Accent, cx - 50, cy + 96, 100, 26, HAlign.Center, VAlign.Middle, false, false, false);
                    AddHit("empty-go-clean", cx - 56, cy + 94, 112, 30, delegate { SwitchPage(Page.Clean); });
                }
                else
                {
                    bool hover = _hoverId == "empty-filter-all";
                    ui.Text("查看全部记录 ›", 12.5f, true, hover ? _pal.AccentHover : _pal.Accent, cx - 60, cy + 96, 120, 26, HAlign.Center, VAlign.Middle, false, false, false);
                    AddHit("empty-filter-all", cx - 64, cy + 94, 128, 30, delegate { _recordFilter = "all"; _recordsScroll = 0; Invalidate(); });
                }
            }
            else
            {
                GraphicsState st = ui.G.Save();
                ui.G.SetClip(ui.Ri(x + 8, listTop, w - 16, viewH));
                RectangleF? oldListHitClip = PushHitClip(x + 8, listTop, w - 16, viewH);
                for (int i = 0; i < entries.Count; i++)
                {
                    float ry = listTop + i * rowH - scroll;
                    if (ry + rowH < listTop - 2 || ry > listTop + viewH + 2) continue;
                    HistoryEntry e = entries[i];
                    string id = "rec-row-" + i;
                    bool hover = _hoverId == id;
                    if (hover) ui.FillRound(x + 12, ry + 2, w - 24, 74, 12, _pal.TrackSoft);

                    bool isClean = e.Type == "clean";
                    ui.FillRound(x + 22, ry + 17, 40, 40, 12, isClean ? (e.DryRun ? _pal.WarningSoft : _pal.AccentSoft) : _pal.SuccessSoft);
                    Icons.Draw(ui.G, isClean ? (e.DryRun ? "document" : "sparkle") : "lightning", x + 33, ry + 28, 18,
                        isClean ? (e.DryRun ? _pal.Warning : _pal.Accent) : _pal.Success, _s, 1.8f);

                    string title, sub;
                    if (isClean)
                    {
                        string amt = e.CleanedBytes > 0 ? (e.DryRun ? "可释放 " : "释放 ") + Fmt.Bytes(e.CleanedBytes) : (e.CleanedCount > 0 ? Fmt.Count(e.CleanedCount) + " 个文件" : "没有可清理项");
                        title = "垃圾清理 · " + (e.DryRun ? "模拟 " : "") + amt;
                        sub = Fmt.FriendlyTime(e.Time) + " · " + (e.DryRun ? "将清理 " : "清理 ") + Fmt.Count(e.CleanedCount) + " 个" +
                              (e.SkippedCount > 0 ? " · 跳过 " + Fmt.Count(e.SkippedCount) + " 项" : "") + " · " + (e.DryRun ? "未删除文件" : "已执行");
                    }
                    else
                    {
                        string amt = e.FreedBytes > 0 ? "释放 " + Fmt.Bytes(e.FreedBytes) : (e.FreedBytes < 0 ? "净变化 -" + Fmt.Bytes(-e.FreedBytes) : "整理完成");
                        title = "内存释放 · " + amt;
                        sub = Fmt.FriendlyTime(e.Time) + " · " + (string.IsNullOrEmpty(e.Mode) ? (e.AdminMode ? "管理员深度模式" : "普通模式") : e.Mode) + " · 整理 " + e.TrimmedProcesses + " 个进程";
                    }
                    ui.Text(title, 14, true, _pal.TextPrimary, x + 74, ry + 11, w - 128, 24, HAlign.Left, VAlign.Middle, true, false, false);
                    ui.Text(sub, 11.5f, false, _pal.TextSecondary, x + 74, ry + 36, w - 124, 20, HAlign.Left, VAlign.Middle, true, false, false);
                    Icons.Draw(ui.G, "chevron_right", x + w - 36, ry + 31, 15, _pal.TextTertiary, _s, 1.7f);
                    if (i < entries.Count - 1) ui.Line(x + 74, ry + rowH, x + w - 22, ry + rowH, _pal.Divider, 1f);
                    HistoryEntry captured = e;
                    AddHit(id, x + 12, ry + 2, w - 24, 74, delegate { OpenRecordDetail(captured); });
                }
                PopHitClip(oldListHitClip);
                ui.G.Restore(st);

                if (_recordsScrollMax > 0.5)
                {
                    float tx = x + w - 7;
                    ui.FillRound(tx, listTop + 4, 3, viewH - 8, 1.5f, _pal.Track);
                    float thumbH = Math.Max(28, (float)(viewH * viewH / contentH));
                    float thumbY = listTop + 4 + (float)(_recordsScroll / _recordsScrollMax) * (viewH - 8 - thumbH);
                    ui.FillRound(tx, thumbY, 3, thumbH, 1.5f, _pal.TextTertiary);
                }
            }
        }

        private void DrawWhitelistCard(UiPainter ui, float x, float y, float w, float h)
        {
            ui.FillRound(x, y, w, h, 16, _pal.Card);
            ui.StrokeRound(x, y, w, h, 16, _pal.CardBorder, 1f);
            ui.Text("排除与保护", 15.5f, true, _pal.TextPrimary, x + 18, y + 12, w - 130, 28, HAlign.Left, VAlign.Middle, false, false, false);

            bool hover = _hoverId == "white-add";
            string addLabel = _whiteTab == 0 ? "添加目录" : "添加程序";
            // 按钮宽度随字号自适应，避免字号放大后“添加目录”被裁切
            float bw = Math.Max(88f, 29f + ui.TextWidth(addLabel, 12, true, false) + 12f), bh = 30, bx = x + w - 18 - bw, by = y + 12;
            ui.FillRound(bx, by, bw, bh, bh / 2f, hover ? _pal.AccentSoft2 : _pal.AccentSoft);
            Icons.Draw(ui.G, "plus", bx + 12, by + 8, 14, _pal.Accent, _s, 2.0f);
            ui.Text(addLabel, 12, true, _pal.Accent, bx + 29, by, bw - 35, bh, HAlign.Left, VAlign.Middle, false, false, false);
            AddHit("white-add", bx, by, bw, bh, delegate { if (_whiteTab == 0) AddWhitelistFolder(); else AddProtectedProcess(); });

            // 分段切换：排除目录 / 保护进程
            float tabX = x + 16, tabY = y + 45, tabW = w - 32, tabH = 30, segW = (tabW - 4) / 2f;
            ui.FillRound(tabX, tabY, tabW, tabH, 9, _pal.TrackSoft);
            string[] tabs = new string[] { "排除目录 " + _settings.Whitelist.Count, "保护进程 " + _settings.ProtectedProcesses.Count };
            for (int i = 0; i < 2; i++)
            {
                bool active = _whiteTab == i;
                string tid = "white-tab-" + i;
                float sx = tabX + 2 + i * segW;
                if (active)
                {
                    ui.Shadow(sx, tabY + 3, segW - 2, tabH - 6, 7, 2, 14);
                    ui.FillRound(sx, tabY + 3, segW - 2, tabH - 6, 7, _pal.Card);
                    ui.StrokeRound(sx, tabY + 3, segW - 2, tabH - 6, 7, _pal.CardBorder, 1f);
                }
                else if (_hoverId == tid) ui.FillRound(sx, tabY + 3, segW - 2, tabH - 6, 7, UiPainter.Alpha(_pal.Card, 110));
                ui.Text(tabs[i], 12, active, active ? _pal.TextPrimary : _pal.TextSecondary, sx, tabY + 3, segW - 2, tabH - 6, HAlign.Center, VAlign.Middle, false, false, false);
                int capturedTab = i;
                AddHit(tid, sx, tabY + 2, segW - 2, tabH - 4, delegate { _whiteTab = capturedTab; _whiteScroll = 0; Invalidate(); });
            }

            float listTop = y + 82, viewH = 62;
            List<string> items = _whiteTab == 0 ? _settings.Whitelist : _settings.ProtectedProcesses;
            int n = items.Count;
            float rowH = 30, gap = 4, contentH = n * (rowH + gap);
            _whiteScrollMax = Math.Max(0, contentH - viewH);
            _whiteScroll = Clamp(_whiteScroll, 0, _whiteScrollMax);
            float scroll = (float)_whiteScroll;

            if (n == 0)
            {
                ui.FillRound(x + 16, listTop, w - 32, 54, 12, _pal.TrackSoft);
                Icons.Draw(ui.G, _whiteTab == 0 ? "folder" : "shield", x + 28, listTop + 18, 15, _pal.TextTertiary, _s, 1.7f);
                string empty = _whiteTab == 0 ? "尚未添加，内置保护规则已生效" : "尚未添加；前台与带窗口程序仍会自动保护";
                ui.Text(empty, 11.5f, false, _pal.TextSecondary, x + 50, listTop, w - 82, 54, HAlign.Left, VAlign.Middle, true, false, false);
            }
            else
            {
                GraphicsState st = ui.G.Save();
                ui.G.SetClip(ui.Ri(x + 14, listTop, w - 28, viewH));
                RectangleF? oldWhiteHitClip = PushHitClip(x + 14, listTop, w - 28, viewH);
                for (int i = 0; i < n; i++)
                {
                    float ry = listTop + i * (rowH + gap) - scroll;
                    if (ry + rowH < listTop - 2 || ry > listTop + viewH + 2) continue;
                    ui.FillRound(x + 16, ry, w - 32, rowH, 9, _pal.CardAlt);
                    Icons.Draw(ui.G, _whiteTab == 0 ? "folder" : "shield", x + 26, ry + 8, 14, _whiteTab == 0 ? _pal.Accent : _pal.Success, _s, 1.7f);
                    ui.Text(items[i], 12, false, _pal.TextPrimary, x + 47, ry, w - 47 - 62, rowH, HAlign.Left, VAlign.Middle, true, false, false);
                    string rid = (_whiteTab == 0 ? "white-remove-" : "proc-remove-") + i;
                    bool rh = _hoverId == rid;
                    float rx = x + w - 46, ryy = ry + 3;
                    if (rh) ui.FillRound(rx, ryy, 26, 26, 8, _pal.DangerSoft);
                    Icons.Draw(ui.G, "close", rx + 7, ryy + 7, 12, rh ? _pal.Danger : _pal.TextTertiary, _s, 1.9f);
                    int captured = i;
                    if (_whiteTab == 0) AddHit(rid, rx, ryy, 26, 26, delegate { RemoveWhitelistAt(captured); });
                    else AddHit(rid, rx, ryy, 26, 26, delegate { RemoveProtectedProcessAt(captured); });
                }
                PopHitClip(oldWhiteHitClip);
                ui.G.Restore(st);
                if (_whiteScrollMax > 0.5)
                {
                    float tx = x + w - 6;
                    ui.FillRound(tx, listTop + 4, 3, viewH - 8, 1.5f, _pal.Track);
                    float thumbH = Math.Max(22, (float)(viewH * viewH / contentH));
                    float thumbY = listTop + 4 + (float)(_whiteScroll / _whiteScrollMax) * (viewH - 8 - thumbH);
                    ui.FillRound(tx, thumbY, 3, thumbH, 1.5f, _pal.TextTertiary);
                }
            }

            float noteH = WhitelistNoteHeight(ui, w);
            float noteY = y + h - 10 - noteH;
            float by2 = noteY - 26;
            Icons.Draw(ui.G, "shield", x + 18, by2 + 3, 14, _pal.Success, _s, 1.7f);
            ui.Text(_whiteTab == 0 ? "已内置保护" : "自动保护，无需添加", 11.5f, true, _pal.TextSecondary, x + 37, by2, w - 50, 22, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text(WhitelistNoteText(), 11, false, _pal.TextTertiary, x + 18, noteY, w - 36, noteH + 2, HAlign.Left, VAlign.Top, false, true, false);
        }

        private void DrawPrefsCard(UiPainter ui, float x, float y, float w, float h)
        {
            ui.FillRound(x, y, w, h, 16, _pal.Card);
            ui.StrokeRound(x, y, w, h, 16, _pal.CardBorder, 1f);
            ui.Text("偏好设置", 15.5f, true, _pal.TextPrimary, x + 18, y + 12, 140, 28, HAlign.Left, VAlign.Middle, false, false, false);

            // 外观主题
            ui.Text("外观主题", 13.5f, false, _pal.TextPrimary, x + 18, y + 46, 100, 34, HAlign.Left, VAlign.Middle, false, false, false);
            string[] tkeys = new string[] { "light", "dark", "system" };
            string[] tlabels = new string[] { "浅色", "深色", "跟随系统" };
            float[] tws = new float[] { 64, 64, 90 };
            float contW = 218, contH = 34, contX = x + w - 18 - contW, contY = y + 45;
            ui.FillRound(contX, contY, contW, contH, 9, _pal.TrackSoft);
            float sx = contX + 2;
            for (int i = 0; i < 3; i++)
            {
                bool active = _settings.Theme == tkeys[i];
                string id = "theme-" + tkeys[i];
                bool hover = _hoverId == id;
                float sw = tws[i] - 2;
                if (active)
                {
                    ui.Shadow(sx, contY + 3, sw, contH - 6, 7, 2, 14);
                    ui.FillRound(sx, contY + 3, sw, contH - 6, 7, _pal.Card);
                    ui.StrokeRound(sx, contY + 3, sw, contH - 6, 7, _pal.CardBorder, 1f);
                }
                else if (hover) ui.FillRound(sx, contY + 3, sw, contH - 6, 7, UiPainter.Alpha(_pal.Card, 110));
                ui.Text(tlabels[i], 12, active, active ? _pal.TextPrimary : _pal.TextSecondary, sx, contY + 3, sw, contH - 6, HAlign.Center, VAlign.Middle, false, false, false);
                string key = tkeys[i];
                AddHit(id, sx, contY + 2, sw, contH - 4, delegate { SetThemeSetting(key); });
                sx += tws[i];
            }

            // 界面字号（用户可自行放大，解决"字太小"的长期反馈）
            ui.Text("界面字号", 13.5f, false, _pal.TextPrimary, x + 18, y + 86, 100, 32, HAlign.Left, VAlign.Middle, false, false, false);
            string[] fkeys = new string[] { "normal", "large", "xlarge" };
            string[] flabels = new string[] { "标准", "大", "更大" };
            float[] fws = new float[] { 58, 58, 58 };
            float fcontW = 182, fcontH = 32, fcontX = x + w - 18 - fcontW, fcontY = y + 86;
            ui.FillRound(fcontX, fcontY, fcontW, fcontH, 9, _pal.TrackSoft);
            float fsx = fcontX + 2;
            for (int i = 0; i < 3; i++)
            {
                bool active = _settings.FontScale == fkeys[i];
                string fid = "font-" + fkeys[i];
                bool hover = _hoverId == fid;
                float sw = fws[i] - 2;
                if (active)
                {
                    ui.Shadow(fsx, fcontY + 3, sw, fcontH - 6, 7, 2, 14);
                    ui.FillRound(fsx, fcontY + 3, sw, fcontH - 6, 7, _pal.Card);
                    ui.StrokeRound(fsx, fcontY + 3, sw, fcontH - 6, 7, _pal.CardBorder, 1f);
                }
                else if (hover) ui.FillRound(fsx, fcontY + 3, sw, fcontH - 6, 7, UiPainter.Alpha(_pal.Card, 110));
                ui.Text(flabels[i], 12, active, active ? _pal.TextPrimary : _pal.TextSecondary, fsx, fcontY + 3, sw, fcontH - 6, HAlign.Center, VAlign.Middle, false, false, false);
                string fkey = fkeys[i];
                AddHit(fid, fsx, fcontY + 2, sw, fcontH - 4, delegate { SetFontScaleSetting(fkey); });
                fsx += fws[i];
            }

            // 试运行（标题与说明分行，给放大字号留足间距）
            ui.Text("试运行模式", 13.5f, false, _pal.TextPrimary, x + 18, y + 130, 140, 24, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("只在清理时生成报告，不删除任何文件", 11.5f, false, _pal.TextSecondary, x + 18, y + 154, w - 90, 22, HAlign.Left, VAlign.Middle, true, false, false);
            float swx = x + w - 18 - 40, swy = y + 136;
            DrawSwitch(ui, swx, swy, 40, 22, _settings.DryRun, true);
            AddHit("pref-dryrun", swx - 10, swy - 8, 60, 38, delegate { ToggleDryRunSetting(); });

            ui.Line(x + 18, y + 184, x + w - 18, y + 184, _pal.Divider, 1f);

            // 托盘模式（默认关闭）
            ui.Text("关闭窗口时留在托盘", 13.5f, false, _pal.TextPrimary, x + 18, y + 194, 180, 24, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("默认关闭，开启后才会驻留托盘", 11.5f, false, _pal.TextSecondary, x + 18, y + 218, w - 90, 22, HAlign.Left, VAlign.Middle, true, false, false);
            float twx = x + w - 18 - 40, twy = y + 199;
            DrawSwitch(ui, twx, twy, 40, 22, _settings.TrayMode, true);
            AddHit("pref-tray", twx - 10, twy - 8, 60, 38, delegate { ToggleTraySetting(); });
        }

        private void DrawQuarantineCard(UiPainter ui, float x, float y, float w, float h)
        {
            ui.FillRound(x, y, w, h, 20, _pal.Card);
            ui.StrokeRound(x, y, w, h, 20, _pal.CardBorder, 1f);
            ui.Text("可恢复清理", 15.5f, true, _pal.TextPrimary, x + 18, y + 12, 150, 28, HAlign.Left, VAlign.Middle, false, false, false);
            string chip = _settings.RecoverableClean ? "防误删开启" : "直接删除";
            float cw = PillWidth(ui, chip, null, 22, 11, true);
            DrawPill(ui, chip, null, _settings.RecoverableClean ? _pal.SuccessSoft : _pal.WarningSoft, _settings.RecoverableClean ? _pal.Success : _pal.Warning, x + w - 18 - cw, y + 15, 22, 11, true);

            ui.Text("垃圾先移入隔离区", 13.5f, false, _pal.TextPrimary, x + 18, y + 48, 180, 24, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("保留 7 天可还原，原位置同名绝不覆盖", 11.5f, false, _pal.TextSecondary, x + 18, y + 73, w - 86, 22, HAlign.Left, VAlign.Middle, true, false, false);
            ui.Text("副本暂占本盘空间，清空后真正释放", 11f, false, _pal.TextTertiary, x + 18, y + 96, w - 36, 20, HAlign.Left, VAlign.Middle, true, false, false);
            float swx = x + w - 18 - 40, swy = y + 54;
            DrawSwitch(ui, swx, swy, 40, 22, _settings.RecoverableClean, true);
            AddHit("pref-quarantine", swx - 10, swy - 8, 60, 38, delegate { ToggleRecoverableSetting(); });

            float by = y + h - 52, bw = w - 36, bh = 38;
            bool hover = _hoverId == "quarantine-open";
            ui.FillRound(x + 18, by, bw, bh, 10, hover ? _pal.TrackSoft : _pal.CardAlt);
            ui.StrokeRound(x + 18, by, bw, bh, 10, hover ? _pal.CardBorderHover : _pal.CardBorder, 1f);
            Icons.Draw(ui.G, "shield", x + 30, by + 11, 15, _pal.Success, _s, 1.6f);
            ui.Text("隔离区与还原", 12.5f, true, _pal.TextPrimary, x + 52, by, 110, bh, HAlign.Left, VAlign.Middle, true, false, false);
            string countText = _quarantineSummary == null ? "查看" : (Fmt.Count(_quarantineSummary.ItemCount) + " 项");
            ui.Text(countText + " ›", 12, false, _pal.TextSecondary, x + 18 + bw - 104, by, 90, bh, HAlign.Right, VAlign.Middle, true, false, false);
            AddHit("quarantine-open", x + 18, by, bw, bh, delegate { OpenQuarantineManager(); });
        }

        private void DrawDataCard(UiPainter ui, float x, float y, float w, float h)
        {
            ui.FillRound(x, y, w, h, 20, _pal.Card);
            ui.StrokeRound(x, y, w, h, 20, _pal.CardBorder, 1f);
            ui.Text("数据与隐私", 15.5f, true, _pal.TextPrimary, x + 18, y + 12, 140, 28, HAlign.Left, VAlign.Middle, false, false, false);
            string chip = "不联网 · 无遥测";
            float cw = PillWidth(ui, chip, null, 22, 11, true);
            DrawPill(ui, chip, null, _pal.SuccessSoft, _pal.Success, x + w - 18 - cw, y + 15, 22, 11, true);

            ui.Text("数据目录", 11, false, _pal.TextTertiary, x + 18, y + 42, 100, 16, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text(_store.DataDirectory, 11.5f, false, _pal.TextSecondary, x + 18, y + 57, w - 36, 18, HAlign.Left, VAlign.Middle, true, false, false);
            ui.Text("仅保存在本机，历史最多 100 条。", 11.5f, false, _pal.TextSecondary, x + 18, y + 79, w - 36, 18, HAlign.Left, VAlign.Middle, true, false, false);
            if (h >= 168)
                ui.Text("不写注册表，不创建后台服务，也不会自动启动。", 11.5f, false, _pal.TextSecondary, x + 18, y + 97, w - 36, 18, HAlign.Left, VAlign.Middle, true, false, false);

            float by = y + h - 44, bh = 32;
            bool hasHistory = _history.Count > 0;
            float t1w = ui.TextWidth("打开数据目录", 12, false, false);
            float t2w = ui.TextWidth("清空历史", 12, false, false);
            float b2w = Math.Max(90, t2w + 28);
            float maxB1 = Math.Max(80, (x + w - 18 - b2w - 10) - (x + 18));
            float b1w = Math.Min(maxB1, Math.Max(112, t1w + 46));
            float b2x = x + w - 18 - b2w;
            bool h1 = _hoverId == "data-open";
            ui.FillRound(x + 18, by, b1w, bh, 9, h1 ? _pal.TrackSoft : _pal.CardAlt);
            ui.StrokeRound(x + 18, by, b1w, bh, 9, h1 ? _pal.CardBorderHover : _pal.CardBorder, 1f);
            Icons.Draw(ui.G, "folder", x + 30, by + 9, 14, _pal.TextSecondary, _s, 1.6f);
            ui.Text("打开数据目录", 12, false, _pal.TextPrimary, x + 49, by, Math.Max(20, b1w - 40), bh, HAlign.Left, VAlign.Middle, true, false, false);
            AddHit("data-open", x + 18, by, b1w, bh, delegate { OpenDataDirectory(); });

            bool h2 = hasHistory && _hoverId == "data-clear";
            ui.FillRound(b2x, by, b2w, bh, 9, hasHistory ? (h2 ? _pal.Danger : _pal.DangerSoft) : _pal.TrackSoft);
            ui.Text("清空历史", 12, false, hasHistory ? (h2 ? Color.White : _pal.DangerText) : _pal.TextDisabled, b2x, by, b2w, bh, HAlign.Center, VAlign.Middle, true, false, false);
            AddHit("data-clear", b2x, by, b2w, bh, delegate { if (_history.Count > 0) OpenModal(ModalKind.ConfirmClearHistory); }, hasHistory, true);
        }
    }
}