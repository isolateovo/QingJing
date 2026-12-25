using System;
using System.Collections.Generic;
using System.IO;

namespace QingJing.Core
{
    /// <summary>
    /// 七类可清理项的定义与“允许扫描根目录”的解析。
    /// 所有根目录都是显式构造的，绝不从用户输入拼接通配符递归目录。
    /// </summary>
    public static class CleanCategories
    {
        public static List<CategoryDefinition> BuildDefinitions()
        {
            List<CategoryDefinition> list = new List<CategoryDefinition>();
            list.Add(new CategoryDefinition
            {
                Kind = CategoryKind.SystemTemp,
                Name = "系统临时文件",
                ShortName = "系统临时",
                Description = "Windows 临时目录中的过期文件。安装程序与系统组件偶尔会使用这里，因此只处理 7 天前修改且当前未被占用的文件。",
                Risk = RiskLevel.Low,
                RiskNote = "可再生：临时文件由程序重新生成；跳过正在使用的内容。",
                SourceNote = "仅扫描 C:\\Windows\\Temp；不触碰 System32、WinSxS 等系统目录。",
                IconKey = "sys"
            });
            list.Add(new CategoryDefinition
            {
                Kind = CategoryKind.UserTemp,
                Name = "用户临时文件",
                ShortName = "用户临时",
                Description = "当前账户临时目录（%TEMP%）中超过 7 天未修改的文件。近 7 天内修改的内容可能是正在运行的程序正在使用，全部保留。",
                Risk = RiskLevel.Low,
                RiskNote = "可再生：应用运行时重新创建；跳过 7 天内文件与占用文件。",
                SourceNote = "仅扫描当前用户 %TEMP% 与 %LOCALAPPDATA%\\Temp。",
                IconKey = "user"
            });
            list.Add(new CategoryDefinition
            {
                Kind = CategoryKind.BrowserCache,
                Name = "浏览器缓存",
                ShortName = "浏览器缓存",
                Description = "Edge、Chrome、Brave、Firefox 的网页缓存目录。删除后网页首次打开会稍慢，但书签、密码、历史记录、Cookie、扩展与登录状态完全不受影响。",
                Risk = RiskLevel.Low,
                RiskNote = "可再生：浏览器按需重新下载网页资源。",
                SourceNote = "仅扫描浏览器缓存子目录；不动书签、密码与用户资料。",
                IconKey = "browser"
            });
            list.Add(new CategoryDefinition
            {
                Kind = CategoryKind.ThumbnailCache,
                Name = "缩略图缓存",
                ShortName = "缩略图",
                Description = "资源管理器生成的缩略图与图标缓存数据库。资源管理器运行期间通常会占用这些数据库，被占用的文件会自动跳过，不强杀资源管理器。",
                Risk = RiskLevel.Low,
                RiskNote = "可再生：Windows 资源管理器自动重建。",
                SourceNote = "仅匹配 %LOCALAPPDATA%\\Microsoft\\Windows\\Explorer 下的 thumbcache_*.db 与 iconcache_*.db。",
                IconKey = "thumb"
            });
            list.Add(new CategoryDefinition
            {
                Kind = CategoryKind.LogFiles,
                Name = "日志文件",
                ShortName = "日志",
                Description = "Windows 组件维护日志（CBS、DISM、Windows Update）中超过 7 天的 .log 文件。清理不影响系统运行，但会减少故障排查线索。",
                Risk = RiskLevel.Medium,
                RiskNote = "需确认：会减少历史排障信息；部分日志正被系统占用或需要管理员权限。",
                SourceNote = "仅扫描 C:\\Windows\\Logs 下的 CBS、DISM、WindowsUpdate 三个子目录中的 *.log。",
                IconKey = "log"
            });
            list.Add(new CategoryDefinition
            {
                Kind = CategoryKind.UpdateLeftover,
                Name = "更新残留",
                ShortName = "更新残留",
                Description = "Windows 更新下载目录中超过 7 天的缓存文件。清理后系统在需要更新时会自动重新下载；正在进行系统更新时建议跳过。",
                Risk = RiskLevel.Medium,
                RiskNote = "需确认：正在安装的更新可能依赖其中的文件，通常需要管理员权限。",
                SourceNote = "仅扫描 C:\\Windows\\SoftwareDistribution\\Download；不触碰 DataStore 与更新状态数据库。",
                IconKey = "update"
            });
            list.Add(new CategoryDefinition
            {
                Kind = CategoryKind.RecycleBin,
                Name = "回收站",
                ShortName = "回收站",
                Description = "回收站中已被删除的文件。它们不属于可再生缓存，清空后无法恢复。默认不勾选，必须手动勾选并在确认页再次确认。",
                Risk = RiskLevel.High,
                RiskNote = "高风险：不可恢复，不属于缓存；默认不勾选。",
                SourceNote = "仅通过系统回收站接口查询与清空；不直接拼接路径删除。",
                IconKey = "recycle",
                IsRecycleBin = true
            });
            return list;
        }

        public static List<ScanTarget> ResolveTargets(CategoryDefinition def)
        {
            List<ScanTarget> targets = new List<ScanTarget>();
            if (def == null || def.IsRecycleBin) return targets;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            switch (def.Kind)
            {
                case CategoryKind.SystemTemp:
                    AddDir(targets, Path.Combine(win, "Temp"), "*", true, null, null);
                    break;

                case CategoryKind.UserTemp:
                    // 环境变量 TMP/TEMP 可能被用户或第三方软件改成任意目录：只接受叶子名为 Temp/Tmp 的非盘根目录，
                    // 防止环境变量误指向 D:\、D:\Work 等目录时把整个目录当作临时文件递归扫描。
                    string envTemp = null;
                    try { envTemp = Path.GetTempPath(); } catch { }
                    if (IsPlausibleTempRoot(envTemp)) AddDir(targets, envTemp, "*", true, null, null);
                    AddDir(targets, Path.Combine(local, "Temp"), "*", true, null, null);
                    break;

                case CategoryKind.BrowserCache:
                    AddChromiumCacheTargets(targets, Path.Combine(local, "Microsoft\\Edge\\User Data"));
                    AddChromiumCacheTargets(targets, Path.Combine(local, "Google\\Chrome\\User Data"));
                    AddChromiumCacheTargets(targets, Path.Combine(local, "BraveSoftware\\Brave-Browser\\User Data"));
                    string ffProfiles = Path.Combine(local, "Mozilla\\Firefox\\Profiles");
                    if (Directory.Exists(ffProfiles))
                    {
                        try
                        {
                            foreach (string prof in Directory.GetDirectories(ffProfiles))
                                AddDir(targets, Path.Combine(prof, "cache2"), "*", true, null, null);
                        }
                        catch { }
                    }
                    break;

                case CategoryKind.ThumbnailCache:
                    AddDir(targets, Path.Combine(local, "Microsoft\\Windows\\Explorer"), "*", false, "thumbicon", "thumbcache_*.db / iconcache_*.db");
                    break;

                case CategoryKind.LogFiles:
                    AddDir(targets, Path.Combine(win, "Logs\\CBS"), "*.log", false, null, null);
                    AddDir(targets, Path.Combine(win, "Logs\\DISM"), "*.log", false, null, null);
                    AddDir(targets, Path.Combine(win, "Logs\\WindowsUpdate"), "*.log", false, null, null);
                    break;

                case CategoryKind.UpdateLeftover:
                    AddDir(targets, Path.Combine(win, "SoftwareDistribution\\Download"), "*", true, null, null);
                    break;
            }
            return targets;
        }

        private static void AddChromiumCacheTargets(List<ScanTarget> targets, string userDataDir)
        {
            if (!Directory.Exists(userDataDir)) return;
            try
            {
                foreach (string prof in Directory.GetDirectories(userDataDir))
                {
                    string name = Path.GetFileName(prof);
                    if (!IsChromiumProfileName(name)) continue;
                    AddDir(targets, Path.Combine(prof, "Cache\\Cache_Data"), "*", true, null, null);
                    AddDir(targets, Path.Combine(prof, "Code Cache"), "*", true, null, null);
                    AddDir(targets, Path.Combine(prof, "GPUCache"), "*", true, null, null);
                }
            }
            catch { }
        }

        private static bool IsChromiumProfileName(string name)
        {
            if (string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
            {
                string suffix = name.Substring(8);
                int n;
                return int.TryParse(suffix, out n);
            }
            return false;
        }

        public static bool IsPlausibleTempRoot(string root)
        {
            string norm = SafetyValidator.NormalizePath(root);
            if (norm == null || SafetyValidator.IsDriveRoot(norm)) return false;
            try
            {
                string leaf = Path.GetFileName(norm);
                return string.Equals(leaf, "temp", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(leaf, "tmp", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// 清理阶段二次核对扫描目标规则（纵深防御，防止被篡改的候选清单绕过文件名筛选或递归限制）：
        /// 1) 必须位于允许根目录内部；2) 非递归目标只允许直接位于根目录下的文件；
        /// 3) 文件名必须匹配 Pattern 通配符与 FileNameFilter。
        /// </summary>
        public static bool MatchesTargetRule(string candidatePath, ScanTarget target, string rootNorm)
        {
            if (target == null) return false;
            string full = SafetyValidator.NormalizePath(candidatePath);
            string root = SafetyValidator.NormalizePath(rootNorm);
            if (full == null || root == null || SafetyValidator.IsDriveRoot(root)) return false;
            if (!SafetyValidator.IsStrictlyUnder(full, root)) return false;
            if (!target.Recursive)
            {
                string parent = Path.GetDirectoryName(full);
                if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)) return false;
            }
            string name = Path.GetFileName(full);
            if (!MatchesFileNameFilter(name, target.FileNameFilter)) return false;
            return WildcardMatch(name, target.Pattern);
        }

        /// <summary>轻量无正则通配符匹配（支持 * 和 ?，大小写不敏感），无回溯爆炸风险。</summary>
        public static bool WildcardMatch(string text, string pattern)
        {
            if (text == null || pattern == null) return false;
            if (pattern.Length == 0 || pattern == "*") return true;
            int t = 0, p = 0, starP = -1, matchT = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
                {
                    t++; p++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    starP = p++;
                    matchT = t;
                }
                else if (starP >= 0)
                {
                    p = starP + 1;
                    t = ++matchT;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        private static void AddDir(List<ScanTarget> list, string root, string pattern, bool recursive, string fileNameFilter, string labelOverride)
        {
            if (string.IsNullOrEmpty(root)) return;
            string norm = SafetyValidator.NormalizePath(root);
            if (norm == null || SafetyValidator.IsDriveRoot(norm)) return;
            foreach (ScanTarget t in list)
            {
                if (string.Equals(t.Root, norm, StringComparison.OrdinalIgnoreCase)) return;
            }
            if (!Directory.Exists(norm)) return;
            ScanTarget target = new ScanTarget();
            target.Root = norm;
            target.Pattern = pattern ?? "*";
            target.Recursive = recursive;
            target.FileNameFilter = fileNameFilter;
            target.Label = labelOverride != null ? norm + "\\" + labelOverride : norm;
            list.Add(target);
        }

        public static bool MatchesFileNameFilter(string fileName, string filter)
        {
            if (string.IsNullOrEmpty(filter)) return true;
            if (filter == "thumbicon")
            {
                string n = fileName.ToLowerInvariant();
                return (n.StartsWith("thumbcache_") || n.StartsWith("iconcache_")) && n.EndsWith(".db");
            }
            return true;
        }
    }
}