using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace QingJing.Core
{
    public class RecycleBinInfo
    {
        public bool Ok { get; set; }
        public long Bytes { get; set; }
        public long Count { get; set; }
        public string Error { get; set; }
    }

    public interface IRecycleBinService
    {
        RecycleBinInfo Query();
        bool Empty(out long bytesBefore, out long countBefore, out string error);
    }

    public class WindowsRecycleBinService : IRecycleBinService
    {
        public RecycleBinInfo Query()
        {
            RecycleBinInfo info = new RecycleBinInfo();
            try
            {
                // 重要性能与安全修复：不使用 SHQueryRecycleBin。
                // SHQueryRecycleBin 走 Windows Shell 命名空间 COM 枚举，当回收站有数万个项目（如 4.9 万项 / 10 万个底层文件）时，
                // 实测会在本机阻塞超过 15 分钟仍不返回，导致扫描卡在“回收站”看似假死、清空回收站前的预查询也无法完成。
                // 改为直接枚举各本地固定盘 $Recycle.Bin\<当前用户SID> 的目录项（FindFirstFile/FindNextFile）：
                // $R 普通数据文件大小直接来自目录项（零文件打开、不触发杀软逐文件打开扫描），$R 目录递归累加内部真实文件（跳过 ReparsePoint），
                // 条目数以 $I 元数据文件个数计。实测 4.99 万项/6.75GB 约 2 秒完成，且只读不写、不触碰用户文件内容。
                string sid = null;
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id.User != null) sid = id.User.Value;
                }
                if (string.IsNullOrEmpty(sid)) { info.Error = "无法识别当前用户 SID，已跳过回收站统计"; return info; }

                long totalBytes = 0;
                long totalCount = 0;
                int okRoots = 0;
                int deniedRoots = 0;
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    DriveType dt;
                    try { dt = d.DriveType; } catch { continue; }
                    if (dt != DriveType.Fixed) continue;
                    string root = d.RootDirectory.FullName + "$Recycle.Bin\\" + sid;
                    long b = 0, c = 0;
                    int code = SumRecycleRoot(root, ref b, ref c);
                    if (code == 0) { okRoots++; totalBytes += b; totalCount += c; }
                    else if (code == 5) deniedRoots++;
                }

                if (okRoots == 0 && deniedRoots > 0)
                {
                    info.Error = "当前账户无法读取回收站元数据（权限不足，未执行任何清理）";
                    return info;
                }

                info.Ok = true;
                info.Bytes = totalBytes;
                info.Count = (int)Math.Min(int.MaxValue, totalCount);
            }
            catch (Exception ex)
            {
                info.Error = "读取回收站失败：" + ex.Message;
            }
            return info;
        }

        // 返回 0：成功（含该盘尚无回收目录）；5：权限拒绝；其它非零：读取失败（不纳入总量）。
        private static int SumRecycleRoot(string root, ref long bytes, ref long count)
        {
            NativeMethods.WIN32_FIND_DATA fd;
            IntPtr h = NativeMethods.FindFirstFile(System.IO.Path.Combine(root, "*"), out fd);
            if (h == new IntPtr(-1))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 2 || err == 3) return 0; // 该盘当前用户无回收项目
                return err == 5 ? 5 : 1;
            }
            try
            {
                do
                {
                    string name = fd.cFileName;
                    if (name == "." || name == "..") continue;
                    if (name.StartsWith("$I", StringComparison.Ordinal))
                    {
                        count++;
                    }
                    else if (name.StartsWith("$R", StringComparison.Ordinal))
                    {
                        if ((fd.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0)
                        {
                            // $R 目录内部保存的是被删文件夹原始文件名，递归统计所有普通文件（绝不跟随链接）。
                            if ((fd.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) == 0)
                                bytes += SumSubtreeBytes(System.IO.Path.Combine(root, name), 0);
                        }
                        else
                        {
                            bytes += ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                        }
                    }
                } while (NativeMethods.FindNextFile(h, out fd));
            }
            finally
            {
                NativeMethods.FindClose(h);
            }
            return 0;
        }

        private static long SumSubtreeBytes(string dir, int depth)
        {
            if (depth > 64) return 0;
            NativeMethods.WIN32_FIND_DATA fd;
            IntPtr h = NativeMethods.FindFirstFile(System.IO.Path.Combine(dir, "*"), out fd);
            if (h == new IntPtr(-1)) return 0;
            long sum = 0;
            try
            {
                do
                {
                    string name = fd.cFileName;
                    if (name == "." || name == "..") continue;
                    if ((fd.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) != 0) continue;
                    if ((fd.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0)
                        sum += SumSubtreeBytes(System.IO.Path.Combine(dir, name), depth + 1);
                    else
                        sum += ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                } while (NativeMethods.FindNextFile(h, out fd));
            }
            finally
            {
                NativeMethods.FindClose(h);
            }
            return sum;
        }

        public bool Empty(out long bytesBefore, out long countBefore, out string error)
        {
            bytesBefore = 0;
            countBefore = 0;
            error = null;
            RecycleBinInfo before = Query();
            if (!before.Ok)
            {
                error = before.Error;
                return false;
            }
            bytesBefore = before.Bytes;
            countBefore = before.Count;
            try
            {
                // 不带任何交互标志：进度、声音、二次系统弹窗都由轻净自己处理。
                int hr = NativeMethods.SHEmptyRecycleBin(IntPtr.Zero, null,
                    NativeMethods.SHERB_NOCONFIRMATION | NativeMethods.SHERB_NOPROGRESSUI | NativeMethods.SHERB_NOSOUND);
                if (hr < 0)
                {
                    error = "系统未能清空回收站（0x" + hr.ToString("X8") + "）";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "清空回收站失败：" + ex.Message;
                return false;
            }
        }
    }

    public class ScanEngine
    {
        public const int DefaultMaxFilesPerCategory = 50000;

        private readonly SafetyValidator _validator;
        private readonly IRecycleBinService _recycle;
        private readonly int _maxFilesPerCategory;

        public ScanEngine(SafetyValidator validator, IRecycleBinService recycle, int maxFilesPerCategory)
        {
            if (validator == null) throw new ArgumentNullException("validator");
            _validator = validator;
            _recycle = recycle ?? new WindowsRecycleBinService();
            _maxFilesPerCategory = maxFilesPerCategory > 0 ? maxFilesPerCategory : DefaultMaxFilesPerCategory;
        }

        public ScanReport ScanAll(IProgress<ScanProgress> progress, CancellationToken ct)
        {
            return Scan(CleanCategories.BuildDefinitions(), CleanCategories.ResolveTargets, progress, ct);
        }

        public ScanReport Scan(IList<CategoryDefinition> definitions, Func<CategoryDefinition, List<ScanTarget>> targetResolver,
            IProgress<ScanProgress> progress, CancellationToken ct)
        {
            if (definitions == null) throw new ArgumentNullException("definitions");
            if (targetResolver == null) throw new ArgumentNullException("targetResolver");

            ScanReport report = new ScanReport();
            report.ScannedAt = _validator.Now;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int total = definitions.Count;

            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                CategoryDefinition def = definitions[i];
                CategoryScanResult result = new CategoryScanResult();
                result.Definition = def;
                result.IsRecycleBin = def.IsRecycleBin;

                if (def.IsRecycleBin)
                {
                    ScanRecycleBin(result);
                }
                else
                {
                    List<ScanTarget> targets = targetResolver(def);
                    if (targets != null) result.Targets.AddRange(targets);
                    ScanTargets(result, i, total, targets ?? new List<ScanTarget>(), seen, progress, ct);
                }

                report.Categories.Add(result);
                Report(progress, new ScanProgress
                {
                    Kind = def.Kind,
                    CategoryName = def.Name,
                    FilesFound = result.TotalCount,
                    BytesFound = result.TotalBytes,
                    CurrentPath = "",
                    Fraction = total == 0 ? 1.0 : (double)(i + 1) / total,
                    Completed = result
                });
            }
            return report;
        }

        private void ScanRecycleBin(CategoryScanResult result)
        {
            ScanTarget t = new ScanTarget();
            t.Label = "回收站（当前用户，所有本地磁盘）";
            t.Root = "";
            t.Recursive = false;
            result.Targets.Add(t);
            RecycleBinInfo info = _recycle.Query();
            if (!info.Ok)
            {
                result.Error = info.Error ?? "无法读取回收站";
                return;
            }
            result.TotalBytes = info.Bytes;
            result.TotalCount = (int)Math.Min(int.MaxValue, info.Count);
        }

        private void ScanTargets(CategoryScanResult result, int catIndex, int catTotal, List<ScanTarget> targets,
            HashSet<string> seen, IProgress<ScanProgress> progress, CancellationToken ct)
        {
            bool limitReached = false;
            int foundInCat = 0;
            long bytesInCat = 0;

            for (int ti = 0; ti < targets.Count && !limitReached; ti++)
            {
                ct.ThrowIfCancellationRequested();
                ScanTarget target = targets[ti];
                string root = SafetyValidator.NormalizePath(target.Root);
                if (root == null) { AddSkip(result, SafetyValidator.PathFailureReason(target.Root)); continue; }
                string rootSafety = _validator.CheckScanRootSafety(root);
                if (rootSafety != null) { AddSkip(result, rootSafety); continue; }
                if (!Directory.Exists(root)) continue;

                FileAttributes rootAttrs;
                try { rootAttrs = File.GetAttributes(root); }
                catch { AddSkip(result, SkipReasons.NoPermission); continue; }
                if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
                {
                    AddSkip(result, SkipReasons.Reparse);
                    continue;
                }

                int filesInTarget = 0;
                long lastReportTicks = 0;
                int dirVisits = 0;
                const int maxDirVisitsPerTarget = 12000;
                // BFS 广度优先：优先扫完浅层目录，避免一头扎进某个包安装骨架深层目录树耗尽预算。
                // 同时携带枚举时已读到的 Attributes，弹出时不再额外调用 File.GetAttributes。
                Queue<KeyValuePair<string, FileAttributes>> queue = new Queue<KeyValuePair<string, FileAttributes>>();
                queue.Enqueue(new KeyValuePair<string, FileAttributes>(root, rootAttrs));

                while (queue.Count > 0 && !limitReached)
                {
                    if (dirVisits >= maxDirVisitsPerTarget)
                    {
                        result.Truncated = true;
                        AddSkip(result, SkipReasons.ScanLimit);
                        limitReached = true;
                        break;
                    }
                    dirVisits++;
                    ct.ThrowIfCancellationRequested();
                    KeyValuePair<string, FileAttributes> current = queue.Dequeue();
                    string dir = current.Key;

                    bool isRoot = string.Equals(dir, root, StringComparison.OrdinalIgnoreCase);
                    if (!isRoot)
                    {
                        string dirReason = _validator.CheckSubdirStructureUnderVerifiedParent(dir, root, current.Value);
                        if (dirReason != null) { AddSkip(result, dirReason); continue; }
                    }

                    // 单遍枚举当前这一个目录的条目到小型列表：大小、修改时间、属性复用目录列举缓冲（FindFirstFile 数据），
                    // 且 .git 标记直接在已取回的列表里查找，不再对上万目录逐个额外发 Win32 查询（被杀软过滤驱动放大）。
                    List<FileSystemInfo> entries = new List<FileSystemInfo>();
                    IEnumerator<FileSystemInfo> entryEnum = null;
                    try
                    {
                        entryEnum = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly).GetEnumerator();
                    }
                    catch (UnauthorizedAccessException) { AddSkip(result, SkipReasons.NoPermission); }
                    catch (DirectoryNotFoundException) { }
                    catch (PathTooLongException) { AddSkip(result, SkipReasons.PathTooLong); }
                    catch (IOException) { AddSkip(result, SkipReasons.Other); }
                    catch (Exception) { AddSkip(result, SkipReasons.Other); }

                    if (entryEnum == null) continue;
                    using (entryEnum)
                    {
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                if (!entryEnum.MoveNext()) break;
                                entries.Add(entryEnum.Current);
                            }
                            catch (UnauthorizedAccessException) { AddSkip(result, SkipReasons.NoPermission); break; }
                            catch (DirectoryNotFoundException) { break; }
                            catch (PathTooLongException) { AddSkip(result, SkipReasons.PathTooLong); break; }
                            catch (IOException) { AddSkip(result, SkipReasons.Other); break; }
                            catch (Exception) { AddSkip(result, SkipReasons.Other); break; }
                        }
                    }

                    bool hasDotGit = false;
                    for (int gi = 0; gi < entries.Count; gi++)
                    {
                        if (string.Equals(entries[gi].Name, ".git", StringComparison.OrdinalIgnoreCase)) { hasDotGit = true; break; }
                    }
                    if (hasDotGit)
                    {
                        // 与 CheckDirectory 一致：整棵 Git 仓库目录只记 1 次 GitRepo 跳过，绝不进入其内部。
                        AddSkip(result, SkipReasons.GitRepo);
                        continue;
                    }

                    for (int ei = 0; ei < entries.Count && !limitReached; ei++)
                    {
                        FileSystemInfo entry = entries[ei];
                        {
                            if (limitReached) break;
                            ct.ThrowIfCancellationRequested();

                            try
                            {
                                string f = entry.FullName;
                                string nameOnly = Path.GetFileName(f);
                                FileAttributes fa = entry.Attributes;

                                if ((fa & FileAttributes.Directory) != 0)
                                {
                                    if (!target.Recursive) continue;
                                    // ReparsePoint（符号链接/联接点）子目录直接计跳过、绝不入栈跟随。
                                    if ((fa & FileAttributes.ReparsePoint) != 0) { AddSkip(result, SkipReasons.Reparse); continue; }
                                    queue.Enqueue(new KeyValuePair<string, FileAttributes>(f, fa));
                                    continue;
                                }

                                // 单文件处理全部隔离在 try 内：一个特殊文件名（超长/特殊字符/瞬时消失）绝不中断整类扫描。
                                if (!CleanCategories.MatchesFileNameFilter(nameOnly, target.FileNameFilter)) continue;
                                if (!CleanCategories.WildcardMatch(nameOnly, target.Pattern)) continue;

                                string full = SafetyValidator.NormalizePath(f);
                                if (full == null) { AddSkip(result, SafetyValidator.PathFailureReason(f)); continue; }
                                if (seen.Contains(full)) { AddSkip(result, SkipReasons.Duplicate); continue; }

                                long len;
                                DateTime mtime;
                                try
                                {
                                    len = ((FileInfo)entry).Length;
                                    mtime = entry.LastWriteTimeUtc;
                                }
                                catch (FileNotFoundException) { continue; }
                                catch (DirectoryNotFoundException) { continue; }
                                catch (UnauthorizedAccessException) { AddSkip(result, SkipReasons.NoPermission); continue; }
                                catch (PathTooLongException) { AddSkip(result, SkipReasons.PathTooLong); continue; }
                                catch (IOException) { AddSkip(result, SkipReasons.Other); continue; }
                                catch (Exception) { AddSkip(result, SkipReasons.Other); continue; }

                                string reason = _validator.CheckFileUnderVerifiedParent(full, root, true, mtime, fa);
                                if (reason != null) { AddSkip(result, reason); continue; }

                                if (result.Files.Count >= _maxFilesPerCategory)
                                {
                                    result.Truncated = true;
                                    AddSkip(result, SkipReasons.ScanLimit);
                                    limitReached = true;
                                    break;
                                }
                                seen.Add(full);

                                FileCandidate c = new FileCandidate();
                                c.Path = full;
                                c.Length = len;
                                c.LastWriteUtc = mtime;
                                result.Files.Add(c);
                                foundInCat++;
                                filesInTarget++;
                                bytesInCat += len;
                                result.TotalCount = foundInCat;
                                result.TotalBytes = bytesInCat;

                                long nowTicks = DateTime.UtcNow.Ticks;
                                if (nowTicks - lastReportTicks > 700000L || (filesInTarget % 64) == 0)
                                {
                                    lastReportTicks = nowTicks;
                                    double within = Math.Min(0.92, filesInTarget / (filesInTarget + 260.0));
                                    double targetPart = (ti + within) / Math.Max(1, targets.Count);
                                    Report(progress, new ScanProgress
                                    {
                                        Kind = result.Definition.Kind,
                                        CategoryName = result.Definition.Name,
                                        FilesFound = foundInCat,
                                        BytesFound = bytesInCat,
                                        CurrentPath = full,
                                        Fraction = Math.Min(0.999, (catIndex + Math.Min(1.0, targetPart)) / Math.Max(1, catTotal))
                                    });
                                }
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception) { AddSkip(result, SkipReasons.Other); }
                        }
                    }
                }
            }
        }

        private static void AddSkip(CategoryScanResult result, string reason)
        {
            int cur;
            result.SkippedReasons.TryGetValue(reason, out cur);
            result.SkippedReasons[reason] = cur + 1;
        }

        private static void Report(IProgress<ScanProgress> progress, ScanProgress p)
        {
            if (progress != null) progress.Report(p);
        }
    }
}