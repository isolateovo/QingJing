using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using QingJing.Core;

namespace QingJing.Tests
{
    internal class FakeRecycleBin : IRecycleBinService
    {
        public long Bytes = 1024 * 1024;
        public long Count = 5;
        public int EmptyCalls;
        public RecycleBinInfo Query()
        {
            RecycleBinInfo i = new RecycleBinInfo();
            i.Ok = true; i.Bytes = Bytes; i.Count = Count;
            return i;
        }
        public bool Empty(out long bytesBefore, out long countBefore, out string error)
        {
            EmptyCalls++;
            bytesBefore = Bytes; countBefore = Count; error = null;
            Bytes = 0; Count = 0;
            return true;
        }
    }

    /// <summary>模拟系统清空回收站失败的清洁工，用于验证失败路径不误报成功。</summary>
    internal class FailingRecycleBin : IRecycleBinService
    {
        public int EmptyCalls;
        public RecycleBinInfo Query()
        {
            RecycleBinInfo i = new RecycleBinInfo();
            i.Ok = true; i.Bytes = 1024 * 1024; i.Count = 5;
            return i;
        }
        public bool Empty(out long bytesBefore, out long countBefore, out string error)
        {
            EmptyCalls++;
            bytesBefore = 1024 * 1024; countBefore = 5;
            error = "模拟系统清空失败";
            return false;
        }
    }

    internal class MemAudit : IAuditSink
    {
        public readonly List<string> Lines = new List<string>();
        public void Write(string line) { Lines.Add(line); }
    }

    internal static class TestRunner
    {
        private static int _pass, _fail;
        private static readonly StringBuilder Log = new StringBuilder();
        private static readonly StringBuilder Fails = new StringBuilder();

        private static void Check(string name, bool ok, string detail = null)
        {
            if (ok) { _pass++; Log.AppendLine("PASS  " + name); }
            else
            {
                _fail++;
                Log.AppendLine("FAIL  " + name + (detail == null ? "" : "  -> " + detail));
                Fails.AppendLine("FAIL  " + name + (detail == null ? "" : "  -> " + detail));
            }
        }

        private static void Eq(string name, string actual, string expected)
        {
            Check(name, actual == expected, "expected=[" + expected + "] actual=[" + actual + "]");
        }

        private static string _sandbox;
        private static SafetyEnvironment _env;
        private static DateTime _now;

        private static string P(params string[] parts)
        {
            string p = _sandbox;
            foreach (string s in parts) p = Path.Combine(p, s);
            return p;
        }

        private static string WriteOld(string path, string content, int ageDays)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, _now.AddDays(-ageDays).ToUniversalTime());
            return path;
        }

        private static FileCandidate Cand(string path)
        {
            FileInfo fi = new FileInfo(path);
            FileCandidate c = new FileCandidate();
            c.Path = path; c.Length = fi.Length; c.LastWriteUtc = fi.LastWriteTimeUtc;
            return c;
        }

        private static ScanReport SingleReport(CategoryKind kind, string root, List<FileCandidate> files)
        {
            CategoryDefinition def = CleanCategories.BuildDefinitions().First(d => d.Kind == kind);
            CategoryScanResult cr = new CategoryScanResult();
            cr.Definition = def;
            cr.Targets.Add(new ScanTarget { Root = root, Label = root, Recursive = true });
            cr.Files.AddRange(files);
            cr.TotalCount = files.Count;
            cr.TotalBytes = files.Sum(f => f.Length);
            ScanReport r = new ScanReport();
            r.ScannedAt = _now;
            r.Categories.Add(cr);
            return r;
        }

        private static CleanRequest Req(CategoryKind kind, params string[] whitelist)
        {
            CleanRequest q = new CleanRequest();
            q.SelectedKinds.Add(kind);
            q.UserConfirmed = true;
            q.Now = _now;
            if (whitelist != null) q.Whitelist.AddRange(whitelist);
            return q;
        }

        private static SafetyValidator NewValidator(params string[] whitelist)
        {
            return new SafetyValidator(_env, whitelist, _now);
        }

        private static int Main(string[] args)
        {
            _now = DateTime.Now;
            _sandbox = Path.Combine(Path.GetTempPath(), "QingJingTests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(_sandbox);
                BuildEnv();
                RunPathTests();
                RunSafetyTests();
                RunSelectionTests();
                RunCleanEngineTests();
                RunConfigStoreTests();
                RunFormatTests();
                RunMemoryTests();
            }
            finally
            {
                try { if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, true); } catch { }
            }

            Log.AppendLine();
            Log.AppendLine("RESULT: " + _pass + " passed, " + _fail + " failed");
            string text = Log.ToString();
            Console.OutputEncoding = Encoding.UTF8;
            Console.Write(text);
            string outFile = args.Length > 0 ? args[0] : null;
            if (!string.IsNullOrEmpty(outFile))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(outFile));
                    File.WriteAllText(outFile, "QingJing 自动化测试报告\r\n时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n沙箱：" + _sandbox + "\r\n\r\n" + text, Encoding.UTF8);
                }
                catch { }
            }
            return _fail == 0 ? 0 : 1;
        }

        private static void BuildEnv()
        {
            _env = new SafetyEnvironment();
            _env.UserProfile = P("profile");
            _env.WindowsDir = P("win");
            _env.AppDirectory = P("app");
            _env.DataDirectory = P("app", "QingJing-data");
            _env.CurrentDirectory = P("work");
            _env.UserProtectedDirs.Add(P("profile", "Desktop"));
            _env.UserProtectedDirs.Add(P("profile", "Documents"));
            _env.UserProtectedDirs.Add(P("profile", "Downloads"));
            _env.UserProtectedDirs.Add(P("profile", "Pictures"));
            _env.UserProtectedDirs.Add(P("profile", "Videos"));
            _env.UserProtectedDirs.Add(P("profile", "Music"));
            _env.CloudDirs.Add(P("profile", "OneDrive"));
            _env.ProgramDirs.Add(P("app"));
            _env.ProgramDirs.Add(P("work"));
            _env.WindowsCriticalDirs.Add(P("win", "System32"));
            _env.RecentProtectionWindow = TimeSpan.FromDays(7);
            Directory.CreateDirectory(P("temp"));
            Directory.CreateDirectory(P("app"));
            Directory.CreateDirectory(P("win", "Temp"));
            Directory.CreateDirectory(P("profile", "Desktop"));
        }

        // ---------------- 路径与边界 ----------------

        private static void RunPathTests()
        {
            Check("路径：拒绝相对路径", SafetyValidator.NormalizePath("temp\\a.tmp") == null);
            Check("路径：拒绝 UNC", SafetyValidator.NormalizePath("\\\\server\\share\\a.tmp") == null);
            Check("路径：拒绝备用数据流 ADS", SafetyValidator.NormalizePath(@"C:\temp\a.txt:hidden") == null);
            Eq("路径：消解 ..", SafetyValidator.NormalizePath(@"C:\temp\x\..\y\a.tmp"), @"C:\temp\y\a.tmp");
            Check("边界：C:\\TempEvil 不属于 C:\\Temp", !SafetyValidator.IsStrictlyUnder(@"C:\TempEvil\a.tmp", @"C:\Temp"));
            Check("边界：C:\\Temp\\a 属于 C:\\Temp", SafetyValidator.IsStrictlyUnder(@"C:\Temp\a.tmp", @"C:\Temp"));
            Check("边界：同目录不算 strictly under", !SafetyValidator.IsStrictlyUnder(@"C:\Temp", @"C:\Temp"));
            Check("边界：大小写不敏感", SafetyValidator.IsStrictlyUnder(@"c:\temp\a.tmp", @"C:\TEMP"));
            Check("边界：IsSameOrUnder 同目录为真", SafetyValidator.IsSameOrUnder(@"C:\Temp", @"c:\temp"));
        }

        // ---------------- 安全校验 ----------------

        private static void RunSafetyTests()
        {
            string root = P("temp");
            string old = WriteOld(Path.Combine(root, "old.tmp"), "x", 30);
            string recent = WriteOld(Path.Combine(root, "recent.tmp"), "x", 3);
            string exact = WriteOld(Path.Combine(root, "exact7.tmp"), "x", 7);
            string sixDays = WriteOld(Path.Combine(root, "sixd23h.tmp"), "x", 30);
            File.SetLastWriteTimeUtc(sixDays, _now.AddDays(-7).AddHours(1).ToUniversalTime());
            DateTime oldUtc = File.GetLastWriteTimeUtc(old);

            SafetyValidator v = NewValidator();
            Check("校验：白名单根目录内旧文件放行", v.CheckFile(old, root, true, oldUtc, FileAttributes.Normal) == null);
            Eq("校验：7 天内修改跳过", v.CheckFile(recent, root, true, File.GetLastWriteTimeUtc(recent), FileAttributes.Normal), SkipReasons.Recent);
            Check("校验：恰好 7 天前放行", v.CheckFile(exact, root, true, File.GetLastWriteTimeUtc(exact), FileAttributes.Normal) == null);
            Eq("校验：6 天 23 小时前跳过", v.CheckFile(sixDays, root, true, File.GetLastWriteTimeUtc(sixDays), FileAttributes.Normal), SkipReasons.Recent);
            Eq("校验：不应用时间规则时近期文件放行", v.CheckFile(recent, root, false, File.GetLastWriteTimeUtc(recent), FileAttributes.Normal), (string)null);
            Eq("校验：根目录外文件拒绝", v.CheckFile(@"C:\TempEvil\a.tmp", root, true, oldUtc, FileAttributes.Normal), SkipReasons.OutsideScope);
            Eq("校验：根目录自身不算文件", v.CheckFile(root, root, true, oldUtc, FileAttributes.Normal), SkipReasons.OutsideScope);
            Eq("校验：重解析点拒绝", v.CheckFile(old, root, true, oldUtc, FileAttributes.ReparsePoint), SkipReasons.Reparse);
            Eq("校验：系统属性拒绝", v.CheckFile(old, root, true, oldUtc, FileAttributes.System), SkipReasons.SystemAttr);
            Eq("校验：UNC 候选拒绝", v.CheckFile(@"\\server\share\x.tmp", root, true, oldUtc, FileAttributes.Normal), SkipReasons.OutsideScope);

            // 用户保护区 / 云同步 / 程序目录 / 自身数据目录 / 系统关键目录
            string f;
            f = WriteOld(P("profile", "Documents", "thesis.docx"), "x", 30);
            Eq("保护：文档目录跳过", v.CheckFile(f, P("profile"), true, oldUtc, FileAttributes.Normal), SkipReasons.UserProtected);
            f = WriteOld(P("profile", "Desktop", "a.tmp"), "x", 30);
            Eq("保护：桌面目录跳过", v.CheckFile(f, P("profile"), true, oldUtc, FileAttributes.Normal), SkipReasons.UserProtected);
            f = WriteOld(P("profile", "Downloads", "setup.exe"), "x", 30);
            Eq("保护：下载目录跳过", v.CheckFile(f, P("profile"), true, oldUtc, FileAttributes.Normal), SkipReasons.UserProtected);
            f = WriteOld(P("profile", "OneDrive", "note.tmp"), "x", 30);
            Eq("保护：云同步目录跳过", v.CheckFile(f, P("profile"), true, oldUtc, FileAttributes.Normal), SkipReasons.Cloud);
            f = WriteOld(P("app", "cache.tmp"), "x", 30);
            Eq("保护：程序目录跳过", v.CheckFile(f, P("app"), true, oldUtc, FileAttributes.Normal), SkipReasons.ProgramDir);
            f = WriteOld(P("app", "QingJing-data", "audit.log"), "x", 30);
            Eq("保护：自身数据目录跳过", v.CheckFile(f, P("app", "QingJing-data"), true, oldUtc, FileAttributes.Normal), SkipReasons.AppSelf);
            f = WriteOld(P("win", "System32", "drivers", "x.tmp"), "x", 30);
            Eq("保护：系统关键目录跳过", v.CheckFile(f, P("win"), true, oldUtc, FileAttributes.Normal), SkipReasons.SystemDir);
            f = WriteOld(P("win", "Temp", "x.tmp"), "x", 30); // 测试环境不是真实 C:\Windows，按系统关键目录保护
            Eq("保护：非真实 Windows 目录下的 win 子目录跳过", v.CheckFile(f, P("win", "Temp"), true, oldUtc, FileAttributes.Normal), SkipReasons.SystemDir);

            // 联想电脑管家相关目录一律不触碰
            string[] vendors = new string[] { "Lenovo", "联想电脑管家", "LPCManager", "PCManager", "MSPCManager" };
            foreach (string vendor in vendors)
            {
                string vf = WriteOld(P("temp", vendor, "cache.tmp"), "x", 30);
                Eq("保护：厂商目录跳过 " + vendor, v.CheckFile(vf, root, true, oldUtc, FileAttributes.Normal), SkipReasons.Vendor);
            }

            // Git 仓库：.git 目录 / .git 文件 / 子目录 / 仓库外文件
            string repo = P("temp", "myrepo");
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            f = WriteOld(Path.Combine(repo, "build", "obj.tmp"), "x", 30);
            Eq("保护：Git 仓库内文件跳过", v.CheckFile(f, root, true, oldUtc, FileAttributes.Normal), SkipReasons.GitRepo);
            string repo2 = P("temp", "worktree");
            Directory.CreateDirectory(repo2);
            File.WriteAllText(Path.Combine(repo2, ".git"), "gitdir: elsewhere");
            f = WriteOld(Path.Combine(repo2, "a.tmp"), "x", 30);
            Eq("保护：.git 文件的仓库同样跳过", v.CheckFile(f, root, true, oldUtc, FileAttributes.Normal), SkipReasons.GitRepo);
            string outsideRepo = WriteOld(P("temp", "plain", "b.tmp"), "x", 30);
            Check("保护：仓库外普通文件放行", v.CheckFile(outsideRepo, root, true, oldUtc, FileAttributes.Normal) == null);

            // 白名单目录及其子目录
            string keep = P("temp", "keep");
            string kf = WriteOld(Path.Combine(keep, "sub", "c.tmp"), "x", 30);
            SafetyValidator vw = NewValidator(keep);
            Eq("白名单：目录内文件跳过", vw.CheckFile(kf, root, true, oldUtc, FileAttributes.Normal), SkipReasons.Whitelist);
            Eq("白名单：目录遍历同样跳过", vw.CheckDirectory(Path.Combine(keep, "sub"), root, FileAttributes.Directory), SkipReasons.Whitelist);
            Eq("白名单：仅前缀相似的目录不误伤", NewValidator(Path.Combine(root, "keep")).CheckFile(WriteOld(P("temp", "keep2", "d.tmp"), "x", 30), root, true, oldUtc, FileAttributes.Normal), (string)null);
            Eq("目录：越界目录拒绝", v.CheckDirectory(P("app"), root, FileAttributes.Directory), SkipReasons.OutsideScope);
        }

        // ---------------- 默认勾选策略 ----------------

        private static void RunSelectionTests()
        {
            ScanReport r = new ScanReport();
            foreach (CategoryDefinition def in CleanCategories.BuildDefinitions())
            {
                CategoryScanResult c = new CategoryScanResult();
                c.Definition = def;
                c.TotalCount = 5; c.TotalBytes = 1024;
                if (def.Kind == CategoryKind.SystemTemp) { c.Files.Add(new FileCandidate { Path = "x", Length = 10 }); }
                r.Categories.Add(c);
            }
            HashSet<CategoryKind> sel = SelectionPolicy.GetDefaultSelection(r);
            Check("勾选：默认只选 4 个低风险类", sel.Count == 4, "count=" + sel.Count);
            Check("勾选：系统/用户临时、浏览器、缩略图默认选中",
                sel.Contains(CategoryKind.SystemTemp) && sel.Contains(CategoryKind.UserTemp) && sel.Contains(CategoryKind.BrowserCache) && sel.Contains(CategoryKind.ThumbnailCache));
            Check("勾选：日志/更新残留/回收站默认不选",
                !sel.Contains(CategoryKind.LogFiles) && !sel.Contains(CategoryKind.UpdateLeftover) && !sel.Contains(CategoryKind.RecycleBin));
            Check("勾选：高风险类别定义正确", r.Find(CategoryKind.RecycleBin).Definition.Risk == RiskLevel.High);
            Check("勾选：日志与更新残留为中风险", r.Find(CategoryKind.LogFiles).Definition.Risk == RiskLevel.Medium && r.Find(CategoryKind.UpdateLeftover).Definition.Risk == RiskLevel.Medium);

            r.Find(CategoryKind.SystemTemp).TotalCount = 0;
            r.Find(CategoryKind.SystemTemp).TotalBytes = 0;
            HashSet<CategoryKind> sel2 = SelectionPolicy.GetDefaultSelection(r);
            Check("勾选：没有内容的低风险类不默认选中", !sel2.Contains(CategoryKind.SystemTemp) && sel2.Count == 3);
            r.Find(CategoryKind.RecycleBin).Error = "无法读取";
            Check("勾选：出错类别不选中", !SelectionPolicy.GetDefaultSelection(r).Contains(CategoryKind.RecycleBin));
            Check("勾选：空报告安全返回空集", SelectionPolicy.GetDefaultSelection(null).Count == 0);
        }

        // ---------------- 清理执行与误删防护 ----------------

        private static void RunCleanEngineTests()
        {
            string root = P("temp", "clean");
            Directory.CreateDirectory(root);
            MemoryReleaser.IsElevated(); // 仅访问，不改变权限
            FakeRecycleBin fake = new FakeRecycleBin();
            SafetyValidator baseV = NewValidator();

            // 1) 未确认必须抛异常且不删除
            string fNoConfirm = WriteOld(Path.Combine(root, "noconfirm.tmp"), "hello world", 30);
            ScanReport rep = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(fNoConfirm) });
            CleanRequest bad = new CleanRequest();
            bad.SelectedKinds.Add(CategoryKind.SystemTemp);
            bad.Now = _now;
            bool threw = false;
            try { new CleanEngine(baseV, fake).Execute(rep, bad, null, CancellationToken.None, null); }
            catch (InvalidOperationException) { threw = true; }
            Check("清理：未确认（UserConfirmed=false）直接抛异常", threw);
            Check("清理：未确认时文件仍然存在", File.Exists(fNoConfirm));

            // 2) 未勾选的类别不处理
            string fUnsel = WriteOld(Path.Combine(root, "unselected.tmp"), "abc", 30);
            ScanReport rep2 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(fUnsel) });
            CleanRequest qUnsel = Req(CategoryKind.UserTemp);
            CleanReport rUnsel = new CleanEngine(baseV, fake).Execute(rep2, qUnsel, null, CancellationToken.None, null);
            Check("清理：未勾选类别不删除", File.Exists(fUnsel) && rUnsel.TotalCleanedCount == 0 && !rUnsel.Categories[0].Selected);

            // 3) 试运行只报告不删除
            string fDry = WriteOld(Path.Combine(root, "dry.tmp"), "dry run content", 30);
            MemAudit auditDry = new MemAudit();
            ScanReport rep3 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(fDry) });
            CleanRequest qDry = Req(CategoryKind.SystemTemp); qDry.DryRun = true;
            CleanReport rDry = new CleanEngine(baseV, fake).Execute(rep3, qDry, null, CancellationToken.None, auditDry);
            Check("试运行：文件不被删除", File.Exists(fDry));
            Check("试运行：结果计入可清理数量与字节", rDry.DryRun && rDry.TotalCleanedCount == 1 && rDry.TotalCleanedBytes == new FileInfo(fDry).Length);
            Check("试运行：审计记录 WOULD_DELETE", auditDry.Lines.Any(l => l.StartsWith("WOULD_DELETE")) && !auditDry.Lines.Any(l => l.StartsWith("DELETED")));

            // 4) 真实清理旧文件（仅删除所选单个文件）
            string keepSibling = WriteOld(Path.Combine(root, "sibling-doc.txt"), "not selected", 30);
            string fReal = WriteOld(Path.Combine(root, "real.tmp"), "delete me", 30);
            long realLen = new FileInfo(fReal).Length;
            MemAudit audit = new MemAudit();
            ScanReport rep4 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(fReal) });
            CleanReport rReal = new CleanEngine(baseV, fake).Execute(rep4, Req(CategoryKind.SystemTemp), null, CancellationToken.None, audit);
            Check("真实清理：旧临时文件已删除", !File.Exists(fReal));
            Check("真实清理：未在清单中的同目录文件不受影响", File.Exists(keepSibling));
            Check("真实清理：结果统计正确", rReal.TotalCleanedCount == 1 && rReal.TotalCleanedBytes == realLen && rReal.CleanedCategoryCount == 1);
            Check("真实清理：审计记录 DELETED", audit.Lines.Any(l => l.StartsWith("DELETED\t") && l.Contains("real.tmp")));

            // 5) 近期文件跳过
            string fRecent = WriteOld(Path.Combine(root, "recent.tmp"), "new", 2);
            ScanReport rep5 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(fRecent) });
            CleanReport rRecent = new CleanEngine(baseV, fake).Execute(rep5, Req(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            int nRecent; rRecent.SkippedReasons.TryGetValue(SkipReasons.Recent, out nRecent);
            Check("防护：7 天内修改的文件跳过并保留", File.Exists(fRecent) && nRecent == 1 && rRecent.TotalCleanedCount == 0);

            // 6) 被占用文件跳过
            string fLock = WriteOld(Path.Combine(root, "locked.tmp"), "locked", 30);
            FileCandidate cLock = Cand(fLock);
            ScanReport rep6 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { cLock });
            int nInUse;
            using (FileStream hold = new FileStream(fLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                CleanReport rLock = new CleanEngine(baseV, fake).Execute(rep6, Req(CategoryKind.SystemTemp), null, CancellationToken.None, null);
                rLock.SkippedReasons.TryGetValue(SkipReasons.InUse, out nInUse);
            }
            Check("防护：正在被占用的文件跳过并保留", File.Exists(fLock) && nInUse == 1);

            // 7) 扫描后文件变化跳过
            string fChanged = WriteOld(Path.Combine(root, "changed.tmp"), "v1", 30);
            FileCandidate cChanged = Cand(fChanged);
            File.AppendAllText(fChanged, "v2-more-data");
            ScanReport rep7 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { cChanged });
            CleanReport rChanged = new CleanEngine(baseV, fake).Execute(rep7, Req(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            int nChanged; rChanged.SkippedReasons.TryGetValue(SkipReasons.ChangedAfterScan, out nChanged);
            Check("防护：扫描后内容变化的文件跳过并保留", File.Exists(fChanged) && nChanged == 1 && rChanged.TotalCleanedCount == 0);

            // 8) 扫描后新增白名单跳过
            string fWl = WriteOld(Path.Combine(root, "afterwl.tmp"), "wl", 30);
            string wlDir = Path.Combine(root, "subkeep"); Directory.CreateDirectory(wlDir);
            string fWl2 = WriteOld(Path.Combine(wlDir, "deep.tmp"), "wl", 30);
            ScanReport rep8 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(fWl), Cand(fWl2) });
            CleanReport rWl = new CleanEngine(baseV, fake).Execute(rep8, Req(CategoryKind.SystemTemp, wlDir), null, CancellationToken.None, null);
            int nWl; rWl.SkippedReasons.TryGetValue(SkipReasons.Whitelist, out nWl);
            Check("防护：清理前复核白名单（含子目录）", File.Exists(fWl2) && nWl == 1);
            Check("防护：白名单之外的同批文件正常清理", !File.Exists(fWl));

            // 9) 扫描清单里混入根目录外的文件
            string fOutside = WriteOld(P("outside", "evil.tmp"), "outside", 30);
            ScanReport rep9 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(fOutside) });
            CleanReport rOut = new CleanEngine(baseV, fake).Execute(rep9, Req(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            int nOut; rOut.SkippedReasons.TryGetValue(SkipReasons.OutsideScope, out nOut);
            Check("防护：扫描清单中越界路径拒绝删除", File.Exists(fOutside) && nOut == 1);

            // 10) 目录与 Git 仓库中的文件即使混入清单也不删
            string gitFile = WriteOld(Path.Combine(root, "repo", "src", "a.tmp"), "git", 30);
            Directory.CreateDirectory(Path.Combine(root, "repo", ".git"));
            ScanReport rep10 = SingleReport(CategoryKind.SystemTemp, root, new List<FileCandidate> { Cand(gitFile) });
            CleanReport rGit = new CleanEngine(baseV, fake).Execute(rep10, Req(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            Check("防护：清单中 Git 仓库文件跳过", File.Exists(gitFile) && rGit.TotalCleanedCount == 0);

            // 11) 高风险回收站：未确认不调用；DryRun 不调用；确认后调用
            CategoryDefinition rb = CleanCategories.BuildDefinitions().First(d => d.IsRecycleBin);
            CategoryScanResult rbc = new CategoryScanResult();
            rbc.Definition = rb; rbc.IsRecycleBin = true; rbc.TotalCount = 5; rbc.TotalBytes = fake.Bytes;
            ScanReport rbRep = new ScanReport(); rbRep.Categories.Add(rbc);
            CleanRequest qRb = Req(CategoryKind.RecycleBin);
            qRb.HighRiskAcknowledged = false;
            CleanReport rRb1 = new CleanEngine(baseV, fake).Execute(rbRep, qRb, null, CancellationToken.None, null);
            int nAck; rRb1.SkippedReasons.TryGetValue(SkipReasons.HighRiskUnconfirmed, out nAck);
            Check("回收站：未二次确认时不调用系统清空", fake.EmptyCalls == 0 && nAck == 5 && rRb1.TotalCleanedCount == 0);
            qRb.DryRun = true; qRb.HighRiskAcknowledged = true;
            CleanReport rRbDry = new CleanEngine(baseV, fake).Execute(rbRep, qRb, null, CancellationToken.None, null);
            Check("回收站：试运行不调用系统清空但计入预览", fake.EmptyCalls == 0 && rRbDry.TotalCleanedCount == 5);
            qRb.DryRun = false;
            MemAudit auditRb = new MemAudit();
            CleanReport rRb2 = new CleanEngine(baseV, fake).Execute(rbRep, qRb, null, CancellationToken.None, auditRb);
            Check("回收站：确认后调用模拟清空并统计释放量", fake.EmptyCalls == 1 && rRb2.TotalCleanedCount == 5 && rRb2.TotalCleanedBytes == 1024 * 1024);
            Check("回收站：输出 RECYCLE 审计", auditRb.Lines.Any(l => l.StartsWith("RECYCLE\t") && l.Contains("EMPTIED")));

            // 12) 回收站清空失败：必须报错、不误报清理成功、跳过数只计一次
            FailingRecycleBin failRecycle = new FailingRecycleBin();
            CleanReport rRbFail = new CleanEngine(baseV, failRecycle).Execute(rbRep, qRb, null, CancellationToken.None, null);
            Check("回收站：失败路径报告错误且不误报成功",
                failRecycle.EmptyCalls == 1 && !string.IsNullOrEmpty(rRbFail.Categories[0].Error) &&
                rRbFail.TotalCleanedCount == 0 && rRbFail.TotalCleanedBytes == 0);
            int nFail; rRbFail.SkippedReasons.TryGetValue(SkipReasons.RecycleFailed, out nFail);
            Check("回收站：失败时跳过数与原因明细一致（不重复计数）",
                nFail == rbc.TotalCount && rRbFail.TotalSkippedCount == rbc.TotalCount,
                "reason=" + nFail + " total=" + rRbFail.TotalSkippedCount);

            // 13) 高风险未确认时跳过数不重复计数（回归：曾出现原因明细 N 项、总数 2N 项）
            CleanRequest qRbNoAck = Req(CategoryKind.RecycleBin);
            qRbNoAck.HighRiskAcknowledged = false;
            FakeRecycleBin noAckBin = new FakeRecycleBin();
            CleanReport rRbNoAck = new CleanEngine(baseV, noAckBin).Execute(rbRep, qRbNoAck, null, CancellationToken.None, null);
            int nNoAck; rRbNoAck.SkippedReasons.TryGetValue(SkipReasons.HighRiskUnconfirmed, out nNoAck);
            Check("回收站：未确认时跳过数与原因明细一致（不重复计数）",
                nNoAck == rbc.TotalCount && rRbNoAck.TotalSkippedCount == rbc.TotalCount,
                "reason=" + nNoAck + " total=" + rRbNoAck.TotalSkippedCount);
            Check("回收站：成功路径结果不含错误", string.IsNullOrEmpty(rRb2.Categories[0].Error));
        }

        // ---------------- 配置、历史与审计 ----------------

        private static void RunConfigStoreTests()
        {
            ConfigStore store = new ConfigStore(P("data"));
            SettingsData def = store.LoadSettings();
            Check("设置：默认跟随系统主题", def.Theme == "system");
            Check("设置：默认关闭试运行", !def.DryRun);
            Check("设置：默认不常驻托盘", !def.TrayMode);
            Check("设置：默认无保护进程", def.ProtectedProcesses.Count == 0);
            Check("设置：默认界面字号为 large", def.FontScale == "large", def.FontScale);

            SettingsData s = new SettingsData();
            s.Theme = "dark"; s.DryRun = true; s.TrayMode = true;
            s.FontScale = "xlarge";
            s.Whitelist.Add("D:\\Projects\\my-game");
            s.ProtectedProcesses.Add(@"C:\Games\CS2\cs2.EXE");
            s.ProtectedProcesses.Add("cs2");
            s.ProtectedProcesses.Add("VALORANT-Win64-Shipping");
            s.ProtectedProcesses.Add("obs64.exe");
            s.ProtectedProcesses.Add("");
            store.SaveSettings(s);
            SettingsData l = store.LoadSettings();
            Check("设置：主题/试运行/托盘/字号可持久化", l.Theme == "dark" && l.DryRun && l.TrayMode && l.FontScale == "xlarge", l.FontScale);
            Check("设置：白名单可持久化", l.Whitelist.Count == 1 && l.Whitelist[0] == "D:\\Projects\\my-game");
            Check("设置：保护进程规范化去路径、补 .exe、去重",
                l.ProtectedProcesses.Count == 3 && l.ProtectedProcesses.Contains("cs2.exe") && l.ProtectedProcesses.Any(x => x.ToLowerInvariant() == "valorant-win64-shipping.exe") && l.ProtectedProcesses.Contains("obs64.exe"),
                string.Join(",", l.ProtectedProcesses.ToArray()));

            List<HistoryEntry> list = new List<HistoryEntry>();
            for (int i = 0; i < 130; i++)
            {
                HistoryEntry e = new HistoryEntry();
                e.Type = "clean"; e.Id = "C-" + (129 - i); e.Time = "2026-12-20 10:00:00"; e.CleanedBytes = i;
                list.Add(e);
            }
            store.SaveHistory(list);
            List<HistoryEntry> hl = store.LoadHistory();
            Check("历史：最多保留 100 条", hl.Count == 100, "count=" + hl.Count);
            Check("历史：保留最新记录", hl[0].Id == "C-129" && hl[99].Id == "C-30", hl.Count > 0 ? hl[0].Id : "empty");

            // 损坏隔离
            File.WriteAllText(Path.Combine(P("data"), "history.json"), "{ this is not valid json !!");
            List<HistoryEntry> afterCorrupt = store.LoadHistory();
            bool isolated = Directory.GetFiles(P("data"), "history.json.corrupt-*").Length == 1;
            Check("历史：损坏文件被隔离且不影响启动", afterCorrupt.Count == 0 && isolated);

            // 同一秒内的两次内存释放 ID 必须唯一（回归：旧版按秒生成，会碰撞）
            MemorySnapshot snap = new MemorySnapshot { TotalBytes = 1000, AvailableBytes = 600, UsedBytes = 400, UsedPercent = 40 };
            MemoryReleaseResult r1 = new MemoryReleaseResult { Timestamp = new DateTime(2026, 12, 20, 10, 0, 0), Before = snap, After = snap };
            MemoryReleaseResult r2 = new MemoryReleaseResult { Timestamp = new DateTime(2026, 12, 20, 10, 0, 0), Before = snap, After = snap };
            string id1 = HistoryEntry.FromMemory(r1).Id;
            string id2 = HistoryEntry.FromMemory(r2).Id;
            Check("历史：同一秒两次内存释放 ID 唯一", id1 != id2, id1 + " / " + id2);

            // 审计日志
            using (FileAuditSink sink = new FileAuditSink(Path.Combine(P("data"), "audit.log")))
            {
                sink.Write("DELETED\tC-1\t12\tC:\\temp\\a.tmp");
                sink.Write("SKIP\tC-1\t7 天内修改\tC:\\temp\\b.tmp");
            }
            string auditPath = Path.Combine(P("data"), "audit.log");
            string[] lines = File.Exists(auditPath) ? File.ReadAllLines(auditPath) : new string[0];
            Check("审计：逐文件写入 audit.log", lines.Length == 2 && lines[0].Contains("DELETED") && lines[1].Contains("SKIP"));

            // 便携目录：优先 exe 同级目录，不可写时回退
            string portable = ConfigStore.ResolvePortableDirectory(P("work"));
            Check("数据目录：便携目录可写时优先使用同级 QingJing-data", portable != null && portable.IndexOf("QingJing-data", StringComparison.OrdinalIgnoreCase) >= 0, portable);
        }

        private static void RunFormatTests()
        {
            Eq("格式化：字节", Fmt.Bytes(1536), "1.5 KB");
            Eq("格式化：百分比", Fmt.Percent(0.655), "66%");
            Eq("格式化：百分比上限", Fmt.Percent(12.0), "999%");
            Eq("格式化：省略过长文本", Fmt.Elide("abcdefghij", 5), "abcd…");
            Check("格式化：计数带千分位", Fmt.Count(12345) == "12,345", Fmt.Count(12345));
        }

        // ---------------- 内存释放安全 ----------------

        private static bool IsCriticalName(string n)
        {
            string x = (n ?? "").ToLowerInvariant();
            if (x.EndsWith(".exe")) x = x.Substring(0, x.Length - 4);
            string[] crit = new string[] { "system", "idle", "registry", "memory compression", "smss", "csrss", "wininit", "services", "lsass", "winlogon", "svchost", "dwm", "fontdrvhost", "spoolsv", "explorer", "taskhostw", "sihost", "ctfmon", "conhost", "audiodg", "wudfhost", "searchindexer" };
            return crit.Contains(x);
        }

        private static void RunMemoryTests()
        {
            Eq("进程名：去掉路径与 .exe 后缀", MemoryReleaser.NormalizeProcessName(@"C:\Games\CS2\cs2.EXE"), "cs2");
            Eq("进程名：空值安全", MemoryReleaser.NormalizeProcessName(null), "");
            Eq("进程名：带 .exe 输入得到同名主体", MemoryReleaser.NormalizeProcessName("VALORANT-Win64-Shipping.exe"), "VALORANT-Win64-Shipping");
            Check("保护名单：cs2 保护 cs2.exe", MemoryReleaser.IsUserProtected("cs2.exe", new List<string> { "CS2" }));
            Check("保护名单：带路径输入也有效", MemoryReleaser.IsUserProtected("cs2.exe", new List<string> { @"D:\Steam\cs2.exe" }));
            Check("保护名单：未列入的进程不受影响", !MemoryReleaser.IsUserProtected("notepad.exe", new List<string> { "cs2.exe" }));
            Check("保护名单：空名单安全", !MemoryReleaser.IsUserProtected("cs2.exe", null));
            string canon;
            Check("保护名单校验：拒绝冒号洗白输入", !MemoryReleaser.TryNormalizeProtectedProcess("bad:name.exe", out canon));
            Check("保护名单校验：拒绝通配符与控制字符", !MemoryReleaser.TryNormalizeProtectedProcess("cs2|*.exe", out canon) && !MemoryReleaser.TryNormalizeProtectedProcess("cs2\tevil.exe", out canon));
            Check("保护名单校验：合法路径可规范化为 cs2.exe", MemoryReleaser.TryNormalizeProtectedProcess(@"D:\Steam\cs2.exe", out canon) && canon == "cs2.exe");

            // 目录伪装为文件候选必须被明确拒绝
            SafetyEnvironment dirEnv = SafetyEnvironment.CreateDefault(AppDomain.CurrentDomain.BaseDirectory, Path.Combine(Path.GetTempPath(), "qj-nodata"));
            SafetyValidator dirVal = new SafetyValidator(dirEnv, new List<string>(), DateTime.Now);
            string dirReason = dirVal.CheckFile(@"C:\Temp\looks-like.tmp", @"C:\Temp", true, DateTime.UtcNow.AddDays(-30), FileAttributes.Directory | FileAttributes.Normal);
            Eq("防护：目录候选被明确拒绝", dirReason, SkipReasons.NotRegular);

            MemorySnapshot s = MemoryReleaser.GetSnapshot();
            Check("内存快照：总量/可用/已用一致", s.TotalBytes > 0 && s.AvailableBytes > 0 && s.UsedBytes == s.TotalBytes - s.AvailableBytes && s.UsedPercent >= 0 && s.UsedPercent <= 100, s.UsedBytes + "/" + s.TotalBytes + " " + s.UsedPercent);
            bool elevated = MemoryReleaser.IsElevated(); // 不应抛异常；默认普通权限

            MemoryReleaser r = new MemoryReleaser();
            MemoryPlan p1 = r.BuildPlan(new List<string>());
            Check("候选计划：返回非空计划", p1 != null && p1.Candidates != null);
            Check("候选计划：保护了系统关键进程与带窗口程序", p1.CriticalProtected > 0 && p1.TotalProtected > 0);
            Check("候选计划：按工作集从大到小排序", p1.Candidates.Count < 2 || p1.Candidates[0].WorkingSetBytes >= p1.Candidates[1].WorkingSetBytes);
            Check("候选计划：估算释放量保守（工作集 20%，四舍五入误差 ≤ 1 字节）", Math.Abs(p1.EstimatedBytes - (long)Math.Round(p1.CandidateWorkingSetBytes * 0.2)) <= 1 && p1.EstimatedBytes <= p1.CandidateWorkingSetBytes);
            int selfPid = Process.GetCurrentProcess().Id;
            Check("候选计划：不包含自身进程", !p1.Candidates.Any(c => c.ProcessId == selfPid));
            Check("候选计划：不包含 PID<=4 与系统关键进程", !p1.Candidates.Any(c => c.ProcessId <= 4 || IsCriticalName(c.Name)), string.Join(",", p1.Candidates.Take(5).Select(c => c.Name).ToArray()));
            bool windowedHit = false;
            foreach (MemoryCandidate c in p1.Candidates)
            {
                try
                {
                    Process pr = Process.GetProcessById(c.ProcessId);
                    if (pr.MainWindowHandle != IntPtr.Zero || pr.MainWindowTitle.Length > 0) { windowedHit = true; break; }
                }
                catch { }
            }
            Check("候选计划：暂未发现带可见窗口的候选进程", !windowedHit);

            // 用户保护名单：按名字排除候选并计入保护数量
            if (p1.Candidates.Count > 0)
            {
                string protectedName = p1.Candidates[0].Name;
                MemoryPlan p2 = r.BuildPlan(new List<string> { protectedName });
                Check("候选计划：用户保护名单中的进程被排除", !p2.Candidates.Any(c => c.Name == protectedName));
                Check("候选计划：保护名单计数增加", p2.WhitelistProtected > p1.WhitelistProtected || p2.Candidates.Count < p1.Candidates.Count);
            }

            // 启动一个独立子进程，验证释放前后它都不会被结束
            ProcessStartInfo psi = new ProcessStartInfo("ping.exe", "-n 25 127.0.0.1");
            psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
            Process child = Process.Start(psi);
            try
            {
                Thread.Sleep(300);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long wsBefore = Process.GetCurrentProcess().WorkingSet64;
                MemoryReleaseResult res = r.Release(false, new List<string> { "cs2.exe" });
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long wsAfter = Process.GetCurrentProcess().WorkingSet64;
                Check("内存释放：返回前后快照与统计", res != null && res.Before != null && res.After != null && res.Before.TotalBytes > 0 && res.After.TotalBytes == res.Before.TotalBytes);
                Check("内存释放：普通模式不启用管理员能力", !res.AdminMode && !res.StandbyListPurged && !res.FileCacheTrimmed);
                Check("内存释放：FreedBytes = 释放后可用 - 释放前可用", res.FreedBytes == res.After.AvailableBytes - res.Before.AvailableBytes);
                Check("内存释放：输出说明文字", !string.IsNullOrEmpty(res.Note));
                Check("内存释放：结果快照百分比范围正确", res.After.UsedPercent >= 0 && res.After.UsedPercent <= 100, res.After.UsedPercent.ToString());
                Check("内存释放：不结束正在运行的程序（子进程仍存活）", !child.HasExited);
                Check("内存释放：调用方进程正常存活", Process.GetCurrentProcess().Id == selfPid);
                Check("内存释放：自身工作集不会异常上涨（<= 之前 + 16MB）", wsAfter <= wsBefore + 16L * 1024 * 1024, "before=" + wsBefore + " after=" + wsAfter);
                MemoryPlan pAfter = r.BuildPlan(new List<string>());
                Check("内存释放后：计划可重新生成", pAfter != null);
                bool trimOk = false;
                try { MemoryReleaser.TrimSelfWorkingSetIfLarge(long.MaxValue); MemoryReleaser.TrimSelfWorkingSetIfLarge(0); trimOk = true; }
                catch { trimOk = false; }
                Check("自身回收：按阈值判断路径安全不抛异常", trimOk);
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(); } catch { }
                try { child.Dispose(); } catch { }
            }
        }
    }
}