using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using QingJing.Core;

namespace QingJing.App
{
    /// <summary>
    /// 界面命中与导航的自动化冒烟测试（随 --ui-self-test 运行，随 -WithTests 执行）。
    /// 只做离屏绘制与导航/弹窗点击，不启动扫描、不删除文件、不触发内存释放。
    /// </summary>
    internal static class UiSelfTest
    {
        public static int Run(string reportPath)
        {
            List<string> lines = new List<string>();
            bool ok = true;
            string tmp = Path.Combine(Path.GetTempPath(), "QingJing-uitest-" + Guid.NewGuid().ToString("N"));
            ShellCanvas canvas = null;
            try
            {
                Directory.CreateDirectory(tmp);
                ConfigStore store = new ConfigStore(tmp);
                SettingsData settings = new SettingsData();
                store.SaveSettings(settings);
                // 与正式启动路径保持一致：先应用设置里的字号倍率，否则测的是错误的默认字号。
                UiMetrics.SetFontScale(settings.FontScale);
                canvas = new ShellCanvas(store, settings, "clean");

                using (Bitmap bmp = new Bitmap(1800, 1200))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    Check(ref ok, lines, "绘制：垃圾清理页", Paint(canvas, g, 1179, 760, 1.5f));
                    Check(ref ok, lines, "命中：存在侧边栏 内存释放", canvas.HasHitForTest("nav-memory"));
                    Check(ref ok, lines, "命中：存在侧边栏 记录与设置", canvas.HasHitForTest("nav-records"));
                    Check(ref ok, lines, "点击：垃圾清理 → 内存释放", canvas.ClickHitForTest("nav-memory") && canvas.CurrentPage == Page.Memory);

                    Check(ref ok, lines, "绘制：内存释放页（含紧凑布局）", Paint(canvas, g, 1179, 760, 1.5f));
                    Check(ref ok, lines, "点击：内存释放 → 记录与设置", canvas.ClickHitForTest("nav-records") && canvas.CurrentPage == Page.Records);

                    Check(ref ok, lines, "绘制：记录与设置页", Paint(canvas, g, 1179, 760, 1.5f));
                    Check(ref ok, lines, "点击：记录与设置 → 垃圾清理", canvas.ClickHitForTest("nav-clean") && canvas.CurrentPage == Page.Clean);
                    Paint(canvas, g, 1179, 760, 1.5f);
                    canvas.ClickHitForTest("nav-records");
                    Paint(canvas, g, 1179, 760, 1.5f);
                    Check(ref ok, lines, "点击：主题切换为深色", canvas.ClickHitForTest("theme-dark") && canvas.Settings.Theme == "dark");
                    Paint(canvas, g, 1179, 760, 1.5f);
                    Check(ref ok, lines, "点击：主题跟随系统", canvas.ClickHitForTest("theme-system") && canvas.Settings.Theme == "system");
                    Paint(canvas, g, 1179, 760, 1.5f);
                    Check(ref ok, lines, "命中：存在界面字号 更大", canvas.HasHitForTest("font-xlarge"));
                    Check(ref ok, lines, "点击：界面字号切换为更大", canvas.ClickHitForTest("font-xlarge") && canvas.Settings.FontScale == "xlarge" && UiMetrics.FontScaleMode == "xlarge" && Math.Abs(UiMetrics.UserFontScale - UiMetrics.FontScaleFor("xlarge")) < 0.0001f);
                    Check(ref ok, lines, "绘制：更大字号下记录页不异常", Paint(canvas, g, 1179, 760, 1.5f));
                    Check(ref ok, lines, "点击：界面字号恢复为默认大", canvas.ClickHitForTest("font-large") && canvas.Settings.FontScale == "large" && UiMetrics.FontScaleMode == "large" && Math.Abs(UiMetrics.UserFontScale - UiMetrics.FontScaleFor("large")) < 0.0001f);
                    Paint(canvas, g, 1179, 760, 1.5f);

                    // 可恢复清理（隔离区）开关与管理弹窗：右栏滚动后操作，绝不触碰真实用户目录（data-dir 为本测试自建临时目录）
                    for (int k = 0; k < 12; k++) canvas.WheelLogicalForTest(900, 400, -1);
                    Check(ref ok, lines, "隔离区：右栏滚动后可恢复清理开关进入可视区域", Paint(canvas, g, 1179, 760, 1.5f) && canvas.HasHitForTest("pref-quarantine") && canvas.HasHitForTest("quarantine-open"));
                    Check(ref ok, lines, "隔离区：开关可关闭（允许高级用户选择直接删除）", canvas.ClickHitForTest("pref-quarantine") && !canvas.Settings.RecoverableClean);
                    Check(ref ok, lines, "隔离区：开关恢复为默认开启（安全默认值）", canvas.ClickHitForTest("pref-quarantine") && canvas.Settings.RecoverableClean);
                    Check(ref ok, lines, "隔离区：点击「隔离区与还原」打开专属管理弹窗", canvas.ClickHitForTest("quarantine-open") && Paint(canvas, g, 1179, 760, 1.5f) && canvas.HasHitForTest("q-close") && canvas.HitCenterInsideViewportForTest("q-close"));
                    Check(ref ok, lines, "隔离区：空隔离区时还原与清空按钮禁用不可误点", !canvas.HasHitForTest("q-restore-all") && !canvas.HasHitForTest("q-clear"));
                    Check(ref ok, lines, "隔离区：小视口下管理弹窗整体缩放且关闭按钮中心仍在窗口内", Paint(canvas, g, 942, 502, 1.45f) && canvas.HasHitForTest("q-close") && canvas.HitCenterInsideViewportForTest("q-close"));
                    Check(ref ok, lines, "隔离区：点击关闭按钮关闭管理弹窗", canvas.ClickHitForTest("q-close") && Paint(canvas, g, 1179, 760, 1.5f) && !canvas.HasHitForTest("q-close"));

                    Check(ref ok, lines, "点击：记录与设置 → 垃圾清理（返回）", canvas.ClickHitForTest("nav-clean") && canvas.CurrentPage == Page.Clean);

                    // 小视口下弹窗缩放与命中
                    Check(ref ok, lines, "绘制：小视口垃圾清理页（942×502 逻辑）", Paint(canvas, g, 942, 502, 1.45f));
                    Check(ref ok, lines, "点击：打开保护规则弹窗", canvas.ClickHitForTest("hero-secondary"));
                    Check(ref ok, lines, "绘制：小视口缩放弹窗", Paint(canvas, g, 942, 502, 1.45f));
                    Check(ref ok, lines, "命中：缩放弹窗内 知道了 按钮", canvas.HasHitForTest("modal-ok"));
                    Check(ref ok, lines, "缩放弹窗内 知道了 按钮中心位于窗口可视范围内", canvas.HitCenterInsideViewportForTest("modal-ok"));
                    Check(ref ok, lines, "点击：关闭缩放弹窗", canvas.ClickHitForTest("modal-ok"));
                    Check(ref ok, lines, "绘制：关闭弹窗后恢复页面", Paint(canvas, g, 942, 502, 1.45f));
                    Check(ref ok, lines, "命中：弹窗已关闭", !canvas.HasHitForTest("modal-ok"));

                    // 三个侧边栏项退出后都不能再触发数组越界：再次完整走一遍
                    Check(ref ok, lines, "回归：再次切换到内存释放", canvas.ClickHitForTest("nav-memory") && canvas.CurrentPage == Page.Memory);
                    Paint(canvas, g, 942, 502, 1.45f);
                    Check(ref ok, lines, "回归：再次切换到记录与设置", canvas.ClickHitForTest("nav-records") && canvas.CurrentPage == Page.Records);
                    Paint(canvas, g, 942, 502, 1.45f);
                    Check(ref ok, lines, "记录页：小视口下滚出视口的底部按钮不可误点", !canvas.HasHitForTest("data-open"));
                    for (int k = 0; k < 12; k++) canvas.WheelLogicalForTest(850, 300, -1);
                    Paint(canvas, g, 942, 502, 1.45f);
                    Check(ref ok, lines, "记录页：右栏滚动后数据目录按钮进入可视区域", canvas.HasHitForTest("data-open") && canvas.HitCenterInsideViewportForTest("data-open"));
                    Check(ref ok, lines, "回归：再次切换到垃圾清理", canvas.ClickHitForTest("nav-clean") && canvas.CurrentPage == Page.Clean);

                    // 停止按钮可见性、点击触发令牌取消与状态复位（纯 UI 模拟，不启动任何后台清理或内存释放）
                    canvas.SimulateCleaningBusyForTest();
                    Paint(canvas, g, 1179, 760, 1.5f);
                    Check(ref ok, lines, "清理停止：Cleaning 状态下显示停止按钮且中心在窗口内", canvas.HasHitForTest("cancel-clean") && canvas.HitCenterInsideViewportForTest("cancel-clean"));
                    Check(ref ok, lines, "清理停止：点击后触发取消令牌且按钮禁用防连点",
                        canvas.ClickHitForTest("cancel-clean") && canvas.CleanCancelTriggeredForTest && Paint(canvas, g, 1179, 760, 1.5f) && !canvas.HasHitForTest("cancel-clean"));
                    canvas.ResetBusySimulationForTest();

                    canvas.SimulateMemBusyForTest();
                    Paint(canvas, g, 1179, 760, 1.5f);
                    Check(ref ok, lines, "内存停止：整理进行中显示停止按钮且中心在窗口内", canvas.HasHitForTest("mem-cancel") && canvas.HitCenterInsideViewportForTest("mem-cancel"));
                    Check(ref ok, lines, "内存停止：点击后设置取消令牌且不启动新整理", canvas.ClickHitForTest("mem-cancel") && canvas.MemCancelTriggeredForTest);
                    canvas.ResetBusySimulationForTest();
                }
            }
            catch (Exception ex)
            {
                ok = false;
                lines.Add("FAIL  未捕获异常：" + ex);
            }
            finally
            {
                try { if (canvas != null) { canvas.StopForTest(); canvas.Dispose(); } } catch { }
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            }

            lines.Insert(0, ok ? "RESULT: UI self-test passed" : "RESULT: UI self-test FAILED");
            string text = string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine;
            if (!string.IsNullOrEmpty(reportPath))
            {
                try { File.WriteAllText(reportPath, text, new UTF8Encoding(false)); } catch { }
            }
            return ok ? 0 : 1;
        }

        private static bool Paint(ShellCanvas canvas, Graphics g, float w, float h, float scale)
        {
            try
            {
                canvas.PaintForTest(g, w, h, scale);
                return canvas.HitCountForTest > 0;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("绘制抛出异常：" + ex.Message, ex);
            }
        }

        private static void Check(ref bool ok, List<string> lines, string name, bool pass)
        {
            if (!pass) ok = false;
            lines.Add((pass ? "PASS  " : "FAIL  ") + name);
        }
    }
}