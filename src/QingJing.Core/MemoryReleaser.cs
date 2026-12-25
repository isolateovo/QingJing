using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace QingJing.Core
{
    /// <summary>
    /// 安全内存释放（参考 Mem Reduct / Windows Memory Cleaner 的公开思路，独立实现）：
    /// - 只整理“没有任何顶层窗口（含最小化到托盘/隐藏窗口）的后台进程”的工作集，绝不结束任何进程；
    /// - 前台进程、拥有顶层窗口的程序（包括窗口化/无边框游戏及最小化到托盘的软件）、系统关键进程、
    ///   联想电脑管家系列、内置保护的游戏平台/反作弊/通讯语音软件、UWP 应用、用户白名单进程一律跳过；
    /// - 普通模式只调用 EmptyWorkingSet，不需要管理员权限；
    /// - 管理员模式（需用户明确通过 UAC 启动并逐次确认）才额外清理备用列表与系统文件缓存；
    /// - 不修改虚拟内存/页面文件，不修改系统服务、启动项或任何系统设置。
    /// </summary>
    public class MemoryReleaser
    {
        /// <summary>
        /// 预估净可用内存增益比例（20%）：EmptyWorkingSet 会把大量干净文件页移入 Standby，
        /// 而 Standby 本来就计入系统“可用内存”，因此可用内存净增量通常远小于工作集总量。
        /// </summary>
        public const double EstimateRatio = 0.20;

        private const long MinCandidateWorkingSet = 6L * 1024L * 1024L;

        private static readonly HashSet<string> ProtectedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "Memory Compression", "Secure System",
            "csrss", "wininit", "winlogon", "smss", "services", "lsass", "LsaIso",
            "dwm", "fontdrvhost", "MsMpEng", "SecurityHealthService", "MpDefenderCoreService",
            "SgrmBroker", "antimalware service executable", "spoolsv", "audiodg", "WUDFHost",
            "svchost", "conhost", "sihost", "taskhostw", "ctfmon", "explorer", "ShellExperienceHost",
            "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "ApplicationFrameHost",
            "SearchIndexer", "shellhost", "dllhost",
            // 游戏平台与启动器（最小化到托盘时窗口不可见，但切回游戏 Overlay / 下载会受影响）
            "steam", "steamwebhelper", "steamerrorreporter", "epicgameslauncher", "epicwebhelper",
            "battlenet", "battle.net", "agent", "wegame", "origin", "originclient", "eadesktop", "ealauncher",
            "ubisoftconnect", "upc", "galaxyclient", "riotclient", "riotclientservices", "leagueclient", "leagueclientux",
            // 游戏本体与用户态反作弊组件（显式兜底；多数游戏本身也带顶层窗口）
            "cs2", "csgo", "valorant", "valorant-win64-shipping", "r5apex", "overwatch", "gta5", "gta5_enhanced",
            "vgtray", "vgc", "beservice", "sguard64", "sguard32", "ace-tray", "ace-base", "tp3helper",
            "easyanticheat", "easyanticheat_eos",
            // 通讯、语音、游戏内 overlay、录屏与显卡即时回放（托盘常驻时主窗口隐藏）
            "wechat", "weixin", "qq", "tim", "qqmusic", "qqbrowser", "dingtalk", "feishu", "lark", "slack",
            "teams", "ms-teams", "discord", "discordptb", "discordcanary", "telegram", "kook", "oopz", "yy",
            "obs", "obs64", "obs32", "nvcontainer", "nvidia overlay", "nvsphelper64"
        };

        private static readonly string[] ProtectedNameTokens = new string[]
        {
            "lenovo", "pcmanager", "mspcmanager", "联想", "qingjing",
            // 家族级反作弊/平台/通讯组件特征（保持具体，不用过短泛词）
            "anticheat", "easyanticheat", "battleye", "beservice", "sguard", "ace-tray", "ace-base",
            "tenprotect", "tp3helper", "xigncode", "nprotect", "mhyprot", "vgtray",
            "steamwebhelper", "wechat", "weixin", "discord", "dingtalk", "lark", "kook", "oopz",
            "epicgames", "riotclient", "nvsphelper"
        };

        /// <summary>纯函数：按进程名判断是否属于内置保护名单（不含 .exe 也可，大小写不敏感）。</summary>
        public static bool IsProtectedByName(string processName)
        {
            string n = NormalizeProcessName(processName);
            if (n.Length == 0) return true;
            return IsProtectedProcess(n);
        }

        /// <summary>纯函数：按映像路径判断是否属于 WindowsApps（UWP / 商店应用）。</summary>
        public static bool IsProtectedImagePath(string imagePath)
        {
            if (string.IsNullOrEmpty(imagePath)) return false;
            return imagePath.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// 仅当本进程工作集超过阈值时才执行回收，用于定时刷新等高频路径，避免周期性强制 GC 造成界面抖动。
        /// </summary>
        public static void TrimSelfWorkingSetIfLarge(long thresholdBytes)
        {
            try
            {
                using (Process p = Process.GetCurrentProcess())
                {
                    if (p.WorkingSet64 < thresholdBytes) return;
                }
            }
            catch { return; }
            TrimSelfWorkingSet();
        }

        /// <summary>
        /// 仅整理当前进程自身的临时对象与工作集（GC + EmptyWorkingSet），用于扫描/规划/释放结束后回收内存，
        /// 避免界面进程常驻内存随刷新逐渐上涨。不影响任何其他进程。
        /// </summary>
        public static void TrimSelfWorkingSet()
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                NativeMethods.EmptyWorkingSet(NativeMethods.GetCurrentProcess());
            }
            catch { }
        }

        public static MemorySnapshot GetSnapshot()
        {
            NativeMethods.MEMORYSTATUSEX m = new NativeMethods.MEMORYSTATUSEX();
            m.dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));
            if (!NativeMethods.GlobalMemoryStatusEx(ref m))
                throw new InvalidOperationException("无法读取系统内存状态。");

            MemorySnapshot s = new MemorySnapshot();
            s.TotalBytes = m.ullTotalPhys;
            s.AvailableBytes = Math.Max(0, Math.Min(m.ullTotalPhys, m.ullAvailPhys));
            s.UsedBytes = Math.Max(0, s.TotalBytes - s.AvailableBytes);
            s.UsedPercent = s.TotalBytes > 0 ? (double)s.UsedBytes * 100.0 / s.TotalBytes : 0;
            s.CommittedBytes = Math.Max(0, m.ullTotalPageFile - m.ullAvailPageFile);
            return s;
        }

        public static string NormalizeProcessName(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string s = input.Trim().Trim('"');
            try
            {
                int slash = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
                if (slash >= 0) s = s.Substring(slash + 1);
                s = Path.GetFileName(s);
            }
            catch { }
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            return s.Trim();
        }

        /// <summary>
        /// 先校验原始输入（拒绝控制字符、通配符与非法冒号），再规范化为「主体.exe」。
        /// 校验发生在规范化之前，避免路径分隔符 / 冒号把非法输入悄悄“洗白”。
        /// </summary>
        public static bool TryNormalizeProtectedProcess(string raw, out string canonical)
        {
            canonical = null;
            if (string.IsNullOrEmpty(raw)) return false;
            string t = raw.Trim().Trim('"');
            if (t.Length == 0 || t.Length > 260) return false;
            for (int i = 0; i < t.Length; i++)
            {
                char ch = t[i];
                if (ch < 32 || ch == 127) return false;
                if ("<>|?*".IndexOf(ch) >= 0) return false;
                if (ch == ':')
                {
                    bool driveColon = (i == 1 && char.IsLetter(t[0]) && t.Length > 2 && (t[2] == '\\' || t[2] == '/'));
                    if (!driveColon) return false;
                }
            }
            string n = NormalizeProcessName(t);
            if (n.Length == 0 || n.Length > 64) return false;
            foreach (char ch in n)
            {
                if (ch < 32 || "<>:\"/\\|?*".IndexOf(ch) >= 0) return false;
            }
            canonical = n + ".exe";
            return true;
        }

        public static bool IsUserProtected(string processName, IList<string> whitelist)
        {
            if (whitelist == null || whitelist.Count == 0) return false;
            string name = NormalizeProcessName(processName);
            if (name.Length == 0) return false;
            for (int i = 0; i < whitelist.Count; i++)
            {
                string w = NormalizeProcessName(whitelist[i]);
                if (w.Length > 0 && string.Equals(w, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool IsProtectedProcess(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (ProtectedProcessNames.Contains(name)) return true;
            foreach (string token in ProtectedNameTokens)
            {
                if (name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>查询当前前台窗口 PID。成功返回 true（无前台窗口时 pid=-1 也视为成功）；系统调用失败返回 false（调用方须 fail-closed）。</summary>
        private static bool TryGetForegroundPid(out int pid)
        {
            pid = -1;
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return true;
                uint p;
                uint tid = NativeMethods.GetWindowThreadProcessId(fg, out p);
                if (tid == 0 || p == 0) return false;
                pid = (int)p;
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 生成释放计划：只把“没有任何顶层窗口的后台进程”列为候选，前台程序、带窗口的程序（含最小化到托盘/隐藏窗口的游戏与软件）、
        /// 系统关键进程、内置保护的游戏平台/反作弊/通讯软件、UWP、用户保护名单与联想/轻净自身进程全部排除。
        /// 本方法只读取进程信息，不会修改任何进程。
        /// </summary>
        /// <summary>
        /// 枚举所有拥有顶层窗口的 PID：刻意不按 IsWindowVisible 过滤，把最小化到托盘（主窗口隐藏）的程序也保护起来。
        /// 枚举失败返回 null（调用方必须 fail-closed，不能当作“没有窗口”）。
        /// </summary>
        private static HashSet<int> GetTopLevelWindowPids()
        {
            HashSet<int> pids = new HashSet<int>();
            try
            {
                NativeMethods.EnumWindowsProc cb = delegate(IntPtr hWnd, IntPtr lParam)
                {
                    try
                    {
                        uint pid;
                        NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                        if (pid > 0) pids.Add((int)pid);
                    }
                    catch { }
                    return true;
                };
                if (!NativeMethods.EnumWindows(cb, IntPtr.Zero)) return null;
                GC.KeepAlive(cb);
                return pids;
            }
            catch { return null; }
        }

        /// <summary>读取进程映像路径（仅 QUERY_LIMITED_INFORMATION，不申请其它权限）；失败返回 false。</summary>
        private static bool TryGetImagePath(int pid, out string path)
        {
            path = "";
            IntPtr h = IntPtr.Zero;
            try
            {
                h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return false;
                StringBuilder sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (!NativeMethods.QueryFullProcessImageNameW(h, 0, sb, ref size)) return false;
                path = sb.ToString(0, (int)size);
                return true;
            }
            catch { return false; }
            finally { if (h != IntPtr.Zero) NativeMethods.CloseHandle(h); }
        }

        /// <summary>UWP / Microsoft Store 应用进程映像位于 WindowsApps 目录，其窗口由 ApplicationFrameHost 持有，需按映像路径整体排除。
        /// 返回值：1=UWP，0=不是 UWP，-1=查询失败（不确定，调用方必须按 Inaccessible 跳过）。</summary>
        private static int UwpCheck(int pid)
        {
            string p;
            if (!TryGetImagePath(pid, out p)) return -1;
            return IsProtectedImagePath(p) ? 1 : 0;
        }

        private static bool TryGetStartTicks(Process proc, out long ticks)
        {
            ticks = 0;
            try { ticks = proc.StartTime.ToUniversalTime().Ticks; return true; }
            catch { return false; }
        }

        private static bool EnablePrivilege(string name)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!NativeMethods.OpenProcessToken(NativeMethods.GetCurrentProcess(),
                        NativeMethods.TOKEN_ADJUST_PRIVILEGES | NativeMethods.TOKEN_QUERY, out token)) return false;
                NativeMethods.LUID luid;
                if (!NativeMethods.LookupPrivilegeValue(null, name, out luid)) return false;
                NativeMethods.TOKEN_PRIVILEGES tp = new NativeMethods.TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Privilege.Luid = luid;
                tp.Privilege.Attributes = NativeMethods.SE_PRIVILEGE_ENABLED;
                // AdjustTokenPrivileges 在部分特权未分配时也会返回 true（ERROR_NOT_ALL_ASSIGNED=1300），必须检查最后错误码。
                NativeMethods.SetLastError(0);
                bool ok = NativeMethods.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                return ok && err == 0;
            }
            catch { return false; }
            finally { if (token != IntPtr.Zero) NativeMethods.CloseHandle(token); }
        }

        public MemoryPlan BuildPlan(IList<string> processWhitelist)
        {
            MemoryPlan plan = new MemoryPlan();
            plan.BuiltAt = DateTime.Now;
            int fgPid;
            if (!TryGetForegroundPid(out fgPid)) { plan.Inaccessible++; return plan; } // 前台查询失败：fail-closed
            int selfPid = -1, selfSession = -1;
            try { using (Process self = Process.GetCurrentProcess()) { selfPid = self.Id; selfSession = self.SessionId; } } catch { }
            // 会话信息获取失败时 fail-closed：不生成任何候选，避免跨会话误整理
            if (selfSession < 0) { plan.Inaccessible++; return plan; }
            HashSet<int> visiblePids = GetTopLevelWindowPids();
            if (visiblePids == null) { plan.Inaccessible++; return plan; } // 顶层窗口枚举失败：fail-closed，不能当作“没有窗口”

            Process[] processes = null;
            try
            {
                processes = Process.GetProcesses();
                foreach (Process proc in processes)
                {
                    int pid = -1;
                    try { pid = proc.Id; } catch { plan.Inaccessible++; continue; }
                    if (pid <= 4) { plan.CriticalProtected++; continue; }
                    if (pid == selfPid) continue;

                    string name = "";
                    try { name = proc.ProcessName; } catch { plan.Inaccessible++; continue; }
                    if (string.IsNullOrEmpty(name)) { plan.Inaccessible++; continue; }

                    if (IsProtectedProcess(name)) { plan.CriticalProtected++; continue; }
                    if (IsUserProtected(name, processWhitelist)) { plan.WhitelistProtected++; continue; }

                    int session = -1;
                    try { session = proc.SessionId; } catch { plan.Inaccessible++; continue; }
                    // 只处理当前登录会话；Session 0 服务会话、其它用户/远程会话一律视为受保护。
                    // 会话过滤放在读取映像路径之前，避免为其它会话进程做无意义的 OpenProcess 查询。
                    if (selfSession >= 0 && session != selfSession) { plan.CriticalProtected++; continue; }

                    if (pid == fgPid) { plan.ForegroundProtected++; continue; }

                    if (visiblePids.Contains(pid)) { plan.VisibleWindowProtected++; continue; }

                    // UWP / 商店应用（含游戏）：窗口由 ApplicationFrameHost 持有，按进程映像路径位于 WindowsApps 整体保护；
                    // 映像路径查询失败时无法判断是否 UWP，按 Inaccessible 保守跳过（不再当作“不是 UWP”放行）。
                    int uwp = UwpCheck(pid);
                    if (uwp < 0) { plan.Inaccessible++; continue; }
                    if (uwp == 1) { plan.CriticalProtected++; continue; }

                    long createdTicks;
                    if (!TryGetStartTicks(proc, out createdTicks)) { plan.Inaccessible++; continue; }

                    long ws = 0;
                    try { ws = proc.WorkingSet64; } catch { plan.Inaccessible++; continue; }
                    if (ws < MinCandidateWorkingSet) continue;

                    MemoryCandidate c = new MemoryCandidate();
                    c.ProcessId = pid;
                    c.Name = name;
                    c.CreatedUtcTicks = createdTicks;
                    c.WorkingSetBytes = ws;
                    plan.Candidates.Add(c);
                    plan.CandidateWorkingSetBytes += ws;
                }
            }
            catch
            {
                // 枚举失败时保留已收集的候选。
            }
            finally
            {
                if (processes != null)
                {
                    foreach (Process proc in processes)
                    {
                        try { proc.Dispose(); } catch { }
                    }
                    processes = null;
                }
            }

            plan.Candidates.Sort(delegate(MemoryCandidate a, MemoryCandidate b) { return b.WorkingSetBytes.CompareTo(a.WorkingSetBytes); });
            plan.EstimatedBytes = (long)Math.Round(plan.CandidateWorkingSetBytes * EstimateRatio);
            return plan;
        }

        public MemoryReleaseResult Release(bool elevated)
        {
            return Release(elevated, null, CancellationToken.None);
        }

        public MemoryReleaseResult Release(bool elevated, IList<string> processWhitelist)
        {
            return Release(elevated, processWhitelist, CancellationToken.None);
        }

        /// <summary>
        /// 安全整理后台进程工作集（绝不结束任何进程）。
        /// 支持 CancellationToken：在构建计划前或循环中响应取消时，不再处理剩余进程，也不再执行管理员备用列表/缓存清理。
        /// </summary>
        public MemoryReleaseResult Release(bool elevated, IList<string> processWhitelist, CancellationToken cancellationToken)
        {
            MemoryReleaseResult result = new MemoryReleaseResult();
            result.Timestamp = DateTime.Now;
            bool effectiveElevated = elevated && IsElevated();
            result.AdminMode = effectiveElevated;
            result.Before = GetSnapshot();

            // 入口即已取消：纯只读快照后直接返回，不生成计划、不打开任何进程句柄、不睡眠。
            if (cancellationToken.IsCancellationRequested)
            {
                result.Cancelled = true;
                result.After = GetSnapshot();
                result.FreedBytes = 0;
                result.TrimmedProcesses = 0;
                result.SkippedProcesses = 0;
                result.Note = "已取消，未执行内存整理。";
                return result;
            }

            // 重新生成计划：只处理当下没有任何顶层窗口、非前台、非关键、非内置保护、非白名单的后台进程。
            MemoryPlan plan = BuildPlan(processWhitelist);
            Dictionary<int, string> allowed = new Dictionary<int, string>();
            Dictionary<int, long> allowedTicks = new Dictionary<int, long>();
            foreach (MemoryCandidate c in plan.Candidates) { allowed[c.ProcessId] = c.Name; allowedTicks[c.ProcessId] = c.CreatedUtcTicks; }
            int selfSession = -1;
            int selfPid = -1;
            try { using (Process selfNow = Process.GetCurrentProcess()) { selfSession = selfNow.SessionId; selfPid = selfNow.Id; } } catch { }
            int liveFgPid;
            bool liveQueryOk = TryGetForegroundPid(out liveFgPid);
            HashSet<int> liveTopLevel = GetTopLevelWindowPids();
            if (liveTopLevel == null) liveQueryOk = false;
            if (!liveQueryOk)
            {
                // 执行前的实时安全查询失败：fail-closed，不整理任何进程（不把“查不到窗口”当作“没有窗口”）。
                result.Cancelled = false;
                result.After = GetSnapshot();
                result.FreedBytes = 0;
                result.TrimmedProcesses = 0;
                result.SkippedProcesses = plan.TotalProtected;
                result.Note = "系统窗口/前台查询失败，已安全跳过本次内存整理（未改动任何进程）。";
                return result;
            }

            int trimmed = 0;
            int skipped = plan.TotalProtected;
            Process[] processes = null;
            try
            {
                processes = Process.GetProcesses();
                foreach (Process proc in processes)
                {
                    if (cancellationToken.IsCancellationRequested) { result.Cancelled = true; break; }
                    int pid = -1;
                    string expectedName = null;
                    try
                    {
                        pid = proc.Id;
                        if (!allowed.TryGetValue(pid, out expectedName)) continue;
                        // 防止 PID 复用 / 目标变成前台或弹出窗口：名字、创建时间、会话、前台、可见窗口逐项复核。
                        if (!string.Equals(proc.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase))
                        { skipped++; continue; }
                        long liveTicks;
                        if (!TryGetStartTicks(proc, out liveTicks) || liveTicks != allowedTicks[pid])
                        { skipped++; continue; }
                        if (proc.SessionId != selfSession || pid == liveFgPid || liveTopLevel.Contains(pid))
                        { skipped++; continue; }
                        if (IsProtectedByName(proc.ProcessName) || IsUserProtected(proc.ProcessName, processWhitelist))
                        { skipped++; continue; }
                    }
                    catch { skipped++; continue; }
                    if (pid == selfPid) { skipped++; continue; }

                    IntPtr h = IntPtr.Zero;
                    try
                    {
                        // 仅申请“查询受限信息 + 设置配额”，这是 EmptyWorkingSet 需要的最小权限；
                        // 绝不申请 PROCESS_TERMINATE，也不发送任何关闭/结束消息。
                        h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_QUOTA, false, pid);
                        if (h == IntPtr.Zero)
                        {
                            skipped++;
                            continue;
                        }
                        // 修复（T11）：开句柄之后再复核一次进程身份与前台/窗口状态，堵住“复核→OpenProcess”之间 PID 被复用或弹出窗口的窄窗口。
                        bool recheckOk = false;
                        try
                        {
                            using (Process again = Process.GetProcessById(pid))
                            {
                                long ticks2;
                                recheckOk = string.Equals(again.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase)
                                    && TryGetStartTicks(again, out ticks2) && ticks2 == allowedTicks[pid]
                                    && again.SessionId == selfSession;
                            }
                            if (recheckOk)
                            {
                                int fgNow;
                                if (!TryGetForegroundPid(out fgNow)) recheckOk = false;
                                else if (pid == fgNow) recheckOk = false;
                                else
                                {
                                    HashSet<int> topNow = GetTopLevelWindowPids();
                                    if (topNow == null || topNow.Contains(pid)) recheckOk = false;
                                }
                            }
                        }
                        catch { recheckOk = false; }
                        if (!recheckOk) { skipped++; continue; }

                        if (NativeMethods.EmptyWorkingSet(h)) trimmed++;
                        else skipped++;
                    }
                    catch { skipped++; }
                    finally
                    {
                        if (h != IntPtr.Zero) NativeMethods.CloseHandle(h);
                    }
                }
            }
            catch
            {
                // 枚举进程失败不应影响已经完成的安全整理。
            }
            finally
            {
                if (processes != null)
                {
                    foreach (Process proc in processes)
                    {
                        try { proc.Dispose(); } catch { }
                    }
                    processes = null;
                }
            }

            // 修复（T13）：循环结束后以取消令牌的最终状态为准，防止“最后一次 EmptyWorkingSet 期间收到取消”漏检后仍执行管理员回收。
            if (cancellationToken.IsCancellationRequested) result.Cancelled = true;

            bool standbyTried = false, standbyOk = false, cacheOk = false;
            string adminWarning = "";
            if (effectiveElevated && !result.Cancelled && !cancellationToken.IsCancellationRequested)
            {
                // 仅在管理员模式下按需启用与备用列表/文件缓存回收直接相关的特权，并核验特权确实已启用。
                EnablePrivilege("SeProfileSingleProcessPrivilege");
                bool quotaOk = EnablePrivilege("SeIncreaseQuotaPrivilege");
                if (quotaOk)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        try
                        {
                            int purgeStandby = NativeMethods.MemoryPurgeStandbyList;
                            int status = NativeMethods.NtSetSystemInformation(NativeMethods.SystemMemoryListInformation, ref purgeStandby, sizeof(int));
                            standbyTried = true;
                            standbyOk = status == 0;
                            result.StandbyListPurged = standbyOk;
                        }
                        catch { result.StandbyListPurged = false; }
                    }

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        try
                        {
                            // (SIZE_T)-1, (SIZE_T)-1, 0：刷新系统文件缓存工作集，不改变缓存大小上限。
                            cacheOk = NativeMethods.SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0);
                            result.FileCacheTrimmed = cacheOk;
                        }
                        catch { result.FileCacheTrimmed = false; }
                    }
                    if (cancellationToken.IsCancellationRequested) result.Cancelled = true;
                    if (standbyTried && (standbyOk || cacheOk))
                        adminWarning = "（提示：备用列表与文件缓存页原本就计入“可用内存”，清空缓存不会额外释放等量可用内存，且其它程序稍后重读文件时可能短暂变慢、卡顿；游戏/录屏/编译等负载期间建议避开管理员深度回收）";
                }
                else
                {
                    adminWarning = "（SeIncreaseQuotaPrivilege 未能启用，已安全回退为仅整理候选进程工作集）";
                }
            }
            else if (elevated)
            {
                adminWarning = "（当前进程非管理员令牌，已自动降级为普通模式）";
            }

            // 仅释放本轮局部集合引用供常规 GC 自然回收；去掉原先在这里无条件执行的 GC.Collect()×2 与
            // 对自身 EmptyWorkingSet（否则会把本程序界面代码页换出到硬盘，导致用户下一次点击时明显卡顿）。
            allowed.Clear();

            // 给系统一点时间更新可用内存计数；使用可取消等待，取消时立即返回。
            if (!result.Cancelled)
            {
                try { if (cancellationToken.WaitHandle.WaitOne(180)) result.Cancelled = true; }
                catch { Thread.Sleep(60); }
            }
            result.After = GetSnapshot();
            result.FreedBytes = result.After.AvailableBytes - result.Before.AvailableBytes;
            result.TrimmedProcesses = trimmed;
            result.SkippedProcesses = skipped;

            string protectedText = "前台 " + plan.ForegroundProtected + "、带窗口程序 " + plan.VisibleWindowProtected +
                                   "、系统关键进程 " + plan.CriticalProtected + "、保护名单 " + plan.WhitelistProtected + " 个";
            string adminDetail = "";
            if (effectiveElevated)
            {
                if (result.StandbyListPurged && result.FileCacheTrimmed) adminDetail = "；已请求回收备用列表与文件缓存";
                else if (result.StandbyListPurged) adminDetail = "；已请求回收备用列表（文件缓存未回收）";
                else if (result.FileCacheTrimmed) adminDetail = "；已请求回收文件缓存（备用列表未回收）";
                else adminDetail = "；管理员级回收未生效（可能缺少权限或系统拒绝），已回退为工作集整理";
            }
            adminDetail += adminWarning;
            if (result.Cancelled)
            {
                result.Note = "已取消剩余整理（已整理 " + trimmed + " 个进程）" + adminDetail + "。";
            }
            else if (result.FreedBytes > 0)
            {
                result.Note = "已把 " + trimmed + " 个后台进程的工作集整理为可回收状态（跳过 " + protectedText + "）" + adminDetail + "。";
            }
            else
            {
                result.Note = "已整理 " + trimmed + " 个后台进程的工作集（跳过 " + protectedText + "）" + adminDetail + "；系统同时有新的内存分配，本次未观察到净释放。";
            }
            // 及时释放计划里的引用，避免常驻对象持有已结束进程的名字列表。
            allowed.Clear();
            plan.Candidates.Clear();
            return result;
        }
    }
}