using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace QingJing.Core
{
    /// <summary>隔离区索引条目（磁盘索引只记录纯文件名，不记录隔离区内部完整路径，防止索引被篡改后任意读写）。</summary>
    public sealed class QuarantineItemInfo
    {
        public string Id { get; set; }
        public string BatchId { get; set; }
        public DateTime StoredUtc { get; set; }
        public long Size { get; set; }
        public string OriginalPath { get; set; }
        public string FileName { get; set; }
        /// <summary>源文件原始修改时间（UTC），还原时写回；旧版索引缺省为隔离时间。</summary>
        public DateTime OriginalLastWriteUtc { get; set; }
        /// <summary>内容 FNV-1a 64 位摘要（十六进制）；跨盘复制与还原时核对，长度一致但内容损坏也能发现。</summary>
        public string ContentHash { get; set; }

        public DateTime StoredLocal { get { return StoredUtc.ToLocalTime(); } }
        public int AgeDays(DateTime nowUtc) { return Math.Max(0, (int)((nowUtc - StoredUtc).TotalDays)); }
    }

    public sealed class QuarantineSummary
    {
        public int ItemCount { get; set; }
        public long TotalBytes { get; set; }
        public int RetentionDays { get; set; }
        public List<QuarantineItemInfo> Items { get; set; }
        public QuarantineSummary() { Items = new List<QuarantineItemInfo>(); }
    }

    public sealed class QuarantineRestoreResult
    {
        public int RequestedCount { get; set; }
        public int RestoredCount { get; set; }
        public long RestoredBytes { get; set; }
        public int ConflictCount { get; set; }
        public int FailedCount { get; set; }
        public string Note { get; set; }

        public string ToSummaryText()
        {
            string s = "已还原 " + RestoredCount + " 个文件";
            if (ConflictCount > 0) s += "，" + ConflictCount + " 个因原位置已有同名文件而保留在隔离区（未覆盖）";
            if (FailedCount > 0) s += "，" + FailedCount + " 个未能还原（已保留在隔离区）";
            return s;
        }
    }

    public sealed class QuarantinePurgeResult
    {
        public int RemovedCount { get; set; }
        public long FreedBytes { get; set; }
    }

    /// <summary>一次清理移入隔离区前的槽位预留信息。</summary>
    public sealed class QuarantineReservation
    {
        public string Id { get; internal set; }
        public string BatchId { get; internal set; }
        public string FileName { get; internal set; }
        public string QuarantinePath { get; internal set; }
        public string PartialPath { get; internal set; }
        public string OriginalPath { get; internal set; }
        public long Size { get; internal set; }
        public bool CrossVolume { get; internal set; }
    }

    /// <summary>
    /// 可恢复清理隔离区：
    /// 1) 文件存放在 RootDirectory\items\ 下的随机 .qdata 文件中，索引使用预写日志（WAL，先记索引再落位），崩溃也不会产生“文件丢了却查不到记录”的状态；
    /// 2) 移入失败绝不删除用户原文件（CleanEngine 保证开启隔离区时绝不回退永久删除）；
    /// 3) 还原时原位置已存在同名文件或目录一律跳过，绝不覆盖；父目录重建时逐级拒绝 junction / 重解析点；
    /// 4) 过期/超容量/手动清空只删除 items 目录内经过严格校验的非重解析普通文件，绝不触碰任何原始路径。
    /// </summary>
    public sealed class QuarantineService
    {
        public const int DefaultRetentionDays = 7;
        public const long DefaultMaxTotalBytes = 2L * 1024 * 1024 * 1024;      // 2 GB
        public const long DefaultMaxSingleCopyBytes = 512L * 1024 * 1024;       // 跨盘复制单文件上限 512 MB（同盘重命名不受此限）
        public const long FreeSpaceMarginBytes = 64L * 1024 * 1024;

        private readonly object _gate = new object();
        private readonly Action<string> _audit;
        private readonly Mutex _processMutex;
        private List<QuarantineItemInfo> _cache;
        private long _cacheBytes;
        // 已预留但尚未落位/登记的槽位：同样计入容量闭锁，避免并发或连续预留时超出总容量上限。
        private readonly HashSet<string> _pendingReservationIds = new HashSet<string>(StringComparer.Ordinal);
        private long _pendingReservedBytes;

        public string RootDirectory { get; private set; }
        public string ItemsDirectory { get; private set; }
        public string IndexPath { get; private set; }
        public int RetentionDays { get; set; }
        public long MaxTotalBytes { get; set; }
        public long MaxSingleCopyBytes { get; set; }

        public QuarantineService(string rootDirectory, Action<string> auditLog)
        {
            string norm = SafetyValidator.NormalizePath(rootDirectory);
            if (norm == null || SafetyValidator.IsDriveRoot(norm)) throw new ArgumentException("隔离区目录无效", "rootDirectory");
            RootDirectory = norm;
            ItemsDirectory = SafetyValidator.NormalizePath(Path.Combine(norm, "items"));
            IndexPath = SafetyValidator.NormalizePath(Path.Combine(norm, "quarantine.index"));
            _audit = auditLog;
            RetentionDays = DefaultRetentionDays;
            MaxTotalBytes = DefaultMaxTotalBytes;
            MaxSingleCopyBytes = DefaultMaxSingleCopyBytes;
            // 跨进程互斥体：多开一个实例时也串行化索引读写，避免两个实例各自缓存重写索引互相挤掉条目。
            string mutexName = "Local\\QingJing.Quarantine." + StableName(norm);
            Mutex mx = null;
            try { mx = new Mutex(false, mutexName); } catch { mx = null; }
            _processMutex = mx;
        }

        private static string StableName(string path)
        {
            System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create();
            byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes(path));
            StringBuilder sb = new StringBuilder(32);
            foreach (byte b in h) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private bool AcquireProcessLock()
        {
            if (_processMutex == null) return true;
            try { return _processMutex.WaitOne(5000); }
            catch (AbandonedMutexException) { return true; }
            catch { return true; }
        }

        private void ReleaseProcessLock()
        {
            if (_processMutex == null) return;
            try { _processMutex.ReleaseMutex(); } catch { }
        }

        /// <summary>
        /// 进入跨进程临界区：获取命名互斥体，并从磁盘重新加载索引缓存，保证本实例不会用过期缓存覆盖其他实例/进程刚写入的条目。
        /// 与 lock(_gate) 配合使用（同进程线程互斥 + 跨进程互斥）。
        /// </summary>
        private sealed class ProcessGate : IDisposable
        {
            private readonly QuarantineService _owner;
            private readonly bool _held;
            public ProcessGate(QuarantineService owner)
            {
                _owner = owner;
                _held = owner.AcquireProcessLock();
                owner._cache = null;
                owner._cacheBytes = 0;
            }
            public void Dispose()
            {
                if (_held) _owner.ReleaseProcessLock();
            }
        }

        private IDisposable EnterProcessGate()
        {
            return new ProcessGate(this);
        }

        /// <summary>FNV-1a 64 位摘要（十六进制）。用于跨盘复制与还原的内容完整性核对。</summary>
        public static string ComputeHash(string filePath)
        {
            const ulong Offset = 14695981039346656037UL;
            const ulong Prime = 1099511628211UL;
            ulong hash = Offset;
            byte[] buf = new byte[65536];
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            {
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        hash ^= buf[i];
                        hash *= Prime;
                    }
                }
            }
            return hash.ToString("x16");
        }

        public QuarantineService(string rootDirectory) : this(rootDirectory, null) { }

        private void LogAudit(string line)
        {
            if (_audit == null) return;
            try { _audit(line); } catch { }
        }

        private static string SafeField(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
        }

        private static bool IsHex32(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 32) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!ok) return false;
            }
            return true;
        }

        private bool IsValidOriginalPath(string raw, out string norm)
        {
            norm = SafetyValidator.NormalizePath(raw);
            if (norm == null) return false;
            if (SafetyValidator.IsDriveRoot(norm)) return false;
            if (raw.IndexOf('\t') >= 0 || raw.IndexOf('\r') >= 0 || raw.IndexOf('\n') >= 0) return false;
            if (SafetyValidator.IsSameOrUnder(norm, RootDirectory)) return false;
            // 防篡改附加保护：绝不把还原请求指向系统目录或程序安装目录。
            // 例外：扫描类别明确允许的 5 个 Windows 垃圾子目录（系统临时 / CBS / DISM / WindowsUpdate 日志 / 更新下载缓存）
            // 本身就是合法清理候选，允许以隔离方式移入与还原；System32、WinSxS 等其余 Windows 目录仍一律拒绝。
            string win = SafetyValidator.NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            string pf1 = SafetyValidator.NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            string pf2 = SafetyValidator.NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            if (!string.IsNullOrEmpty(win) && SafetyValidator.IsSameOrUnder(norm, win))
            {
                if (!IsAllowedWindowsScanSubdir(norm, win)) return false;
            }
            if (!string.IsNullOrEmpty(pf1) && SafetyValidator.IsSameOrUnder(norm, pf1)) return false;
            if (!string.IsNullOrEmpty(pf2) && SafetyValidator.IsSameOrUnder(norm, pf2)) return false;
            return true;
        }

        /// <summary>Windows 目录下唯一允许进入隔离区的 5 个扫描根（与 CleanCategories.ResolveTargets 一一对应）。</summary>
        private static bool IsAllowedWindowsScanSubdir(string norm, string win)
        {
            string[] allowed = new string[]
            {
                Path.Combine(win, "Temp"),
                Path.Combine(win, "Logs", "CBS"),
                Path.Combine(win, "Logs", "DISM"),
                Path.Combine(win, "Logs", "WindowsUpdate"),
                Path.Combine(win, "SoftwareDistribution", "Download")
            };
            foreach (string dir in allowed)
            {
                string n = SafetyValidator.NormalizePath(dir);
                if (n != null && SafetyValidator.IsStrictlyUnder(norm, n)) return true;
            }
            return false;
        }

        private bool IsValidItemFileName(string id, string fileName)
        {
            if (!IsHex32(id)) return false;
            if (string.IsNullOrEmpty(fileName)) return false;
            if (!string.Equals(fileName, id + ".qdata", StringComparison.Ordinal)) return false;
            if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
            return true;
        }

        private string ResolveQuarantineFile(QuarantineItemInfo item)
        {
            if (item == null || !IsValidItemFileName(item.Id, item.FileName)) return null;
            string full = SafetyValidator.NormalizePath(Path.Combine(ItemsDirectory, item.FileName));
            if (full == null || !SafetyValidator.IsStrictlyUnder(full, ItemsDirectory)) return null;
            return full;
        }

        /// <summary>逐级校验目录链：从目标目录一直上溯到盘根，所有已存在的祖先（盘根除外）都不能是重解析点/junction；缺失目录逐层新建并复核。</summary>
        private static bool EnsureDirectoryChainNoReparse(string dirPath, out string error)
        {
            error = null;
            string norm = SafetyValidator.NormalizePath(dirPath);
            if (norm == null) { error = SkipReasons.InvalidPath; return false; }
            Stack<string> missing = new Stack<string>();
            string cur = norm;
            int guard = 0;
            while (!string.IsNullOrEmpty(cur) && guard++ < 64)
            {
                bool exists;
                try { exists = Directory.Exists(cur); }
                catch (Exception ex) { error = ex.Message; return false; }

                if (exists)
                {
                    if (!SafetyValidator.IsDriveRoot(cur))
                    {
                        FileAttributes a;
                        try { a = File.GetAttributes(cur); }
                        catch (Exception ex) { error = ex.Message; return false; }
                        if ((a & FileAttributes.ReparsePoint) != 0) { error = SkipReasons.Reparse; return false; }
                    }
                }
                else
                {
                    if (File.Exists(cur)) { error = SkipReasons.Other; return false; }
                    missing.Push(cur);
                }
                string parent = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase)) break;
                cur = parent;
            }
            while (missing.Count > 0)
            {
                string next = missing.Pop();
                try
                {
                    Directory.CreateDirectory(next);
                    FileAttributes a = File.GetAttributes(next);
                    if ((a & FileAttributes.ReparsePoint) != 0 || (a & FileAttributes.Directory) == 0)
                    { error = SkipReasons.Reparse; return false; }
                }
                catch (Exception ex) { error = ex.Message; return false; }
            }
            return true;
        }

        private void EnsureCacheLoadedLocked()
        {
            if (_cache != null) return;
            _cache = new List<QuarantineItemInfo>();
            _cacheBytes = 0;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (QuarantineItemInfo it in ReadIndexFileRaw())
            {
                string qfull = ResolveQuarantineFile(it);
                if (qfull == null) continue;
                if (seen.Contains(it.Id)) continue;
                seen.Add(it.Id);
                long actual = ReadActualLength(qfull);
                if (actual >= 0) it.Size = actual; // 以磁盘实体长度为准，避免索引声明值被篡改后撑爆容量闭锁
                _cache.Add(it);
                _cacheBytes += Math.Max(0, it.Size);
            }
        }

        /// <summary>读取实体文件长度；权限/I/O 不确定时返回 -1（调用方保留条目，不据此剔除）。</summary>
        private static long ReadActualLength(string qfull)
        {
            try { return new FileInfo(qfull).Length; }
            catch (UnauthorizedAccessException) { return -1; }
            catch (IOException) { return -1; }
            catch { return -1; }
        }

        private List<QuarantineItemInfo> ReadIndexFileRaw()
        {
            List<QuarantineItemInfo> list = new List<QuarantineItemInfo>();
            try
            {
                string old = IndexPath + ".old";
                // 崩溃恢复：索引缺失但 .old 还在（替换中途崩溃）→ 用 .old 恢复；两者都在 → 新索引已就位，清理 .old。
                try
                {
                    if (!File.Exists(IndexPath) && File.Exists(old)) File.Move(old, IndexPath);
                    else if (File.Exists(IndexPath) && File.Exists(old)) File.Delete(old);
                }
                catch { }
                if (!File.Exists(IndexPath)) return list;
                string[] lines = File.ReadAllLines(IndexPath, Encoding.UTF8);
                foreach (string line in lines)
                {
                    if (string.IsNullOrEmpty(line)) continue;
                    string[] p = line.Split(new string[] { "\t" }, 8, StringSplitOptions.None);
                    if (p.Length < 6) continue;
                    string id = p[0], batchId = p[1], rel = p[4], origRaw = p[5];
                    if (!IsHex32(id) || !IsValidItemFileName(id, rel)) continue;
                    long ticks, size;
                    if (!long.TryParse(p[2], out ticks) || ticks < 0 || ticks > DateTime.MaxValue.Ticks) continue;
                    if (!long.TryParse(p[3], out size) || size < 0) continue;
                    string origNorm;
                    if (!IsValidOriginalPath(origRaw, out origNorm)) continue;
                    DateTime storedUtc;
                    try { storedUtc = new DateTime(ticks, DateTimeKind.Utc); }
                    catch { continue; }
                    DateTime origMtime = storedUtc;
                    string hash = "";
                    if (p.Length >= 8)
                    {
                        long mt;
                        if (long.TryParse(p[6], out mt) && mt >= 0 && mt <= DateTime.MaxValue.Ticks)
                        {
                            try { origMtime = new DateTime(mt, DateTimeKind.Utc); } catch { origMtime = storedUtc; }
                        }
                        hash = p[7] ?? "";
                    }
                    list.Add(new QuarantineItemInfo
                    {
                        Id = id,
                        BatchId = batchId ?? "",
                        StoredUtc = storedUtc,
                        Size = size,
                        OriginalPath = origNorm,
                        FileName = rel,
                        OriginalLastWriteUtc = origMtime,
                        ContentHash = hash
                    });
                }
            }
            catch { }
            return list;
        }

        private static string FormatLine(QuarantineItemInfo it)
        {
            DateTime mt = it.OriginalLastWriteUtc == default(DateTime) ? it.StoredUtc : it.OriginalLastWriteUtc;
            return string.Join("\t", new string[]
            {
                it.Id, SafeField(it.BatchId), it.StoredUtc.Ticks.ToString(), it.Size.ToString(),
                it.FileName, it.OriginalPath, mt.Ticks.ToString(), SafeField(it.ContentHash)
            });
        }

        private void AppendIndexLineLocked(QuarantineItemInfo it)
        {
            string err;
            if (!EnsureDirectoryChainNoReparse(RootDirectory, out err))
                throw new IOException("隔离区目录不可写：" + err);
            using (FileStream fs = new FileStream(IndexPath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096))
            using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                sw.WriteLine(FormatLine(it));
                sw.Flush();
                fs.Flush(true);
            }
        }

        /// <summary>
        /// 原子重写索引：先写 .tmp 并刷盘，再用 File.Replace 原子替换；文件系统不支持 Replace（exFAT）时改用
        /// 「旧索引改名 .old → 新文件改名就位 → 删除 .old」的可恢复序列，绝不直接 Copy 覆盖正在使用的索引。
        /// 启动读取时若发现 index 缺失而 .old 存在，会先从 .old 恢复。
        /// </summary>
        private void RewriteIndexLocked(List<QuarantineItemInfo> keep)
        {
            string tmp = IndexPath + ".tmp-" + Guid.NewGuid().ToString("N");
            string old = IndexPath + ".old";
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192))
                using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    foreach (QuarantineItemInfo it in keep) sw.WriteLine(FormatLine(it));
                    sw.Flush();
                    fs.Flush(true);
                }
                if (File.Exists(IndexPath))
                {
                    bool replaced = false;
                    for (int attempt = 0; attempt < 3 && !replaced; attempt++)
                    {
                        try { File.Replace(tmp, IndexPath, null); replaced = true; }
                        catch (FileNotFoundException) { break; }
                        catch (PlatformNotSupportedException) { break; }
                        catch (IOException) { if (attempt < 2) Thread.Sleep(60); }
                    }
                    if (!replaced)
                    {
                        // 可恢复替换：先把旧索引挪到 .old，再让新索引就位；任一步崩溃，下次读取都能恢复出完整索引。
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(IndexPath, old);
                        File.Move(tmp, IndexPath);
                        try { File.Delete(old); } catch { }
                    }
                }
                else
                {
                    File.Move(tmp, IndexPath);
                }
                _cache = new List<QuarantineItemInfo>(keep);
                long sum = 0;
                foreach (QuarantineItemInfo it in keep) sum += Math.Max(0, it.Size);
                _cacheBytes = sum;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        /// <summary>预检并预留一个隔离区槽位（尚未移动任何文件、未写索引）。失败返回 null 并给出跳过原因。</summary>
        public QuarantineReservation Reserve(string batchId, string originalPath, long size, out string reason)
        {
            reason = null;
            lock (_gate)
            using (EnterProcessGate())
            {
                string origNorm, checkNorm;
                if (!IsValidOriginalPath(originalPath, out origNorm)) { reason = SkipReasons.OutsideScope; return null; }
                origNorm = SafetyValidator.NormalizePath(originalPath);
                checkNorm = origNorm;
                if (size < 0) { reason = SkipReasons.Other; return null; }

                string err;
                if (!EnsureDirectoryChainNoReparse(ItemsDirectory, out err)) { reason = SkipReasons.QuarantineFailed; return null; }

                string srcRoot = Path.GetPathRoot(checkNorm);
                string dstRoot = Path.GetPathRoot(ItemsDirectory);
                bool cross = !string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase);
                if (cross)
                {
                    if (size > MaxSingleCopyBytes) { reason = SkipReasons.QuarantineTooLarge; return null; }
                    try
                    {
                        DriveInfo di = new DriveInfo(dstRoot);
                        if (di.AvailableFreeSpace < size + FreeSpaceMarginBytes) { reason = SkipReasons.QuarantineTooLarge; return null; }
                    }
                    catch { reason = SkipReasons.QuarantineFailed; return null; }
                }

                EnsureCacheLoadedLocked();
                // 清理索引里已不存在的幽灵记录（例如外部手动清理过 items），让容量估算真实准确
                PruneGhostEntriesLocked();

                if (MaxTotalBytes > 0 && _cacheBytes + _pendingReservedBytes + size > MaxTotalBytes)
                {
                    reason = SkipReasons.QuarantineTooLarge;
                    return null;
                }

                string id = Guid.NewGuid().ToString("N");
                string fileName = id + ".qdata";
                string qpath = SafetyValidator.NormalizePath(Path.Combine(ItemsDirectory, fileName));
                _pendingReservationIds.Add(id);
                _pendingReservedBytes += Math.Max(0, size);
                return new QuarantineReservation
                {
                    Id = id,
                    BatchId = string.IsNullOrEmpty(batchId) ? "unknown" : batchId,
                    FileName = fileName,
                    QuarantinePath = qpath,
                    PartialPath = qpath + ".partial",
                    OriginalPath = checkNorm,
                    Size = size,
                    CrossVolume = cross
                };
            }
        }

        /// <summary>预写日志：在文件落位前先写入索引并刷盘，崩溃后重启也能凭索引找回已落位的隔离副本。</summary>
        public bool RegisterIndexEntry(QuarantineReservation r, DateTime storedUtc, out string error)
        {
            return RegisterIndexEntry(r, storedUtc, default(DateTime), "", out error);
        }

        /// <summary>带原始修改时间与内容摘要的预写日志登记（旧调用方缺省值保持兼容）。</summary>
        public bool RegisterIndexEntry(QuarantineReservation r, DateTime storedUtc, DateTime originalLastWriteUtc, string contentHash, out string error)
        {
            error = null;
            lock (_gate)
            using (EnterProcessGate())
            {
                try
                {
                    QuarantineItemInfo item = new QuarantineItemInfo
                    {
                        Id = r.Id,
                        BatchId = r.BatchId,
                        StoredUtc = storedUtc.ToUniversalTime(),
                        Size = r.Size,
                        OriginalPath = r.OriginalPath,
                        FileName = r.FileName,
                        OriginalLastWriteUtc = originalLastWriteUtc == default(DateTime) ? storedUtc.ToUniversalTime() : originalLastWriteUtc.ToUniversalTime(),
                        ContentHash = contentHash ?? ""
                    };
                    string qfull = ResolveQuarantineFile(item);
                    if (qfull == null || !string.Equals(qfull, r.QuarantinePath, StringComparison.OrdinalIgnoreCase))
                    { error = SkipReasons.OutsideScope; return false; }
                    AppendIndexLineLocked(item);
                    EnsureCacheLoadedLocked();
                    _cache.Add(item);
                    _cacheBytes += Math.Max(0, item.Size);
                    if (_pendingReservationIds.Remove(r.Id)) _pendingReservedBytes = Math.Max(0, _pendingReservedBytes - Math.Max(0, r.Size));
                    return true;
                }
                catch (Exception ex) { error = ex.Message; return false; }
            }
        }

        /// <summary>移动未成功（原文件仍在原处）时撤销索引条目并清理 .partial 临时文件；绝不触碰 origPath。</summary>
        public void AbortUnplaced(QuarantineReservation r)
        {
            if (r == null) return;
            lock (_gate)
            using (EnterProcessGate())
            {
                if (_pendingReservationIds.Remove(r.Id))
                    _pendingReservedBytes = Math.Max(0, _pendingReservedBytes - Math.Max(0, r.Size));
                try { if (!string.IsNullOrEmpty(r.PartialPath) && IsStrictlyInsideItems(r.PartialPath) && File.Exists(r.PartialPath)) File.Delete(r.PartialPath); } catch { }
                // 只有目标 .qdata 尚不存在时才移除索引行；若已存在说明已落位，保留索引可还原。
                try { if (File.Exists(r.QuarantinePath)) return; } catch { }
                RemoveEntriesFromIndexLocked(delegate(QuarantineItemInfo it) { return it.Id != r.Id; });
            }
        }

        private bool IsStrictlyInsideItems(string path)
        {
            string n = SafetyValidator.NormalizePath(path);
            return n != null && SafetyValidator.IsStrictlyUnder(n, ItemsDirectory);
        }

        /// <summary>判断文件是否存在：0=确定不存在，1=存在，2=无法判断（权限/I/O 异常）。绝不把“无法访问”当作“不存在”。</summary>
        private static int FilePresence(string path)
        {
            try
            {
                FileAttributes a = File.GetAttributes(path);
                return (a & FileAttributes.Directory) != 0 ? 0 : 1;
            }
            catch (FileNotFoundException) { return 0; }
            catch (DirectoryNotFoundException) { return 0; }
            catch (UnauthorizedAccessException) { return 2; }
            catch (IOException) { return 2; }
            catch { return 2; }
        }

        private void PruneGhostEntriesLocked()
        {
            bool changed = false;
            List<QuarantineItemInfo> live = new List<QuarantineItemInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (QuarantineItemInfo it in _cache)
            {
                string qfull = ResolveQuarantineFile(it);
                if (qfull == null || seen.Contains(it.Id)) { changed = true; continue; }
                int pres = FilePresence(qfull);
                // 只有系统明确返回“文件不存在”时才剔除索引；权限/I/O 不确定时保留条目，避免把可还原副本变成无索引孤儿。
                if (pres == 0) { changed = true; continue; }
                if (pres == 1)
                {
                    long actual = ReadActualLength(qfull);
                    if (actual >= 0 && actual != it.Size) { it.Size = actual; changed = true; }
                }
                seen.Add(it.Id);
                live.Add(it);
            }
            if (changed)
            {
                try { RewriteIndexLocked(live); }
                catch
                {
                    _cache = live;
                    long sum = 0; foreach (QuarantineItemInfo it in live) sum += Math.Max(0, it.Size);
                    _cacheBytes = sum;
                }
            }
        }

        private void RemoveEntriesFromIndexLocked(Predicate<QuarantineItemInfo> keepPredicate)
        {
            EnsureCacheLoadedLocked();
            List<QuarantineItemInfo> keep = new List<QuarantineItemInfo>();
            foreach (QuarantineItemInfo it in _cache)
                if (keepPredicate(it)) keep.Add(it);
            try { RewriteIndexLocked(keep); }
            catch
            {
                // 索引重写失败时以内存列表保持一致；重启后按索引中的实际 .qdata 存在性校准。
                _cache = keep;
                long sum = 0; foreach (QuarantineItemInfo it in keep) sum += it.Size;
                _cacheBytes = sum;
            }
        }

        private bool DeleteQuarantineCopyOnly(QuarantineItemInfo it)
        {
            string qfull = ResolveQuarantineFile(it);
            if (qfull == null) return true; // 非法路径绝不删除，视为已处理
            try
            {
                int pres = FilePresence(qfull);
                if (pres == 0) return true;   // 确定不存在：无需删除
                if (pres == 2) return false;  // 无法判断：保留索引，等待下次重试
                FileAttributes a = File.GetAttributes(qfull);
                if ((a & FileAttributes.Directory) != 0 || (a & FileAttributes.ReparsePoint) != 0) return false;
                File.Delete(qfull);
                return FilePresence(qfull) == 0;
            }
            catch { return false; }
        }

        /// <summary>读取隔离区摘要（顺带清理幽灵索引与超过 24 小时的 .partial 残片，不触碰任何 .qdata 有效文件）。</summary>
        public QuarantineSummary GetSummary()
        {
            lock (_gate)
            using (EnterProcessGate())
            {
                EnsureCacheLoadedLocked();
                PruneGhostEntriesLocked();
                CleanupOldPartialsLocked();
                QuarantineSummary s = new QuarantineSummary();
                s.RetentionDays = RetentionDays;
                s.Items = new List<QuarantineItemInfo>(_cache);
                s.Items.Sort(delegate(QuarantineItemInfo a, QuarantineItemInfo b) { return b.StoredUtc.CompareTo(a.StoredUtc); });
                foreach (QuarantineItemInfo it in s.Items) { s.ItemCount++; s.TotalBytes += it.Size; }
                return s;
            }
        }

        private void CleanupOldPartialsLocked()
        {
            try
            {
                if (!Directory.Exists(ItemsDirectory)) return;
                DateTime cutoff = DateTime.UtcNow.AddHours(-24);
                foreach (string p in Directory.GetFiles(ItemsDirectory, "*.qdata.partial", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        if (!IsStrictlyInsideItems(p)) continue;
                        FileAttributes a = File.GetAttributes(p);
                        if ((a & FileAttributes.ReparsePoint) != 0 || (a & FileAttributes.Directory) != 0) continue;
                        if (File.GetLastWriteTimeUtc(p) < cutoff) File.Delete(p);
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>把已落位的隔离文件安全还原到原始位置。原位置已有同名文件/目录时跳过并保留在隔离区。</summary>
        public QuarantineRestoreResult Restore(string filterId, string filterBatchId)
        {
            QuarantineRestoreResult res = new QuarantineRestoreResult();
            lock (_gate)
            using (EnterProcessGate())
            {
                EnsureCacheLoadedLocked();
                PruneGhostEntriesLocked();
                List<QuarantineItemInfo> targets = new List<QuarantineItemInfo>();
                foreach (QuarantineItemInfo it in _cache)
                {
                    if (filterId != null && !string.Equals(it.Id, filterId, StringComparison.Ordinal)) continue;
                    if (filterBatchId != null && !string.Equals(it.BatchId, filterBatchId, StringComparison.OrdinalIgnoreCase)) continue;
                    targets.Add(it);
                }
                // 先还原最新的，避免同一路径多次清理时把旧的覆盖到新的位置逻辑搞混（同样绝不覆盖）
                targets.Sort(delegate(QuarantineItemInfo a, QuarantineItemInfo b) { return b.StoredUtc.CompareTo(a.StoredUtc); });
                res.RequestedCount = targets.Count;
                HashSet<string> doneIds = new HashSet<string>(StringComparer.Ordinal);

                foreach (QuarantineItemInfo it in targets)
                {
                    string qfull = ResolveQuarantineFile(it);
                    string origNorm;
                    if (qfull == null || !IsValidOriginalPath(it.OriginalPath, out origNorm))
                    {
                        res.FailedCount++;
                        continue;
                    }
                    try
                    {
                        int qPres = FilePresence(qfull);
                        if (qPres == 0) { doneIds.Add(it.Id); continue; } // 确定不存在：剔除幽灵条目
                        if (qPres == 2) { res.FailedCount++; continue; }  // 权限/I/O 不确定：保留条目与索引，不当作已处理
                        FileAttributes qa = File.GetAttributes(qfull);
                        if ((qa & FileAttributes.Directory) != 0 || (qa & FileAttributes.ReparsePoint) != 0) { res.FailedCount++; continue; }

                        // 原位置已存在（文件或目录）：绝不覆盖、绝不删除对方！
                        if (File.Exists(origNorm) || Directory.Exists(origNorm))
                        {
                            res.ConflictCount++;
                            continue;
                        }

                        string origDir = Path.GetDirectoryName(origNorm);
                        string err;
                        if (string.IsNullOrEmpty(origDir) || !EnsureDirectoryChainNoReparse(origDir, out err))
                        {
                            res.FailedCount++;
                            continue;
                        }

                        long qLen = new FileInfo(qfull).Length;
                        // 还原后的修改时间：优先写回源文件原始时间（旧版索引无该字段时退化为隔离时间）。
                        DateTime restoreMtime = it.OriginalLastWriteUtc == default(DateTime) ? it.StoredUtc : it.OriginalLastWriteUtc;
                        // 有摘要记录时先核对副本内容完整性，损坏的副本不还原（保留在隔离区供排查）。
                        bool hasHash = !string.IsNullOrEmpty(it.ContentHash);
                        if (hasHash)
                        {
                            string actualHash;
                            try { actualHash = ComputeHash(qfull); }
                            catch { res.FailedCount++; continue; }
                            if (!string.Equals(actualHash, it.ContentHash, StringComparison.OrdinalIgnoreCase)) { res.FailedCount++; continue; }
                        }
                        string qRoot = Path.GetPathRoot(qfull);
                        string oRoot = Path.GetPathRoot(origNorm);

                        if (string.Equals(qRoot, oRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            // File.Move 目标已存在会抛异常，绝不覆盖
                            File.Move(qfull, origNorm);
                            try { File.SetLastWriteTimeUtc(origNorm, restoreMtime); } catch { }
                        }
                        else
                        {
                            bool createdNew = false;
                            try
                            {
                                using (FileStream src = new FileStream(qfull, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
                                using (FileStream dst = new FileStream(origNorm, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                                {
                                    createdNew = true;
                                    src.CopyTo(dst);
                                    dst.Flush(true);
                                }
                                if (new FileInfo(origNorm).Length != qLen)
                                    throw new IOException("还原副本长度不一致");
                                if (hasHash && !string.Equals(ComputeHash(origNorm), it.ContentHash, StringComparison.OrdinalIgnoreCase))
                                    throw new IOException("还原副本内容校验不一致");
                                try { File.SetLastWriteTimeUtc(origNorm, restoreMtime); } catch { }
                                File.Delete(qfull);
                            }
                            catch
                            {
                                if (createdNew) { try { if (File.Exists(origNorm)) File.Delete(origNorm); } catch { } }
                                throw;
                            }
                        }
                        doneIds.Add(it.Id);
                        res.RestoredCount++;
                        res.RestoredBytes += qLen;
                    }
                    catch
                    {
                        res.FailedCount++;
                    }
                }

                RemoveEntriesFromIndexLocked(delegate(QuarantineItemInfo it) { return !doneIds.Contains(it.Id); });
                if (res.RestoredCount > 0 || res.ConflictCount > 0 || res.FailedCount > 0)
                    LogAudit("RESTORE\t" + (filterBatchId ?? filterId ?? "all") + "\t" + res.RestoredCount + "\t" + res.RestoredBytes +
                        "\tconflict=" + res.ConflictCount + "\tfailed=" + res.FailedCount);
            }
            return res;
        }

        public QuarantineRestoreResult RestoreAll() { return Restore(null, null); }
        public QuarantineRestoreResult RestoreById(string id) { return Restore(id, null); }
        public QuarantineRestoreResult RestoreBatch(string batchId) { return Restore(null, batchId); }

        /// <summary>清理超过保留天数或超出总容量上限的旧隔离副本（只动 items 目录内的 .qdata）。</summary>
        public QuarantinePurgeResult PruneExpired(DateTime nowUtc)
        {
            QuarantinePurgeResult res = new QuarantinePurgeResult();
            lock (_gate)
            using (EnterProcessGate())
            {
                EnsureCacheLoadedLocked();
                PruneGhostEntriesLocked();
                DateTime cutoff = nowUtc.ToUniversalTime().AddDays(-Math.Max(0, RetentionDays));
                List<QuarantineItemInfo> ordered = new List<QuarantineItemInfo>(_cache);
                ordered.Sort(delegate(QuarantineItemInfo a, QuarantineItemInfo b) { return a.StoredUtc.CompareTo(b.StoredUtc); });

                HashSet<string> removeIds = new HashSet<string>(StringComparer.Ordinal);
                long liveBytes = _cacheBytes;

                foreach (QuarantineItemInfo it in ordered)
                {
                    bool expired = RetentionDays >= 0 && it.StoredUtc < cutoff;
                    bool overflow = MaxTotalBytes > 0 && liveBytes > MaxTotalBytes;
                    if (!expired && !overflow) continue;
                    if (DeleteQuarantineCopyOnly(it))
                    {
                        removeIds.Add(it.Id);
                        long removeSize = it.Size;
                        // 以实际占用容量保守回减
                        liveBytes = Math.Max(0, liveBytes - removeSize);
                        res.RemovedCount++;
                        res.FreedBytes += removeSize;
                    }
                }
                if (removeIds.Count > 0)
                {
                    RemoveEntriesFromIndexLocked(delegate(QuarantineItemInfo it) { return !removeIds.Contains(it.Id); });
                    LogAudit("PURGE\texpired_or_quota\t" + res.RemovedCount + "\t" + res.FreedBytes);
                }
                CleanupOldPartialsLocked();
            }
            return res;
        }

        /// <summary>用户主动清空隔离区（永久删除隔离副本，不影响原位置任何文件）。</summary>
        public QuarantinePurgeResult ClearAll()
        {
            QuarantinePurgeResult res = new QuarantinePurgeResult();
            lock (_gate)
            using (EnterProcessGate())
            {
                EnsureCacheLoadedLocked();
                PruneGhostEntriesLocked();
                HashSet<string> removeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (QuarantineItemInfo it in new List<QuarantineItemInfo>(_cache))
                {
                    if (DeleteQuarantineCopyOnly(it))
                    {
                        removeIds.Add(it.Id);
                        res.RemovedCount++;
                        res.FreedBytes += it.Size;
                    }
                }
                // 仅当没有因权限等原因删不掉的条目时才清空对应索引；删不掉的保留索引以便重试
                RemoveEntriesFromIndexLocked(delegate(QuarantineItemInfo it) { return !removeIds.Contains(it.Id); });
                LogAudit("PURGE\tmanual_clear_all\t" + res.RemovedCount + "\t" + res.FreedBytes);
            }
            return res;
        }
    }
}
