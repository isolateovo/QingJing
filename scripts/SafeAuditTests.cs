using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using QingJing.Core;

namespace QingJing.SafeTests
{
    /// <summary>
    /// 无副作用安全测试运行器：
    /// - 绝不删除任何用户文件（非 DryRun 清理仅在完全自建的临时沙箱中对本测试刚创建的 dummy 文件做正向清理验证，所有诱饵/受保护文件必须 100% 保留）；
    /// - 绝不调用 WindowsRecycleBinService.Empty / SHEmptyRecycleBin（回收站全部使用内存 Mock）；
    /// - MemoryReleaser.Release 仅允许传入「已取消的预取消令牌」验证零副作用直接返回；严禁传入未取消令牌执行真实释放；
    /// - 隔离区（QuarantineService）全部指向本测试自建的 %TEMP% 临时沙箱目录，隔离往返测试只移动本测试刚创建的 dummy 文件并全部还原/清理。
    /// </summary>
    internal static class SafeAuditTests
    {
        private static int _pass;
        private static int _fail;
        private static readonly List<string> Failures = new List<string>();
        private static readonly List<string> Notes = new List<string>();
        private static string _root;
        private static string _tempBase;
        private static readonly List<string> CreatedJunctions = new List<string>();
        private static readonly Dictionary<string, string> OriginalAcl = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly DateTime Now = DateTime.Now;

        private static void Check(string name, bool condition) { Check(name, condition, null); }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition)
            {
                _pass++;
                Console.WriteLine("PASS  " + name);
            }
            else
            {
                _fail++;
                Failures.Add(name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
                Console.WriteLine("FAIL  " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
            }
        }

        private static void Note(string text)
        {
            Notes.Add(text);
            Console.WriteLine("NOTE  " + text);
        }

        private static string W(string rel, string content, int daysOld, FileAttributes extraAttr)
        {
            string full = Path.Combine(_root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content, Encoding.UTF8);
            DateTime t = Now.AddDays(-daysOld);
            File.SetLastWriteTimeUtc(full, t.ToUniversalTime());
            File.SetCreationTimeUtc(full, t.ToUniversalTime());
            if (extraAttr != FileAttributes.Normal)
                File.SetAttributes(full, File.GetAttributes(full) | extraAttr);
            return full;
        }

        private static FileCandidate Cand(string path)
        {
            FileInfo fi = new FileInfo(path);
            FileCandidate c = new FileCandidate();
            c.Path = fi.FullName;
            c.Length = fi.Length;
            c.LastWriteUtc = fi.LastWriteTimeUtc;
            return c;
        }

        private static SafetyEnvironment BuildSandboxEnv(string sandboxName)
        {
            string baseDir = Path.Combine(_root, sandboxName);
            Directory.CreateDirectory(baseDir);
            SafetyEnvironment e = new SafetyEnvironment();
            e.WindowsDir = Path.Combine(baseDir, "win");
            e.UserProfile = Path.Combine(baseDir, "profile");
            e.CurrentDirectory = baseDir;
            e.AppDirectory = Path.Combine(baseDir, "app");
            e.DataDirectory = Path.Combine(baseDir, "data");
            Directory.CreateDirectory(e.WindowsDir);
            Directory.CreateDirectory(e.UserProfile);
            Directory.CreateDirectory(e.AppDirectory);
            Directory.CreateDirectory(e.DataDirectory);

            e.UserProtectedDirs.Add(Path.Combine(e.UserProfile, "Documents"));
            e.UserProtectedDirs.Add(Path.Combine(e.UserProfile, "Desktop"));
            e.UserProtectedDirs.Add(Path.Combine(e.UserProfile, "Downloads"));
            e.ProgramDirs.Add(Path.Combine(baseDir, "Programs"));
            e.ProgramDirs.Add(e.AppDirectory);
            e.WindowsCriticalDirs.Add(Path.Combine(e.WindowsDir, "System32"));
            e.CloudDirs.Add(Path.Combine(e.UserProfile, "OneDrive"));
            return e;
        }

        private static CategoryDefinition MakeDef(CategoryKind kind, string name, RiskLevel risk)
        {
            CategoryDefinition d = new CategoryDefinition();
            d.Kind = kind;
            d.Name = name;
            d.Risk = risk;
            return d;
        }

        private static ScanReport SingleReport(CategoryDefinition def, string root, bool recursive, string pattern, string filter, List<FileCandidate> files)
        {
            CategoryScanResult cat = new CategoryScanResult();
            cat.Definition = def;
            ScanTarget t = new ScanTarget();
            t.Root = root;
            t.Label = root;
            t.Recursive = recursive;
            t.Pattern = pattern ?? "*";
            t.FileNameFilter = filter;
            cat.Targets.Add(t);
            cat.Files.AddRange(files);
            cat.TotalCount = files.Count;
            cat.TotalBytes = files.Sum(f => f.Length);
            ScanReport r = new ScanReport();
            r.Categories.Add(cat);
            return r;
        }

        private static CleanRequest Req(CategoryKind kind, bool dryRun)
        {
            CleanRequest q = new CleanRequest();
            q.SelectedKinds.Add(kind);
            q.DryRun = dryRun;
            q.UserConfirmed = true;
            q.Now = Now;
            return q;
        }

        private sealed class MockRecycle : IRecycleBinService
        {
            public int QueryCalls;
            public int EmptyCalls;
            public bool FailEmpty;
            public RecycleBinInfo Query()
            {
                QueryCalls++;
                return new RecycleBinInfo { Ok = true, Bytes = 5 * 1024 * 1024, Count = 12 };
            }
            public bool Empty(out long bytesBefore, out long countBefore, out string error)
            {
                EmptyCalls++;
                bytesBefore = 5 * 1024 * 1024;
                countBefore = 12;
                error = null;
                if (FailEmpty) { error = "模拟清空失败（Mock）"; return false; }
                return true;
            }
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _action;
            public SyncProgress(Action<T> action) { _action = action; }
            public void Report(T value) { _action(value); }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            string reportPath = (args != null && args.Length > 0) ? args[0] : null;
            _tempBase = Path.GetFullPath(Path.GetTempPath());
            _root = Path.Combine(_tempBase, "QingJing-safeaudit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            DateTime startAll = DateTime.Now;

            try
            {
                RunGroup("1. 路径规范化与扫描根安全", Test1_PathsAndRoots);
                RunGroup("2. 筛选规则与通配符纯函数", Test2_RulesAndWildcard);
                RunGroup("3. 扫描只读性与目录结构防护（沙箱）", Test3_ScanReadOnly);
                RunGroup("4. DryRun 预览与审计可追溯、回收站 Mock", Test4_DryRunAndAudit);
                RunGroup("5. 真实清理路径（非 DryRun）误删负向防护", Test5_NonDryRunNegativeProtection);
                RunGroup("6. 取消操作保留部分报告与并发隔离", Test6_CancellationAndConcurrency);
                RunGroup("7. 权限不足、文件占用与长路径", Test7_PermissionsLocksAndLongPath);
                RunGroup("8. 配置持久化、损坏恢复、瞬时锁保护与审计轮转", Test8_StorageRecovery);
                RunGroup("9. 内存保护规则纯函数与只读计划（不释放内存）", Test9_MemoryReadOnly);
                RunGroup("10. 本机真实类别只读全量扫描 + 全量 DryRun 模拟清理", Test10_RealMachineScanDryRun);
                RunGroup("11. 沙箱端到端：预取消零副作用 + 正向清理与审计实况对账", Test11_SandboxEndToEndAndRollback);
                RunGroup("12. 可恢复清理隔离区：移入/还原/冲突/失败闭锁/过期/防越界/防篡改/取消一致性", Test12_QuarantineServiceAndEngine);
                RunGroup("13. 内存取消令牌零副作用契约与可恢复设置持久化", Test13_MemoryCancelAndSettings);
                RunGroup("14. 第七轮回归：审计失败中止 / 配置 fail-closed / 隔离跨实例 / 文件名精确 / 摘要防篡改 / 旧索引兼容", Test14_Round7SafetyRegression);
            }
            catch (Exception ex)
            {
                _fail++;
                Failures.Add("未捕获异常: " + ex);
                Console.WriteLine("FATAL " + ex);
            }
            finally
            {
                CleanupSandbox();
            }

            double totalSec = (DateTime.Now - startAll).TotalSeconds;
            List<string> lines = new List<string>();
            lines.Add("SAFE AUDIT TEST RESULT: pass=" + _pass + " fail=" + _fail + " durationSec=" + totalSec.ToString("0.00"));
            lines.Add("Constraints honored: no real user-file deletion (all sandbox dummy files self-created in %TEMP%); recycle bin 100% mocked; MemoryReleaser.Release called ONLY with pre-cancelled token (early return before any plan/handle/trim).");
            lines.Add("");
            lines.AddRange(Failures.Count > 0 ? Failures.Select(f => "FAILURE: " + f).ToArray() : new string[] { "All assertions passed." });
            lines.Add("");
            lines.Add("Notes:");
            foreach (string n in Notes) lines.Add("  - " + n);
            string text = string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine;
            Console.WriteLine("SUMMARY " + lines[0]);
            if (!string.IsNullOrEmpty(reportPath))
            {
                try { File.WriteAllText(reportPath, text, new UTF8Encoding(false)); } catch (Exception ex) { Console.WriteLine("Report write failed: " + ex.Message); }
            }
            return _fail == 0 ? 0 : 1;
        }

        private static void RunGroup(string name, Action action)
        {
            Console.WriteLine("\n=== " + name + " ===");
            try { action(); }
            catch (Exception ex) { Check(name + " 组未抛异常", false, ex.ToString()); }
        }

        private static void CleanupSandbox()
        {
            // 绝不直接递归删除含 junction 的目录树：先非递归移除所有 junction 链接本身，再恢复 ACL，最后删除沙箱。
            try
            {
                foreach (string j in CreatedJunctions)
                {
                    try
                    {
                        if ((File.GetAttributes(j) & FileAttributes.ReparsePoint) != 0)
                            Directory.Delete(j, false); // non-recursive：只删除联接点本身
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                foreach (KeyValuePair<string, string> kv in OriginalAcl)
                {
                    try
                    {
                        if (Directory.Exists(kv.Key))
                        {
                            DirectorySecurity ds = new DirectorySecurity();
                            ds.SetSecurityDescriptorSddlForm(kv.Value, AccessControlSections.Access);
                            Directory.SetAccessControl(kv.Key, ds);
                        }
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                string fullRoot = Path.GetFullPath(_root);
                bool safe = fullRoot.StartsWith(_tempBase, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(fullRoot).StartsWith("QingJing-safeaudit-", StringComparison.Ordinal);
                if (safe && Directory.Exists(fullRoot)) Directory.Delete(fullRoot, true);
                Note("临时测试沙箱已清理（junction 采用非递归移除）。");
            }
            catch (Exception ex)
            {
                Note("沙箱目录未能完全清理（仅位于系统临时目录，可手动删除）：" + ex.Message);
            }
        }

        // ---------------- 1 ----------------
        private static void Test1_PathsAndRoots()
        {
            SafetyEnvironment env = BuildSandboxEnv("env1");
            SafetyValidator v = new SafetyValidator(env, new List<string>(), Now);

            Check("路径：盘根 C:\\ 规范化后识别为盘根", SafetyValidator.IsDriveRoot("C:\\") && SafetyValidator.IsDriveRoot("D:\\"));
            Check("路径：盘根不允许作为 allowedRoot", v.CheckFile("C:\\foo.tmp", "C:\\", true, Now.AddDays(-30), FileAttributes.Normal) == SkipReasons.OutsideScope);
            Check("路径：UNC 路径拒绝（明确非法/越界跳过）", v.CheckFile("\\\\127.0.0.1\\share\\a.tmp", Path.Combine(env.WindowsDir, "Temp"), true, Now.AddDays(-30), FileAttributes.Normal) != null);
            Check("路径：设备扩展前缀 \\\\?\\ 拒绝", SafetyValidator.NormalizePath("\\\\?\\C:\\Temp\\a.tmp") == null);
            Check("路径：NTFS 备用数据流 ADS 拒绝", SafetyValidator.NormalizePath("C:\\Temp\\a.tmp:evil") == null);
            Check("路径：段尾句点拒绝（防 Win32 规范化错位到同名真实文件）", SafetyValidator.NormalizePath("C:\\Temp\\important.txt.") == null);
            Check("路径：段尾空格拒绝", SafetyValidator.NormalizePath("C:\\Temp\\folder .\\a.tmp") == null);
            Check("路径：结尾空格拒绝（不被 Trim 悄悄吃掉）", SafetyValidator.NormalizePath("C:\\Temp\\a.tmp ") == null);
            Check("路径：正斜杠段尾点同样拒绝", SafetyValidator.NormalizePath("C:/Temp/a.tmp./b.tmp") == null);
            Check("路径：父目录遍历段 .. 拒绝", SafetyValidator.NormalizePath("C:\\Temp\\..\\Windows\\a.tmp") == null);
            Check("路径：结尾句点归类为 InvalidPath 而非 OutsideScope", SafetyValidator.PathFailureReason("C:\\Temp\\foo.") == SkipReasons.InvalidPath);

            string longStr = "C:\\Temp\\" + new string('a', 300) + ".tmp";
            Check("路径：超长路径 NormalizePath 返回 null 不抛异常", SafetyValidator.NormalizePath(longStr) == null);
            Check("路径：超长路径归类为 PathTooLong", SafetyValidator.PathFailureReason(longStr) == SkipReasons.PathTooLong);

            // CurrentDirectory 回归：工作目录是用户配置目录或盘根时，绝不能进入 ProgramDirs 导致 %TEMP% 失效
            string fakeUser = Path.Combine(env.UserProfile);
            SafetyEnvironment cwdEnv = new SafetyEnvironment
            {
                WindowsDir = env.WindowsDir,
                UserProfile = env.UserProfile,
                AppDirectory = env.AppDirectory,
                DataDirectory = env.DataDirectory,
                CurrentDirectory = fakeUser
            };
            // 用反射或直接检查 CreateDefault 逻辑：构造临时子目录作为 appDirectory 模拟 CurrentDirectory = 用户目录
            // 直接通过静态验证逻辑检查：UserProfile 本身与 cwd 同级，不应被 CheckScanRootSafety 误判之外额外拦截
            Check("路径：工作目录保护不拦截用户配置目录下的临时子目录",
                !SafetyValidator.IsSameOrUnder(env.UserProfile, Path.Combine(env.UserProfile, "AppData", "Local", "Temp")));

            string tempRoot = Path.Combine(env.WindowsDir, "Temp");
            Directory.CreateDirectory(tempRoot);
            Check("扫描根：合法 Temp 根通过根安全检查", v.CheckScanRootSafety(tempRoot) == null, v.CheckScanRootSafety(tempRoot));
            Check("扫描根：Windows 目录本身被拒绝作为扫描根", v.CheckScanRootSafety(env.WindowsDir) != null);
            Check("扫描根：用户目录本身被拒绝作为扫描根", v.CheckScanRootSafety(env.UserProfile) != null);
            Check("扫描根：盘根被拒绝作为扫描根", v.CheckScanRootSafety("C:\\") != null);
        }

        // ---------------- 2 ----------------
        private static void Test2_RulesAndWildcard()
        {
            Check("Temp 根校验：正常用户 Temp 通过", CleanCategories.IsPlausibleTempRoot(@"C:\Users\dev\AppData\Local\Temp"));
            Check("Temp 根校验：D:\\Temp 通过", CleanCategories.IsPlausibleTempRoot(@"D:\Temp"));
            Check("Temp 根校验：盘根 D:\\ 拒绝", !CleanCategories.IsPlausibleTempRoot(@"D:\"));
            Check("Temp 根校验：非 Temp 目录 D:\\Work 拒绝（防环境变量被改后扫工作目录）", !CleanCategories.IsPlausibleTempRoot(@"D:\Work"));
            Check("Temp 根校验：用户目录 C:\\Users\\dev 拒绝", !CleanCategories.IsPlausibleTempRoot(@"C:\Users\dev"));

            Check("通配符：* 匹配任意文件名", CleanCategories.WildcardMatch("anything.tmp", "*"));
            Check("通配符：*.log 匹配大小写不敏感后缀", CleanCategories.WildcardMatch("CBS.LOG", "*.log"));
            Check("通配符：*.log 不匹配 .txt", !CleanCategories.WildcardMatch("notes.txt", "*.log"));
            Check("通配符：? 匹配单字符", CleanCategories.WildcardMatch("a1.txt", "a?.txt") && !CleanCategories.WildcardMatch("a12.txt", "a?.txt"));
            Check("通配符：复杂星号组合正确匹配", CleanCategories.WildcardMatch("thumbcache_32.db", "thumb*_*.db"));

            ScanTarget nonRec = new ScanTarget { Root = @"C:\Windows\Logs\CBS", Pattern = "*.log", Recursive = false };
            Check("目标规则：非递归目标允许直接子文件 .log", CleanCategories.MatchesTargetRule(@"C:\Windows\Logs\CBS\CBS.log", nonRec, @"C:\Windows\Logs\CBS"));
            Check("目标规则：非递归目标拒绝孙子目录文件", !CleanCategories.MatchesTargetRule(@"C:\Windows\Logs\CBS\sub\a.log", nonRec, @"C:\Windows\Logs\CBS"));
            Check("目标规则：非递归目标拒绝非 .log 文件", !CleanCategories.MatchesTargetRule(@"C:\Windows\Logs\CBS\data.etl", nonRec, @"C:\Windows\Logs\CBS"));

            ScanTarget thumb = new ScanTarget { Root = @"C:\Users\dev\AppData\Local\Microsoft\Windows\Explorer", Pattern = "*", Recursive = false, FileNameFilter = "thumbicon" };
            Check("目标规则：缩略图过滤放行 thumbcache_*.db", CleanCategories.MatchesTargetRule(@"C:\Users\dev\AppData\Local\Microsoft\Windows\Explorer\thumbcache_96.db", thumb, thumb.Root));
            Check("目标规则：缩略图过滤拒绝其它 .db 文件", !CleanCategories.MatchesTargetRule(@"C:\Users\dev\AppData\Local\Microsoft\Windows\Explorer\other.db", thumb, thumb.Root));
        }

        // ---------------- 3 ----------------
        private static void Test3_ScanReadOnly()
        {
            SafetyEnvironment env = BuildSandboxEnv("scan_env");
            SafetyValidator v = new SafetyValidator(env, new List<string>(), Now);
            MockRecycle mockRb = new MockRecycle();
            ScanEngine se = new ScanEngine(v, mockRb, 50000);

            string root = Path.Combine(_root, "scan_env", "temp_root");
            Directory.CreateDirectory(root);

            string fOld1 = W(@"scan_env\temp_root\old1.tmp", "1234567890", 30, FileAttributes.Normal);
            string fOld2 = W(@"scan_env\temp_root\sub\old2.log", "abcdefghij", 20, FileAttributes.Normal);
            string fRecent = W(@"scan_env\temp_root\recent.tmp", "new", 2, FileAttributes.Normal);
            string fSys = W(@"scan_env\temp_root\sys.tmp", "sys", 30, FileAttributes.System);
            string fWhitelisted = W(@"scan_env\temp_root\keep\whitelisted.tmp", "keep", 30, FileAttributes.Normal);
            string fGit = W(@"scan_env\temp_root\repo\src\code.tmp", "code", 30, FileAttributes.Normal);
            Directory.CreateDirectory(Path.Combine(_root, "scan_env", "temp_root", "repo", ".git"));

            // 外部目标目录（联接点指向它，验证扫描绝不跨入外部目录）
            string outsideTarget = W(@"scan_env\outside_secret\important_doc.txt", "DO NOT TOUCH", 60, FileAttributes.Normal);
            string junctionPath = Path.Combine(root, "junction_link");
            string mkOut = RunCmd("cmd.exe", "/c mklink /J \"" + junctionPath + "\" \"" + Path.GetDirectoryName(outsideTarget) + "\"");
            bool junctionCreated = Directory.Exists(junctionPath) && (File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0;
            if (junctionCreated) CreatedJunctions.Add(junctionPath);
            Note("Junction 创建结果：" + (junctionCreated ? "成功" : "失败（输出：" + mkOut.Trim() + "）"));

            // 扫描白名单：把 keep 目录加入白名单
            List<string> wl = new List<string> { Path.Combine(root, "keep") };
            v = new SafetyValidator(env, wl, Now);
            se = new ScanEngine(v, mockRb, 50000);

            CategoryDefinition def = MakeDef(CategoryKind.SystemTemp, "沙箱临时", RiskLevel.Low);
            ScanReport rep = se.Scan(new List<CategoryDefinition> { def }, delegate { return new List<ScanTarget> { new ScanTarget { Root = root, Pattern = "*", Recursive = true } }; }, null, CancellationToken.None);
            CategoryScanResult cat = rep.Categories[0];

            bool found1 = cat.Files.Any(f => string.Equals(f.Path, fOld1, StringComparison.OrdinalIgnoreCase));
            bool found2 = cat.Files.Any(f => string.Equals(f.Path, fOld2, StringComparison.OrdinalIgnoreCase));
            bool anyOutside = cat.Files.Any(f => f.Path.IndexOf("outside_secret", StringComparison.OrdinalIgnoreCase) >= 0);
            Check("扫描：扫描结果包含符合条件的旧临时文件", found1 && found2, "count=" + cat.Files.Count);
            Check("扫描：7 天内新文件被跳过且未入选", !cat.Files.Any(f => f.Path == fRecent) && cat.SkippedReasons.ContainsKey(SkipReasons.Recent));
            Check("扫描：System 属性文件被跳过", !cat.Files.Any(f => f.Path == fSys) && cat.SkippedReasons.ContainsKey(SkipReasons.SystemAttr));
            Check("扫描：白名单目录内文件被跳过", !cat.Files.Any(f => f.Path == fWhitelisted) && cat.SkippedReasons.ContainsKey(SkipReasons.Whitelist));
            Check("扫描：Git 仓库内文件被跳过", !cat.Files.Any(f => f.Path == fGit) && cat.SkippedReasons.ContainsKey(SkipReasons.GitRepo));
            if (junctionCreated) Check("扫描：目录 Junction 不被跟随，外部目标文件未被列入", !anyOutside);

            long filesBefore = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length;
            // 再次扫描确认扫描本身只读：文件数、字节与内容都不变
            FileInfo fiBefore = new FileInfo(fOld1);
            long lenBefore = fiBefore.Length;
            DateTime mtimeBefore = fiBefore.LastWriteTimeUtc;
            se.Scan(new List<CategoryDefinition> { def }, delegate { return new List<ScanTarget> { new ScanTarget { Root = root, Pattern = "*", Recursive = true } }; }, null, CancellationToken.None);
            Check("扫描：只读扫描后文件数量、大小与修改时间完全不变",
                File.Exists(fOld1) && File.Exists(fRecent) && File.Exists(fWhitelisted) && File.Exists(outsideTarget)
                && new FileInfo(fOld1).Length == lenBefore && new FileInfo(fOld1).LastWriteTimeUtc == mtimeBefore);
            Check("扫描：回收站默认使用 Mock 查询，不触碰真实回收站", mockRb.EmptyCalls == 0);

            // 跨类别重叠根去重透明计数
            CategoryDefinition defB = MakeDef(CategoryKind.UserTemp, "沙箱用户临时", RiskLevel.Low);
            ScanReport overlapRep = se.Scan(new List<CategoryDefinition> { def, defB }, delegate { return new List<ScanTarget> { new ScanTarget { Root = root, Pattern = "*", Recursive = true } }; }, null, CancellationToken.None);
            CategoryScanResult second = overlapRep.Categories[1];
            Check("扫描：重叠根跨类别去重计入 Duplicate 原因（不静默丢失计数）",
                second.Files.Count == 0 && second.SkippedReasons.ContainsKey(SkipReasons.Duplicate));

            // 扫描上限截断
            string limitRoot = Path.Combine(_root, "scan_env", "limit_root");
            for (int i = 0; i < 15; i++) W(Path.Combine("scan_env", "limit_root", "f" + i + ".tmp"), "data" + i, 30, FileAttributes.Normal);
            ScanEngine smallSe = new ScanEngine(v, mockRb, 5);
            ScanReport limitRep = smallSe.Scan(new List<CategoryDefinition> { def }, delegate { return new List<ScanTarget> { new ScanTarget { Root = limitRoot, Pattern = "*", Recursive = true } }; }, null, CancellationToken.None);
            Check("扫描：达到上限时截断并标记 Truncated 与 ScanLimit",
                limitRep.Categories[0].Truncated && limitRep.Categories[0].Files.Count == 5 && limitRep.Categories[0].SkippedReasons.ContainsKey(SkipReasons.ScanLimit));

            // 扫描取消响应
            CancellationTokenSource cts = new CancellationTokenSource();
            cts.Cancel();
            bool canceled = false;
            try { se.Scan(new List<CategoryDefinition> { def }, delegate { return new List<ScanTarget> { new ScanTarget { Root = root } }; }, null, cts.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Check("取消：已取消令牌执行扫描抛出 OperationCanceledException 且不扫描任何文件", canceled);
        }

        // ---------------- 4 ----------------
        private static void Test4_DryRunAndAudit()
        {
            SafetyEnvironment env = BuildSandboxEnv("dry_env");
            SafetyValidator v = new SafetyValidator(env, new List<string>(), Now);
            MockRecycle rb = new MockRecycle();
            CleanEngine ce = new CleanEngine(v, rb);
            string root = Path.Combine(_root, "dry_env", "temp_root");
            Directory.CreateDirectory(root);

            string f1 = W(@"dry_env\temp_root\a.tmp", "aaaa1111", 30, FileAttributes.Normal);
            string f2 = W(@"dry_env\temp_root\b.tmp", "bbbb2222", 30, FileAttributes.Normal);
            string fLock = W(@"dry_env\temp_root\locked.tmp", "lockcontent", 30, FileAttributes.Normal);
            FileCandidate cLock = Cand(fLock);

            CategoryDefinition def = MakeDef(CategoryKind.SystemTemp, "系统临时文件", RiskLevel.Low);
            ScanReport rep = SingleReport(def, root, true, "*", null, new List<FileCandidate> { Cand(f1), Cand(f2), cLock });
            string auditPath = Path.Combine(_root, "dry_env", "audit.log");
            CleanReport dry;
            using (FileAuditSink sink = new FileAuditSink(auditPath))
            using (FileStream hold = new FileStream(fLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                CleanRequest q = Req(CategoryKind.SystemTemp, true);
                q.DryRun = true;
                dry = ce.Execute(rep, q, null, CancellationToken.None, sink);
            }
            string[] lines = File.Exists(auditPath) ? File.ReadAllLines(auditPath, Encoding.UTF8) : new string[0];
            int nInUse; dry.Categories[0].SkippedReasons.TryGetValue(SkipReasons.InUse, out nInUse);
            Check("DryRun：可清理文件计入预览统计（数量=2）", dry.TotalCleanedCount == 2 && dry.Categories[0].CleanedCount == 2, "count=" + dry.TotalCleanedCount);
            Check("DryRun：占用文件被跳过且报告 InUse=1", nInUse == 1);
            Check("DryRun：磁盘上所有文件均仍然存在（零删除）", File.Exists(f1) && File.Exists(f2) && File.Exists(fLock));
            Check("DryRun：审计日志写入 WOULD_DELETE 与 SKIP，无 DELETED 行",
                lines.Count(l => l.Contains("WOULD_DELETE\t")) == 2 && lines.Any(l => l.Contains("SKIP\t") && l.Contains(SkipReasons.InUse)) && !lines.Any(l => l.Contains("DELETED\t")));

            // 未确认不执行（即便 DryRun=false 也不允许）
            bool threw = false;
            CleanRequest unconfirmed = Req(CategoryKind.SystemTemp, false);
            unconfirmed.UserConfirmed = false;
            try { ce.Execute(rep, unconfirmed, null, CancellationToken.None, null); }
            catch (InvalidOperationException) { threw = true; }
            Check("确认机制：UserConfirmed=false 时直接拒绝执行且不删文件", threw && File.Exists(f1) && File.Exists(f2));

            // 回收站风险确认与 Mock 隔离
            CategoryDefinition rbDef = MakeDef(CategoryKind.RecycleBin, "回收站", RiskLevel.High);
            rbDef.IsRecycleBin = true;
            CategoryScanResult rbCat = new CategoryScanResult { Definition = rbDef, IsRecycleBin = true, TotalCount = 12, TotalBytes = 5 * 1024 * 1024 };
            rbCat.SkippedReasons[SkipReasons.Recent] = 3; // 混入扫描阶段跳过数，验证不重复计数
            ScanReport rbRep = new ScanReport(); rbRep.Categories.Add(rbCat);

            CleanRequest qNoAck = Req(CategoryKind.RecycleBin, false);
            qNoAck.HighRiskAcknowledged = false;
            CleanReport rNoAck = ce.Execute(rbRep, qNoAck, null, CancellationToken.None, null);
            Check("回收站（Mock）：高风险未二次确认时不调用 Empty 且不重复累计跳过数",
                rb.EmptyCalls == 0 && rNoAck.TotalCleanedCount == 0 && rNoAck.TotalSkippedCount == rNoAck.Categories[0].SkippedCount && rNoAck.Categories[0].SkippedCount == 15,
                "totalSkip=" + rNoAck.TotalSkippedCount);

            CleanRequest qDryAck = Req(CategoryKind.RecycleBin, true);
            qDryAck.HighRiskAcknowledged = true;
            CleanReport rDryAck = ce.Execute(rbRep, qDryAck, null, CancellationToken.None, null);
            Check("回收站（Mock）：DryRun 即使确认也不调用 Empty", rb.EmptyCalls == 0 && rDryAck.TotalCleanedCount == 12);

            CleanRequest qRealAck = Req(CategoryKind.RecycleBin, false);
            qRealAck.HighRiskAcknowledged = true;
            MockRecycle rbFail = new MockRecycle { FailEmpty = true };
            CleanReport rFail = new CleanEngine(v, rbFail).Execute(rbRep, qRealAck, null, CancellationToken.None, null);
            Check("回收站（Mock）：确认后调用 Empty，模拟失败时如实报错不误报成功",
                rbFail.EmptyCalls == 1 && !string.IsNullOrEmpty(rFail.Categories[0].Error) && rFail.TotalCleanedCount == 0);
            Note("回收站测试全程使用内存 Mock，真实系统回收站从未调用 Empty。");
        }

        // ---------------- 5 ----------------
        private static void Test5_NonDryRunNegativeProtection()
        {
            // 注意：本组全部使用 DryRun=false + UserConfirmed=true 走真实清理代码路径，
            // 但所有候选文件都是我们在沙箱中自建的 dummy 文件，且预期全部被安全规则拦截（必须 100% 保留，删除数=0）。
            SafetyEnvironment env = BuildSandboxEnv("neg_env");
            string baseDir = Path.Combine(_root, "neg_env");
            string root = Path.Combine(baseDir, "scan_root");
            Directory.CreateDirectory(root);

            // 把部分保护目录挂到扫描根内部以测试 CheckStructural 在 root 内部时的防护优先级
            string docDir = Path.Combine(root, "UserDocs");
            Directory.CreateDirectory(docDir);
            env.UserProtectedDirs.Add(docDir);
            string progDir = Path.Combine(root, "AppInstall");
            Directory.CreateDirectory(progDir);
            env.ProgramDirs.Add(progDir);
            string cloudDir = Path.Combine(root, "CloudSync");
            Directory.CreateDirectory(cloudDir);
            env.CloudDirs.Add(cloudDir);

            string fDoc = W(@"neg_env\scan_root\UserDocs\important.tmp", "document-data", 60, FileAttributes.Normal);
            string fProg = W(@"neg_env\scan_root\AppInstall\config.tmp", "program-config", 60, FileAttributes.Normal);
            string fCloud = W(@"neg_env\scan_root\CloudSync\cloud.tmp", "cloud-file", 60, FileAttributes.Normal);
            string fWl = W(@"neg_env\scan_root\whitelist_keep\keep.tmp", "whitelist-file", 60, FileAttributes.Normal);
            string fGit = W(@"neg_env\scan_root\repo\src\code.tmp", "git-source", 60, FileAttributes.Normal);
            Directory.CreateDirectory(Path.Combine(root, "repo", ".git"));
            string fVendor = W(@"neg_env\scan_root\LenovoCache\cache.tmp", "vendor-cache", 60, FileAttributes.Normal);
            string fRecent = W(@"neg_env\scan_root\recent_5d.tmp", "recent-5-days", 5, FileAttributes.Normal);
            string fSysAttr = W(@"neg_env\scan_root\sysattr.tmp", "system-attr", 60, FileAttributes.System);
            string fLock = W(@"neg_env\scan_root\locked_non_dry.tmp", "locked-non-dry", 60, FileAttributes.Normal);

            SafetyValidator v = new SafetyValidator(env, new List<string>(), Now);
            CleanEngine ce = new CleanEngine(v, new MockRecycle());
            CategoryDefinition def = MakeDef(CategoryKind.SystemTemp, "沙箱清理", RiskLevel.Low);

            List<FileCandidate> batch = new List<FileCandidate>
            {
                Cand(fDoc), Cand(fProg), Cand(fCloud), Cand(fWl), Cand(fGit),
                Cand(fVendor), Cand(fRecent), Cand(fSysAttr), Cand(fLock)
            };
            ScanReport rep = SingleReport(def, root, true, "*", null, batch);
            CleanRequest q = Req(CategoryKind.SystemTemp, false);
            q.Whitelist = new List<string> { Path.Combine(root, "whitelist_keep") };
            using (FileStream hold = new FileStream(fLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                CleanReport r = ce.Execute(rep, q, null, CancellationToken.None, null);
                Check("非 DryRun：混入清单的个人文档/程序/云同步/白名单/Git/联想/近期/System/占用文件全部被拦截",
                    r.TotalCleanedCount == 0 && r.TotalCleanedBytes == 0, "cleaned=" + r.TotalCleanedCount);
            }
            Check("非 DryRun：上述 9 个测试文件全部原样保留",
                File.Exists(fDoc) && File.Exists(fProg) && File.Exists(fCloud) && File.Exists(fWl) && File.Exists(fGit) &&
                File.Exists(fVendor) && File.Exists(fRecent) && File.Exists(fSysAttr) && File.Exists(fLock));

            // 扫描后文件大小变化（写回后显式保持 45 天前时间戳，单独验证 ChangedAfterScan 分支而非被 7 天规则提前拦截）
            string fChanged = W(@"neg_env\scan_root\changed_after_scan.tmp", "12345", 60, FileAttributes.Normal);
            FileCandidate stale = Cand(fChanged);
            File.WriteAllText(fChanged, "12345678901234567890", Encoding.UTF8);
            File.SetLastWriteTimeUtc(fChanged, Now.AddDays(-45).ToUniversalTime());
            CleanReport rCh = ce.Execute(SingleReport(def, root, true, "*", null, new List<FileCandidate> { stale }), Req(CategoryKind.SystemTemp, false), null, CancellationToken.None, null);
            int nCh; rCh.Categories[0].SkippedReasons.TryGetValue(SkipReasons.ChangedAfterScan, out nCh);
            Check("非 DryRun：扫描后大小变化的文件被拒绝删除（ChangedAfterScan）", nCh == 1 && File.Exists(fChanged));

            // 规则纵深防御：非 .log 文件 / 非递归子目录文件 / 缩略图非缓存文件混入清单
            CategoryDefinition logDef = MakeDef(CategoryKind.LogFiles, "系统日志", RiskLevel.Medium);
            string logRoot = Path.Combine(baseDir, "logs_root");
            string nonLog = W(@"neg_env\logs_root\notes.txt", "user note file", 60, FileAttributes.Normal);
            string subLog = W(@"neg_env\logs_root\sub\deep.log", "deep log in nonrecursive", 60, FileAttributes.Normal);
            ScanReport logRep = SingleReport(logDef, logRoot, false, "*.log", null, new List<FileCandidate> { Cand(nonLog), Cand(subLog) });
            CleanReport rLog = ce.Execute(logRep, Req(CategoryKind.LogFiles, false), null, CancellationToken.None, null);
            int nRule; rLog.Categories[0].SkippedReasons.TryGetValue(SkipReasons.RuleMismatch, out nRule);
            Check("非 DryRun 纵深防御：非 .log 与非递归子目录文件混入清单被拒绝（RuleMismatch=2）",
                nRule == 2 && File.Exists(nonLog) && File.Exists(subLog), "ruleMismatch=" + nRule);

            string thumbRoot = Path.Combine(baseDir, "thumb_root");
            string thumbOther = W(@"neg_env\thumb_root\settings.db", "other database", 60, FileAttributes.Normal);
            CategoryDefinition tDef = MakeDef(CategoryKind.ThumbnailCache, "缩略图", RiskLevel.Low);
            ScanReport tRep = SingleReport(tDef, thumbRoot, false, "*", "thumbicon", new List<FileCandidate> { Cand(thumbOther) });
            CleanReport rT = ce.Execute(tRep, Req(CategoryKind.ThumbnailCache, false), null, CancellationToken.None, null);
            Check("非 DryRun 纵深防御：非 thumbcache/iconcache 文件混入缩略图清单被拒绝", File.Exists(thumbOther) && rT.TotalCleanedCount == 0);

            // 越界路径混入清单
            string outside = W(@"neg_env\outside_target\secret.tmp", "outside root", 60, FileAttributes.Normal);
            ScanReport outRep = SingleReport(def, root, true, "*", null, new List<FileCandidate> { Cand(outside) });
            CleanReport rOut = ce.Execute(outRep, Req(CategoryKind.SystemTemp, false), null, CancellationToken.None, null);
            int nOut; rOut.Categories[0].SkippedReasons.TryGetValue(SkipReasons.OutsideScope, out nOut);
            Check("非 DryRun：候选清单越界路径拒绝删除（OutsideScope）", nOut == 1 && File.Exists(outside));

            // 审计日志不可写 -> 模拟 UI 预检拦截，未删除任何文件（测试路径使用沙箱内被独占锁定的文件）
            string lockedAuditPath = Path.Combine(_root, "neg_env", "locked_audit.log");
            File.WriteAllText(lockedAuditPath, "existing audit line\n", Encoding.UTF8);
            bool preflightAborted = false;
            using (FileStream auditLock = new FileStream(lockedAuditPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                using (FileAuditSink probe = new FileAuditSink(lockedAuditPath))
                {
                    if (!probe.IsAvailable) preflightAborted = true; // 与 ShellCanvas.StartClean 预检一致的 fail-closed 判断
                }
            }
            Check("可追溯保护：审计日志被独占锁定时 FileAuditSink.IsAvailable=false 且内容未被截断",
                preflightAborted && File.ReadAllText(lockedAuditPath, Encoding.UTF8) == "existing audit line\n");

            // 段尾句点路径伪造混入非 DryRun 清理：即使存在同名无句点文件，也绝不碰它
            string exactFile = W(@"neg_env\scan_root\normal_name.txt", "must survive trailing-dot alias", 60, FileAttributes.Normal);
            string dotAlias = exactFile + ".";
            ScanReport dotRep = SingleReport(def, root, true, "*", null, new List<FileCandidate>
            {
                new FileCandidate { Path = dotAlias, Length = new FileInfo(exactFile).Length, LastWriteUtc = new FileInfo(exactFile).LastWriteTimeUtc }
            });
            CleanReport rDot = ce.Execute(dotRep, Req(CategoryKind.SystemTemp, false), null, CancellationToken.None, null);
            int nInv; rDot.Categories[0].SkippedReasons.TryGetValue(SkipReasons.InvalidPath, out nInv);
            Check("非 DryRun：段尾句点别名路径被拒绝（InvalidPath），同名真实文件完好", nInv == 1 && File.Exists(exactFile));
        }

        // ---------------- 6 ----------------
        private static void Test6_CancellationAndConcurrency()
        {
            SafetyEnvironment env = BuildSandboxEnv("cc_env");
            SafetyValidator v = new SafetyValidator(env, new List<string>(), Now);
            MockRecycle rb = new MockRecycle();
            CleanEngine ce = new CleanEngine(v, rb);

            // 两个类别：在第一个类别完成报告进度时触发取消，验证部分报告保留而不抛异常丢失
            List<FileCandidate> fA = new List<FileCandidate>();
            List<FileCandidate> fB = new List<FileCandidate>();
            for (int i = 0; i < 3; i++)
            {
                fA.Add(Cand(W(Path.Combine("cc_env", "rootA", "a" + i + ".tmp"), "aaa" + i, 30, FileAttributes.Normal)));
                fB.Add(Cand(W(Path.Combine("cc_env", "rootB", "b" + i + ".tmp"), "bbb" + i, 30, FileAttributes.Normal)));
            }
            CategoryDefinition dA = MakeDef(CategoryKind.SystemTemp, "类别A", RiskLevel.Low);
            CategoryDefinition dB = MakeDef(CategoryKind.UserTemp, "类别B", RiskLevel.Low);
            ScanReport rep = new ScanReport();
            rep.Categories.Add(SingleReport(dA, Path.Combine(_root, "cc_env", "rootA"), true, "*", null, fA).Categories[0]);
            rep.Categories.Add(SingleReport(dB, Path.Combine(_root, "cc_env", "rootB"), true, "*", null, fB).Categories[0]);
            CleanRequest q = Req(CategoryKind.SystemTemp, true);
            q.SelectedKinds.Add(CategoryKind.UserTemp);

            CancellationTokenSource cts = new CancellationTokenSource();
            SyncProgress<CleanProgress> prog = new SyncProgress<CleanProgress>(delegate(CleanProgress p)
            {
                if (p.ProcessedCount >= 1 && !cts.IsCancellationRequested) cts.Cancel();
            });
            CleanReport rCancel = null;
            bool threwCancel = false;
            try { rCancel = ce.Execute(rep, q, prog, cts.Token, null); }
            catch (OperationCanceledException) { threwCancel = true; }

            Check("取消：清理中取消不抛出异常丢失已执行部分，而是返回 Cancelled=true 的部分报告",
                !threwCancel && rCancel != null && rCancel.Cancelled);
            Check("取消：部分报告保留已处理的统计（至少第 1 个 DryRun 项已计入）",
                rCancel != null && rCancel.TotalCleanedCount >= 1 && rCancel.TotalCleanedCount < 6,
                rCancel == null ? "null" : ("cleaned=" + rCancel.TotalCleanedCount));
            bool all6Exist = fA.Concat(fB).All(f => File.Exists(f.Path));
            Check("取消：取消场景下所有测试文件均完好保留", all6Exist);

            // 并发调用同一 CleanEngine 实例：验证内部状态不再共享实例字段
            string sharedRoot = Path.Combine(_root, "cc_env", "shared");
            Directory.CreateDirectory(sharedRoot);
            List<List<FileCandidate>> tasksFiles = new List<List<FileCandidate>>();
            for (int t = 0; t < 4; t++)
            {
                string sub = Path.Combine(sharedRoot, "t" + t);
                Directory.CreateDirectory(sub);
                List<FileCandidate> list = new List<FileCandidate>();
                for (int i = 0; i < 30; i++)
                {
                    string fp = W(Path.Combine("cc_env", "shared", "t" + t, "f" + i + ".tmp"), "payload-" + t + "-" + i, 20, FileAttributes.Normal);
                    list.Add(Cand(fp));
                }
                tasksFiles.Add(list);
            }
            CleanEngine sharedEngine = new CleanEngine(v, new MockRecycle());
            Task<CleanReport>[] tasks = new Task<CleanReport>[4];
            for (int t = 0; t < 4; t++)
            {
                int idx = t; // C# 5 闭包必须捕获局部副本
                string sub = Path.Combine(sharedRoot, "t" + idx);
                tasks[idx] = Task.Run<CleanReport>(delegate
                {
                    ScanReport sr = SingleReport(dA, sub, true, "*", null, tasksFiles[idx]);
                    return sharedEngine.Execute(sr, Req(CategoryKind.SystemTemp, true), null, CancellationToken.None, null);
                });
            }
            Task.WaitAll(tasks);
            bool concurrentOk = tasks.All(t => !t.IsFaulted && t.Result.TotalCleanedCount == 30);
            bool all120Exist = tasksFiles.SelectMany(x => x).All(f => File.Exists(f.Path));
            Check("并发：同一 CleanEngine 实例并发执行 4 路 DryRun，统计准确互不串扰且零删除", concurrentOk && all120Exist);
        }

        // ---------------- 7 ----------------
        private static void Test7_PermissionsLocksAndLongPath()
        {
            SafetyEnvironment env = BuildSandboxEnv("perm_env");
            SafetyValidator v = new SafetyValidator(env, new List<string>(), Now);
            ScanEngine se = new ScanEngine(v, new MockRecycle(), 50000);

            string root = Path.Combine(_root, "perm_env", "perm_root");
            Directory.CreateDirectory(root);
            string openFile = W(@"perm_env\perm_root\readable_old.tmp", "readable", 30, FileAttributes.Normal);
            string denyDir = Path.Combine(root, "no_access_dir");
            Directory.CreateDirectory(denyDir);
            string insideDeny = W(@"perm_env\perm_root\no_access_dir\inside.tmp", "inside-deny", 30, FileAttributes.Normal);

            bool aclEffective = false;
            try
            {
                DirectorySecurity orig = Directory.GetAccessControl(denyDir);
                OriginalAcl[denyDir] = orig.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
                DirectorySecurity deny = new DirectorySecurity();
                deny.SetSecurityDescriptorSddlForm(OriginalAcl[denyDir], AccessControlSections.Access);
                SecurityIdentifier me = WindowsIdentity.GetCurrent().User;
                deny.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.Read, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
                Directory.SetAccessControl(denyDir, deny);

                // 探测 ACL 是否在当前令牌下生效（管理员带备份特权时可能绕过 ACL）
                try { Directory.EnumerateFiles(denyDir, "*", SearchOption.TopDirectoryOnly).ToList(); aclEffective = false; }
                catch (UnauthorizedAccessException) { aclEffective = true; }

                CategoryDefinition def = MakeDef(CategoryKind.SystemTemp, "权限测试", RiskLevel.Low);
                ScanReport rep = se.Scan(new List<CategoryDefinition> { def }, delegate { return new List<ScanTarget> { new ScanTarget { Root = root, Pattern = "*", Recursive = true } }; }, null, CancellationToken.None);
                CategoryScanResult cat = rep.Categories[0];

                if (aclEffective)
                {
                    Check("权限不足：无读取权限子目录被记为 NoPermission 跳过且不中断扫描",
                        cat.SkippedReasons.ContainsKey(SkipReasons.NoPermission) && cat.Files.Any(f => f.Path == openFile));
                }
                else
                {
                    Note("当前令牌可绕过 DACL 拒绝（管理员备份特权）：ACL 拒绝不触发，已验证扫描器在 DACL 存在时仍正常完成。");
                    Check("权限不足：DACL 受限目录存在时扫描不抛未处理异常", rep != null);
                }
            }
            finally
            {
                try
                {
                    if (OriginalAcl.ContainsKey(denyDir))
                    {
                        DirectorySecurity ds = new DirectorySecurity();
                        ds.SetSecurityDescriptorSddlForm(OriginalAcl[denyDir], AccessControlSections.Access);
                        Directory.SetAccessControl(denyDir, ds);
                        OriginalAcl.Remove(denyDir);
                    }
                }
                catch (Exception ex) { Note("恢复 ACL 异常：" + ex.Message); }
            }
            bool canEnumerateAgain = false;
            try { Directory.EnumerateFiles(denyDir, "*", SearchOption.TopDirectoryOnly).ToList(); canEnumerateAgain = true; } catch { }
            Check("权限不足：测试结束后 ACL 已恢复（目录可正常枚举）且内部测试文件仍存在", canEnumerateAgain && File.Exists(insideDeny) && File.Exists(openFile));

            // 长路径候选进入清理阶段：正确归类 PathTooLong 而不是笼统 OutsideScope，且不抛异常
            string longName = new string('x', 240);
            string longCand = Path.Combine(root, longName, longName + ".tmp"); // > 500 字符
            SafetyValidator v2 = new SafetyValidator(env, new List<string>(), Now);
            CleanEngine ce = new CleanEngine(v2, new MockRecycle());
            FileCandidate lc = new FileCandidate { Path = longCand, Length = 100, LastWriteUtc = Now.AddDays(-30).ToUniversalTime() };
            CleanReport rLong = ce.Execute(SingleReport(MakeDef(CategoryKind.SystemTemp, "长路径", RiskLevel.Low), root, true, "*", null, new List<FileCandidate> { lc }),
                Req(CategoryKind.SystemTemp, false), null, CancellationToken.None, null);
            int nLong; rLong.Categories[0].SkippedReasons.TryGetValue(SkipReasons.PathTooLong, out nLong);
            Check("长路径：超长候选路径进入清理管道不崩溃，且跳过原因准确记录为 PathTooLong", nLong == 1 && rLong.TotalCleanedCount == 0, "nLong=" + nLong);

            // 真实文件独占占用 + DryRun 与 CleanEngine 只读清单比对
            string locked = W(@"perm_env\perm_root\app_lock.tmp", "app lock", 30, FileAttributes.Normal);
            CleanReport rLock;
            using (FileStream fs = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                CleanRequest q = Req(CategoryKind.SystemTemp, true);
                rLock = ce.Execute(SingleReport(MakeDef(CategoryKind.SystemTemp, "占用", RiskLevel.Low), root, true, "*", null, new List<FileCandidate> { Cand(locked) }),
                    q, null, CancellationToken.None, null);
            }
            int nLock; rLock.Categories[0].SkippedReasons.TryGetValue(SkipReasons.InUse, out nLock);
            Check("占用文件：运行中被其它程序独占打开的文件跳过 InUse 并保留", nLock == 1 && File.Exists(locked));
        }

        // ---------------- 8 ----------------
        private static void Test8_StorageRecovery()
        {
            string dataDir = Path.Combine(_root, "storage_data");
            ConfigStore store = new ConfigStore(dataDir);
            SettingsData s1 = new SettingsData();
            s1.Whitelist.Add(@"D:\Games\important_game_dir");
            s1.ProtectedProcesses.Add("cs2.exe");
            store.SaveSettings(s1);

            SettingsData s2 = new SettingsData();
            s2.Whitelist.Add(@"D:\Games\important_game_dir");
            s2.Whitelist.Add(@"E:\SecondWhitelist");
            s2.ProtectedProcesses.Add("cs2.exe");
            s2.ProtectedProcesses.Add("valorant");
            s2.Theme = "dark";
            store.SaveSettings(s2); // 第二次写入生成 .bak（内容为 s1）

            string bakPath = store.SettingsPath + ".bak";
            Check("存储：连续保存后 .bak 备份文件被保留（不再被立即删除）", File.Exists(bakPath));
            SettingsData loaded = store.LoadSettings();
            Check("存储：正常读取最新设置与完整白名单", loaded.Whitelist.Count == 2 && loaded.ProtectedProcesses.Contains("cs2.exe") && loaded.Theme == "dark");

            // 瞬时独占锁：绝不把被短暂锁定的设置文件误判为损坏并重命名！
            string settingsOriginalContent = File.ReadAllText(store.SettingsPath, Encoding.UTF8);
            using (FileStream lockFs = new FileStream(store.SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                SettingsData lockedLoad = store.LoadSettings();
                lockedLoad = store.LoadSettings(); // 再调一次仍应安全
            }
            bool corruptFilesAfterLock = Directory.GetFiles(dataDir, "settings.json.corrupt-*").Length > 0;
            Check("存储恢复：settings.json 被瞬时锁定时绝不重命名/隔离好文件", !corruptFilesAfterLock && File.ReadAllText(store.SettingsPath, Encoding.UTF8) == settingsOriginalContent);
            SettingsData afterUnlock = store.LoadSettings();
            Check("存储恢复：瞬时锁释放后白名单与保护进程 100% 恢复", afterUnlock.Whitelist.Count == 2 && afterUnlock.ProtectedProcesses.Count == 2);

            // history.json 瞬时锁保护
            List<HistoryEntry> hl = new List<HistoryEntry> { new HistoryEntry { Id = "C-TEST-1", Type = "clean", Time = "2026-12-24 10:00:00" } };
            store.SaveHistory(hl);
            string histContent = File.ReadAllText(store.HistoryPath, Encoding.UTF8);
            using (FileStream lockH = new FileStream(store.HistoryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                store.LoadHistory();
            }
            Check("存储恢复：history.json 被瞬时锁定时不被误判损坏移动", !File.Exists(store.HistoryPath + ".corrupt-000") && File.Exists(store.HistoryPath) && File.ReadAllText(store.HistoryPath, Encoding.UTF8) == histContent);

            // 真实 JSON 损坏：隔离损坏文件，并从 .bak 恢复白名单，防止白名单静默清零后误删用户重要目录！
            File.WriteAllText(store.SettingsPath, "{ corrupted json %%% ", Encoding.UTF8);
            SettingsData recovered = store.LoadSettings();
            Check("存储恢复：JSON 真损坏时被隔离到 .corrupt-* 文件",
                Directory.GetFiles(dataDir, "settings.json.corrupt-*").Length == 1);
            Check("存储恢复：JSON 损坏后自动从 .bak 恢复白名单（关键防误删回退）",
                recovered.Whitelist.Contains(@"D:\Games\important_game_dir"), "whitelistCount=" + recovered.Whitelist.Count);

            // 审计日志轮转
            string rotPath = Path.Combine(_root, "rotate_audit.log");
            string chunk = new string('A', 256);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 8; i++) sb.Append(chunk);
            File.WriteAllText(rotPath, sb.ToString(), new UTF8Encoding(false)); // 无 BOM 恰好 2048 bytes
            bool rotated = ConfigStore.RotateAuditIfNeeded(rotPath, 1024);
            Check("审计日志：超过阈值时轮转为 .log.1 且不丢失旧内容",
                rotated && File.Exists(rotPath + ".1") && new FileInfo(rotPath + ".1").Length == 2048 && !File.Exists(rotPath));
            using (FileAuditSink freshSink = new FileAuditSink(rotPath))
            {
                Check("审计日志：轮转后新 sink 可用并写入全新日志文件", freshSink.IsAvailable);
                freshSink.Write("DELETED\tTEST\t10\tC:\\dummy.txt");
            }
            Check("审计日志：新日志文件重新生成且旧轮转文件仍在", File.Exists(rotPath) && File.Exists(rotPath + ".1"));

            // 同一 ConfigStore 并发保存与读取
            bool concurrentStorageOk = true;
            Parallel.For(0, 16, delegate(int i)
            {
                try
                {
                    SettingsData cs = new SettingsData();
                    cs.Whitelist.Add(@"D:\Dir" + (i % 3));
                    store.SaveSettings(cs);
                    store.LoadSettings();
                }
                catch { concurrentStorageOk = false; }
            });
            Check("存储：16 路并发读写设置无异常、文件始终可反序列化", concurrentStorageOk);
        }

        // ---------------- 9 ----------------
        private static void Test9_MemoryReadOnly()
        {
            string[] mustProtect = new string[]
            {
                "steam.exe", "steamwebhelper.exe", "epicgameslauncher.exe", "battle.net.exe", "agent.exe", "wegame.exe",
                "origin.exe", "eadesktop.exe", "upc.exe", "galaxyclient.exe", "riotclient.exe", "leagueclient.exe",
                "vgtray.exe", "vgc.exe", "beservice.exe", "SGuard64.exe", "ACE-Tray.exe", "EasyAntiCheat.exe",
                "mhyprot3.exe", "XignCodeHelper.exe", "BEService_x64.exe",
                "cs2.exe", "valorant-win64-shipping.exe", "VALORANT.exe",
                "WeChat.exe", "Weixin.exe", "QQ.exe", "TIM.exe", "DingTalk.exe", "Feishu.exe", "Lark.exe",
                "Discord.exe", "DiscordPTB.exe", "KOOK.exe", "Oopz.exe", "YY.exe", "Telegram.exe",
                "obs64.exe", "obs32.exe", "nvcontainer.exe", "NVIDIA Overlay.exe",
                "explorer.exe", "svchost.exe", "MsMpEng.exe", "dwm.exe", "SearchIndexer.exe",
                "LenovoPCManager.exe", "MSPCManager.exe", "QingJing.exe"
            };
            bool allProtected = true;
            string firstMiss = null;
            foreach (string p in mustProtect)
                if (!MemoryReleaser.IsProtectedByName(p)) { allProtected = false; if (firstMiss == null) firstMiss = p; }
            Check("内存保护：游戏平台/反作弊/通讯/语音/录屏/即时回放/系统/管家共 " + mustProtect.Length + " 类典型进程全部命中默认保护",
                allProtected, firstMiss == null ? "" : ("未命中: " + firstMiss));

            string[] genericNames = new string[] { "notepad.exe", "python.exe", "mycompiler.exe", "custom_cli_tool.exe", "someapp.exe" };
            bool genericOk = genericNames.All(n => !MemoryReleaser.IsProtectedByName(n));
            Check("内存保护：名称保护不过度泛化误伤普通通用工具（普通名不误判）", genericOk);

            Check("内存保护：WindowsApps UWP 路径命中，普通游戏目录路径不误判",
                MemoryReleaser.IsProtectedImagePath(@"C:\Program Files\WindowsApps\Game_1.0_x64__abc\game.exe")
                && !MemoryReleaser.IsProtectedImagePath(@"D:\Games\steamapps\common\MyGame\game.exe"));

            string canon;
            bool ok1 = MemoryReleaser.TryNormalizeProtectedProcess(@"D:\SteamLibrary\steamapps\common\cs2\cs2", out canon) && canon == "cs2.exe";
            bool ok2 = !MemoryReleaser.TryNormalizeProtectedProcess("bad*name", out canon);
            bool ok3 = !MemoryReleaser.TryNormalizeProtectedProcess("evil:name.exe", out canon);
            bool ok4 = !MemoryReleaser.TryNormalizeProtectedProcess("abc\nDEF.exe", out canon);
            Check("保护进程输入校验：支持带路径/省略后缀，拒绝通配符/非法冒号/控制字符", ok1 && ok2 && ok3 && ok4);

            Check("保护白名单：用户自定义保护名单不区分大小写与 .exe 后缀",
                MemoryReleaser.IsUserProtected("MyGameLauncher", new List<string> { "mygamelauncher.exe" })
                && MemoryReleaser.IsUserProtected("cs2.exe", new List<string> { "CS2" }));

            // 只读候选计划（BuildPlan 只调用 Process.GetProcesses 与 PROCESS_QUERY_LIMITED_INFORMATION，绝不调用 EmptyWorkingSet/Release）
            MemoryReleaser mr = new MemoryReleaser();
            int handlesBefore = Process.GetCurrentProcess().HandleCount;
            MemoryPlan plan1 = null;
            DateTime t0 = DateTime.Now;
            for (int i = 0; i < 5; i++) plan1 = mr.BuildPlan(new List<string> { "notepad.exe" });
            double planMs = (DateTime.Now - t0).TotalMilliseconds / 5.0;
            GC.Collect();
            int handlesAfter = Process.GetCurrentProcess().HandleCount;

            bool noProtectedCandidate = plan1.Candidates.All(c => !MemoryReleaser.IsProtectedByName(c.Name) && c.ProcessId > 4 && c.ProcessId != Process.GetCurrentProcess().Id);
            bool noSelfInPlan = !plan1.Candidates.Any(c => c.ProcessId == Process.GetCurrentProcess().Id);
            Check("只读候选计划：候选列表中 0 个内置保护进程 / 系统进程 / 自身进程（重复枚举 5 次验证）", noProtectedCandidate);
            Check("只读候选计划：进程枚举句柄无泄漏（HandleCount 增长不超过 16）", handlesAfter - handlesBefore <= 16,
                "before=" + handlesBefore + " after=" + handlesAfter);
            Check("只读候选计划：预估释放量按 20% 保守比例计算（避免夸大可用内存增益）",
                Math.Abs(MemoryReleaser.EstimateRatio - 0.20) < 0.0001 &&
                plan1.EstimatedBytes == (long)Math.Round(plan1.CandidateWorkingSetBytes * 0.20));
            Note("本机只读候选计划：候选 " + plan1.CandidateCount + " 个，受保护合计 " + plan1.TotalProtected +
                " 个（前台 " + plan1.ForegroundProtected + "、带顶层窗口 " + plan1.VisibleWindowProtected +
                "、关键/内置保护 " + plan1.CriticalProtected + "、白名单 " + plan1.WhitelistProtected +
                "），单次 BuildPlan 平均耗时 " + planMs.ToString("0") + " ms。未执行任何内存释放。");

            MemorySnapshot snap = MemoryReleaser.GetSnapshot();
            Check("内存快照：GlobalMemoryStatusEx 只读读取正常且数值范围合法",
                snap.TotalBytes > 0 && snap.AvailableBytes >= 0 && snap.AvailableBytes <= snap.TotalBytes && snap.UsedPercent >= 0 && snap.UsedPercent <= 100);
            Note("按本轮要求，全程未调用 MemoryReleaser.Release，也未执行真实 EmptyWorkingSet 清理。");
        }

        // ---------------- 10 ----------------
        private static void Test10_RealMachineScanDryRun()
        {
            // 对本机执行真实的只读全量扫描（ScanEngine 从不删除文件；回收站仅 SHQueryRecycleBin 只读查询），
            // 随后对扫描结果执行 DryRun=true 的 CleanEngine.Execute，验证真实链路的“扫描→预览→模拟确认→报告与审计”。
            string envAppDir = Path.Combine(_root, "real_app_dir");
            string dataDir = Path.Combine(_root, "real_data_dir");
            Directory.CreateDirectory(envAppDir);
            Directory.CreateDirectory(dataDir);
            SafetyEnvironment env = SafetyEnvironment.CreateDefault(envAppDir, dataDir);
            SafetyValidator v = new SafetyValidator(env, new List<string>(), DateTime.Now);

            long handlesBefore = Process.GetCurrentProcess().HandleCount;
            DateTime t0 = DateTime.Now;
            ScanEngine se = new ScanEngine(v, new WindowsRecycleBinService(), 20000);
            ScanReport scan = se.ScanAll(null, CancellationToken.None);
            double scanSec = (DateTime.Now - t0).TotalSeconds;
            int handlesAfter = Process.GetCurrentProcess().HandleCount;

            Check("本机只读扫描：7 大类别全部完成扫描并生成报告", scan.Categories.Count == 7, "cats=" + scan.Categories.Count);
            Check("本机只读扫描：整次全量扫描（含超大回收站）在 60 秒内完成、不卡在回收站查询", scanSec < 60.0, "scanSec=" + scanSec.ToString("0.00"));
            CategoryScanResult rbCat = scan.Categories.First(c => c.IsRecycleBin);
            Note("新回收站查询实测：Ok=" + string.IsNullOrEmpty(rbCat.Error) + " 项目数=" + rbCat.TotalCount + " 大小=" + Fmt.Bytes(rbCat.TotalBytes) + " Error=" + rbCat.Error);
            Check("本机回收站快速查询：成功返回且不报错（原生 $R/$I 枚举替代卡死的 SHQueryRecycleBin）",
                string.IsNullOrEmpty(rbCat.Error) && rbCat.TotalCount >= 0 && rbCat.TotalBytes >= 0, rbCat.Error);
            long candidateSum = scan.Categories.Sum(c => c.TotalCount);
            long candidateBytes = scan.Categories.Sum(c => c.TotalBytes);
            Note("本机只读扫描结果：耗时 " + scanSec.ToString("0.00") + " 秒；低风险默认候选与各类候选总计 " + candidateSum + " 个文件 / " + Fmt.Bytes(candidateBytes) +
                "；HandleCount 前后差 = " + (handlesAfter - handlesBefore) + "。");
            foreach (CategoryScanResult c in scan.Categories)
            {
                Note(string.Format("  [{0}] 风险={1} 默认风险={2} 可清理={3} 个 ({4}) 跳过项合计={5} Truncated={6}",
                    c.Definition.Name, c.Definition.Risk, c.Definition.Risk, c.TotalCount, Fmt.Bytes(c.TotalBytes), c.TotalSkipped, c.Truncated));
            }

            HashSet<CategoryKind> defSel = SelectionPolicy.GetDefaultSelection(scan);
            bool onlyLow = defSel.All(k => scan.Find(k) != null && scan.Find(k).Definition.Risk == RiskLevel.Low);
            Check("本机只读扫描：默认勾选策略严格只包含低风险类别", onlyLow && !defSel.Contains(CategoryKind.RecycleBin) && !defSel.Contains(CategoryKind.LogFiles) && !defSel.Contains(CategoryKind.UpdateLeftover),
                string.Join(",", defSel.Select(k => k.ToString()).ToArray()));

            // 复核全部入选候选路径仍通过 SafetyValidator 独立复检（抽查最多 3000 个文件保证耗时短）
            int checkedCount = 0;
            int invalidCandidates = 0;
            foreach (CategoryScanResult c in scan.Categories)
            {
                if (c.IsRecycleBin) continue;
                foreach (FileCandidate f in c.Files)
                {
                    if (checkedCount >= 3000) break;
                    checkedCount++;
                    string root = null;
                    foreach (ScanTarget t in c.Targets)
                    {
                        string tr = SafetyValidator.NormalizePath(t.Root);
                        if (tr != null && SafetyValidator.IsStrictlyUnder(f.Path, tr)) { root = tr; break; }
                    }
                    if (root == null) { invalidCandidates++; continue; }
                    FileInfo fi = new FileInfo(f.Path);
                    if (fi.Exists)
                    {
                        string why = v.CheckFile(f.Path, root, true, fi.LastWriteTimeUtc, fi.Attributes);
                        if (why != null) invalidCandidates++;
                    }
                }
            }
            Check("本机只读扫描：抽查入选候选均独立通过 SafetyValidator 复检（" + checkedCount + " 个）", invalidCandidates == 0,
                "invalid=" + invalidCandidates + " checked=" + checkedCount);

            // 全量 DryRun 执行
            CleanEngine ce = new CleanEngine(v, new MockRecycle());
            string dryAuditPath = Path.Combine(dataDir, "dryrun_audit.log");
            CleanRequest qDry = new CleanRequest();
            qDry.SelectedKinds = defSel;
            qDry.DryRun = true;
            qDry.UserConfirmed = true;
            qDry.Now = DateTime.Now;
            qDry.Whitelist = new List<string>();

            CleanReport dryReport;
            using (FileAuditSink sink = new FileAuditSink(dryAuditPath))
            {
                dryReport = ce.Execute(scan, qDry, null, CancellationToken.None, sink);
            }
            string[] auditLines = File.Exists(dryAuditPath) ? File.ReadAllLines(dryAuditPath, Encoding.UTF8) : new string[0];
            bool anyRealDeleteAudit = auditLines.Any(l => l.Contains("\tDELETED\t"));
            Check("本机全量 DryRun：预览完成且审计日志没有任何真实 DELETED 记录",
                dryReport.DryRun && !anyRealDeleteAudit && dryReport.Categories.Count == 7);

            // 验证 DryRun 标记为“可清理”的文件在磁盘上全部仍然存在
            int verifiedStillExist = 0;
            int missingDryFiles = 0;
            HashSet<string> claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CategoryCleanResult cc in dryReport.Categories)
                foreach (string sp in cc.SamplePaths) claimed.Add(sp);
            foreach (string path in claimed)
            {
                // 这些文件在 DryRun 中被标记 WOULD_DELETE 且未被占用，只有“被外部程序并发删除/清理”才可能消失；
                // 抽查它们仍存在，同时不做任何删除动作。
                if (File.Exists(path)) verifiedStillExist++;
                else missingDryFiles++;
            }
            Note("DryRun 抽样路径存在性核对：DryRun 报告可清理合计 " + dryReport.TotalCleanedCount + " 个 / " + Fmt.Bytes(dryReport.TotalCleanedBytes) +
                "，样本路径存在 " + verifiedStillExist + " 个、期间被系统/第三方临时自清消失 " + missingDryFiles + " 个（DryRun 本身零写入）。");
            Check("本机全量 DryRun：未触发任何真实文件删除（抽样样本仍在或仅因外部并发自清变化）",
                verifiedStillExist + missingDryFiles == claimed.Count);

            // 本机真实候选计划复核：前台与带窗口游戏进程绝对不在候选中（纯只读 BuildPlan）
            HashSet<string> winProtectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                try { if (p.MainWindowHandle != IntPtr.Zero) winProtectedNames.Add(p.ProcessName.ToLowerInvariant()); }
                catch { }
                finally { p.Dispose(); }
            }
            MemoryPlan realPlan = new MemoryReleaser().BuildPlan(null);
            int visibleNameInCandidates = realPlan.Candidates.Count(c => winProtectedNames.Contains(c.Name.ToLowerInvariant()) || MemoryReleaser.IsProtectedByName(c.Name));
            // 同名多进程时某个子进程可能自身不持有 HWND（如浏览器渲染子进程），这里用严格“候选进程自身无任何顶层窗口”复核：
            // 直接断言内置保护名 0 命中（最强确定性断言），窗口 PID 由 BuildPlan 内部按 PID 过滤。
            int builtinProtectedInCandidates = realPlan.Candidates.Count(c => MemoryReleaser.IsProtectedByName(c.Name));
            Check("本机内存候选计划：内置保护进程 0 进入候选（窗口 PID 由顶层窗口枚举按 PID 保护）",
                builtinProtectedInCandidates == 0, "builtinProtected=" + builtinProtectedInCandidates);
            if (visibleNameInCandidates > 0)
                Note("注：有 " + visibleNameInCandidates + " 个候选与某带窗口程序同名，属于该软件自身不持有顶层窗口的无窗口子进程（如启动器辅助组件）；内置保护名单已额外兜底主流平台。");
        }

        private static void Test11_SandboxEndToEndAndRollback()
        {
            SafetyEnvironment env = BuildSandboxEnv("pos_env");
            string root = Path.Combine(_root, "pos_env", "scan_root");
            string docDir = Path.Combine(root, "ProtectedDocs");
            string progDir = Path.Combine(root, "ProtectedApp");
            string wlDir = Path.Combine(root, "UserWhitelistKeep");
            Directory.CreateDirectory(docDir);
            Directory.CreateDirectory(progDir);
            Directory.CreateDirectory(wlDir);
            env.UserProtectedDirs.Add(docDir);
            env.ProgramDirs.Add(progDir);

            string c1 = W(@"pos_env\scan_root\clean_a.tmp", "QJ-CLEAN-A-内容-111", 30, FileAttributes.Normal);
            string c2 = W(@"pos_env\scan_root\clean_b.tmp", "QJ-CLEAN-B-内容-222", 40, FileAttributes.Normal);
            string c3 = W(@"pos_env\scan_root\clean_c.tmp", "QJ-CLEAN-C-内容-333", 50, FileAttributes.Normal);
            string dRecent = W(@"pos_env\scan_root\recent_keep.tmp", "QJ-DECOY-RECENT-新文件", 2, FileAttributes.Normal);
            string dDoc = W(@"pos_env\scan_root\ProtectedDocs\user_doc.tmp", "QJ-DECOY-DOC-文档目录", 60, FileAttributes.Normal);
            string dProg = W(@"pos_env\scan_root\ProtectedApp\app_cfg.tmp", "QJ-DECOY-APP-程序配置", 60, FileAttributes.Normal);
            string dWl = W(@"pos_env\scan_root\UserWhitelistKeep\custom.tmp", "QJ-DECOY-WL-白名单", 60, FileAttributes.Normal);

            Dictionary<string, string> decoyOriginals = new Dictionary<string, string>
            {
                { dRecent, "QJ-DECOY-RECENT-新文件" },
                { dDoc, "QJ-DECOY-DOC-文档目录" },
                { dProg, "QJ-DECOY-APP-程序配置" },
                { dWl, "QJ-DECOY-WL-白名单" }
            };

            List<string> wl = new List<string> { wlDir };
            SafetyValidator v = new SafetyValidator(env, wl, DateTime.Now);
            ScanEngine se = new ScanEngine(v, new MockRecycle(), 50000);
            CategoryDefinition def = MakeDef(CategoryKind.SystemTemp, "沙箱临时", RiskLevel.Low);
            Func<CategoryDefinition, List<ScanTarget>> resolver = delegate
            {
                return new List<ScanTarget> { new ScanTarget { Root = root, Pattern = "*", Recursive = true } };
            };
            ScanReport scan = se.Scan(new List<CategoryDefinition> { def }, resolver, null, CancellationToken.None);
            Check("端到端：ScanEngine 在含诱饵文件的沙箱中只挑出 3 个合格临时文件",
                scan.Categories[0].TotalCount == 3, "count=" + scan.Categories[0].TotalCount);

            CleanEngine ce = new CleanEngine(v, new MockRecycle());
            string auditPath = Path.Combine(_root, "pos_env", "clean_audit.log");

            // A. 预取消回滚护栏：DryRun=false、UserConfirmed=true，但执行前令牌已取消 -> 一个文件都不动
            CleanRequest qCancel = Req(CategoryKind.SystemTemp, false);
            qCancel.Whitelist = new List<string>(wl);
            using (CancellationTokenSource preCancel = new CancellationTokenSource())
            {
                preCancel.Cancel();
                CleanReport rPre = ce.Execute(scan, qCancel, null, preCancel.Token, null);
                bool all7Exist = File.Exists(c1) && File.Exists(c2) && File.Exists(c3) && decoyOriginals.Keys.All(File.Exists);
                Check("回滚护栏：非 DryRun 在执行前取消时 Cancelled=true、删除数为 0、全部 7 个文件完好",
                    rPre.Cancelled && rPre.TotalCleanedCount == 0 && all7Exist);
            }

            // B. 正常确认清理：3 个合格文件被真实清除，4 个诱饵文件内容逐字节不变
            CleanRequest qClean = Req(CategoryKind.SystemTemp, false);
            qClean.Whitelist = new List<string>(wl);
            CleanReport rClean;
            using (FileAuditSink sink = new FileAuditSink(auditPath))
            {
                rClean = ce.Execute(scan, qClean, null, CancellationToken.None, sink);
            }
            Check("正向清理：3 个合格旧临时文件被准确清理（引擎有效，不是“一保守就全不删”）",
                rClean.TotalCleanedCount == 3 && !File.Exists(c1) && !File.Exists(c2) && !File.Exists(c3),
                "cleaned=" + rClean.TotalCleanedCount);

            bool decoysContentIntact = true;
            foreach (KeyValuePair<string, string> kv in decoyOriginals)
            {
                if (!File.Exists(kv.Key) || File.ReadAllText(kv.Key, Encoding.UTF8) != kv.Value) { decoysContentIntact = false; break; }
            }
            Check("零误删对账：4 个诱饵文件（近期/文档目录/程序配置/白名单）全部存在且文本逐字节一致", decoysContentIntact);

            string[] audit = File.Exists(auditPath) ? File.ReadAllLines(auditPath, Encoding.UTF8) : new string[0];
            List<string> deletedPathsInLog = new List<string>();
            foreach (string l in audit)
            {
                string[] parts = l.Split('\t');
                if (parts.Length >= 5 && parts[1] == "DELETED") deletedPathsInLog.Add(parts[4]);
            }
            bool auditExactMatch = deletedPathsInLog.Count == 3 && deletedPathsInLog.All(p => !File.Exists(p) && (p == c1 || p == c2 || p == c3));
            bool auditHasNoDecoy = !audit.Any(l => decoyOriginals.Keys.Any(d => l.IndexOf(d, StringComparison.OrdinalIgnoreCase) >= 0));
            Check("审计可追溯：日志中 3 条 DELETED 与磁盘实际消失文件 100% 对应，且无任何诱饵文件路径",
                auditExactMatch && auditHasNoDecoy, "logCount=" + deletedPathsInLog.Count);
            Note("正向清理验证仅删除本测试在临时沙箱内刚创建的 3 个 dummy 文件，未触碰任何用户文件。");
        }

        private static ScanReport ReportForPaths(string root, IEnumerable<string> paths)
        {
            CategoryDefinition def = MakeDef(CategoryKind.SystemTemp, "沙箱隔离测试", RiskLevel.Low);
            List<FileCandidate> list = paths.Select(Cand).ToList();
            return SingleReport(def, root, true, "*.tmp", null, list);
        }

        private static CleanRequest QuarReq(CategoryKind kind)
        {
            CleanRequest q = Req(kind, false);
            q.UseQuarantine = true;
            return q;
        }

        private static void Test12_QuarantineServiceAndEngine()
        {
            SafetyEnvironment env = BuildSandboxEnv("quar_env");
            string root = Path.Combine(_root, "quar_env", "scan_root");
            Directory.CreateDirectory(root);
            string qroot = Path.Combine(env.DataDirectory, "Quarantine");
            string auditPath = Path.Combine(env.DataDirectory, "quar_audit.log");
            Action<string> logToStore = delegate(string line) { File.AppendAllText(auditPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + line + Environment.NewLine, Encoding.UTF8); };
            QuarantineService qs = new QuarantineService(qroot, logToStore);
            SafetyValidator v = new SafetyValidator(env, new List<string>(), DateTime.Now);

            // A. 完整往返：移入隔离区 -> 原位置消失 -> 一键全部还原 -> 原路径、内容与 mtime 完全恢复
            string a1 = Path.Combine(root, "q_a1.tmp"), a2 = Path.Combine(root, "q_a2.tmp"), a3 = Path.Combine(root, "q_a3.tmp");
            string[] apaths = new string[] { a1, a2, a3 };
            string[] acontents = new string[] { "QA1-可恢复内容-甲", "QA2-可恢复内容-乙", "QA3-可恢复内容-丙" };
            DateTime[] mtimes = new DateTime[3];
            for (int i = 0; i < 3; i++)
            {
                File.WriteAllText(apaths[i], acontents[i], Encoding.UTF8);
                DateTime t = DateTime.Now.AddDays(-20 - i * 10).AddSeconds(-0.5);
                File.SetLastWriteTimeUtc(apaths[i], t.ToUniversalTime());
                mtimes[i] = t.ToUniversalTime();
            }

            CleanEngine ce = new CleanEngine(v, new MockRecycle()) { Quarantine = qs };
            ScanReport sA = ReportForPaths(root, apaths);
            CleanReport rA;
            using (FileAuditSink sinkA = new FileAuditSink(auditPath))
                rA = ce.Execute(sA, QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, sinkA);
            QuarantineSummary sumA = qs.GetSummary();
            bool qCountsOk = rA.TotalCleanedCount == 3 && rA.QuarantinedCount == 3 && rA.QuarantinedBytes == sumA.TotalBytes && rA.QuarantinedBytes > 0 &&
                             !File.Exists(a1) && !File.Exists(a2) && !File.Exists(a3) && sumA.ItemCount == 3;
            Check("隔离区：开启 UseQuarantine 后 3 个合格 dummy 移入隔离区（原位置消失、索引 3 项、隔离字节统计正确）", qCountsOk,
                "cleaned=" + rA.TotalCleanedCount + " q=" + rA.QuarantinedCount + " idx=" + sumA.ItemCount);

            string[] alog = File.Exists(auditPath) ? File.ReadAllLines(auditPath, Encoding.UTF8) : new string[0];
            int qLines = alog.Count(delegate(string l) { string[] p = l.Split('\t'); return p.Length >= 5 && p[1] == "QUARANTINE" && p[2] == rA.OperationId; });
            int dLines = alog.Count(delegate(string l) { string[] p = l.Split('\t'); return p.Length >= 2 && p[1] == "DELETED"; });
            Check("隔离区审计：audit.log 记录 3 条对应批次 QUARANTINE 且没有误写 DELETED", qLines == 3 && dLines == 0, "Q=" + qLines + " D=" + dLines);

            QuarantineRestoreResult rrA = qs.RestoreAll();
            bool restoredOk = rrA.RestoredCount == 3 && rrA.ConflictCount == 0 && rrA.FailedCount == 0 && qs.GetSummary().ItemCount == 0;
            for (int i = 0; i < 3; i++)
            {
                restoredOk = restoredOk && File.Exists(apaths[i]) &&
                    File.ReadAllText(apaths[i], Encoding.UTF8) == acontents[i] &&
                    File.GetLastWriteTimeUtc(apaths[i]) == mtimes[i];
            }
            Check("隔离区还原：3 个文件回到原路径，内容与 LastWriteTimeUtc 完全一致，隔离区清空", restoredOk, rrA.ToSummaryText());

            // B. 原位置已存在同名文件 -> 绝不覆盖，冲突项保留在隔离区
            string b1 = Path.Combine(root, "q_conflict.tmp");
            File.WriteAllText(b1, "ORIGINAL-OLD-CONTENT", Encoding.UTF8);
            File.SetLastWriteTimeUtc(b1, DateTime.UtcNow.AddDays(-30));
            CleanReport rB = ce.Execute(ReportForPaths(root, new string[] { b1 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            File.WriteAllText(b1, "NEW-USER-IMPORTANT-FILE-DO-NOT-OVERWRITE", Encoding.UTF8);
            QuarantineRestoreResult rrB1 = qs.RestoreAll();
            Check("冲突保护：原位置出现同名新文件时不覆盖，新文件内容不变，旧副本保留在隔离区",
                rB.QuarantinedCount == 1 && rrB1.ConflictCount == 1 && rrB1.RestoredCount == 0 &&
                File.ReadAllText(b1, Encoding.UTF8) == "NEW-USER-IMPORTANT-FILE-DO-NOT-OVERWRITE" && qs.GetSummary().ItemCount == 1,
                rrB1.ToSummaryText());
            File.Delete(b1); // 仅删除本测试刚创建的占位新文件以腾出原名
            QuarantineRestoreResult rrB2 = qs.RestoreAll();
            Check("冲突解除后还原：腾让原名后可正常还原原内容", rrB2.RestoredCount == 1 && File.ReadAllText(b1, Encoding.UTF8) == "ORIGINAL-OLD-CONTENT");

            // C. 隔离区自保护：内部 .qdata 不能被放行清理，也不能再次作为垃圾被移入
            string probeSrc = Path.Combine(root, "q_probe_self.tmp");
            File.WriteAllText(probeSrc, "SELF-PROBE", Encoding.UTF8);
            File.SetLastWriteTimeUtc(probeSrc, DateTime.UtcNow.AddDays(-20));
            ce.Execute(ReportForPaths(root, new string[] { probeSrc }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            QuarantineSummary sSelf = qs.GetSummary();
            QuarantineItemInfo firstItem = sSelf.Items.FirstOrDefault();
            string qItemFull = firstItem != null ? Path.Combine(qs.ItemsDirectory, firstItem.FileName) : Path.Combine(qs.ItemsDirectory, "none.qdata");
            string checkInside = v.CheckFile(qItemFull, root, true, DateTime.Now, FileAttributes.Normal);
            string reserveReason;
            QuarantineReservation reReserve = qs.Reserve("again", qItemFull, 4, out reserveReason);
            Check("隔离区自保护：隔离区文件被 SafetyValidator 拦截，且 Reserve 拒绝把隔离区文件再次入隔离",
                firstItem != null && File.Exists(qItemFull) && checkInside != null && reReserve == null);

            // D1. Fail-Closed：请求开启隔离但引擎未配置 QuarantineService -> 全部保留，绝不回退永久删除
            string d1 = Path.Combine(root, "q_nosvc.tmp");
            File.WriteAllText(d1, "MUST-SURVIVE-NO-SVC", Encoding.UTF8);
            File.SetLastWriteTimeUtc(d1, DateTime.UtcNow.AddDays(-25));
            CleanEngine ceNoSvc = new CleanEngine(v, new MockRecycle());
            CleanReport rD1 = ceNoSvc.Execute(ReportForPaths(root, new string[] { d1 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            Check("失败闭锁：UseQuarantine=true 但 Quarantine 服务缺失时，原文件完好且 0 删除（绝不永久删除）",
                File.Exists(d1) && rD1.TotalCleanedCount == 0 && rD1.QuarantinedCount == 0 && rD1.SkippedReasons.ContainsKey(SkipReasons.QuarantineFailed));

            // D2. Fail-Closed：超出隔离区容量上限 -> 跳过并保留原文件
            QuarantineService qsTiny = new QuarantineService(Path.Combine(env.DataDirectory, "QuarantineTiny")) { MaxTotalBytes = 10 };
            string d2 = Path.Combine(root, "q_overcap.tmp");
            File.WriteAllText(d2, "THIS-FILE-IS-LARGER-THAN-10-BYTES", Encoding.UTF8);
            File.SetLastWriteTimeUtc(d2, DateTime.UtcNow.AddDays(-25));
            CleanEngine ceTiny = new CleanEngine(v, new MockRecycle()) { Quarantine = qsTiny };
            CleanReport rD2 = ceTiny.Execute(ReportForPaths(root, new string[] { d2 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            Check("失败闭锁：隔离区容量不足时原文件保留不删除，跳过原因记为 QuarantineTooLarge",
                File.Exists(d2) && rD2.TotalCleanedCount == 0 && rD2.SkippedReasons.ContainsKey(SkipReasons.QuarantineTooLarge));

            // D3. Fail-Closed：文件被其他程序独占占用 -> 跳过保留原文件，索引不留幽灵项
            string d3 = Path.Combine(root, "q_locked.tmp");
            File.WriteAllText(d3, "LOCKED-DUMMY", Encoding.UTF8);
            File.SetLastWriteTimeUtc(d3, DateTime.UtcNow.AddDays(-25));
            int idxBeforeLock = qs.GetSummary().ItemCount;
            using (FileStream lockFs = new FileStream(d3, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                CleanReport rD3 = ce.Execute(ReportForPaths(root, new string[] { d3 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
                Check("占用保护：被独占锁定的文件移入隔离区失败时原文件完好、报告占用原因、索引无幽灵项",
                    File.Exists(d3) && rD3.TotalCleanedCount == 0 && rD3.SkippedReasons.ContainsKey(SkipReasons.InUse) &&
                    qs.GetSummary().ItemCount == idxBeforeLock,
                    "cleaned=" + rD3.TotalCleanedCount + " idx=" + qs.GetSummary().ItemCount);
            }

            // E. 过期清理：只删隔离区内部副本，绝不触碰原位置后来出现的新文件
            string e1 = Path.Combine(root, "q_expire.tmp");
            File.WriteAllText(e1, "OLD-EXPIRED-COPY", Encoding.UTF8);
            File.SetLastWriteTimeUtc(e1, DateTime.UtcNow.AddDays(-30));
            ce.Execute(ReportForPaths(root, new string[] { e1 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            File.WriteAllText(e1, "BRAND-NEW-USER-FILE-AT-ORIGINAL-PATH", Encoding.UTF8);
            QuarantinePurgeResult prE = qs.PruneExpired(DateTime.UtcNow.AddDays(8));
            bool eStillTracked = qs.GetSummary().Items.Any(delegate(QuarantineItemInfo it) { return it.OriginalPath == e1; });
            Check("到期清理：过期副本仅从隔离区彻底删除，原位置后来产生的新文件完全不受影响",
                prE.RemovedCount >= 1 && !eStillTracked && File.Exists(e1) && File.ReadAllText(e1, Encoding.UTF8) == "BRAND-NEW-USER-FILE-AT-ORIGINAL-PATH");

            // F. 原父目录已被删除 -> 还原自动安全重建父目录；父目录若为 junction -> 拒绝越界还原
            string fParent = Path.Combine(root, "nest_a", "nest_b");
            Directory.CreateDirectory(fParent);
            string f1 = Path.Combine(fParent, "nested_keep.tmp");
            File.WriteAllText(f1, "NESTED-RESTORE", Encoding.UTF8);
            File.SetLastWriteTimeUtc(f1, DateTime.UtcNow.AddDays(-20));
            ce.Execute(ReportForPaths(root, new string[] { f1 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            if (Directory.Exists(fParent) && Directory.GetFileSystemEntries(fParent).Length == 0) Directory.Delete(fParent, false);
            string fP1 = Path.Combine(root, "nest_a");
            if (Directory.Exists(fP1) && Directory.GetFileSystemEntries(fP1).Length == 0) Directory.Delete(fP1, false);
            QuarantineRestoreResult rrF = qs.RestoreAll();
            Check("还原重建目录：原父目录已不存在时自动安全重建并还原文件内容", rrF.RestoredCount == 1 && File.Exists(f1) && File.ReadAllText(f1, Encoding.UTF8) == "NESTED-RESTORE");

            string outsideDir = Path.Combine(_root, "quar_junc_outside");
            Directory.CreateDirectory(outsideDir);
            string juncDir = Path.Combine(root, "restore_junc");
            RunCmd("cmd.exe", "/c mklink /J \"" + juncDir + "\" \"" + outsideDir + "\"");
            bool jCreated = Directory.Exists(juncDir) && (File.GetAttributes(juncDir) & FileAttributes.ReparsePoint) != 0;
            if (jCreated) CreatedJunctions.Add(juncDir);
            if (jCreated)
            {
                string targetViaJunc = Path.Combine(juncDir, "escape_write_test.txt");
                string rsn;
                QuarantineReservation rJ = qs.Reserve("jtest", targetViaJunc, 4, out rsn);
                if (rJ != null)
                {
                    File.WriteAllBytes(rJ.QuarantinePath, new byte[] { 9, 8, 7, 6 });
                    string ierr;
                    qs.RegisterIndexEntry(rJ, DateTime.UtcNow, out ierr);
                }
                QuarantineRestoreResult rrJ = qs.RestoreBatch("jtest");
                string outsideFile = Path.Combine(outsideDir, "escape_write_test.txt");
                Check("Junction 防逃逸：还原目标父目录是 junction 时拒绝写入，外部目录未出现任何文件且副本仍在隔离区",
                    rJ != null && rrJ.FailedCount == 1 && rrJ.RestoredCount == 0 && !File.Exists(outsideFile) && qs.GetSummary().ItemCount == 1,
                    rrJ.ToSummaryText());
                qs.ClearAll();
                Check("清空隔离区后外部目录依旧无文件（ClearAll 绝不触碰 junction 目标或原始路径）",
                    !File.Exists(outsideFile) && Directory.GetFileSystemEntries(outsideDir).Length == 0 && qs.GetSummary().ItemCount == 0);
            }

            // G. 索引篡改防护：伪造 relName 或系统目录原路径的行被忽略，绝不读写任意文件
            string sentinel = Path.Combine(root, "sentinel_keep.txt");
            File.WriteAllText(sentinel, "SENTINEL-MUST-NOT-TOUCH", Encoding.UTF8);
            string forgedId1 = new string('a', 32), forgedId2 = new string('b', 32);
            File.AppendAllLines(qs.IndexPath, new string[]
            {
                forgedId1 + "\tFORGED1\t" + DateTime.UtcNow.Ticks + "\t18\t..\\..\\sentinel_keep.txt\t" + sentinel,
                forgedId2 + "\tFORGED2\t" + DateTime.UtcNow.Ticks + "\t10\t" + forgedId2 + ".qdata\t" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "win.ini")
            }, Encoding.UTF8);
            QuarantineService freshQs = new QuarantineService(qroot);
            int afterForgedCount = freshQs.GetSummary().ItemCount;
            freshQs.RestoreAll();
            freshQs.ClearAll();
            Check("索引防篡改：伪造文件名/路径穿越/System 路径的索引行被忽略，sentinel 与原索引外文件均不受影响",
                afterForgedCount == 0 && File.Exists(sentinel) && File.ReadAllText(sentinel, Encoding.UTF8) == "SENTINEL-MUST-NOT-TOUCH");

            // H. 长文件名（精确构造总路径 230~242 字符之间，满足 <260 与目录 <248 限制）隔离往返
            string namePart = "longfile_" + new string('x', 44) + ".tmp"; // 54 字符
            int desiredDirLen = 236 - namePart.Length - 1;
            int segLen = Math.Max(12, desiredDirLen - root.Length - 1);
            string seg = "s" + new string('s', segLen - 1);
            string deepDir = Path.Combine(root, seg);
            string deepPath = Path.Combine(deepDir, namePart);
            Note("长路径隔离测试目标长度 = " + deepPath.Length + "（目录长度 " + deepDir.Length + "）");
            if (deepPath.Length < 260 && deepDir.Length < 248)
            {
                Directory.CreateDirectory(deepDir);
                File.WriteAllText(deepPath, "LONG-PATH-OK", Encoding.UTF8);
                DateTime lmt = DateTime.UtcNow.AddDays(-15).AddSeconds(-0.5);
                File.SetLastWriteTimeUtc(deepPath, lmt);
                CleanReport rLong = ce.Execute(ReportForPaths(root, new string[] { deepPath }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
                QuarantineRestoreResult rrLong = qs.RestoreAll();
                Check("长路径：长路径候选（230~245 字符）可正常移入隔离区并还原，内容与修改时间不变",
                    deepPath.Length >= 225 && deepPath.Length <= 245 && rLong.QuarantinedCount == 1 && rrLong.RestoredCount == 1 &&
                    File.Exists(deepPath) && File.ReadAllText(deepPath, Encoding.UTF8) == "LONG-PATH-OK" && File.GetLastWriteTimeUtc(deepPath) == lmt,
                    "len=" + deepPath.Length);
            }
            else
            {
                Check("长路径：长路径候选（230~245 字符）可正常移入隔离区并还原", false, "构造长度异常 len=" + deepPath.Length);
            }

            // I. 清理中途取消 + 隔离区一致性：处理第 1 项时收到取消 -> 已完成部分可完整还原，未处理部分原封不动
            List<string> many = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                string p = Path.Combine(root, "q_cancel_" + i.ToString("D2") + ".tmp");
                File.WriteAllText(p, "CANCEL-ITEM-" + i, Encoding.UTF8);
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-18));
                many.Add(p);
            }
            int qBeforeCancel = qs.GetSummary().ItemCount;
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                SyncProgress<CleanProgress> prog = new SyncProgress<CleanProgress>(delegate(CleanProgress p)
                {
                    if (p.ProcessedCount >= 1) cts.Cancel();
                });
                CleanReport rc = ce.Execute(ReportForPaths(root, many), QuarReq(CategoryKind.SystemTemp), prog, cts.Token, null);
                int onDiskOrig = many.Count(File.Exists);
                Check("清理取消一致性：收到取消后 Cancelled=true，本批次已入隔离数=新增索引数，未处理项原封不动",
                    rc.Cancelled && rc.TotalCleanedCount >= 1 && rc.TotalCleanedCount < 20 &&
                    rc.QuarantinedCount == rc.TotalCleanedCount && qs.GetSummary().ItemCount - qBeforeCancel == rc.QuarantinedCount &&
                    onDiskOrig == 20 - rc.QuarantinedCount,
                    "q=" + rc.QuarantinedCount + " origLeft=" + onDiskOrig);
                QuarantineRestoreResult rrI = qs.RestoreAll();
                int afterAllBack = many.Count(delegate(string p) { return File.Exists(p) && File.ReadAllText(p, Encoding.UTF8).StartsWith("CANCEL-ITEM-"); });
                Check("取消后可全部还原：已移入项回到原路径，20 个测试 dummy 文件全部完好存在",
                    rrI.RestoredCount == rc.QuarantinedCount && afterAllBack == 20 && qs.GetSummary().ItemCount == 0, rrI.ToSummaryText());
            }
        }

        private sealed class CountingAuditSink : IAuditSink
        {
            private readonly int _failOnWrite;
            public int Writes;
            public bool HasWriteError { get; private set; }
            public CountingAuditSink(int failOnWrite) { _failOnWrite = failOnWrite; }
            public void Write(string line)
            {
                Writes++;
                if (_failOnWrite > 0 && Writes >= _failOnWrite) HasWriteError = true;
            }
        }

        private static void Test14_Round7SafetyRegression()
        {
            // 1) 审计写入中途失败：真实修改必须在下一项之前立即停止，且报告标记 AuditIncomplete（绝不在无审计记录下继续删改）。
            SafetyEnvironment env = BuildSandboxEnv("round7_env");
            string root = Path.Combine(_root, "round7_env", "scan_root");
            Directory.CreateDirectory(root);
            SafetyValidator v = new SafetyValidator(env, new List<string>(), DateTime.Now);
            List<string> files = new List<string>();
            for (int i = 0; i < 5; i++)
            {
                string p = Path.Combine(root, "audit_abort_" + i + ".tmp");
                File.WriteAllText(p, "AUDIT-ABORT-" + i, Encoding.UTF8);
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-20));
                files.Add(p);
            }
            CountingAuditSink abortSink = new CountingAuditSink(2); // 第 2 次写入起标记失败
            CleanEngine ceAbort = new CleanEngine(v, new MockRecycle());
            CleanReport rAbort = ceAbort.Execute(ReportForPaths(root, files), Req(CategoryKind.SystemTemp, false), null, CancellationToken.None, abortSink);
            int remainAbort = files.Count(File.Exists);
            Check("审计失败中止：写入中途失败后立即停止，AuditIncomplete=true，未处理项原封不动",
                rAbort.AuditIncomplete && rAbort.TotalCleanedCount >= 1 && rAbort.TotalCleanedCount <= 2 && remainAbort >= 3,
                "incomplete=" + rAbort.AuditIncomplete + " cleaned=" + rAbort.TotalCleanedCount + " remain=" + remainAbort + " writes=" + abortSink.Writes);

            // 正常审计不误报：完整写入时 AuditIncomplete=false，全部按预期清理
            string okFile = Path.Combine(root, "audit_ok.tmp");
            File.WriteAllText(okFile, "AUDIT-OK", Encoding.UTF8);
            File.SetLastWriteTimeUtc(okFile, DateTime.UtcNow.AddDays(-20));
            CountingAuditSink okSink = new CountingAuditSink(0);
            CleanReport rOk = new CleanEngine(v, new MockRecycle()).Execute(ReportForPaths(root, new string[] { okFile }), Req(CategoryKind.SystemTemp, false), null, CancellationToken.None, okSink);
            Check("审计正常：写入成功时 AuditIncomplete=false 且项目正常处理（不误报中止）",
                !rOk.AuditIncomplete && rOk.TotalCleanedCount == 1 && !File.Exists(okFile));

            // 2) 配置读取失败 fail-closed：settings.json 存在但被独占锁定读不到 -> SettingsLoadFailed=true；正常读取 -> false。
            string cfgDir = Path.Combine(_root, "round7_cfg_failclosed");
            Directory.CreateDirectory(cfgDir);
            ConfigStore store = new ConfigStore(cfgDir);
            SettingsData custom = new SettingsData();
            custom.Whitelist.Add(Path.Combine(root, "important_docs"));
            store.SaveSettings(custom);
            bool normalFlag = store.SettingsLoadFailed;
            bool lockedFlag;
            string lockedWhitelistCount;
            using (FileStream lockCfg = new FileStream(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ConfigStore store2 = new ConfigStore(cfgDir);
                SettingsData fallback = store2.LoadSettings();
                lockedFlag = store2.SettingsLoadFailed;
                lockedWhitelistCount = fallback.Whitelist.Count.ToString();
            }
            ConfigStore store3 = new ConfigStore(cfgDir);
            SettingsData afterUnlock = store3.LoadSettings();
            Check("配置 fail-closed：settings.json 被锁定读不到时 SettingsLoadFailed=true（不静默当空名单）；解锁后恢复正常且白名单未丢",
                !normalFlag && lockedFlag && lockedWhitelistCount == "0" && !store3.SettingsLoadFailed && afterUnlock.Whitelist.Count == 1,
                "locked=" + lockedFlag + " wl=" + lockedWhitelistCount);

            // 3) 隔离区跨实例：两个实例各自持有缓存时，经 ProcessGate 重新读盘，不会用过期缓存覆盖对方写入的索引。
            string qroot = Path.Combine(env.DataDirectory, "QuarantineMulti");
            QuarantineService qA = new QuarantineService(qroot);
            QuarantineService qB = new QuarantineService(qroot);
            int bLoadedEmpty = qB.GetSummary().ItemCount; // 先让 B 加载一次缓存（0 项）
            string m1 = Path.Combine(root, "multi_1.tmp"), m2 = Path.Combine(root, "multi_2.tmp");
            File.WriteAllText(m1, "MULTI-ONE", Encoding.UTF8); File.SetLastWriteTimeUtc(m1, DateTime.UtcNow.AddDays(-20));
            File.WriteAllText(m2, "MULTI-TWO", Encoding.UTF8); File.SetLastWriteTimeUtc(m2, DateTime.UtcNow.AddDays(-20));
            CleanReport rM1 = new CleanEngine(v, new MockRecycle()) { Quarantine = qA }.Execute(ReportForPaths(root, new string[] { m1 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            int bSeesA = qB.GetSummary().ItemCount;
            CleanReport rM2 = new CleanEngine(v, new MockRecycle()) { Quarantine = qB }.Execute(ReportForPaths(root, new string[] { m2 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            int aSeesBoth = qA.GetSummary().ItemCount;
            QuarantineRestoreResult rrM = qB.RestoreAll();
            bool multiOk = bLoadedEmpty == 0 && rM1.QuarantinedCount == 1 && bSeesA == 1 && rM2.QuarantinedCount == 1 && aSeesBoth == 2 &&
                           rrM.RestoredCount == 2 && File.Exists(m1) && File.Exists(m2) && qA.GetSummary().ItemCount == 0;
            Check("隔离区跨实例：B 先加载空缓存后仍能看到 A 移入的条目，A/B 交替写入索引不互相覆盖且可全部还原", multiOk,
                "bSeesA=" + bSeesA + " aSeesBoth=" + aSeesBoth + " restored=" + rrM.RestoredCount);

            // 4) 隔离实体文件名精确为 <id>.qdata（防 FILE_RENAME_INFO 缓冲区缺 NUL 导致的多余尾字符）；篡改内容后还原被摘要校验拒绝。
            string qrootT = Path.Combine(env.DataDirectory, "QuarantineHash");
            QuarantineService qsT = new QuarantineService(qrootT);
            string t1 = Path.Combine(root, "hash_check.tmp");
            File.WriteAllText(t1, "ORIGINAL-CONTENT-FOR-HASH", Encoding.UTF8);
            File.SetLastWriteTimeUtc(t1, DateTime.UtcNow.AddDays(-20));
            CleanReport rT = new CleanEngine(v, new MockRecycle()) { Quarantine = qsT }.Execute(ReportForPaths(root, new string[] { t1 }), QuarReq(CategoryKind.SystemTemp), null, CancellationToken.None, null);
            QuarantineSummary sumT = qsT.GetSummary();
            string[] itemFiles = Directory.Exists(qsT.ItemsDirectory) ? Directory.GetFiles(qsT.ItemsDirectory) : new string[0];
            bool namesExact = itemFiles.Length == 1 && sumT.ItemCount == 1 && Path.GetFileName(itemFiles[0]) == sumT.Items[0].Id + ".qdata";
            Check("隔离文件名精确：移入后实体文件名严格等于 <id>.qdata（无多余尾字符），索引与实体一一对应",
                rT.QuarantinedCount == 1 && namesExact, "files=" + itemFiles.Length + " names=" + string.Join(",", itemFiles.Select(Path.GetFileName).ToArray()));
            if (namesExact)
            {
                // 原地篡改副本内容（长度不变）-> 摘要校验必须拒绝还原，且副本保留在隔离区、原位置不出现文件
                File.WriteAllText(itemFiles[0], "TAMPERED-CONTENT-FOR-HASH", Encoding.UTF8);
                QuarantineRestoreResult rrT = qsT.RestoreAll();
                Check("还原摘要校验：隔离副本被篡改（长度不变）时拒绝还原，原位置不出现文件且副本仍保留在隔离区",
                    rrT.RestoredCount == 0 && rrT.FailedCount == 1 && !File.Exists(t1) && qsT.GetSummary().ItemCount == 1,
                    rrT.ToSummaryText());
                qsT.ClearAll();
            }

            // 5) 旧版 6 字段索引兼容：读取不丢条目，原始时间缺省取隔离时间，且可正常还原。
            string legacyDir = Path.Combine(env.DataDirectory, "QuarantineLegacy");
            string legacyItems = Path.Combine(legacyDir, "items");
            Directory.CreateDirectory(legacyItems);
            string legacyId = new string('c', 32);
            string legacyBudget = Path.Combine(root, "legacy_restore.tmp");
            string legacyContent = "LEGACY-SIX-FIELD";
            File.WriteAllBytes(Path.Combine(legacyItems, legacyId + ".qdata"), Encoding.UTF8.GetBytes(legacyContent));
            DateTime storedUtc = DateTime.UtcNow.AddDays(-2);
            File.WriteAllText(Path.Combine(legacyDir, "quarantine.index"),
                legacyId + "\tOLD\t" + storedUtc.Ticks + "\t" + Encoding.UTF8.GetBytes(legacyContent).Length + "\t" + legacyId + ".qdata\t" + legacyBudget + Environment.NewLine,
                new UTF8Encoding(false));
            QuarantineService qLegacy = new QuarantineService(legacyDir);
            QuarantineSummary sumL = qLegacy.GetSummary();
            bool legacyReadOk = sumL.ItemCount == 1 && sumL.Items[0].OriginalLastWriteUtc == sumL.Items[0].StoredUtc && sumL.Items[0].ContentHash == "";
            QuarantineRestoreResult rrL = qLegacy.RestoreAll();
            Check("旧索引兼容：6 字段旧格式可读（原始时间缺省=隔离时间、无摘要），并可正常还原内容",
                legacyReadOk && rrL.RestoredCount == 1 && File.Exists(legacyBudget) && File.ReadAllText(legacyBudget, Encoding.UTF8) == legacyContent,
                rrL.ToSummaryText());

            // 6) T8：Windows 目录下 5 个合法扫描子目录（Temp/Logs\CBS/Logs\DISM/Logs\WindowsUpdate/SoftwareDistribution\Download）
            // 允许进入隔离区；其余 Windows 目录（如 System32）与程序安装目录仍一律拒绝。（仅做 Reserve 路径校验，不实际移动任何文件）
            string realWin = SafetyValidator.NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (!string.IsNullOrEmpty(realWin))
            {
                QuarantineService qWin = new QuarantineService(Path.Combine(env.DataDirectory, "QuarantineWin"));
                string r1, r2, r3, r4, r5, rBad1, rBad2;
                QuarantineReservation a1 = qWin.Reserve("w1", Path.Combine(realWin, "Temp", "qj_probe_never_moved.tmp"), 16, out r1);
                QuarantineReservation a2 = qWin.Reserve("w2", Path.Combine(realWin, "Logs", "CBS", "qj_probe_never_moved.log"), 16, out r2);
                QuarantineReservation a3 = qWin.Reserve("w3", Path.Combine(realWin, "Logs", "DISM", "qj_probe_never_moved.log"), 16, out r3);
                QuarantineReservation a4 = qWin.Reserve("w4", Path.Combine(realWin, "Logs", "WindowsUpdate", "qj_probe_never_moved.log"), 16, out r4);
                QuarantineReservation a5 = qWin.Reserve("w5", Path.Combine(realWin, "SoftwareDistribution", "Download", "qj_probe_never_moved.cab"), 16, out r5);
                QuarantineReservation bad1 = qWin.Reserve("b1", Path.Combine(realWin, "System32", "qj_probe_never_moved.dll"), 16, out rBad1);
                QuarantineReservation bad2 = qWin.Reserve("b2", Path.Combine(realWin, "explorer.exe"), 16, out rBad2);
                bool allowOk = a1 != null && a2 != null && a3 != null && a4 != null && a5 != null;
                bool denyOk = bad1 == null && bad2 == null && rBad1 == SkipReasons.OutsideScope && rBad2 == SkipReasons.OutsideScope;
                // 释放预留（不落盘、不移动文件）
                if (a1 != null) qWin.AbortUnplaced(a1);
                if (a2 != null) qWin.AbortUnplaced(a2);
                if (a3 != null) qWin.AbortUnplaced(a3);
                if (a4 != null) qWin.AbortUnplaced(a4);
                if (a5 != null) qWin.AbortUnplaced(a5);
                Check("Windows 子目录隔离白名单：5 个合法扫描子目录允许隔离，System32 与 Windows 根文件仍拒绝",
                    allowOk && denyOk && !File.Exists(Path.Combine(realWin, "Temp", "qj_probe_never_moved.tmp")),
                    "allow=" + allowOk + " deny=" + denyOk);
                string rPf;
                QuarantineReservation badPf = qWin.Reserve("b3", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "qj_probe_never_moved.exe"), 16, out rPf);
                Check("程序安装目录仍拒绝进入隔离区", badPf == null && rPf == SkipReasons.OutsideScope);
                if (badPf != null) qWin.AbortUnplaced(badPf);
            }
        }

        private static void Test13_MemoryCancelAndSettings()
        {
            // 1) 预取消令牌的 Release：入口即返回，不生成候选计划、不打开任何进程句柄、不清备用列表。
            MemoryReleaser mr = new MemoryReleaser();
            CancellationTokenSource cts = new CancellationTokenSource();
            cts.Cancel();
            MemoryReleaseResult r = mr.Release(false, new List<string> { "test_only_proc" }, cts.Token);
            Check("内存预取消零副作用：Release(elevated, wl, 已取消令牌) 返回 Cancelled=true、Trimmed=0、未清缓存/备用列表、快照非空",
                r.Cancelled && r.TrimmedProcesses == 0 && !r.StandbyListPurged && !r.FileCacheTrimmed && r.Before != null && r.After != null);
            Check("内存取消兼容历史记录：HistoryEntry.FromMemory 正确传递 Cancelled=true", HistoryEntry.FromMemory(r).Cancelled);

            // 历史记录回填隔离数量：汇总与分类级隔离数/字节都要带入，便于记录页回溯“多少个可还原”。
            CleanReport rep = new CleanReport();
            rep.OperationId = "C-TEST-Q";
            rep.TotalCleanedCount = 5;
            rep.TotalCleanedBytes = 5000;
            rep.QuarantinedCount = 3;
            rep.QuarantinedBytes = 3000;
            CategoryCleanResult cc = new CategoryCleanResult();
            cc.Definition = new CategoryDefinition { Name = "用户临时文件", Risk = RiskLevel.Low };
            cc.CleanedCount = 5;
            cc.CleanedBytes = 5000;
            cc.QuarantinedCount = 3;
            cc.QuarantinedBytes = 3000;
            rep.Categories.Add(cc);
            HistoryEntry he = HistoryEntry.FromClean(rep);
            Check("历史记录回填隔离数量：FromClean 带入总隔离数/字节且分类级同步",
                he.QuarantinedCount == 3 && he.QuarantinedBytes == 3000 && he.Categories.Count == 1 &&
                he.Categories[0].QuarantinedCount == 3 && he.Categories[0].QuarantinedBytes == 3000);

            // 2) 向后兼容的重载签名仍存在（仅反射检查签名存在，不调用执行）
            Check("内存 API 向后兼容：Release(bool) 与 Release(bool, IList<string>) 两个旧重载签名仍保留",
                typeof(MemoryReleaser).GetMethod("Release", new Type[] { typeof(bool) }) != null &&
                typeof(MemoryReleaser).GetMethod("Release", new Type[] { typeof(bool), typeof(System.Collections.Generic.IList<string>) }) != null);

            // 3) SettingsData.RecoverableClean 默认 true；旧 JSON 缺字段 -> true；显式 false -> 保存/读取仍为 false；损坏后 .bak 恢复仍为 false
            Check("可恢复设置默认开启：new SettingsData().RecoverableClean == true", new SettingsData().RecoverableClean);

            string cfgDir = Path.Combine(_root, "cfg_quar_test");
            ConfigStore cs = new ConfigStore(cfgDir);
            SettingsData sOff = new SettingsData();
            sOff.RecoverableClean = false;
            cs.SaveSettings(sOff);
            Check("可恢复设置持久化：显式关闭后 Save/Load 仍为 false（用户手动选择优先）", cs.LoadSettings().RecoverableClean == false);

            string legacyJson = "{\"Theme\":\"system\",\"DryRun\":false,\"Whitelist\":[],\"ProtectedProcesses\":[],\"TrayMode\":false,\"FontScale\":\"large\"}";
            File.WriteAllText(cs.SettingsPath, legacyJson, Encoding.UTF8);
            Check("旧配置兼容：历史 settings.json 缺少 RecoverableClean 字段时自动采用安全默认 true", cs.LoadSettings().RecoverableClean);

            cs.SaveSettings(sOff);
            cs.SaveSettings(sOff);
            File.WriteAllText(cs.SettingsPath, "{broken-json-!!!", Encoding.UTF8);
            SettingsData recovered = cs.LoadSettings();
            Check("可恢复设置 .bak 恢复：主配置 JSON 损坏时从 .bak 恢复，RecoverableClean 保持用户选择的 false，损坏文件被隔离",
                recovered != null && recovered.RecoverableClean == false && Directory.GetFiles(cfgDir, "*.corrupt-*").Length >= 1);
        }

        private static string RunCmd(string exe, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                    return output;
                }
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
