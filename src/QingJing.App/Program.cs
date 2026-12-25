using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using QingJing.Core;

namespace QingJing.App
{
    internal static class Program
    {
        private const string MutexName = "Local\\QingJing.SingleInstance.v1";
        private const string ActivateEventName = "Local\\QingJing.Activate.v1";
        private const string ExitForElevationEventName = "Local\\QingJing.ExitForElevation.v1";

        [STAThread]
        private static int Main(string[] args)
        {
            string page = "clean";
            string renderDir = null;
            string dataDirOverride = null;
            string uiSelfTestReport = null;
            bool fromElevate = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--page" && i + 1 < args.Length) { page = args[++i].ToLowerInvariant(); }
                else if (a == "--render-previews" && i + 1 < args.Length) { renderDir = args[++i]; }
                else if (a == "--data-dir" && i + 1 < args.Length) { dataDirOverride = args[++i]; }
                else if (a == "--ui-self-test") { uiSelfTestReport = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[++i] : ""; }
                else if (a == "--from-elevate") { fromElevate = true; }
            }
            if (page != "clean" && page != "memory" && page != "records") page = "clean";

            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
                {
                    ShowFatal(e.Exception);
                };
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // 预览渲染与 UI 自测：不解析/探测/写入正式数据目录，也不占用正式单实例锁，
                // 确保测试与截图流程与真实用户数据、正在运行的窗口完全隔离。
                if (!string.IsNullOrEmpty(renderDir))
                {
                    int n = ShellCanvas.ExportPreviews(renderDir);
                    return n > 0 ? 0 : 1;
                }
                if (uiSelfTestReport != null)
                {
                    return UiSelfTest.Run(uiSelfTestReport);
                }

                string appDir = AppDomain.CurrentDomain.BaseDirectory;
                string dataDir = string.IsNullOrEmpty(dataDirOverride) ? ConfigStore.ResolvePortableDirectory(appDir) : dataDirOverride;
                Directory.CreateDirectory(dataDir);

                // 单实例保护：防止双击多次或普通+管理员双开导致 settings/history 读写竞争与审计日志互相挤占。
                // 重复双击时激活已有窗口；提权交接时通知旧实例退出并等待其释放互斥体。
                Mutex singleMutex = new Mutex(false, MutexName);
                EventWaitHandle activateEvent = null, exitEvent = null;
                FileStream fallbackLock = null;
                bool mutexOwned = false;
                try
                {
                    try { activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName); } catch { }
                    try { exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitForElevationEventName); } catch { }

                    bool mutexFailed = false;
                    mutexOwned = TryAcquireMutex(singleMutex, 0, out mutexFailed);
                    if (!mutexOwned && !mutexFailed && fromElevate)
                    {
                        for (int i = 0; i < 50 && !mutexOwned; i++)
                        {
                            TrySignalNamedEvent(ExitForElevationEventName);
                            Thread.Sleep(200);
                            mutexOwned = TryAcquireMutex(singleMutex, 0, out mutexFailed);
                            if (mutexFailed) break;
                        }
                    }
                    bool owned = mutexOwned;
                    if (mutexFailed)
                    {
                        // 命名互斥体因 ACL/权限异常而不可访问时，不再静默放行（否则可双开并踩写 settings/history/audit）。
                        // 退化为数据目录独占锁文件：能创建则视为唯一实例；被其他实例占用则按重复启动处理。
                        try
                        {
                            fallbackLock = new FileStream(Path.Combine(dataDir, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                            owned = true;
                        }
                        catch (System.IO.IOException) { owned = false; }
                        catch { owned = true; } // 数据目录也不可写时恢复原降级：不阻止软件打开（此时本就不应写入任何数据）
                    }
                    if (!owned)
                    {
                        if (!fromElevate) TrySignalNamedEvent(ActivateEventName);
                        else MessageBox.Show("已有轻净窗口正在运行（可能正在执行清理或释放任务），请稍后再试。",
                            "轻净控制台", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return 0;
                    }

                    ConfigStore store = new ConfigStore(dataDir);
                    SettingsData settings = store.LoadSettings();
                    UiMetrics.SetFontScale(settings.FontScale);
                    try
                    {
                        using (MainForm form = new MainForm(store, settings, page, activateEvent, exitEvent))
                        {
                            Application.Run(form);
                        }
                    }
                    finally
                    {
                        TryReleaseMutex(singleMutex, mutexOwned);
                    }
                    return 0;
                }
                finally
                {
                    if (fallbackLock != null) try { fallbackLock.Dispose(); } catch { }
                    if (activateEvent != null) try { activateEvent.Dispose(); } catch { }
                    if (exitEvent != null) try { exitEvent.Dispose(); } catch { }
                    try { singleMutex.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                ShowFatal(ex);
                return 1;
            }
        }

        private static bool TryAcquireMutex(Mutex m, int millisecondsTimeout, out bool mutexFailed)
        {
            mutexFailed = false;
            try
            {
                return m.WaitOne(millisecondsTimeout);
            }
            catch (AbandonedMutexException)
            {
                // 前一个持有者异常退出（遗弃互斥体）：当前线程已获得所有权。
                return true;
            }
            catch
            {
                // ACL 等原因无法访问命名互斥体：标记为失败，由调用方退化为数据目录独占锁文件（不再静默放行）。
                mutexFailed = true;
                return false;
            }
        }

        private static void TryReleaseMutex(Mutex m, bool owned)
        {
            if (!owned) return;
            try { m.ReleaseMutex(); } catch { }
        }

        private static void TrySignalNamedEvent(string name)
        {
            try
            {
                EventWaitHandle h = EventWaitHandle.OpenExisting(name);
                using (h) { h.Set(); }
            }
            catch { }
        }

        private static void ShowFatal(Exception ex)
        {
            try
            {
                string logDir = Path.Combine(Path.GetTempPath(), "QingJing");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + ex + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
            try
            {
                MessageBox.Show("轻净遇到问题：" + ex.Message + "\n\n不会删除任何文件，你可以安全关闭后重试。",
                    "轻净控制台", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }
    }
}