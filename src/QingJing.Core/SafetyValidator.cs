using System;
using System.Collections.Generic;
using System.IO;

namespace QingJing.Core
{
    /// <summary>
    /// 描述当前机器上需要保护的目录集合。所有路径在比较前都会标准化。
    /// </summary>
    public class SafetyEnvironment
    {
        public string UserProfile { get; set; }
        public string WindowsDir { get; set; }
        public string AppDirectory { get; set; }
        public string DataDirectory { get; set; }
        public string CurrentDirectory { get; set; }
        public List<string> UserProtectedDirs { get; set; }
        public List<string> CloudDirs { get; set; }
        public List<string> ProgramDirs { get; set; }
        public List<string> WindowsCriticalDirs { get; set; }
        public List<string> VendorTokens { get; set; }
        public TimeSpan RecentProtectionWindow { get; set; }

        public SafetyEnvironment()
        {
            UserProtectedDirs = new List<string>();
            CloudDirs = new List<string>();
            ProgramDirs = new List<string>();
            WindowsCriticalDirs = new List<string>();
            VendorTokens = new List<string>();
            RecentProtectionWindow = TimeSpan.FromDays(7);
            VendorTokens.Add("lenovo");
            VendorTokens.Add("联想");
            VendorTokens.Add("pcmanager");
            VendorTokens.Add("mspcmanager");
        }

        public static SafetyEnvironment CreateDefault(string appDirectory, string dataDirectory)
        {
            SafetyEnvironment e = new SafetyEnvironment();
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            e.UserProfile = profile;
            e.WindowsDir = win;
            e.AppDirectory = appDirectory;
            e.DataDirectory = dataDirectory;
            try { e.CurrentDirectory = Environment.CurrentDirectory; } catch { e.CurrentDirectory = appDirectory; }

            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments));
            AddExistingOrNot(e.UserProtectedDirs, Combine(profile, "Downloads"));
            // 下载目录可能被用户重定向到其他盘（Known Folder 重定向）：优先取 Windows Known Folder 的真实路径，再兜底默认路径。
            string knownDownloads = TryGetKnownDownloads();
            if (!string.IsNullOrEmpty(knownDownloads)) AddExistingOrNot(e.UserProtectedDirs, knownDownloads);
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonPictures));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonVideos));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
            AddExistingOrNot(e.UserProtectedDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonMusic));

            // 云同步目录（OneDrive 等）。只保护同步根目录，不扩大到整个用户目录。
            AddExistingOrNot(e.CloudDirs, Environment.GetEnvironmentVariable("OneDrive"));
            AddExistingOrNot(e.CloudDirs, Environment.GetEnvironmentVariable("OneDriveConsumer"));
            AddExistingOrNot(e.CloudDirs, Environment.GetEnvironmentVariable("OneDriveCommercial"));
            string[] cloudNames = new string[]
            {
                "OneDrive", "OneDrive - Personal", "OneDrive - Business", "Dropbox", "Google Drive", "GoogleDrive",
                "iCloudDrive", "iCloud Drive", "百度网盘", "百度网盘同步空间", "Nutstore", "坚果云"
            };
            foreach (string n in cloudNames) AddExistingOrNot(e.CloudDirs, Combine(profile, n));
            try
            {
                if (!string.IsNullOrEmpty(profile) && Directory.Exists(profile))
                {
                    foreach (string dir in Directory.GetDirectories(profile))
                    {
                        string name = Path.GetFileName(dir);
                        if (LooksLikeCloudFolder(name)) AddExistingOrNot(e.CloudDirs, dir);
                    }
                }
            }
            catch { /* 仅用于补充识别云目录，读取失败不影响主流程 */ }

            AddExistingOrNot(e.ProgramDirs, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            AddExistingOrNot(e.ProgramDirs, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            AddExistingOrNot(e.ProgramDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles));
            AddExistingOrNot(e.ProgramDirs, Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86));
            AddExistingOrNot(e.ProgramDirs, Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
            AddExistingOrNot(e.ProgramDirs, appDirectory);
            // 工作目录只在它是具体子目录（非盘根、非用户目录或 Windows 目录本身/祖先）时加入保护，
            // 避免从命令提示符的 C:\Users\xxx 或 C:\ 启动时把 %TEMP% 误判为“程序安装目录”。
            string cwd = e.CurrentDirectory;
            if (!string.IsNullOrEmpty(cwd) && cwd.Length > 3
                && !SafetyValidator.IsSameOrUnder(profile, cwd) && !SafetyValidator.IsSameOrUnder(win, cwd))
            {
                AddExistingOrNot(e.ProgramDirs, cwd);
            }
            AddExistingOrNot(e.ProgramDirs, dataDirectory);

            // Windows 目录下明确属于系统关键区域的子目录（C:\Windows\Temp 等白名单区域不在其中）。
            string[] critical = new string[]
            {
                "System32", "SysWOW64", "WinSxS", "Boot", "Fonts", "assembly", "servicing", "Microsoft.NET",
                "SystemApps", "SystemResources", "BootResources", "PolicyDefinitions", "Registration",
                "RemotePackages", "SchCache", "ShellComponents", "Speech", "Speech_OneCore", "tracing",
                "Web", "AppCompat", "BrowserCore", "Cursors", "Media", "Help", "IME", "INF", "diagnostics",
                "DigitalLocker", "Migration", "Panther", "Performance", "PLA", "Prefetch", "Resources", "security"
            };
            foreach (string c in critical) AddExistingOrNot(e.WindowsCriticalDirs, Combine(win, c));
            return e;
        }

        private static string TryGetKnownDownloads()
        {
            try
            {
                Guid fid = new Guid("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads
                IntPtr p;
                int hr = NativeMethods.SHGetKnownFolderPath(ref fid, 0, IntPtr.Zero, out p);
                if (hr != 0 || p == IntPtr.Zero) return null;
                try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(p); }
                finally { NativeMethods.CoTaskMemFree(p); }
            }
            catch { return null; }
        }

        private static bool LooksLikeCloudFolder(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string[] tokens = new string[] { "OneDrive", "Dropbox", "Google Drive", "GoogleDrive", "iCloud", "百度网盘", "坚果云", "Nutstore" };
            foreach (string t in tokens)
            {
                if (name.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static void AddExistingOrNot(List<string> list, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string n = SafetyValidator.NormalizePath(path);
            if (n == null) return;
            foreach (string s in list)
            {
                if (string.Equals(s, n, StringComparison.OrdinalIgnoreCase)) return;
            }
            list.Add(n);
        }

        private static string Combine(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return null;
            return Path.Combine(a, b);
        }
    }

    /// <summary>
    /// 安全守卫：正向白名单（必须位于类别允许的根目录内）+ 反向排除规则。
    /// 任何不确定情况都返回跳过原因，而不是放行。
    /// </summary>
    public class SafetyValidator
    {
        private readonly SafetyEnvironment _env;
        private readonly List<string> _whitelist;
        private readonly Dictionary<string, bool> _gitCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gitCacheLock = new object();
        private DateTime _gitCacheResetUtc = DateTime.UtcNow;
        private readonly string[] _allowedWindowsRoots;
        private readonly string[] _userProtectedNorm;
        private readonly string[] _cloudNorm;
        private readonly string[] _programNorm;
        private readonly string[] _winCriticalNorm;
        private readonly string[] _vendorFastTokens;
        private readonly string[] _vendorSepTokens;
        private readonly string _dataDirNorm;
        private readonly string _winDirNorm;

        public SafetyEnvironment Environment { get { return _env; } }
        public DateTime Now { get; set; }
        public IList<string> Whitelist { get { return _whitelist.AsReadOnly(); } }

        public SafetyValidator(SafetyEnvironment env, IEnumerable<string> whitelist, DateTime now)
        {
            if (env == null) throw new ArgumentNullException("env");
            _env = env;
            Now = now;
            string win = NormalizePath(env.WindowsDir);
            _winDirNorm = string.IsNullOrEmpty(win) ? null : win;
            _dataDirNorm = string.IsNullOrEmpty(env.DataDirectory) ? null : NormalizePath(env.DataDirectory);
            _userProtectedNorm = BuildProtectedList(env.UserProtectedDirs);
            _cloudNorm = BuildProtectedList(env.CloudDirs);
            _programNorm = BuildProtectedList(env.ProgramDirs);
            _winCriticalNorm = BuildProtectedList(env.WindowsCriticalDirs);
            List<string> vf = new List<string>(), vs = new List<string>();
            if (env.VendorTokens != null)
            {
                foreach (string t in env.VendorTokens)
                {
                    if (string.IsNullOrEmpty(t)) continue;
                    if (t.IndexOf('\\') >= 0 || t.IndexOf('/') >= 0) vs.Add(t); else vf.Add(t);
                }
            }
            _vendorFastTokens = vf.ToArray();
            _vendorSepTokens = vs.ToArray();
            if (!string.IsNullOrEmpty(win))
            {
                string[] raw =
                {
                    Path.Combine(win, "Temp"),
                    Path.Combine(win, "Logs\\CBS"),
                    Path.Combine(win, "Logs\\DISM"),
                    Path.Combine(win, "Logs\\WindowsUpdate"),
                    Path.Combine(win, "SoftwareDistribution\\Download")
                };
                List<string> okRoots = new List<string>();
                foreach (string r in raw) { string nr = NormalizePath(r); if (nr != null) okRoots.Add(nr); }
                _allowedWindowsRoots = okRoots.ToArray();
            }
            else
            {
                _allowedWindowsRoots = new string[0];
            }
            _whitelist = new List<string>();
            if (whitelist != null)
            {
                foreach (string w in whitelist)
                {
                    string n = NormalizePath(w);
                    if (n != null && !ContainsIgnoreCase(_whitelist, n)) _whitelist.Add(n);
                }
            }
        }

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            // 关键：必须在 Path.GetFullPath 之前检查原始字符串！
            // Win32/.NET 的 GetFullPath 会自动剥掉每个路径段末尾的空格和句点（"important.txt." -> "important.txt"），
            // 若只在 GetFullPath 后检查，攻击/异常路径会指向同名真实文件而造成误删或白名单绕过。
            if (HasUnsafeSegmentEnding(path)) return null;
            string p = path.Trim().Trim('"');
            if (p.Length == 0 || HasUnsafeSegmentEnding(p)) return null;
            try
            {
                if (!Path.IsPathRooted(p)) return null;
                // 仅接受本地盘符路径，拒绝 UNC、设备路径与备用数据流。
                if (p.StartsWith("\\\\") || p.StartsWith("//") || p.StartsWith("/")) return null;
                string full = Path.GetFullPath(p);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root) || root.Length < 3 || root[1] != ':') return null;
                if (full.IndexOf(':', 2) >= 0) return null;
                if (full.Length > root.Length) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (HasUnsafeSegmentEnding(full)) return null;
                return full;
            }
            catch
            {
                return null;
            }
        }

        private static bool HasUnsafeSegmentEnding(string full)
        {
            if (string.IsNullOrEmpty(full)) return false;
            for (int i = 0; i < full.Length; i++)
            {
                char c = full[i];
                if (c < 32 || c == 127) return true;
                // 拒绝段尾空格、段尾句点（同时拦截 ".." 父目录遍历段），兼容 \ 与 / 分隔符。
                if ((c == '\\' || c == '/') && i > 0 && (full[i - 1] == ' ' || full[i - 1] == '.')) return true;
            }
            char last = full[full.Length - 1];
            if (last == ' ' || last == '.') return true;
            return false;
        }

        /// <summary>当 NormalizePath 返回 null 时，区分“超长路径”与“非法路径”，避免统一误报为超出扫描范围。</summary>
        public static string PathFailureReason(string rawPath)
        {
            if (string.IsNullOrEmpty(rawPath)) return SkipReasons.InvalidPath;
            string t = rawPath.Trim();
            if (t.Length >= 248)
            {
                try { Path.GetFullPath(t); return SkipReasons.PathTooLong; }
                catch (PathTooLongException) { return SkipReasons.PathTooLong; }
                catch { }
            }
            return SkipReasons.InvalidPath;
        }

        /// <summary>是否盘符根目录（如 C:\）。任何扫描类别都不允许把盘根作为临时文件根目录递归扫描。</summary>
        public static bool IsDriveRoot(string norm)
        {
            if (string.IsNullOrEmpty(norm)) return true;
            try
            {
                string r = Path.GetPathRoot(norm);
                if (string.IsNullOrEmpty(r)) return false;
                return string.Equals(norm.TrimEnd('\\'), r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        /// <summary>
        /// 校验扫描根目录本身是否允许作为扫描起点：拒绝盘根、用户目录/Windows 目录的祖先或同级、
        /// 落入个人保护/程序/系统目录的根，以及位于 Git 仓库内的根。
        /// </summary>
        public string CheckScanRootSafety(string rootNorm)
        {
            string root = NormalizePath(rootNorm);
            if (root == null || IsDriveRoot(root)) return SkipReasons.OutsideScope;
            // 扫描根不能等于或成为用户配置目录 / Windows 目录的祖先（例如拿 C:\Users 当扫描根）。
            if (!string.IsNullOrEmpty(_env.UserProfile) && IsSameOrUnder(_env.UserProfile, root)) return SkipReasons.UserProtected;
            if (!string.IsNullOrEmpty(_env.WindowsDir) && IsSameOrUnder(_env.WindowsDir, root)) return SkipReasons.SystemDir;
            // 注意：根目录“内部嵌套”保护子目录/程序子目录是正常的（遍历时 CheckDirectory/CheckFile 会逐子项跳过），
            // 不能因此拒绝整个扫描根；根目录本身落入程序/个人目录由下面的 CheckStructural 以正确方向（full 在保护目录下）拦截。
            string structural = CheckStructural(Path.Combine(root, "__qj_root_probe__.tmp"));
            if (structural != null) return structural;
            if (IsInsideGitRepo(root)) return SkipReasons.GitRepo;
            return null;
        }

        public static bool IsSameOrUnder(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = root.EndsWith("\\") ? root : root + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string[] BuildProtectedList(IList<string> items)
        {
            if (items == null || items.Count == 0) return new string[0];
            List<string> list = new List<string>();
            foreach (string s in items)
            {
                if (string.IsNullOrEmpty(s)) continue;
                string n = NormalizePath(s);
                // 无法规范化的配置项保守保留原字符串比较，绝不因预规范化漏掉保护。
                list.Add(n ?? s.TrimEnd('\\'));
            }
            return list.ToArray();
        }

        private static bool IsSameOrUnderFast(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            int n = root.Length;
            if (path.Length < n) return false;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
            return path.Length == n || root[n - 1] == '\\' || path[n] == '\\';
        }

        private static bool IsStrictlyUnderFast(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            int n = root.Length;
            if (n == 0 || path.Length <= n) return false;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
            return root[n - 1] == '\\' || path[n] == '\\';
        }

        public static bool IsStrictlyUnder(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return false;
            return IsSameOrUnder(path, root);
        }

        /// <summary>
        /// 校验一个候选文件。返回 null 表示通过；否则返回用户可读的跳过原因。
        /// </summary>
        public string CheckFile(string candidatePath, string allowedRoot, bool applyAgeRule, DateTime lastWriteUtc, FileAttributes attrs)
        {
            string full = NormalizePath(candidatePath);
            string root = NormalizePath(allowedRoot);
            if (root == null || IsDriveRoot(root)) return SkipReasons.OutsideScope;
            if (full == null) return PathFailureReason(candidatePath);
            if (!IsStrictlyUnder(full, root)) return SkipReasons.OutsideScope;
            if ((attrs & FileAttributes.Directory) != 0) return SkipReasons.NotRegular;

            if ((attrs & FileAttributes.ReparsePoint) != 0) return SkipReasons.Reparse;
            if ((attrs & FileAttributes.System) != 0) return SkipReasons.SystemAttr;

            string structural = CheckStructural(full);
            if (structural != null) return structural;

            foreach (string w in _whitelist)
            {
                if (IsSameOrUnder(full, w)) return SkipReasons.Whitelist;
            }
            // CheckFile 已确认非目录，直接从父目录向上查 Git 根，省去每个文件一次多余的 Directory.Exists 与重复规范化。
            if (IsInsideGitRepoDir(Path.GetDirectoryName(full))) return SkipReasons.GitRepo;

            // 统一换算到 UTC 再比较，避免本地时区偏移导致 7 天边界判断出现数小时误差。
            if (applyAgeRule && lastWriteUtc.ToUniversalTime() > Now.ToUniversalTime().Subtract(_env.RecentProtectionWindow)) return SkipReasons.Recent;
            return null;
        }

        /// <summary>
        /// 遍历目录时判断是否应跳过整个子目录。
        /// </summary>
        public string CheckDirectory(string dirPath, string allowedRoot, FileAttributes attrs)
        {
            string full = NormalizePath(dirPath);
            string root = NormalizePath(allowedRoot);
            if (full == null || root == null) return SkipReasons.OutsideScope;
            if (!IsStrictlyUnder(full, root)) return SkipReasons.OutsideScope;
            if ((attrs & FileAttributes.ReparsePoint) != 0) return SkipReasons.Reparse;
            if ((attrs & FileAttributes.System) != 0) return SkipReasons.SystemAttr;

            string structural = CheckStructural(full);
            if (structural != null) return structural;

            foreach (string w in _whitelist)
            {
                if (IsSameOrUnder(w, full)) return SkipReasons.Whitelist;
                if (IsSameOrUnder(full, w)) return SkipReasons.Whitelist;
            }

            if (IsInsideGitRepoDir(full)) return SkipReasons.GitRepo;
            return null;
        }

        /// <summary>
        /// 仅由 ScanEngine 在“已验证干净根目录下逐级向下遍历、父目录均已通过 CheckSubdirUnderVerifiedParent”时调用。
        /// fullNorm 必须是 NormalizePath 的输出（与 rootNorm 一样已规范化）。
        /// 与 CheckFile 的唯一差别是不再沿父目录向上查 .git（父目录在本轮遍历中已确认非 Git 仓库），跳过原因优先级完全一致。
        /// </summary>
        internal string CheckFileUnderVerifiedParent(string fullNorm, string rootNorm, bool applyAgeRule, DateTime lastWriteUtc, FileAttributes attrs)
        {
            if (rootNorm == null || IsDriveRoot(rootNorm) || fullNorm == null || !IsStrictlyUnderFast(fullNorm, rootNorm)) return SkipReasons.OutsideScope;
            if ((attrs & FileAttributes.Directory) != 0) return SkipReasons.NotRegular;
            if ((attrs & FileAttributes.ReparsePoint) != 0) return SkipReasons.Reparse;
            if ((attrs & FileAttributes.System) != 0) return SkipReasons.SystemAttr;

            string structural = CheckStructural(fullNorm);
            if (structural != null) return structural;

            for (int i = 0; i < _whitelist.Count; i++)
                if (IsSameOrUnderFast(fullNorm, _whitelist[i])) return SkipReasons.Whitelist;

            if (applyAgeRule && lastWriteUtc.ToUniversalTime() > Now.ToUniversalTime().Subtract(_env.RecentProtectionWindow)) return SkipReasons.Recent;
            return null;
        }

        /// <summary>
        /// 仅由 ScanEngine 在已验证非 Git、非保护目录的根下逐级向下遍历时调用（不含 .git 探测）。
        /// 调用方必须从当前目录的枚举列表中检查 .git 标记并跳过整棵子树；父链已在本轮遍历中确认不含 .git。
        /// 跳过原因优先级与 CheckDirectory 的非 Git 部分完全一致。
        /// </summary>
        internal string CheckSubdirStructureUnderVerifiedParent(string dirRaw, string rootNorm, FileAttributes attrs)
        {
            string full = NormalizePath(dirRaw);
            if (full == null || rootNorm == null || !IsStrictlyUnderFast(full, rootNorm)) return SkipReasons.OutsideScope;
            if ((attrs & FileAttributes.ReparsePoint) != 0) return SkipReasons.Reparse;
            if ((attrs & FileAttributes.System) != 0) return SkipReasons.SystemAttr;

            string structural = CheckStructural(full);
            if (structural != null) return structural;

            for (int i = 0; i < _whitelist.Count; i++)
            {
                if (IsSameOrUnderFast(_whitelist[i], full) || IsSameOrUnderFast(full, _whitelist[i])) return SkipReasons.Whitelist;
            }
            return null;
        }

        /// <summary>
        /// 与时间、Git 状态无关的结构性保护规则。
        /// </summary>
        private string CheckStructural(string full)
        {
            if (ContainsVendorToken(full)) return SkipReasons.Vendor;

            for (int i = 0; i < _userProtectedNorm.Length; i++)
                if (IsSameOrUnderFast(full, _userProtectedNorm[i])) return SkipReasons.UserProtected;

            for (int i = 0; i < _cloudNorm.Length; i++)
                if (IsSameOrUnderFast(full, _cloudNorm[i])) return SkipReasons.Cloud;

            // 轻净自身的数据目录最先判断，保证跳过原因准确（它位于程序目录之下）。
            if (!string.IsNullOrEmpty(_dataDirNorm) && IsSameOrUnderFast(full, _dataDirNorm))
                return SkipReasons.AppSelf;

            for (int i = 0; i < _programNorm.Length; i++)
                if (IsSameOrUnderFast(full, _programNorm[i])) return SkipReasons.ProgramDir;

            for (int i = 0; i < _winCriticalNorm.Length; i++)
                if (IsSameOrUnderFast(full, _winCriticalNorm[i])) return SkipReasons.SystemDir;

            // 若位于 Windows 目录下，只允许落在显式的可清理区域中；否则视为系统关键目录。
            if (!string.IsNullOrEmpty(_winDirNorm) && IsSameOrUnderFast(full, _winDirNorm))
            {
                if (!IsInAllowedWindowsArea(full)) return SkipReasons.SystemDir;
            }
            return null;
        }

        private bool IsInAllowedWindowsArea(string full)
        {
            foreach (string na in _allowedWindowsRoots)
            {
                if (IsStrictlyUnderFast(full, na)) return true;
            }
            return false;
        }

        private bool ContainsVendorToken(string full)
        {
            for (int i = 0; i < _vendorFastTokens.Length; i++)
            {
                // 厂商 token 不含路径分隔符时，整路径包含与逐段包含严格等价（零字符串切分分配）。
                if (full.IndexOf(_vendorFastTokens[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            if (_vendorSepTokens.Length == 0) return false;
            string[] parts = full.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int p = 0; p < parts.Length; p++)
            {
                for (int t = 0; t < _vendorSepTokens.Length; t++)
                    if (parts[p].IndexOf(_vendorSepTokens[t], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        public bool IsInsideGitRepo(string path)
        {
            string full = NormalizePath(path);
            if (full == null) return false;
            string dir = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            return IsInsideGitRepoDir(dir);
        }

        private bool IsInsideGitRepoDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;

            List<string> visited = new List<string>();
            bool result = false;
            string cur = dir;
            DateTime nowUtc = DateTime.UtcNow;
            lock (_gitCacheLock)
            {
                // 单次扫描内有效缓存：30 秒或超 2 万条目录时整体失效，兼顾大目录树扫描速度与事后 git init 的安全性。
                if ((nowUtc - _gitCacheResetUtc).TotalSeconds > 30 || _gitCache.Count > 20000)
                {
                    _gitCache.Clear();
                    _gitCacheResetUtc = nowUtc;
                }
                while (!string.IsNullOrEmpty(cur))
                {
                    bool cached;
                    if (_gitCache.TryGetValue(cur, out cached))
                    {
                        result = cached;
                        break;
                    }
                    visited.Add(cur);
                    try
                    {
                        string dotGit = Path.Combine(cur, ".git");
                        if (Directory.Exists(dotGit) || File.Exists(dotGit))
                        {
                            result = true;
                            break;
                        }
                    }
                    catch { result = true; break; } // 无法判断时按受保护处理

                    string parent = Path.GetDirectoryName(cur);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase)) break;
                    cur = parent;
                }
                foreach (string v in visited) _gitCache[v] = result;
            }
            return result;
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            foreach (string s in list) if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}