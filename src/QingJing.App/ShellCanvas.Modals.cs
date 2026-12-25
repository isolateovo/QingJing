using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using QingJing.Core;

namespace QingJing.App
{
    public partial class ShellCanvas
    {
        private void DrawModal(UiPainter ui)
        {
            _modalFitActive = false;
            _modalFitK = 1f;
            _modalFitState = null;
            ui.ForceGdiPlus = false;
            switch (_modal)
            {
                case ModalKind.ConfirmClean: DrawConfirmCleanModal(ui); break;
                case ModalKind.CategoryDetail: DrawCategoryDetailModal(ui); break;
                case ModalKind.SafetyInfo: DrawSafetyInfoModal(ui); break;
                case ModalKind.AdminInfo: DrawAdminInfoModal(ui); break;
                case ModalKind.MemoryPlan: DrawMemoryPlanModal(ui); break;
                case ModalKind.RecordDetail: DrawRecordDetailModal(ui); break;
                case ModalKind.ConfirmClearHistory: DrawConfirmClearHistoryModal(ui); break;
                case ModalKind.AdminPurgeConfirm: DrawAdminPurgeConfirmModal(ui); break;
                case ModalKind.Quarantine: DrawQuarantineModal(ui); break;
                case ModalKind.ConfirmClearQuarantine: DrawConfirmClearQuarantineModal(ui); break;
            }
            // 小视口下整个弹窗按比例缩放居中，恢复画布变换
            if (_modalFitActive && _modalFitState != null) ui.G.Restore(_modalFitState);
            _modalFitActive = false;
            ui.ForceGdiPlus = false;
            _modalFitK = 1f;
            _modalFitState = null;
        }

        private void BeginModal(UiPainter ui, float w, float h, out float x, out float y)
        {
            x = (_w - w) / 2f;
            y = (_h - h) / 2f;
            ui.FillRect(0, 0, _w, _h, _pal.Overlay);
            AddHit("modal-backdrop", 0, 0, _w, _h, delegate { CloseModal(); }, true, false);
            // 1366×768 / 高 DPI 等逻辑高度较小时，按比例整体缩放，确保底部确认按钮始终在窗口内
            float k = 1f;
            if (h > _h - 12) k = Math.Min(k, (_h - 12) / h);
            if (w > _w - 12) k = Math.Min(k, (_w - 12) / w);
            if (k < 0.999f)
            {
                _modalFitK = k;
                _modalFitOffX = _w * (1f - k) / 2f;
                _modalFitOffY = _h * (1f - k) / 2f;
                _modalFitState = ui.G.Save();
                // UiPainter 内部已把逻辑坐标乘 _s 变为物理像素，因此 GDI+ 变换（物理空间）的平移量也必须乘 _s；
                // 命中热区仍保存在逻辑空间，使用未乘 _s 的 _modalFitOffX/Y，两套空间映射到同一物理位置。
                ui.G.TranslateTransform(_modalFitOffX * _s, _modalFitOffY * _s);
                ui.G.ScaleTransform(k, k);
                ui.ForceGdiPlus = true;
                _modalFitActive = true;
            }
            ui.Shadow(x, y, w, h, 22, 18, 80);
            ui.FillRound(x, y, w, h, 22, _pal.ModalBg);
            ui.StrokeRound(x, y, w, h, 22, _pal.CardBorder, 1f);
            AddHit("modal-body", x, y, w, h, delegate { }, true, false);
        }

        private void DrawModalClose(UiPainter ui, float x, float y, string id)
        {
            float s = 32;
            bool hover = _hoverId == id;
            if (hover) ui.FillRound(x, y, s, s, 9, _pal.TrackSoft);
            Icons.Draw(ui.G, "close", x + 9, y + 9, 14, hover ? _pal.TextPrimary : _pal.TextSecondary, _s, 1.7f);
            AddHit(id, x, y, s, s, delegate { CloseModal(); });
        }

        private void DrawModalButton(UiPainter ui, string id, float x, float y, float w, float h, string label, string icon,
            bool primary, bool danger, bool enabled, Action onClick)
        {
            bool hover = enabled && _hoverId == id;
            Color fg;
            if (!enabled)
            {
                ui.FillRound(x, y, w, h, 12, _pal.TrackSoft);
                ui.StrokeRound(x, y, w, h, 12, _pal.Divider, 1f);
                fg = _pal.TextTertiary;
            }
            else if (primary)
            {
                Color c1 = danger ? _pal.Danger : _pal.Accent;
                Color c2 = UiPainter.Blend(c1, Color.White, _pal.IsDark ? 0.06f : 0.12f);
                if (hover) c1 = UiPainter.Blend(c1, Color.Black, _pal.IsDark ? 0.10f : 0.08f);
                ui.Shadow(x, y, w, h, 12, 4, 24);
                ui.GradRound(x, y, w, h, 12, c1, c2, 0f);
                fg = Color.White;
            }
            else
            {
                ui.FillRound(x, y, w, h, 12, hover ? _pal.TrackSoft : _pal.CardAlt);
                ui.StrokeRound(x, y, w, h, 12, hover ? _pal.CardBorderHover : _pal.CardBorder, 1f);
                fg = _pal.TextPrimary;
            }
            float px = 13.5f;
            float tw = ui.TextWidth(label, px, true, false);
            float iw = string.IsNullOrEmpty(icon) ? 0 : 15;
            float gap = string.IsNullOrEmpty(icon) ? 0 : 7;
            float sx = x + (w - (tw + iw + gap)) / 2f;
            if (!string.IsNullOrEmpty(icon))
                Icons.Draw(ui.G, icon, sx, y + (h - iw) / 2f, iw, primary && enabled ? Color.White : (enabled ? fg : _pal.TextTertiary), _s, 1.8f);
            ui.Text(label, px, true, fg, sx + iw + gap, y, tw + 6, h, HAlign.Left, VAlign.Middle, false, false, false);
            if (enabled && onClick != null) AddHit(id, x, y, w, h, onClick);
        }

        // ---------------- 确认清理 ----------------

        private void DrawConfirmCleanModal(UiPainter ui)
        {
            if (_scanReport == null) { CloseModal(); return; }
            List<CategoryScanResult> sel = new List<CategoryScanResult>();
            foreach (CategoryScanResult c in _scanReport.Categories)
                if (_selected.Contains(c.Definition.Kind) && c.HasCleanable) sel.Add(c);
            if (sel.Count == 0) { CloseModal(); return; }

            bool hasHigh = HasSelectedHighRisk();
            bool dry = _pendingDryRun;
            long bytes = 0; int files = 0;
            foreach (CategoryScanResult c in sel) { bytes += c.TotalBytes; files += c.TotalCount; }

            float w = 620;
            float listH = sel.Count * 38 - 4;
            float extraH = hasHigh ? 112 : 32;
            float h = 90 + 64 + 12 + listH + 12 + extraH + 72;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            // 头部
            ui.FillRound(ix, y + 22, 42, 42, 13, hasHigh ? _pal.DangerSoft : _pal.AccentSoft);
            Icons.Draw(ui.G, hasHigh ? "warning" : "trash", ix + 10, y + 32, 22, hasHigh ? _pal.Danger : _pal.Accent, _s, 1.8f);
            ui.Text(dry ? "确认模拟清理？" : "确认清理所选项目？", 19, true, _pal.TextPrimary, ix + 54, y + 13, iw - 96, 32, HAlign.Left, VAlign.Middle, false, false, false);
            string subTitle = dry ? "模拟模式只生成报告，不会删除任何文件。" :
                (_settings.RecoverableClean ? "文件先移入隔离区（7 天可还原）；回收站清空不可恢复。" : "垃圾文件将永久删除且不可恢复；回收站同样不可恢复。");
            ui.Text(subTitle, 12.5f, false, _pal.TextSecondary, ix + 54, y + 48, iw - 96, 24, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            // 摘要块
            float sy = y + 90;
            ui.FillRound(ix, sy, iw, 64, 14, _pal.AccentSoft);
            string modeLabel = dry ? "模拟清理" : (_settings.RecoverableClean ? "可恢复清理（进隔离区）" : "永久清理（不可恢复）");
            ui.Text(modeLabel, 11.5f, false, _pal.TextSecondary, ix + 18, sy + 9, iw - 250, 18, HAlign.Left, VAlign.Middle, true, false, false);
            ui.Text(sel.Count + " 类 · " + Fmt.Count(files) + " 个文件", 14.5f, true, _pal.TextPrimary, ix + 18, sy + 28, iw - 230, 26, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("约 " + Fmt.Bytes(bytes), 22, true, _pal.Accent, ix + iw - 238, sy, 220, 64, HAlign.Right, VAlign.Middle, false, false, false);

            // 类别列表
            float ry = sy + 76;
            for (int i = 0; i < sel.Count; i++)
            {
                CategoryScanResult c = sel[i];
                float rowY = ry + i * 38;
                ui.FillRound(ix, rowY, iw, 34, 10, _pal.CardAlt);
                float rcw = DrawRiskChip(ui, c.Definition.Risk, ix + 10, rowY + 7, 20);
                // 名称与路径各占固定列，名称超长时省略；避免大字号下相邻的两段文字相碰。
                float nameX = ix + 10 + rcw + 8;
                float descX = ix + 190;
                float amountX = ix + iw - 92;
                float nameW = Math.Max(60, descX - 10 - nameX);
                ui.Text(c.Definition.Name, 13, true, _pal.TextPrimary, nameX, rowY, nameW, 34, HAlign.Left, VAlign.Middle, true, false, false);
                string desc = c.Definition.IsRecycleBin ? "清空回收站 · 内容不可恢复" : ScopeText(c);
                ui.Text(desc, 11.5f, false, _pal.TextTertiary, descX, rowY, Math.Max(40, amountX - 8 - descX), 34, HAlign.Left, VAlign.Middle, true, false, false);
                ui.Text(Fmt.Bytes(c.TotalBytes), 13, true, _pal.TextPrimary, amountX, rowY, 80, 34, HAlign.Right, VAlign.Middle, false, false, true);
            }

            float afterY = ry + listH + 12;
            if (hasHigh)
            {
                ui.FillRound(ix, afterY, iw, 102, 12, _pal.DangerSoft);
                Icons.Draw(ui.G, "warning", ix + 14, afterY + 12, 18, _pal.Danger, _s, 1.8f);
                ui.Text("已选择高风险项：回收站", 13, true, _pal.DangerText, ix + 40, afterY + 8, iw - 56, 22, HAlign.Left, VAlign.Middle, false, false, false);
                // 说明文字单独占一行并允许换行，避免大字号下与下方勾选框重叠。
                ui.Text("中风险项在本次总确认中一并确认；回收站清空后无法恢复，需单独勾选。", 11.5f, false, _pal.TextSecondary, ix + 40, afterY + 31, iw - 60, 32, HAlign.Left, VAlign.Top, true, true, false);
                bool ah = _hoverId == "ack-high";
                float bx = ix + 38, by = afterY + 70;
                if (ah) ui.FillRound(bx - 4, by - 2, 318, 26, 8, UiPainter.Alpha(_pal.Card, 120));
                DrawCheckBox(ui, bx, by, 20, _ackHighRisk, true);
                ui.Text("我已了解风险，确认清理回收站", 12.5f, true, _ackHighRisk ? _pal.DangerText : _pal.TextPrimary, bx + 29, by - 2, 280, 26, HAlign.Left, VAlign.Middle, false, false, false);
                AddHit("ack-high", bx - 6, by - 4, 310, 30, delegate { _ackHighRisk = !_ackHighRisk; Invalidate(); });
            }
            else
            {
                Icons.Draw(ui.G, "shield", ix, afterY + 6, 15, _pal.Success, _s, 1.7f);
                ui.Text("7 天内修改、个人目录、Git 仓库、云同步目录与占用文件均已自动排除；勾选中风险项并点击确认即视为已完成确认。", 11.5f, false, _pal.TextSecondary, ix + 22, afterY, iw - 24, 38, HAlign.Left, VAlign.Top, true, true, false);
            }

            // 底部
            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            string note = dry ? "模拟模式 · 不会删除任何文件" :
                (hasHigh ? "回收站不可恢复，其余进隔离区" : (_settings.RecoverableClean ? "进隔离区 · 7天内可还原" : "永久删除 · 不可恢复"));
            bool can = !hasHigh || _ackHighRisk;
            string primaryLabel = dry ? "开始模拟清理" : (hasHigh ? "确认清理（含回收站）" : "确认清理");
            string primaryIcon = dry ? "document" : "check";
            float cw = 96;
            float bw = Math.Max(hasHigh ? 178 : 138, ui.TextWidth(primaryLabel, 13.5f, true, false) + 38 + (string.IsNullOrEmpty(primaryIcon) ? 0 : 22));
            float by2 = footerY + 11, bh = 42;
            ui.Text(note, 11.5f, false, hasHigh ? _pal.DangerText : _pal.TextTertiary, ix, footerY + 12, Math.Max(60, iw - bw - cw - 34), 40, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalButton(ui, "modal-cancel", ix + iw - bw - 10 - cw, by2, cw, bh, "返回检查", null, false, false, true, delegate { CloseModal(); });
            DrawModalButton(ui, "modal-confirm-clean", ix + iw - bw, by2, bw, bh, primaryLabel, primaryIcon, true, hasHigh, can, delegate { ConfirmCleanExecute(); });
        }

        // ---------------- 分类详情 ----------------

        private void DrawCategoryDetailModal(UiPainter ui)
        {
            if (_detailCat == null) { CloseModal(); return; }
            CategoryScanResult c = _detailCat;
            CategoryDefinition def = c.Definition;
            float w = 620, h = 628;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.TileBgFor((int)def.Kind));
            Icons.Draw(ui.G, def.IconKey, ix + 10, y + 32, 22, _pal.TileFgFor((int)def.Kind), _s, 1.9f);
            ui.Text(def.Name, 19, true, _pal.TextPrimary, ix + 54, y + 13, iw - 100, 32, HAlign.Left, VAlign.Middle, false, false, false);
            DrawRiskChip(ui, def.Risk, ix + 54, y + 50, 20);
            string riskShort = def.RiskNote;
            float chipW = 58;
            ui.Text(riskShort, 11.5f, false, _pal.TextSecondary, ix + 54 + chipW + 8, y + 46, iw - 54 - chipW - 8 - 42, 28, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");
            ui.Text(def.Description, 12.5f, false, _pal.TextSecondary, ix, y + 82, iw, 42, HAlign.Left, VAlign.Top, false, true, false);

            // 三个指标
            float sy = y + 132, sw = (iw - 20) / 3f, sh = 64;
            string err = c.Error;
            DrawMiniStat(ui, ix, sy, sw, sh, "预计占用", Fmt.Bytes(c.TotalBytes), _pal.TextPrimary);
            DrawMiniStat(ui, ix + sw + 10, sy, sw, sh, "可清理数量", Fmt.Count(c.TotalCount) + " 个", _pal.TextPrimary);
            DrawMiniStat(ui, ix + (sw + 10) * 2, sy, sw, sh, "保护性跳过", Fmt.Count(c.TotalSkipped) + " 项", c.TotalSkipped > 0 ? _pal.Warning : _pal.TextPrimary);

            if (!string.IsNullOrEmpty(err))
            {
                ui.FillRound(ix, y + 204, iw, 30, 9, _pal.WarningSoft);
                Icons.Draw(ui.G, "info", ix + 10, y + 212, 14, _pal.Warning, _s, 1.7f);
                ui.Text(Fmt.Elide(err, 78), 11.5f, false, _pal.Warning, ix + 30, y + 204, iw - 40, 30, HAlign.Left, VAlign.Middle, true, false, false);
            }

            float cy = y + 210;
            if (string.IsNullOrEmpty(err)) cy = y + 208;
            else cy = y + 244;

            // 路径范围
            ui.Text("允许扫描的路径范围", 13, true, _pal.TextPrimary, ix, cy, 220, 22, HAlign.Left, VAlign.Middle, false, false, false);
            float py = cy + 26;
            int shownPaths = Math.Min(3, c.Targets.Count);
            if (c.Targets.Count == 0)
            {
                ui.Text("没有解析到可扫描的目录。", 12, false, _pal.TextTertiary, ix, py, iw, 22, HAlign.Left, VAlign.Middle, false, false, false);
            }
            for (int i = 0; i < shownPaths; i++)
            {
                Icons.Draw(ui.G, "folder", ix, py + 4, 13, _pal.TextTertiary, _s, 1.6f);
                ui.Text(c.Targets[i].Label, 11.5f, false, _pal.TextSecondary, ix + 20, py, iw - 20, 22, HAlign.Left, VAlign.Middle, true, false, false);
                py += 22;
            }
            if (c.Targets.Count > shownPaths)
                ui.Text("…… 另外还有 " + (c.Targets.Count - shownPaths) + " 处目录，均已应用相同保护规则", 11.5f, false, _pal.TextTertiary, ix + 20, py, iw - 20, 22, HAlign.Left, VAlign.Middle, true, false, false);

            float secY = y + 330;
            ui.Text("扫描时保护性跳过的原因", 13, true, _pal.TextPrimary, ix, secY, 240, 22, HAlign.Left, VAlign.Middle, false, false, false);
            float ry = secY + 26;
            if (c.SkippedReasons.Count == 0)
            {
                Icons.Draw(ui.G, "check", ix, ry + 4, 13, _pal.Success, _s, 2.0f);
                ui.Text("没有触发跳过规则。", 12, false, _pal.TextSecondary, ix + 20, ry, iw - 40, 22, HAlign.Left, VAlign.Middle, false, false, false);
            }
            else
            {
                int k = 0;
                foreach (KeyValuePair<string, int> kv in c.SkippedReasons.OrderByDescending(v => v.Value))
                {
                    if (k >= 3) break;
                    float rx = ix + (k % 2) * (iw / 2f);
                    float ryy = ry + (k / 2) * 26;
                    ui.FillCircle(rx + 4, ryy + 11, 2.5f, _pal.Warning);
                    ui.Text(kv.Key + "  " + Fmt.Count(kv.Value) + " 项", 12, false, _pal.TextSecondary, rx + 14, ryy, iw / 2f - 24, 22, HAlign.Left, VAlign.Middle, true, false, false);
                    k++;
                }
                if (c.SkippedReasons.Count > 3)
                    ui.Text("另有 " + (c.SkippedReasons.Count - 3) + " 种跳过原因已计入总数", 11, false, _pal.TextTertiary, ix, ry + 54, iw, 18, HAlign.Left, VAlign.Middle, false, false, false);
            }

            float sy2 = y + 432;
            ui.Text("文件示例", 13, true, _pal.TextPrimary, ix, sy2, 220, 22, HAlign.Left, VAlign.Middle, false, false, false);
            float fy = sy2 + 26;
            if (c.Files.Count == 0)
            {
                string msg = def.IsRecycleBin ? "回收站项目由系统接口整体查询与清空，不逐个列出文件。" : "这个类别目前没有符合清理条件的文件。";
                ui.Text(msg, 12, false, _pal.TextTertiary, ix, fy, iw, 22, HAlign.Left, VAlign.Middle, false, false, false);
            }
            else
            {
                int n = Math.Min(4, c.Files.Count);
                for (int i = 0; i < n; i++)
                {
                    FileCandidate f = c.Files[i];
                    string line = "·  " + f.Path;
                    ui.Text(line, 11, false, _pal.TextSecondary, ix, fy + i * 22, iw, 20, HAlign.Left, VAlign.Middle, true, false, false);
                }
                if (c.Files.Count > n)
                    ui.Text("…… 共 " + Fmt.Count(c.Files.Count) + " 个文件，这里只显示前 " + n + " 个", 11, false, _pal.TextTertiary, ix, fy + n * 22, iw, 20, HAlign.Left, VAlign.Middle, false, false, false);
            }
            if (c.Truncated)
                ui.Text("注意：该类触及扫描规模上限，部分深层目录或文件未纳入本次结果。", 11.5f, false, _pal.Warning, ix, fy + 92, iw, 20, HAlign.Left, VAlign.Middle, false, false, false);

            ui.Text("源目录说明：" + def.SourceNote, 11, false, _pal.TextTertiary, ix, y + h - 86, iw, 18, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalButton(ui, "modal-ok", ix + iw - 104, y + h - 58, 104, 38, "知道了", null, true, false, true, delegate { CloseModal(); });
        }

        private void DrawMiniStat(UiPainter ui, float x, float y, float w, float h, string label, string value, Color valueColor)
        {
            ui.FillRound(x, y, w, h, 12, _pal.CardAlt);
            ui.Text(label, 11, false, _pal.TextTertiary, x + 14, y + 8, w - 28, 18, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text(value, 15, true, valueColor, x + 14, y + 28, w - 28, 26, HAlign.Left, VAlign.Middle, true, false, true);
        }

        // ---------------- 安全规则说明 ----------------

        private void DrawSafetyInfoModal(UiPainter ui)
        {
            float w = 630, h = 528;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.SuccessSoft);
            Icons.Draw(ui.G, "shield", ix + 10, y + 32, 22, _pal.Success, _s, 1.8f);
            ui.Text("轻净如何做到不误删？", 19, true, _pal.TextPrimary, ix + 54, y + 13, iw - 100, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("六条规则同时生效；无法确认时保持原样并说明原因。", 12.5f, false, _pal.TextSecondary, ix + 54, y + 48, iw - 90, 24, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            string[] titles = new string[]
            {
                "正向白名单", "个人文件保护区", "Git 与云同步目录", "最近 7 天保护", "清理前再次复核", "本地可追溯"
            };
            string[] texts = new string[]
            {
                "只扫描七类明确的缓存或临时目录，不在用户目录里“猜”哪些是垃圾。",
                "桌面、文档、下载、图片、视频、音乐、程序目录永远不进入扫描范围。",
                "路径中检测到 .git、OneDrive、Dropbox、iCloud、百度网盘等会直接跳过。",
                "最近 7 天内修改过的文件一律保留，避免动到正在使用的数据。",
                "确认后才执行；逐文件复查范围、占用与修改时间，只删单个文件。",
                "不联网、不写注册表；操作写入本地记录与审计日志。"
            };
            float ly = y + 86;
            for (int i = 0; i < 6; i++)
            {
                float ry = ly + i * 58;
                ui.FillCircle(ix + 11, ry + 14, 10, _pal.AccentSoft);
                Icons.Draw(ui.G, "check", ix + 5, ry + 8, 12, _pal.Accent, _s, 2.0f);
                ui.Text((i + 1) + ". " + titles[i], 13, true, _pal.TextPrimary, ix + 30, ry + 1, 220, 24, HAlign.Left, VAlign.Middle, false, false, false);
                ui.Text(texts[i], 12, false, _pal.TextSecondary, ix + 30, ry + 25, iw - 34, 22, HAlign.Left, VAlign.Middle, true, false, false);
            }

            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            ui.Text("当前另有 " + _settings.Whitelist.Count + " 个自定义排除目录。清理范围始终可在确认页逐项核对。", 11.5f, false, _pal.TextTertiary, ix, footerY + 12, iw - 128, 40, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalButton(ui, "modal-ok", ix + iw - 108, footerY + 11, 108, 40, "知道了", null, true, false, true, delegate { CloseModal(); });
        }

        // ---------------- 管理员模式说明 ----------------

        private void DrawAdminInfoModal(UiPainter ui)
        {
            float w = 610, h = 524;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.AccentSoft);
            Icons.Draw(ui.G, "shield", ix + 10, y + 32, 22, _pal.Accent, _s, 1.8f);
            ui.Text("管理员深度释放", 19, true, _pal.TextPrimary, ix + 54, y + 13, iw - 100, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("多一点释放，但需要你通过 Windows UAC 明确授权。", 12.5f, false, _pal.TextSecondary, ix + 54, y + 48, iw - 100, 24, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            // 对比卡
            float cy = y + 86, cw = (iw - 12) / 2f, ch = 138;
            ui.FillRound(ix, cy, cw, ch, 14, _pal.CardAlt);
            ui.StrokeRound(ix, cy, cw, ch, 14, _pal.CardBorder, 1f);
            ui.FillCircle(ix + 22, cy + 24, 10, _pal.SuccessSoft);
            Icons.Draw(ui.G, "check", ix + 16, cy + 18, 12, _pal.Success, _s, 2.0f);
            ui.Text("普通模式（默认）", 13.5f, true, _pal.TextPrimary, ix + 40, cy + 12, cw - 52, 24, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("回收当前权限可访问的用户进程工作集。\n无需管理员权限，日常一键释放足够安全省心。", 12, false, _pal.TextSecondary, ix + 16, cy + 44, cw - 32, 86, HAlign.Left, VAlign.Top, false, true, false);

            float x2 = ix + cw + 12;
            ui.FillRound(x2, cy, cw, ch, 14, _pal.AccentSoft);
            ui.StrokeRound(x2, cy, cw, ch, 14, _pal.AccentBorder, 1f);
            ui.FillCircle(x2 + 22, cy + 24, 10, _pal.Card);
            Icons.Draw(ui.G, "lightning", x2 + 16, cy + 18, 12, _pal.Accent, _s, 1.8f);
            ui.Text("管理员深度模式", 13.5f, true, _pal.TextPrimary, x2 + 40, cy + 12, cw - 52, 24, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("额外回收系统备用列表与文件缓存（清后其它程序重读文件可能短暂变慢）。\n不结束进程，不改虚拟内存。", 12, false, _pal.TextSecondary, x2 + 16, cy + 44, cw - 32, 86, HAlign.Left, VAlign.Top, false, true, false);

            // 原因说明
            float ry = cy + ch + 12;
            ui.FillRound(ix, ry, iw, 96, 14, _pal.TrackSoft);
            Icons.Draw(ui.G, "info", ix + 14, ry + 14, 16, _pal.Accent, _s, 1.7f);
            ui.Text("为什么需要管理员权限？", 13, true, _pal.TextPrimary, ix + 38, ry + 10, iw - 52, 24, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("系统备用列表与系统文件缓存受 Windows 保护，只有管理员令牌才能调用回收接口。轻净不会静默提权：只有你点击下方按钮，并在 UAC 窗口同意后，才会以管理员身份重新打开。",
                12, false, _pal.TextSecondary, ix + 38, ry + 34, iw - 54, 56, HAlign.Left, VAlign.Top, false, true, false);

            Icons.Draw(ui.G, "shield", ix + 2, ry + 108, 14, _pal.Success, _s, 1.7f);
            ui.Text("不会做什么：不结束进程 · 不改虚拟内存 · 不改服务 · 不触碰联想电脑管家", 11.5f, false, _pal.TextSecondary, ix + 22, ry + 104, iw - 24, 24, HAlign.Left, VAlign.Middle, true, false, false);

            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            float bw2 = 122, bw1 = 184;
            float adminNoteW = Math.Max(120, iw - bw1 - 10 - bw2 - 16);
            ui.Text("UAC 可随时取消。", 11.5f, false, _pal.TextTertiary, ix, footerY + 12, adminNoteW, 40, HAlign.Left, VAlign.Middle, false, false, false);
            DrawModalButton(ui, "modal-cancel", ix + iw - bw1 - 10 - bw2, footerY + 11, bw2, 40, "继续普通模式", null, false, false, true, delegate { CloseModal(); });
            DrawModalButton(ui, "admin-launch", ix + iw - bw1, footerY + 11, bw1, 40, "以管理员身份重启", "shield", true, false, true, delegate { RequestAdminMode(); });
        }

        // ---------------- 内存释放候选 ----------------

        private void DrawMemoryPlanModal(UiPainter ui)
        {
            float w = 588, h = 632;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;
            MemoryPlan p = _memPlan;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.AccentSoft);
            Icons.Draw(ui.G, "shield", ix + 10, y + 32, 22, _pal.Accent, _s, 1.8f);
            ui.Text("释放候选", 19, true, _pal.TextPrimary, ix + 54, y + 13, iw - 100, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("只整理无顶层窗口的后台进程工作集，不结束任何进程。", 12.5f, false, _pal.TextSecondary, ix + 54, y + 48, iw - 100, 24, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            float sy = y + 86;
            ui.FillRound(ix, sy, iw, 66, 14, _pal.AccentSoft);
            if (p == null)
            {
                Icons.Draw(ui.G, "refresh", ix + 18, sy + 24, 18, _pal.TextSecondary, _s, 1.7f);
                ui.Text("正在分析候选进程，请稍候…", 13, false, _pal.TextSecondary, ix + 46, sy, iw - 60, 66, HAlign.Left, VAlign.Middle, false, false, false);
            }
            else
            {
                string[] labs = new string[] { "预计可释放（保守估算）", "候选后台进程", "工作集合计" };
                string[] vals = new string[] { "约 " + Fmt.Bytes(p.EstimatedBytes), p.CandidateCount + " 个", Fmt.Bytes(p.CandidateWorkingSetBytes) };
                float col = iw / 3f;
                for (int i = 0; i < 3; i++)
                {
                    float cx0 = ix + col * i + 18;
                    ui.Text(labs[i], 11, false, _pal.TextSecondary, cx0, sy + 9, col - 24, 18, HAlign.Left, VAlign.Middle, false, false, false);
                    ui.Text(vals[i], 16, true, i == 0 ? _pal.Accent : _pal.TextPrimary, cx0, sy + 30, col - 24, 26, HAlign.Left, VAlign.Middle, true, false, i == 0);
                }
            }

            float ly = y + 168;
            ui.Text("候选后台进程（按占用排序）", 13, true, _pal.TextPrimary, ix, ly, 260, 22, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("PID / 工作集", 11, false, _pal.TextTertiary, ix + iw - 150, ly, 150, 22, HAlign.Right, VAlign.Middle, false, false, false);
            float ry = ly + 28;
            int show = 0;
            if (p != null)
            {
                long maxWs = p.Candidates.Count > 0 ? Math.Max(1, p.Candidates[0].WorkingSetBytes) : 1;
                show = Math.Min(6, p.Candidates.Count);
                for (int i = 0; i < show; i++)
                {
                    MemoryCandidate c = p.Candidates[i];
                    float rowY = ry + i * 36;
                    ui.FillRound(ix, rowY, iw, 32, 9, _pal.CardAlt);
                    ui.FillRound(ix + 8, rowY + 5, 22, 22, 7, _pal.TileBgFor((i % 6) + 1));
                    Icons.Draw(ui.G, "chip", ix + 13, rowY + 10, 12, _pal.TileFgFor((i % 6) + 1), _s, 1.7f);
                    string name = Fmt.Elide(c.Name, 26);
                    ui.Text(name, 12.5f, true, _pal.TextPrimary, ix + 38, rowY, 150, 32, HAlign.Left, VAlign.Middle, true, false, false);
                    float barX = ix + 192, barW = iw - 192 - 152, barY = rowY + 13, barH = 6;
                    ui.FillRound(barX, barY, barW, barH, 3, _pal.Track);
                    float fw = Math.Max(4, barW * (float)c.WorkingSetBytes / maxWs);
                    ui.FillRound(barX, barY, fw, barH, 3, UiPainter.Alpha(_pal.Accent, _pal.IsDark ? 200 : 170));
                    ui.Text("PID " + c.ProcessId, 11, false, _pal.TextTertiary, ix + iw - 150, rowY, 62, 32, HAlign.Left, VAlign.Middle, false, false, true);
                    ui.Text(Fmt.Bytes(c.WorkingSetBytes), 12, true, _pal.TextPrimary, ix + iw - 82, rowY, 74, 32, HAlign.Right, VAlign.Middle, true, false, true);
                }
                if (show == 0)
                {
                    ui.FillRound(ix, ry, iw, 54, 12, _pal.TrackSoft);
                    Icons.Draw(ui.G, "check", ix + 18, ry + 19, 15, _pal.Success, _s, 2.0f);
                    ui.Text("当前没有需要整理的后台进程，内存已经很清爽。", 12.5f, false, _pal.TextSecondary, ix + 44, ry, iw - 60, 54, HAlign.Left, VAlign.Middle, false, false, false);
                }
                else if (p.CandidateCount > show)
                {
                    ui.Text("…… 另外还有 " + (p.CandidateCount - show) + " 个较小的后台进程，未在此列出", 11, false, _pal.TextTertiary, ix, ry + show * 36 + 2, iw, 18, HAlign.Left, VAlign.Middle, false, false, false);
                }
            }

            // 已保护对象
            float py = y + 440;
            ui.FillRound(ix, py, iw, 76, 12, _pal.SuccessSoft);
            Icons.Draw(ui.G, "shield", ix + 14, py + 10, 16, _pal.Success, _s, 1.8f);
            ui.Text("这些程序不会被整理，更不会被结束", 12.5f, true, _pal.TextPrimary, ix + 38, py + 6, iw - 52, 22, HAlign.Left, VAlign.Middle, false, false, false);
            string prot = p == null ? "正在统计…" :
                "前台程序 " + p.ForegroundProtected + " · 带窗口程序（含游戏）" + p.VisibleWindowProtected + " · 系统关键进程 " + p.CriticalProtected +
                " · 保护名单 " + p.WhitelistProtected + " · 权限不足 " + p.Inaccessible;
            // 允许换行，避免放大字号后“权限不足”等统计被省略
            ui.Text(prot, 11.5f, false, _pal.TextSecondary, ix + 38, py + 27, iw - 54, 40, HAlign.Left, VAlign.Middle, true, true, false);

            ui.Text("预计释放量按候选工作集总和的 20% 保守估算，实际以释放前后系统“可用内存”差值为准；也可能因系统同时分配内存而小于预计值。",
                10.5f, false, _pal.TextTertiary, ix, py + 84, iw, 34, HAlign.Left, VAlign.Top, false, true, false);

            float footerY = y + h - 62;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            DrawModalButton(ui, "modal-ok", ix + iw - 108, footerY + 12, 108, 38, "知道了", null, true, false, true, delegate { CloseModal(); });
        }

        // ---------------- 记录详情 ----------------

        private void DrawRecordDetailModal(UiPainter ui)
        {
            if (_detailEntry == null) { CloseModal(); return; }
            if (_detailEntry.Type == "memory") DrawMemoryRecordModal(ui, _detailEntry);
            else DrawCleanRecordModal(ui, _detailEntry);
        }

        private void DrawCleanRecordModal(UiPainter ui, HistoryEntry e)
        {
            float w = 668, h = 640;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;
            bool dry = e.DryRun;

            ui.FillRound(ix, y + 22, 42, 42, 13, dry ? _pal.WarningSoft : _pal.AccentSoft);
            Icons.Draw(ui.G, dry ? "document" : "sparkle", ix + 10, y + 32, 22, dry ? _pal.Warning : _pal.Accent, _s, 1.8f);
            ui.Text("清理记录", 19, true, _pal.TextPrimary, ix + 54, y + 13, 160, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text(e.Id + " · " + e.Time, 11.5f, false, _pal.TextTertiary, ix + 54, y + 48, iw - 190, 24, HAlign.Left, VAlign.Middle, true, false, false);
            string badge = dry ? "模拟模式 · 未删除" : "已执行";
            float bw = PillWidth(ui, badge, null, 24, 11, true);
            DrawPill(ui, badge, null, dry ? _pal.WarningSoft : _pal.SuccessSoft, dry ? _pal.Warning : _pal.Success, ix + iw - bw - 40, y + 24, 24, 11, true);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            // 摘要条
            float sy = y + 84;
            ui.FillRound(ix, sy, iw, 64, 14, _pal.AccentSoft);
            float col = iw / 3f;
            string[] labels = new string[] { dry ? "将清理文件" : "已清理文件", dry ? "模拟可释放" : "释放空间", "安全跳过" };
            string[] vals = new string[] { Fmt.Count(e.CleanedCount) + " 个", Fmt.Bytes(e.CleanedBytes), Fmt.Count(e.SkippedCount) + " 项" };
            for (int i = 0; i < 3; i++)
            {
                float cx0 = ix + col * i + 18;
                ui.Text(labels[i], 11, false, _pal.TextSecondary, cx0, sy + 8, col - 24, 18, HAlign.Left, VAlign.Middle, false, false, false);
                ui.Text(vals[i], 16, true, i == 1 ? _pal.Accent : _pal.TextPrimary, cx0, sy + 28, col - 24, 26, HAlign.Left, VAlign.Middle, true, false, i == 1);
            }

            // 分类结果（最多 7 行）
            float cy = y + 164;
            ui.Text("分类结果", 13, true, _pal.TextPrimary, ix, cy, 150, 22, HAlign.Left, VAlign.Middle, false, false, false);
            float ry = cy + 26;
            int n = e.Categories.Count;
            for (int i = 0; i < n; i++)
            {
                HistoryCategory c = e.Categories[i];
                float rowY = ry + i * 29;
                bool selected = c.Selected;
                bool cleaned = c.CleanedCount > 0;
                ui.FillRound(ix, rowY, iw, 26, 8, i == 0 ? _pal.CardAlt : UiPainter.Alpha(_pal.CardAlt, 170));
                ui.FillCircle(ix + 13, rowY + 13, 3, selected ? _pal.Accent : _pal.TextDisabled);
                ui.Text(c.Name, 12.5f, true, selected ? _pal.TextPrimary : _pal.TextSecondary, ix + 24, rowY, 112, 26, HAlign.Left, VAlign.Middle, true, false, false);
                string mid; Color mc = _pal.TextSecondary; string right; Color rc = _pal.TextTertiary;
                if (!selected) { mid = "未选择 · 未改动"; mc = _pal.TextTertiary; right = "—"; }
                else if (cleaned) { mid = (dry ? "将清理 " : "已清理 ") + Fmt.Count(c.CleanedCount) + " 个" + (c.SkippedCount > 0 ? " · 跳过 " + Fmt.Count(c.SkippedCount) + " 项" : ""); right = Fmt.Bytes(c.CleanedBytes); rc = dry ? _pal.Accent : _pal.Success; }
                else if (!string.IsNullOrEmpty(c.Error)) { mid = c.Error; mc = _pal.Warning; right = c.SkippedCount > 0 ? "跳过 " + Fmt.Count(c.SkippedCount) + " 项" : "未执行"; rc = _pal.Warning; }
                else if (c.SkippedCount > 0) { mid = "已保护跳过 " + Fmt.Count(c.SkippedCount) + " 项"; right = "跳过"; }
                else { mid = "没有可清理的内容"; mc = _pal.TextTertiary; right = "—"; }
                ui.Text(mid, 11.5f, false, mc, ix + 140, rowY, iw - 140 - 100, 26, HAlign.Left, VAlign.Middle, true, false, false);
                ui.Text(right, 12, true, rc, ix + iw - 92, rowY, 80, 26, HAlign.Right, VAlign.Middle, true, false, false);
            }

            // 跳过原因
            float ky = ry + Math.Max(1, n) * 29 + 10;
            ui.Text("保护性跳过原因", 13, true, _pal.TextPrimary, ix, ky, 180, 22, HAlign.Left, VAlign.Middle, false, false, false);
            string skipLine = "没有被跳过的项目。";
            if (e.SkippedReasons != null && e.SkippedReasons.Count > 0)
            {
                List<string> parts = new List<string>();
                foreach (KeyValuePair<string, int> kv in e.SkippedReasons.OrderByDescending(v => v.Value).Take(5))
                    parts.Add(kv.Key + " " + Fmt.Count(kv.Value) + " 项");
                skipLine = string.Join(" · ", parts.ToArray());
                if (e.SkippedReasons.Count > 5) skipLine += " 等";
            }
            ui.Text(skipLine, 11.5f, false, _pal.TextSecondary, ix, ky + 24, iw, 40, HAlign.Left, VAlign.Top, true, true, false);

            // 删除记录示例
            float py = ky + 70;
            List<string> samples = new List<string>();
            foreach (HistoryCategory c in e.Categories)
            {
                foreach (string p in c.SamplePaths)
                {
                    samples.Add(p);
                    if (samples.Count >= 4) break;
                }
                if (samples.Count >= 4) break;
            }
            string sampleTitle = dry ? "模拟清理文件示例" : "删除记录示例";
            ui.Text(sampleTitle + "（共 " + Fmt.Count(e.CleanedCount) + " 个，显示前 " + Math.Min(4, samples.Count) + " 个）", 13, true, _pal.TextPrimary, ix, py, iw, 22, HAlign.Left, VAlign.Middle, false, false, false);
            if (samples.Count == 0)
            {
                ui.Text("本次没有产生删除记录。", 11.5f, false, _pal.TextTertiary, ix, py + 26, iw, 20, HAlign.Left, VAlign.Middle, false, false, false);
            }
            else
            {
                for (int i = 0; i < samples.Count; i++)
                    ui.Text("·  " + samples[i], 11, false, _pal.TextSecondary, ix, py + 26 + i * 20, iw, 18, HAlign.Left, VAlign.Middle, true, false, false);
            }

            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            ui.Text("完整逐文件记录见数据目录 audit.log", 11.5f, false, _pal.TextTertiary, ix, footerY + 12, iw - 130, 40, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalButton(ui, "modal-ok", ix + iw - 106, footerY + 11, 106, 40, "知道了", null, true, false, true, delegate { CloseModal(); });
        }

        // ---------------- 管理员系统级回收确认 ----------------

        private void DrawAdminPurgeConfirmModal(UiPainter ui)
        {
            float w = 560, h = 330;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;
            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.AccentSoft);
            Icons.Draw(ui.G, "shield", ix + 10, y + 32, 22, _pal.Accent, _s, 1.8f);
            ui.Text("管理员深度释放确认", 19, true, _pal.TextPrimary, ix + 54, y + 13, iw - 96, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("将执行与普通模式相同的后台工作集整理，并额外请求系统回收缓存。", 12.5f, false, _pal.TextSecondary, ix + 54, y + 48, iw - 96, 24, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            ui.FillRound(ix, y + 86, iw, 132, 14, _pal.CardAlt);
            ui.StrokeRound(ix, y + 86, iw, 132, 14, _pal.CardBorder, 1f);
            string[] lines = new string[]
            {
                "• 额外请求清空全机备用列表与文件缓存：其他程序（含游戏）可能短时变慢，随后会自动重建",
                "• 不会结束任何进程，不会修改虚拟内存、服务或启动项",
                "• 仅在本次点击“确认”后执行一次；下次释放会再次询问"
            };
            for (int i = 0; i < lines.Length; i++)
                ui.Text(lines[i], 12.5f, false, _pal.TextSecondary, ix + 16, y + 96 + i * 38, iw - 32, 32, HAlign.Left, VAlign.Middle, true, false, false);

            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            ui.Text("管理员模式 · 系统级缓存回收", 11.5f, false, _pal.TextTertiary, ix, footerY + 12, iw - 300, 40, HAlign.Left, VAlign.Middle, false, false, false);
            float bw = 168, cw = 96, by2 = footerY + 11, bh = 42;
            DrawModalButton(ui, "modal-cancel", ix + iw - bw - 10 - cw, by2, cw, bh, "取消", null, false, false, true, delegate { CloseModal(); });
            DrawModalButton(ui, "admin-purge-confirm", ix + iw - bw, by2, bw, bh, "确认并开始释放", "lightning", true, false, true, delegate
            {
                _adminPurgeApproved = true;
                CloseModal();
                StartMemoryRelease();
            });
        }

        private void DrawMemoryRecordModal(UiPainter ui, HistoryEntry e)
        {
            float w = 570, h = 482;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.SuccessSoft);
            Icons.Draw(ui.G, "lightning", ix + 10, y + 32, 22, _pal.Success, _s, 1.8f);
            ui.Text("内存释放记录", 19, true, _pal.TextPrimary, ix + 54, y + 13, 200, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text(e.Id + " · " + e.Time, 11.5f, false, _pal.TextTertiary, ix + 54, y + 48, iw - 190, 24, HAlign.Left, VAlign.Middle, true, false, false);
            string mode = string.IsNullOrEmpty(e.Mode) ? (e.AdminMode ? "管理员深度模式" : "普通模式") : e.Mode;
            float bw = PillWidth(ui, mode, "shield", 24, 11, true);
            DrawPill(ui, mode, "shield", e.AdminMode ? _pal.AccentSoft : _pal.TrackSoft, e.AdminMode ? _pal.Accent : _pal.TextSecondary, ix + iw - bw - 40, y + 24, 24, 11, true);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            float sy = y + 84;
            ui.FillRound(ix, sy, iw, 74, 14, e.FreedBytes > 0 ? _pal.SuccessSoft : _pal.TrackSoft);
            ui.Text("本次释放（可用内存变化）", 11.5f, false, _pal.TextSecondary, ix + 18, sy + 10, 240, 18, HAlign.Left, VAlign.Middle, false, false, false);
            string big = e.FreedBytes > 0 ? "+" + Fmt.Bytes(e.FreedBytes) : (e.FreedBytes < 0 ? "-" + Fmt.Bytes(-e.FreedBytes) : "0 B");
            ui.Text(big, 26, true, e.FreedBytes > 0 ? _pal.Success : _pal.TextPrimary, ix + 18, sy + 28, 220, 38, HAlign.Left, VAlign.Middle, false, false, true);
            ui.Text("整理 " + e.TrimmedProcesses + " 个进程的工作集", 12, false, _pal.TextSecondary, ix + iw - 210, sy, 192, 74, HAlign.Right, VAlign.Middle, false, false, false);

            // 前后对比表
            float ty = y + 178;
            ui.Text("释放前后对比", 13, true, _pal.TextPrimary, ix, ty, 180, 22, HAlign.Left, VAlign.Middle, false, false, false);
            float colW = (iw - 20) / 3f;
            float ry = ty + 28;
            DrawMiniStat(ui, ix, ry, colW, 62, "可用内存 · 释放前", Fmt.Bytes(e.BeforeAvailable), _pal.TextPrimary);
            DrawMiniStat(ui, ix + colW + 10, ry, colW, 62, "可用内存 · 释放后", Fmt.Bytes(e.AfterAvailable), _pal.TextPrimary);
            DrawMiniStat(ui, ix + (colW + 10) * 2, ry, colW, 62, "已用内存变化", Fmt.Bytes(e.BeforeUsed) + " → " + Fmt.Bytes(e.AfterUsed), _pal.TextPrimary);

            float ly = ry + 78;
            string[] rows = new string[]
            {
                "物理内存总量：" + Fmt.Bytes(e.TotalMemory),
                "整理进程数量：" + e.TrimmedProcesses + " 个（未结束任何进程）",
                "管理员能力：" + (e.AdminMode ? "已请求回收备用列表与系统文件缓存" : "普通模式未启用（无需管理员权限）")
            };
            for (int i = 0; i < rows.Length; i++)
            {
                Icons.Draw(ui.G, i == 2 && !e.AdminMode ? "lock" : "check", ix, ly + i * 26 + 6, 13, i == 2 && !e.AdminMode ? _pal.TextTertiary : _pal.Success, _s, 1.9f);
                ui.Text(rows[i], 12, false, _pal.TextSecondary, ix + 22, ly + i * 26, iw - 24, 24, HAlign.Left, VAlign.Middle, true, false, false);
            }
            if (!string.IsNullOrEmpty(e.Note))
                ui.Text(e.Note, 11.5f, false, _pal.TextTertiary, ix, ly + 82, iw, 36, HAlign.Left, VAlign.Top, true, true, false);

            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            ui.Text("不结束进程 · 不修改虚拟内存 · 不改系统设置", 11.5f, false, _pal.TextTertiary, ix, footerY + 12, iw - 130, 40, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalButton(ui, "modal-ok", ix + iw - 106, footerY + 11, 106, 40, "知道了", null, true, false, true, delegate { CloseModal(); });
        }

        // ---------------- 清空历史确认 ----------------

        private void DrawConfirmClearHistoryModal(UiPainter ui)
        {
            float w = 480, h = 286;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.DangerSoft);
            Icons.Draw(ui.G, "trash", ix + 10, y + 32, 22, _pal.Danger, _s, 1.8f);
            ui.Text("清空历史记录？", 18, true, _pal.TextPrimary, ix + 54, y + 11, iw - 96, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("界面中的记录将全部移除", 12.5f, false, _pal.TextSecondary, ix + 54, y + 49, iw - 96, 24, HAlign.Left, VAlign.Middle, false, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            ui.FillRound(ix, y + 86, iw, 84, 14, _pal.CardAlt);
            ui.Text("将删除 " + _history.Count + " 条操作记录。逐文件审计日志 audit.log 会继续保留，方便追溯；历史记录清空后不可恢复。",
                12.5f, false, _pal.TextSecondary, ix + 18, y + 96, iw - 36, 64, HAlign.Left, VAlign.Middle, true, true, false);

            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            ui.Text("审计日志不会被删除", 11.5f, false, _pal.TextTertiary, ix, footerY + 12, 190, 40, HAlign.Left, VAlign.Middle, false, false, false);
            DrawModalButton(ui, "modal-cancel", ix + iw - 96 - 10 - 64, footerY + 11, 64, 40, "取消", null, false, false, true, delegate { CloseModal(); });
            DrawModalButton(ui, "confirm-clear-history", ix + iw - 104, footerY + 11, 104, 40, "清空记录", null, true, true, true, delegate { ConfirmClearHistory(); });
        }

        // ---------------- 隔离区与还原 ----------------

        private void DrawQuarantineModal(UiPainter ui)
        {
            float w = 760, h = 568;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.SuccessSoft);
            Icons.Draw(ui.G, "shield", ix + 10, y + 32, 22, _pal.Success, _s, 1.8f);
            ui.Text("隔离区与还原", 19, true, _pal.TextPrimary, ix + 54, y + 13, iw - 120, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("文件先保存在这里再彻底清除；还原时原位置已有同名文件绝不覆盖。", 12.5f, false, _pal.TextSecondary, ix + 54, y + 48, iw - 96, 24, HAlign.Left, VAlign.Middle, true, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "q-close");

            QuarantineSummary summary = _quarantineSummary;
            float sy = y + 82;
            ui.FillRound(ix, sy, iw, 64, 14, _pal.AccentSoft);
            string headLine = summary == null ? "正在读取隔离区…" : ("当前隔离区共 " + Fmt.Count(summary.ItemCount) + " 个文件 · " + Fmt.Bytes(summary.TotalBytes));
            ui.Text(headLine, 14.5f, true, _pal.TextPrimary, ix + 18, sy + 8, iw - 36, 25, HAlign.Left, VAlign.Middle, true, false, false);
            int keepDays = summary != null ? summary.RetentionDays : 7;
            string subLine = _quarantineBusy
                ? "正在执行还原 / 清理操作，请稍候（期间请勿关闭程序）…"
                : ("保留 " + keepDays + " 天后自动彻底清除 · 清空后真正释放磁盘 · 还原操作记入审计日志");
            ui.Text(subLine, 11.5f, false, _quarantineBusy ? _pal.Accent : _pal.TextSecondary, ix + 18, sy + 35, iw - 36, 22, HAlign.Left, VAlign.Middle, true, false, false);

            List<string> batchOrder = new List<string>();
            Dictionary<string, List<QuarantineItemInfo>> groups = new Dictionary<string, List<QuarantineItemInfo>>(StringComparer.Ordinal);
            if (summary != null)
            {
                foreach (QuarantineItemInfo it in summary.Items)
                {
                    string b = string.IsNullOrEmpty(it.BatchId) ? "unknown" : it.BatchId;
                    List<QuarantineItemInfo> g;
                    if (!groups.TryGetValue(b, out g)) { g = new List<QuarantineItemInfo>(); groups[b] = g; batchOrder.Add(b); }
                    g.Add(it);
                }
            }

            const int pageSize = 4;
            int batchCount = batchOrder.Count;
            int totalPages = Math.Max(1, (batchCount + pageSize - 1) / pageSize);
            if (_quarantinePage < 0) _quarantinePage = 0;
            if (_quarantinePage >= totalPages) _quarantinePage = totalPages - 1;

            float bodyY = sy + 80;
            if (summary == null)
            {
                ui.FillRound(ix, bodyY, iw, 316, 14, _pal.CardAlt);
                ui.Text("正在后台读取隔离区记录，请稍候…", 13.5f, false, _pal.TextSecondary, ix + 24, bodyY, iw - 48, 316, HAlign.Center, VAlign.Middle, true, false, false);
            }
            else if (batchCount == 0)
            {
                ui.FillRound(ix, bodyY, iw, 316, 14, _pal.CardAlt);
                Icons.Draw(ui.G, "shield", ix + (iw - 34) / 2f, bodyY + 74, 34, _pal.Success, _s, 1.7f);
                ui.Text("隔离区目前是空的", 15, true, _pal.TextPrimary, ix + 24, bodyY + 122, iw - 48, 28, HAlign.Center, VAlign.Middle, false, false, false);
                ui.Text("开启「可恢复清理」后，清理的垃圾会先移到这里。\n7 天内误删了有用的东西，回到这里点一下就能放回原处。",
                    12.5f, false, _pal.TextSecondary, ix + 48, bodyY + 164, iw - 96, 64, HAlign.Center, VAlign.Top, true, true, false);
            }
            else
            {
                int start = _quarantinePage * pageSize;
                int end = Math.Min(batchCount, start + pageSize);
                for (int i = start; i < end; i++)
                {
                    string bKey = batchOrder[i];
                    List<QuarantineItemInfo> items = groups[bKey];
                    long bBytes = 0;
                    DateTime newest = items[0].StoredUtc, oldest = items[0].StoredUtc;
                    foreach (QuarantineItemInfo it in items)
                    {
                        bBytes += it.Size;
                        if (it.StoredUtc > newest) newest = it.StoredUtc;
                        if (it.StoredUtc < oldest) oldest = it.StoredUtc;
                    }
                    float rowY = bodyY + (i - start) * 80f;
                    ui.FillRound(ix, rowY, iw, 70, 12, _pal.CardAlt);
                    ui.StrokeRound(ix, rowY, iw, 70, 12, _pal.CardBorder, 1f);

                    string title = newest.ToLocalTime().ToString("MM-dd HH:mm") + " 清理批次 · " + Fmt.Count(items.Count) + " 个文件";
                    ui.Text(title, 13.5f, true, _pal.TextPrimary, ix + 16, rowY + 10, iw - 152, 24, HAlign.Left, VAlign.Middle, true, false, false);

                    string sampleName = "";
                    try { sampleName = Path.GetFileName(items[0].OriginalPath) ?? ""; } catch { }
                    string ageHint = items.Count > 1 ? ("等，最早 " + oldest.ToLocalTime().ToString("MM-dd HH:mm")) : "";
                    string line2 = Fmt.Bytes(bBytes) + " · 例：" + sampleName + (string.IsNullOrEmpty(sampleName) ? "" : " ") + ageHint;
                    ui.Text(line2, 11.5f, false, _pal.TextTertiary, ix + 16, rowY + 38, iw - 152, 22, HAlign.Left, VAlign.Middle, true, false, false);

                    string captureBatch = bKey;
                    DrawModalButton(ui, "q-restore-b" + (i - start), ix + iw - 122, rowY + 17, 108, 36, "还原这批", null, true, false, !_quarantineBusy,
                        delegate { RunQuarantineAction("batch", captureBatch); });
                }
            }

            float footerY = y + h - 72;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            float by2 = footerY + 14, bh = 42;
            // 左侧分页控件
            DrawModalButton(ui, "q-prev", ix, by2, 82, bh, "上一页", null, false, false, !_quarantineBusy && _quarantinePage > 0,
                delegate { if (_quarantinePage > 0) { _quarantinePage--; Invalidate(); } });
            ui.Text((_quarantinePage + 1) + " / " + totalPages + " 页", 12, false, _pal.TextSecondary, ix + 86, by2, 64, bh, HAlign.Center, VAlign.Middle, false, false, false);
            DrawModalButton(ui, "q-next", ix + 154, by2, 82, bh, "下一页", null, false, false, !_quarantineBusy && _quarantinePage < totalPages - 1,
                delegate { _quarantinePage++; Invalidate(); });

            // 右侧主操作
            bool hasItems = summary != null && summary.ItemCount > 0;
            DrawModalButton(ui, "q-clear", ix + iw - 162 - 10 - 136, by2, 136, bh, "清空隔离区", null, false, true, hasItems && !_quarantineBusy,
                delegate { OpenModal(ModalKind.ConfirmClearQuarantine); });
            string allLabel = _quarantineBusy ? "处理中…" : "一键全部还原";
            DrawModalButton(ui, "q-restore-all", ix + iw - 162, by2, 162, bh, allLabel, null, true, false, hasItems && !_quarantineBusy,
                delegate { RunQuarantineAction("all", null); });
        }

        private void DrawConfirmClearQuarantineModal(UiPainter ui)
        {
            float w = 500, h = 302;
            float x, y;
            BeginModal(ui, w, h, out x, out y);
            float ix = x + 26, iw = w - 52;

            ui.FillRound(ix, y + 22, 42, 42, 13, _pal.DangerSoft);
            Icons.Draw(ui.G, "trash", ix + 10, y + 32, 22, _pal.Danger, _s, 1.8f);
            ui.Text("清空隔离区？", 18, true, _pal.TextPrimary, ix + 54, y + 11, iw - 96, 32, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("将永久删除备份副本，无法撤销", 12.5f, false, _pal.TextSecondary, ix + 54, y + 49, iw - 96, 24, HAlign.Left, VAlign.Middle, false, false, false);
            DrawModalClose(ui, x + w - 48, y + 18, "modal-close");

            QuarantineSummary s = _quarantineSummary;
            string txt = "将永久删除隔离区内的全部备份副本（约 " + (s != null ? Fmt.Count(s.ItemCount) + " 个文件，共 " + Fmt.Bytes(s.TotalBytes) : "读取中") +
                         "）。这不会改动其他位置的原文件，但清空后这些备份就无法还原了。";
            ui.FillRound(ix, y + 86, iw, 102, 14, _pal.CardAlt);
            ui.Text(txt, 12.5f, false, _pal.TextSecondary, ix + 18, y + 94, iw - 36, 86, HAlign.Left, VAlign.Middle, true, true, false);

            float footerY = y + h - 64;
            ui.Line(ix, footerY, ix + iw, footerY, _pal.Divider, 1f);
            DrawModalButton(ui, "modal-cancel", ix + iw - 96 - 10 - 116, footerY + 11, 96, 40, "保留隔离", null, false, false, true,
                delegate { OpenModal(ModalKind.Quarantine); });
            DrawModalButton(ui, "confirm-clear-quarantine", ix + iw - 116, footerY + 11, 116, 40, "确认清空", null, true, true, true,
                delegate { RunQuarantineAction("clear", null); });
        }
    }
}