using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using QingJing.Core;

namespace QingJing.App
{
    public partial class ShellCanvas
    {
        private const long MB = 1024L * 1024L;
        private const long GB = 1024L * 1024L * 1024L;

        private static FileCandidate Candidate(string path, long bytes, DateTime mtime)
        {
            FileCandidate c = new FileCandidate();
            c.Path = path;
            c.Length = bytes;
            c.LastWriteUtc = mtime;
            return c;
        }

        private ScanReport BuildMockScan()
        {
            DateTime now = new DateTime(2026, 12, 20, 15, 0, 0, DateTimeKind.Local);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            ScanReport r = new ScanReport();
            r.ScannedAt = now;

            // 1. 系统临时文件
            CategoryScanResult sys = new CategoryScanResult();
            sys.Definition = AllDefinitions.First(d => d.Kind == CategoryKind.SystemTemp);
            sys.Targets.Add(new ScanTarget { Root = Path.Combine(win, "Temp"), Label = Path.Combine(win, "Temp"), Recursive = true });
            sys.TotalCount = 423; sys.TotalBytes = 184 * MB + 630 * 1024;
            sys.Files.Add(Candidate(Path.Combine(win, "Temp", "setup_20261210_001.tmp"), 42 * MB, now.AddDays(-9)));
            sys.Files.Add(Candidate(Path.Combine(win, "Temp", "MSI1a2b3c.tmp"), 28 * MB + 512 * 1024, now.AddDays(-12)));
            sys.Files.Add(Candidate(Path.Combine(win, "Temp", "install_cache_81d2.dat"), 17 * MB + 300 * 1024, now.AddDays(-21)));
            sys.SkippedReasons[SkipReasons.Recent] = 37;
            sys.SkippedReasons[SkipReasons.InUse] = 6;
            r.Categories.Add(sys);

            // 2. 用户临时文件
            CategoryScanResult user = new CategoryScanResult();
            user.Definition = AllDefinitions.First(d => d.Kind == CategoryKind.UserTemp);
            user.Targets.Add(new ScanTarget { Root = Path.Combine(local, "Temp"), Label = Path.Combine(local, "Temp"), Recursive = true });
            user.Targets.Add(new ScanTarget { Root = Path.GetTempPath(), Label = Path.GetTempPath(), Recursive = true });
            user.TotalCount = 1284; user.TotalBytes = 532 * MB + 420 * 1024;
            user.Files.Add(Candidate(Path.Combine(local, "Temp", "vcredist_cache_4f2a.tmp"), 64 * MB, now.AddDays(-16)));
            user.Files.Add(Candidate(Path.Combine(local, "Temp", "chrome_installer.log"), 12 * MB + 200 * 1024, now.AddDays(-10)));
            user.Files.Add(Candidate(Path.Combine(local, "Temp", "npx-cache-82c1", "content-v2.tmp"), 32 * MB + 700 * 1024, now.AddDays(-8)));
            user.SkippedReasons[SkipReasons.Recent] = 241;
            user.SkippedReasons[SkipReasons.InUse] = 14;
            user.SkippedReasons[SkipReasons.Whitelist] = 3;
            r.Categories.Add(user);

            // 3. 浏览器缓存
            CategoryScanResult browser = new CategoryScanResult();
            browser.Definition = AllDefinitions.First(d => d.Kind == CategoryKind.BrowserCache);
            string edge = Path.Combine(local, "Microsoft", "Edge", "User Data");
            string chrome = Path.Combine(local, "Google", "Chrome", "User Data");
            browser.Targets.Add(new ScanTarget { Root = Path.Combine(edge, "Default", "Cache", "Cache_Data"), Label = Path.Combine(edge, "Default", "Cache", "Cache_Data") });
            browser.Targets.Add(new ScanTarget { Root = Path.Combine(edge, "Default", "Code Cache"), Label = Path.Combine(edge, "Default", "Code Cache") });
            browser.Targets.Add(new ScanTarget { Root = Path.Combine(chrome, "Default", "Cache", "Cache_Data"), Label = Path.Combine(chrome, "Default", "Cache", "Cache_Data") });
            browser.Targets.Add(new ScanTarget { Root = Path.Combine(edge, "Profile 1", "GPUCache"), Label = Path.Combine(edge, "Profile 1", "GPUCache") });
            browser.TotalCount = 2560; browser.TotalBytes = 428 * MB + 900 * 1024;
            browser.Files.Add(Candidate(Path.Combine(edge, "Default", "Cache", "Cache_Data", "f_000a2b"), 8 * MB + 300 * 1024, now.AddDays(-8)));
            browser.Files.Add(Candidate(Path.Combine(edge, "Default", "Code Cache", "js", "index"), 4 * MB + 128 * 1024, now.AddDays(-9)));
            browser.Files.Add(Candidate(Path.Combine(chrome, "Default", "Cache", "Cache_Data", "data_1"), 6 * MB + 512 * 1024, now.AddDays(-11)));
            browser.SkippedReasons[SkipReasons.Recent] = 728;
            browser.SkippedReasons[SkipReasons.InUse] = 26;
            r.Categories.Add(browser);

            // 4. 缩略图缓存
            CategoryScanResult thumb = new CategoryScanResult();
            thumb.Definition = AllDefinitions.First(d => d.Kind == CategoryKind.ThumbnailCache);
            string explorer = Path.Combine(local, "Microsoft", "Windows", "Explorer");
            thumb.Targets.Add(new ScanTarget { Root = explorer, Label = explorer + "\\thumbcache_*.db / iconcache_*.db" });
            thumb.TotalCount = 12; thumb.TotalBytes = 46 * MB + 200 * 1024;
            thumb.Files.Add(Candidate(Path.Combine(explorer, "thumbcache_256.db"), 24 * MB + 100 * 1024, now.AddDays(-15)));
            thumb.Files.Add(Candidate(Path.Combine(explorer, "iconcache_96.db"), 4 * MB + 300 * 1024, now.AddDays(-15)));
            thumb.SkippedReasons[SkipReasons.InUse] = 4;
            r.Categories.Add(thumb);

            // 5. 日志文件
            CategoryScanResult log = new CategoryScanResult();
            log.Definition = AllDefinitions.First(d => d.Kind == CategoryKind.LogFiles);
            log.Targets.Add(new ScanTarget { Root = Path.Combine(win, "Logs", "CBS"), Label = Path.Combine(win, "Logs", "CBS") });
            log.Targets.Add(new ScanTarget { Root = Path.Combine(win, "Logs", "DISM"), Label = Path.Combine(win, "Logs", "DISM") });
            log.Targets.Add(new ScanTarget { Root = Path.Combine(win, "Logs", "WindowsUpdate"), Label = Path.Combine(win, "Logs", "WindowsUpdate") });
            log.TotalCount = 8; log.TotalBytes = 164 * MB + 800 * 1024;
            log.Files.Add(Candidate(Path.Combine(win, "Logs", "CBS", "CBS.log"), 96 * MB + 400 * 1024, now.AddDays(-18)));
            log.Files.Add(Candidate(Path.Combine(win, "Logs", "DISM", "dism.log"), 38 * MB + 200 * 1024, now.AddDays(-14)));
            log.Files.Add(Candidate(Path.Combine(win, "Logs", "WindowsUpdate", "WindowsUpdate.log"), 20 * MB + 100 * 1024, now.AddDays(-22)));
            log.SkippedReasons[SkipReasons.Recent] = 2;
            log.SkippedReasons[SkipReasons.NoPermission] = 1;
            r.Categories.Add(log);

            // 6. 更新残留
            CategoryScanResult update = new CategoryScanResult();
            update.Definition = AllDefinitions.First(d => d.Kind == CategoryKind.UpdateLeftover);
            string dl = Path.Combine(win, "SoftwareDistribution", "Download");
            update.Targets.Add(new ScanTarget { Root = dl, Label = dl });
            update.TotalCount = 37; update.TotalBytes = 612 * MB;
            update.Files.Add(Candidate(Path.Combine(dl, "a1b2c3d4", "windows11.0-kb5040000-x64.msu"), 286 * MB, now.AddDays(-9)));
            update.Files.Add(Candidate(Path.Combine(dl, "e5f6a7b8", "windows11.0-kb5041111-x64.cab"), 194 * MB, now.AddDays(-16)));
            update.Files.Add(Candidate(Path.Combine(dl, "9c8d7e6f", "ssu-26100-x64.cab"), 72 * MB, now.AddDays(-12)));
            update.SkippedReasons[SkipReasons.Recent] = 18;
            update.SkippedReasons[SkipReasons.InUse] = 3;
            r.Categories.Add(update);

            // 7. 回收站
            CategoryScanResult recycle = new CategoryScanResult();
            recycle.Definition = AllDefinitions.First(d => d.Kind == CategoryKind.RecycleBin);
            recycle.IsRecycleBin = true;
            recycle.Targets.Add(new ScanTarget { Root = "", Label = "回收站（当前用户，所有本地磁盘）" });
            recycle.TotalCount = 23; recycle.TotalBytes = 286 * MB + 500 * 1024;
            r.Categories.Add(recycle);

            return r;
        }

        private CleanReport BuildMockCleanReport(ScanReport scan, bool dry)
        {
            CleanReport r = new CleanReport();
            r.StartedAt = new DateTime(2026, 12, 20, 15, 8, 40, DateTimeKind.Local);
            r.FinishedAt = r.StartedAt.AddSeconds(2);
            r.DryRun = dry;
            r.OperationId = "C-20261220-150842-7A3F";

            long[][] values = new long[][]
            {
                new long[] { 386, 171 * MB + 210 * 1024 },   // sys
                new long[] { 1026, 471 * MB + 520 * 1024 },  // user
                new long[] { 1806, 402 * MB + 610 * 1024 },  // browser
                new long[] { 8, 36 * MB + 120 * 1024 }       // thumb
            };
            for (int i = 0; i < scan.Categories.Count; i++)
            {
                CategoryScanResult sc = scan.Categories[i];
                CategoryCleanResult c = new CategoryCleanResult();
                c.Definition = sc.Definition;
                c.Selected = i < 4;
                if (c.Selected)
                {
                    c.CleanedCount = (int)values[i][0];
                    c.CleanedBytes = values[i][1];
                    c.WouldClean = true;
                    if (!dry)
                    {
                        c.QuarantinedCount = c.CleanedCount;
                        c.QuarantinedBytes = c.CleanedBytes;
                    }
                    foreach (KeyValuePair<string, int> kv in sc.SkippedReasons) c.SkippedReasons[kv.Key] = kv.Value;
                    foreach (KeyValuePair<string, int> kv in c.SkippedReasons) c.SkippedCount += kv.Value;
                    for (int k = 0; k < Math.Min(6, sc.Files.Count); k++) c.SamplePaths.Add(sc.Files[k].Path);
                }
                r.Categories.Add(c);
                if (c.Selected)
                {
                    r.TotalCleanedCount += c.CleanedCount;
                    r.TotalCleanedBytes += c.CleanedBytes;
                    r.QuarantinedCount += c.QuarantinedCount;
                    r.QuarantinedBytes += c.QuarantinedBytes;
                    r.TotalSkippedCount += c.SkippedCount;
                    foreach (KeyValuePair<string, int> kv in c.SkippedReasons)
                    {
                        int cur; r.SkippedReasons.TryGetValue(kv.Key, out cur); r.SkippedReasons[kv.Key] = cur + kv.Value;
                    }
                }
            }
            return r;
        }

        private MemoryReleaseResult BuildMockMemory(long availBefore, long availAfter, bool admin)
        {
            MemoryReleaseResult m = new MemoryReleaseResult();
            long total = 16 * GB;
            m.Before = new MemorySnapshot { TotalBytes = total, AvailableBytes = availBefore, UsedBytes = total - availBefore, UsedPercent = (total - availBefore) * 100.0 / total };
            m.After = new MemorySnapshot { TotalBytes = total, AvailableBytes = availAfter, UsedBytes = total - availAfter, UsedPercent = (total - availAfter) * 100.0 / total };
            m.FreedBytes = availAfter - availBefore;
            m.AdminMode = admin;
            m.TrimmedProcesses = 24;
            m.StandbyListPurged = admin;
            m.FileCacheTrimmed = admin;
            m.Timestamp = new DateTime(2026, 12, 20, 14, 32, 10, DateTimeKind.Local);
            m.Note = "已把 24 个进程的工作集整理为可回收状态，并请求系统回收文件缓存与备用列表。";
            return m;
        }

        private MemoryPlan BuildMockPlan()
        {
            MemoryPlan p = new MemoryPlan();
            string[] names = new string[] { "msedge", "chrome", "Code", "OneDrive", "WeChatAppEx", "msedge", "QQ", "SteamWebHelper", "Discord", "DingTalk", "cloudmusic", "node", "python", "git", "msedgewebview2", "WeChat" };
            int[] pids = new int[] { 14852, 16032, 18896, 7340, 12104, 9408, 15276, 20412, 6688, 13220, 17904, 19888, 2264, 5120, 15612, 10768 };
            long[] mbs = new long[] { 212, 186, 142, 96, 88, 74, 64, 56, 48, 42, 36, 30, 26, 22, 18, 14 };
            long totalWs = 0;
            for (int i = 0; i < names.Length; i++)
            {
                long ws = mbs[i] * MB + (i * 37 + 11) * 1024;
                MemoryCandidate c = new MemoryCandidate();
                c.ProcessId = pids[i];
                c.Name = names[i];
                c.WorkingSetBytes = ws;
                p.Candidates.Add(c);
                totalWs += ws;
            }
            p.CandidateWorkingSetBytes = totalWs;
            p.EstimatedBytes = (long)(totalWs * 0.2);
            p.ForegroundProtected = 1;
            p.VisibleWindowProtected = 13;
            p.CriticalProtected = 46;
            p.WhitelistProtected = 2;
            p.Inaccessible = 7;
            p.BuiltAt = new DateTime(2026, 12, 20, 15, 0, 0, DateTimeKind.Local);
            return p;
        }

        private List<HistoryEntry> BuildMockHistory(ScanReport scan)
        {
            List<HistoryEntry> list = new List<HistoryEntry>();
            CleanReport clean = BuildMockCleanReport(scan, false);
            CleanReport dry = BuildMockCleanReport(scan, true);
            dry.StartedAt = new DateTime(2026, 12, 19, 21, 16, 3, DateTimeKind.Local);
            dry.FinishedAt = dry.StartedAt.AddSeconds(5);
            dry.OperationId = "C-20261219-211603-2E8C";
            dry.DryRun = true;
            MemoryReleaseResult mem = BuildMockMemory(5 * GB + 420 * MB, 5 * GB + 742 * MB, false);
            MemoryReleaseResult mem2 = BuildMockMemory(6 * GB + 120 * MB, 6 * GB + 388 * MB, false);
            mem2.Timestamp = new DateTime(2026, 12, 19, 10, 4, 31, DateTimeKind.Local);
            mem2.TrimmedProcesses = 19;
            mem2.Note = "已把 19 个进程的工作集整理为可回收状态。";
            list.Add(HistoryEntry.FromClean(clean));
            list.Add(HistoryEntry.FromMemory(mem));
            list.Add(HistoryEntry.FromClean(dry));
            list.Add(HistoryEntry.FromMemory(mem2));
            return list;
        }

        internal void ApplyPreviewState(string state)
        {
            _modal = ModalKind.None;
            _toastText = "";
            _ringAnimating = false;
            _page = Page.Clean;
            _cleanPhase = CleanPhase.Idle;
            _memPhase = MemoryPhase.Ready;
            _scanReport = null;
            _lastClean = null;
            _selected.Clear();
            _liveScan.Clear();
            _lastMem = null;
            _detailCat = null;
            _detailEntry = null;
            _memBusy = false;
            _memPlan = null;
            _planGen++;
            _memPlanBusy = false;
            _memTickCount = 0;
            _whiteTab = 0;
            _whiteScroll = 0;
            _whiteScrollMax = 0;
            _hoverId = "";
            _navIndY = NavItemY(Page.Clean);
            _navAnimating = false;
            _navFromY = 0;
            _navToY = 0;
            _navStart = DateTime.MinValue;
            _toastStart = DateTime.MinValue;
            _toastUntil = DateTime.MinValue;
            _now = new DateTime(2026, 12, 20, 7, 0, 0, DateTimeKind.Utc);
            _settings.Theme = "light";
            _settings.DryRun = false;
            _settings.TrayMode = false;
            _settings.RecoverableClean = true;
            _settings.Whitelist = new List<string> { "D:\\Projects\\my-game", "C:\\Users\\Public\\TeamShare" };
            _settings.ProtectedProcesses = new List<string> { "obs64.exe", "qqmusic.exe" };
            bool dark = state.EndsWith("_dark", StringComparison.Ordinal);
            if (dark) _settings.Theme = "dark";
            _resolvedTheme = _settings.Theme;
            _pal = ThemeManager.PaletteFor(_resolvedTheme);
            string baseState = dark ? state.Substring(0, state.Length - 5) : state;

            DateTime now = new DateTime(2026, 12, 20, 15, 0, 0, DateTimeKind.Local);
            ScanReport scan = BuildMockScan();
            _history = BuildMockHistory(scan);
            MemoryReleaseResult mem = BuildMockMemory(5 * GB + 520 * MB, 5 * GB + 954 * MB, false);
            _memSnap = mem.Before;

            switch (baseState)
            {
                case "clean_idle":
                    break;
                case "clean_scanning":
                    _cleanPhase = CleanPhase.Scanning;
                    LiveScanInfo l1 = new LiveScanInfo();
                    l1.Completed = scan.Categories[0];
                    _liveScan[CategoryKind.SystemTemp] = l1;
                    LiveScanInfo l2 = new LiveScanInfo();
                    l2.Completed = scan.Categories[1];
                    _liveScan[CategoryKind.UserTemp] = l2;
                    LiveScanInfo l3 = new LiveScanInfo();
                    l3.FilesFound = 621; l3.BytesFound = 86 * MB + 300 * 1024;
                    _liveScan[CategoryKind.BrowserCache] = l3;
                    _scanCatName = "浏览器缓存";
                    _scanPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data", "f_0018c4");
                    _scanFraction = 0.47;
                    _scanFiles = 1686; _scanBytes = 642 * MB;
                    break;
                case "clean_preview":
                case "clean_preview_dark":
                case "clean_confirm":
                case "clean_confirm_high":
                case "clean_category_detail":
                case "clean_safety_info":
                    _cleanPhase = CleanPhase.Preview;
                    _scanReport = scan;
                    _selected = SelectionPolicy.GetDefaultSelection(scan);
                    _ringCur = SelectedRatio();
                    if (baseState == "clean_confirm") { _pendingDryRun = false; _ackHighRisk = false; _modal = ModalKind.ConfirmClean; }
                    else if (baseState == "clean_confirm_high") { _selected.Add(CategoryKind.RecycleBin); _ringCur = SelectedRatio(); _pendingDryRun = false; _ackHighRisk = false; _modal = ModalKind.ConfirmClean; }
                    else if (baseState == "clean_category_detail") { _detailCat = scan.Categories[2]; _modal = ModalKind.CategoryDetail; }
                    else if (baseState == "clean_safety_info") { _modal = ModalKind.SafetyInfo; }
                    break;
                case "clean_result":
                    _cleanPhase = CleanPhase.Result;
                    _lastClean = BuildMockCleanReport(scan, false);
                    _ringCur = 1.0;
                    break;
                case "clean_result_dry":
                    _cleanPhase = CleanPhase.Result;
                    _lastClean = BuildMockCleanReport(scan, true);
                    _activeDryRun = true;
                    _ringCur = 1.0;
                    break;
                case "memory_ready":
                case "memory_ready_dark":
                case "memory_admin_info":
                case "memory_plan":
                    _page = Page.Memory;
                    _memPhase = MemoryPhase.Ready;
                    _memSnap = mem.Before;
                    _lastMem = null;
                    _memPlan = BuildMockPlan();
                    _memBusy = false;
                    _ringCur = _memSnap.UsedPercent / 100.0;
                    if (baseState == "memory_admin_info") _modal = ModalKind.AdminInfo;
                    else if (baseState == "memory_plan") { _modal = ModalKind.MemoryPlan; }
                    break;
                case "memory_done":
                    _page = Page.Memory;
                    _memPhase = MemoryPhase.Done;
                    _lastMem = mem;
                    _memSnap = mem.After;
                    _ringCur = mem.After.UsedPercent / 100.0;
                    break;
                case "records":
                case "records_dark":
                case "records_detail":
                case "clear_history_confirm":
                case "records_process":
                case "quarantine_manager":
                case "records_quar_scrolled":
                    _page = Page.Records;
                    if (baseState == "records_quar_scrolled") _settingsScroll = 10000;
                    if (baseState == "records_detail") { _detailEntry = _history[0]; _modal = ModalKind.RecordDetail; }
                    else if (baseState == "clear_history_confirm") _modal = ModalKind.ConfirmClearHistory;
                    else if (baseState == "records_process") { _whiteTab = 1; _settings.TrayMode = true; }
                    else if (baseState == "quarantine_manager")
                    {
                        _modal = ModalKind.Quarantine;
                        DateTime utcNow = new DateTime(2026, 12, 20, 7, 0, 0, DateTimeKind.Utc);
                        string pLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        string pWin = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                        string[] origs = new string[]
                        {
                            Path.Combine(pLocal, "Temp", "setup_extract_8f21.tmp"),
                            Path.Combine(pWin, "SoftwareDistribution", "Download", "a1b2c3d4", "windows11.0-kb5040000-x64.msu"),
                            Path.Combine(pLocal, "Temp", "chrome_installer_old.tmp")
                        };
                        long[] sz = new long[] { 48 * MB + 120 * 1024, 286 * MB, 18 * MB + 512 * 1024 };
                        _quarantineSummary = new QuarantineSummary();
                        _quarantineSummary.RetentionDays = QuarantineService.DefaultRetentionDays;
                        for (int i = 0; i < origs.Length; i++)
                        {
                            QuarantineItemInfo it = new QuarantineItemInfo();
                            it.Id = (i + 1).ToString("D32").Substring(0, 32);
                            it.BatchId = "C-20261220-1508" + i + "-1A2B";
                            it.FileName = it.Id + ".qdata";
                            it.OriginalPath = origs[i];
                            it.Size = sz[i];
                            it.StoredUtc = utcNow.AddDays(-1 - i);
                            _quarantineSummary.Items.Add(it);
                            _quarantineSummary.ItemCount++;
                            _quarantineSummary.TotalBytes += it.Size;
                        }
                    }
                    break;
            }
            _navIndY = NavItemY(_page);
            _navFromY = _navIndY;
            _navToY = _navIndY;
        }

        public static int ExportPreviews(string outputDir)
        {
            Directory.CreateDirectory(outputDir);
            // 预览/截图使用独立临时数据目录：不触碰正式 dataDir 的 settings.json / history.json / audit.log，
            // 避免预览渲染覆盖用户真实设置，或与正在运行的正式实例互相踩写。
            string isolatedDir = Path.Combine(Path.GetTempPath(), "QingJing-preview-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(isolatedDir);
            try
            {
                return ExportPreviewsCore(outputDir, isolatedDir);
            }
            finally
            {
                try { Directory.Delete(isolatedDir, true); } catch { }
            }
        }

        private static int ExportPreviewsCore(string outputDir, string dataDir)
        {
            Directory.CreateDirectory(dataDir);
            ConfigStore store = new ConfigStore(dataDir);
            SettingsData settings = new SettingsData();
            store.SaveSettings(settings);
            string[,] specs = new string[,]
            {
                { "01-clean-idle", "clean_idle" },
                { "02-clean-scanning", "clean_scanning" },
                { "03-clean-preview", "clean_preview" },
                { "04-clean-confirm", "clean_confirm" },
                { "05-clean-confirm-high", "clean_confirm_high" },
                { "06-clean-result", "clean_result" },
                { "07-memory-ready", "memory_ready" },
                { "08-memory-done", "memory_done" },
                { "09-records", "records" },
                { "10-records-detail", "records_detail" },
                { "11-admin-info", "memory_admin_info" },
                { "12-category-detail", "clean_category_detail" },
                { "13-safety-info", "clean_safety_info" },
                { "14-clean-preview-dark", "clean_preview_dark" },
                { "15-memory-dark", "memory_ready_dark" },
                { "16-records-dark", "records_dark" },
                { "17-clean-result-dry", "clean_result_dry" },
                { "18-clear-history-confirm", "clear_history_confirm" },
                { "19-memory-candidates", "memory_plan" },
                { "20-records-process-tray", "records_process" },
                { "21-clean-idle-dark", "clean_idle_dark" },
                { "22-memory-done-dark", "memory_done_dark" },
                { "23-quarantine-manager", "quarantine_manager" },
                { "24-records-quarantine-card", "records_quar_scrolled" }
            };
            float pScale = 1.5f, pW = 1200, pH = 780;
            try
            {
                string es = Environment.GetEnvironmentVariable("QJ_PREVIEW_SCALE");
                string ew = Environment.GetEnvironmentVariable("QJ_PREVIEW_W");
                string eh = Environment.GetEnvironmentVariable("QJ_PREVIEW_H");
                if (!string.IsNullOrEmpty(es)) float.TryParse(es, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pScale);
                if (!string.IsNullOrEmpty(ew)) float.TryParse(ew, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pW);
                if (!string.IsNullOrEmpty(eh)) float.TryParse(eh, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pH);
            }
            catch { }
            // 预览必须应用正式启动时的界面字号，否则截图与实际窗口不一致（曾漏掉默认大字号下的排版问题）。
            string previewFont = settings.FontScale;
            try
            {
                string ef = Environment.GetEnvironmentVariable("QJ_PREVIEW_FONT");
                if (ef == "normal" || ef == "large" || ef == "xlarge") previewFont = ef;
            }
            catch { }
            settings.FontScale = previewFont;
            UiMetrics.SetFontScale(previewFont);
            store.SaveSettings(settings);
            for (int i = 0; i < specs.GetLength(0); i++)
            {
                string file = specs[i, 0] + ".png";
                string state = specs[i, 1];
                using (ShellCanvas canvas = new ShellCanvas(store, settings, "clean"))
                {
                    canvas._scaleOverride = pScale;
                    canvas._s = pScale;
                    canvas._w = pW;
                    canvas._h = pH;
                    canvas.ApplyPreviewState(state);
                    using (Bitmap bmp = new Bitmap((int)Math.Round(pW * pScale), (int)Math.Round(pH * pScale), PixelFormat.Format32bppArgb))
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);
                        canvas.PaintAll(g);
                        bmp.Save(Path.Combine(outputDir, file), ImageFormat.Png);
                    }
                }
            }
            return specs.GetLength(0);
        }
    }
}