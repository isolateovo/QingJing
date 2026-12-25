using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace QingJing.Core
{
    /// <summary>
    /// 清理执行器。安全约束：
    /// 1) 没有 UserConfirmed=true 的请求直接拒绝，不删除任何内容；
    /// 2) 逐个文件重新校验路径范围、排除规则、7 天规则、扫描后是否变化、是否被占用；
    /// 3) 通过带 DELETE 权限的独占句柄 + SetFileInformationByHandle 原子删除单个文件，绝不递归删除目录，不触碰注册表；
    /// 4) 高风险类别必须 HighRiskAcknowledged=true 才会执行；
    /// 5) 任何异常只影响当前文件，记录原因后继续，不扩大清理范围。
    /// </summary>
    public class CleanEngine
    {
        public const int MaxSamplePathsPerCategory = 200;

        private readonly SafetyValidator _baseValidator;
        private readonly IRecycleBinService _recycle;

        private const uint GENERIC_READ = 0x80000000u;
        private const uint DELETE = 0x00010000u;
        private const uint FILE_SHARE_NONE = 0u;
        private const uint OPEN_EXISTING = 3u;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80u;
        private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000u;
        private const int FileDispositionInfoClass = 4;
        // 注意：SetFileInformationByHandle 使用的是 FILE_INFO_BY_HANDLE_CLASS 枚举（FileRenameInfo = 3），
        // 不是 NT 内核 FILE_INFORMATION_CLASS（FileRenameInformation = 10）；写错会恒定返回 87 ERROR_INVALID_PARAMETER。
        private const int FileRenameInfoClass = 3;
        private const int FileAttributeNormal = 0x80;

        /// <summary>当 CleanRequest.UseQuarantine=true 时必须提供；未提供时宁可跳过也绝不永久删除。</summary>
        public QuarantineService Quarantine { get; set; }

        public CleanEngine(SafetyValidator baseValidator, IRecycleBinService recycle)
        {
            if (baseValidator == null) throw new ArgumentNullException("baseValidator");
            _baseValidator = baseValidator;
            _recycle = recycle ?? new WindowsRecycleBinService();
        }

        public CleanReport Execute(ScanReport scanReport, CleanRequest request, IProgress<CleanProgress> progress, CancellationToken ct, IAuditSink auditSink)
        {
            if (scanReport == null) throw new ArgumentNullException("scanReport");
            if (request == null) throw new ArgumentNullException("request");
            if (!request.UserConfirmed)
                throw new InvalidOperationException("清理必须先经过用户确认（UserConfirmed=true），已拒绝执行。");

            DateTime now = request.Now == default(DateTime) ? DateTime.Now : request.Now;
            // 每次 Execute 独立持有缓存与进度节流状态，避免同一实例被并发调用时共享可变字段。
            HashSet<string> verifiedAncestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ProgressThrottle throttle = new ProgressThrottle();
            SafetyValidator validator = new SafetyValidator(_baseValidator.Environment, request.Whitelist ?? _baseValidator.Whitelist, now);

            CleanReport report = new CleanReport();
            report.StartedAt = now;
            report.DryRun = request.DryRun;
            report.OperationId = "C-" + now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4).ToUpperInvariant();
            string opId = report.OperationId;

            HashSet<CategoryKind> selected = request.SelectedKinds ?? new HashSet<CategoryKind>();

            // 预先计算进度权重：普通类别按文件数计，回收站按 1 计。
            Dictionary<CategoryKind, double> weights = new Dictionary<CategoryKind, double>();
            List<CategoryScanResult> ordered = scanReport.Categories;
            double totalWeight = 0;
            foreach (CategoryScanResult c in ordered)
            {
                double w = 0;
                if (selected.Contains(c.Definition.Kind))
                {
                    if (c.Definition.IsRecycleBin) w = 1.0;
                    else w = Math.Max(1.0, c.Files.Count);
                }
                weights[c.Definition.Kind] = w;
                totalWeight += w;
            }
            double weightDone = 0;

            foreach (CategoryScanResult cat in ordered)
            {
                // 取消时停止后续类别，但保留并返回已完成部分的 CleanReport，而不是抛异常丢弃已执行统计。
                if (ct.IsCancellationRequested)
                {
                    report.Cancelled = true;
                    break;
                }

                CategoryDefinition def = cat.Definition;
                CategoryCleanResult result = new CategoryCleanResult();
                result.Definition = def;
                result.Selected = selected.Contains(def.Kind);
                double catWeight = weights[def.Kind];

                if (!result.Selected)
                {
                    report.Categories.Add(result);
                    continue;
                }

                // 扫描阶段已经保护性跳过的项目也计入“安全跳过”。
                foreach (KeyValuePair<string, int> kv in cat.SkippedReasons)
                    AddSkip(result, kv.Key, kv.Value);

                if (def.IsRecycleBin)
                {
                    if (ct.IsCancellationRequested)
                    {
                        report.Cancelled = true;
                        result.Error = "已取消，未执行清空。";
                        Accumulate(report, result, cat);
                        report.Categories.Add(result);
                        break;
                    }
                    ExecuteRecycleBin(cat, result, request, ct);
                    string action = request.DryRun ? "DRY_RUN" : (string.IsNullOrEmpty(result.Error) ? "EMPTIED" : "FAILED");
                    Audit(auditSink, "RECYCLE\t" + opId + "\t" + action + "\titems=" + result.CleanedCount + "\tbytes=" + result.CleanedBytes + "\terror=" + Field(result.Error));
                    if (!request.DryRun && AuditFailed(auditSink)) report.AuditIncomplete = true;
                    weightDone += catWeight;
                    Report(progress, def, 1, 1, result, "", totalWeight <= 0 ? 1 : weightDone / totalWeight, request.DryRun);
                    Accumulate(report, result, cat);
                    report.Categories.Add(result);
                    if (report.AuditIncomplete) break;
                    continue;
                }

                if (!string.IsNullOrEmpty(cat.Error) && cat.Files.Count == 0)
                {
                    result.Error = cat.Error;
                    if (cat.TotalCount > 0 && result.SkippedCount == 0)
                    {
                        // AddSkip 自身会累加 SkippedCount，这里不要再手动赋值，否则跳过数翻倍。
                        AddSkip(result, SkipReasons.Other, cat.TotalCount);
                    }
                    weightDone += catWeight;
                    Report(progress, def, 1, 1, result, "", totalWeight <= 0 ? 1 : weightDone / totalWeight, request.DryRun);
                    Accumulate(report, result, cat);
                    report.Categories.Add(result);
                    continue;
                }

                int total = cat.Files.Count;
                int processed = 0;
                bool catCancelled = false;
                bool auditAborted = false;

                foreach (FileCandidate candidate in cat.Files)
                {
                    if (ct.IsCancellationRequested) { catCancelled = true; report.Cancelled = true; break; }
                    // 审计写入中途失败：真实修改必须在下一项之前立即停止，绝不在无审计记录的情况下继续删改。
                    if (!request.DryRun && AuditFailed(auditSink))
                    {
                        auditAborted = true;
                        report.AuditIncomplete = true;
                        break;
                    }
                    processed++;

                    string currentPath = candidate.Path ?? "";
                    string root = null;
                    string ruleErr = null;
                    ScanTarget target = MatchTarget(cat.Targets, currentPath, out root, out ruleErr);
                    if (target == null)
                    {
                        string reasonCode = ruleErr ?? SkipReasons.OutsideScope;
                        SkipFile(auditSink, result, opId, reasonCode, currentPath);
                        ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                        continue;
                    }

                    FileAttributes attrs;
                    long currentLen;
                    DateTime currentMtime;
                    try
                    {
                        FileInfo fi = new FileInfo(currentPath);
                        if (!fi.Exists)
                        {
                            // 扫描后已不存在：不需要处理，也不计为跳过。
                            ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                            continue;
                        }
                        attrs = fi.Attributes;
                        currentLen = fi.Length;
                        currentMtime = fi.LastWriteTimeUtc;
                    }
                    catch (UnauthorizedAccessException) { SkipFile(auditSink, result, opId, SkipReasons.NoPermission, currentPath); ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle); continue; }
                    catch (FileNotFoundException) { continue; }
                    catch (DirectoryNotFoundException) { continue; }
                    catch (PathTooLongException) { SkipFile(auditSink, result, opId, SkipReasons.PathTooLong, currentPath); ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle); continue; }
                    catch (Exception) { SkipFile(auditSink, result, opId, SkipReasons.Other, currentPath); ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle); continue; }

                    // 校验使用当前磁盘最新时间；随后立即与扫描快照比对，任何扫描后修改一律跳过。
                    string reason = validator.CheckFile(currentPath, root, true, currentMtime, attrs);
                    if (reason != null) { SkipFile(auditSink, result, opId, reason, currentPath); ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle); continue; }

                    if (currentMtime != candidate.LastWriteUtc || currentLen != candidate.Length)
                    {
                        SkipFile(auditSink, result, opId, SkipReasons.ChangedAfterScan, currentPath);
                        ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                        continue;
                    }

                    // 删除阶段：占用检查与删除合并为同一次独占句柄操作，消除“检查后被替换 / 占用”的时间窗口。
                    bool quarantinedOne = false;
                    if (!request.DryRun)
                    {
                        bool vanished = false;
                        string delReason;
                        if (request.UseQuarantine)
                        {
                            // 可恢复清理模式：绝不静默回退永久删除！隔离失败一律保留原文件并记录原因。
                            if (Quarantine == null)
                            {
                                SkipFile(auditSink, result, opId, SkipReasons.QuarantineFailed, currentPath);
                                ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                                continue;
                            }
                            delReason = TryMoveToQuarantineExclusive(candidate, root, target, validator, verifiedAncestors, opId, out vanished, out quarantinedOne);
                        }
                        else
                        {
                            delReason = TryDeleteExclusive(candidate, root, target, validator, verifiedAncestors, out vanished);
                        }
                        if (delReason != null)
                        {
                            SkipFile(auditSink, result, opId, delReason, currentPath);
                            ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                            continue;
                        }
                        if (vanished)
                        {
                            ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                            continue;
                        }
                    }
                    else
                    {
                        // 试运行：只做占用探测，不打开删除标记、不删除任何内容。
                        bool dryVanished = false;
                        string lockReason = CheckNotInUse(currentPath, out dryVanished);
                        if (lockReason != null)
                        {
                            SkipFile(auditSink, result, opId, lockReason, currentPath);
                            ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                            continue;
                        }
                        if (dryVanished)
                        {
                            ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                            continue;
                        }
                    }

                    result.WouldClean = true;
                    result.CleanedCount++;
                    result.CleanedBytes += candidate.Length;
                    if (quarantinedOne)
                    {
                        result.QuarantinedCount++;
                        result.QuarantinedBytes += candidate.Length;
                    }
                    if (result.SamplePaths.Count < MaxSamplePathsPerCategory) result.SamplePaths.Add(currentPath);
                    // 关键：清理期间 audit.log 由 FileAuditSink 持有写入句柄，所有逐文件审计必须统一走同一个 auditSink！
                    // 若另用 File.AppendAllText（FileShare.Read）打开 audit.log 会因共享冲突失败并被吞掉，导致审计丢失。
                    if (request.DryRun)
                        Audit(auditSink, "WOULD_DELETE\t" + opId + "\t" + candidate.Length + "\t" + Field(currentPath));
                    else if (quarantinedOne)
                        Audit(auditSink, "QUARANTINE\t" + opId + "\t" + candidate.Length + "\t" + Field(currentPath));
                    else
                        Audit(auditSink, "DELETED\t" + opId + "\t" + candidate.Length + "\t" + Field(currentPath));

                    ReportProgressThrottled(progress, def, processed, total, result, currentPath, weightDone, catWeight, totalWeight, request.DryRun, false, throttle);
                }

                if (catCancelled) result.Error = "已取消：已处理的项目结果保留如上，剩余未处理项未执行。";
                if (auditAborted) result.Error = "审计日志写入失败：已立即停止后续清理，剩余项目未处理（本次审计记录不完整）。";
                weightDone += catWeight;
                Report(progress, def, processed, total, result, "", totalWeight <= 0 ? 1 : weightDone / totalWeight, request.DryRun);
                Accumulate(report, result, cat);
                report.Categories.Add(result);
                if (catCancelled || auditAborted) break;
            }

            report.FinishedAt = DateTime.Now;
            if (!request.DryRun && AuditFailed(auditSink)) report.AuditIncomplete = true;
            if (report.Cancelled)
                Audit(auditSink, "CANCELLED\t" + opId + "\t" + (report.DryRun ? "DRY_RUN" : "CLEAN") + "\titems=" + report.TotalCleanedCount + "\tbytes=" + report.TotalCleanedBytes);
            if (report.AuditIncomplete)
                Audit(auditSink, "AUDIT_INCOMPLETE\t" + opId + "\titems=" + report.TotalCleanedCount);
            return report;
        }

        private sealed class ProgressThrottle
        {
            public long LastTicks;
        }

        private static void SkipFile(IAuditSink auditSink, CategoryCleanResult result, string opId, string reason, string path)
        {
            AddSkip(result, reason, 1);
            Audit(auditSink, "SKIP\t" + opId + "\t" + reason + "\t" + Field(path));
        }

        private static string Field(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
        }

        private void ExecuteRecycleBin(CategoryScanResult cat, CategoryCleanResult result, CleanRequest request, CancellationToken ct)
        {
            if (cat.Definition.Risk == RiskLevel.High && !request.HighRiskAcknowledged)
            {
                // 只通过 AddSkip 累加，避免 SkippedCount 与实际原因明细不一致。
                AddSkip(result, SkipReasons.HighRiskUnconfirmed, Math.Max(1, cat.TotalCount));
                result.Error = "回收站属于高风险项，未完成二次确认，未执行清空。";
                return;
            }
            if (cat.TotalCount <= 0 && cat.TotalBytes <= 0)
            {
                return;
            }
            if (request.DryRun)
            {
                result.WouldClean = true;
                result.CleanedCount = cat.TotalCount;
                result.CleanedBytes = cat.TotalBytes;
                return;
            }

            if (ct.IsCancellationRequested)
            {
                result.Error = "已取消，未执行清空。";
                return;
            }
            long bytesBefore;
            long countBefore;
            string error;
            bool ok = _recycle.Empty(out bytesBefore, out countBefore, out error);
            if (!ok)
            {
                result.Error = error ?? "清空回收站失败";
                AddSkip(result, SkipReasons.RecycleFailed, Math.Max(1, cat.TotalCount));
                return;
            }

            long freedBytes = bytesBefore;
            long freedCount = countBefore;
            RecycleBinInfo after = _recycle.Query();
            if (after.Ok)
            {
                freedBytes = Math.Max(0, bytesBefore - after.Bytes);
                freedCount = Math.Max(0, countBefore - after.Count);
            }
            result.WouldClean = freedCount > 0 || freedBytes > 0;
            result.CleanedCount = (int)Math.Min(int.MaxValue, freedCount);
            result.CleanedBytes = freedBytes;
            if (freedCount == 0 && freedBytes == 0)
            {
                result.Error = null;
            }
        }

        private static ScanTarget MatchTarget(List<ScanTarget> targets, string candidatePath, out string matchedRoot, out string reasonCode)
        {
            matchedRoot = null;
            reasonCode = null;
            string full = SafetyValidator.NormalizePath(candidatePath);
            if (full == null) { reasonCode = SafetyValidator.PathFailureReason(candidatePath); return null; }
            if (targets == null || targets.Count == 0) { reasonCode = SkipReasons.OutsideScope; return null; }

            // 每个候选必须完整满足某一个扫描目标自身的 Root + Recursive + Pattern + FileNameFilter；
            // 重叠目标同时匹配时取 Root 最长（最具体）的那个。防止非 .log 或非递归子目录文件混入清单被删除。
            ScanTarget best = null;
            string bestRoot = null;
            bool insideSomeRoot = false;
            foreach (ScanTarget t in targets)
            {
                if (t == null) continue;
                string tRoot = SafetyValidator.NormalizePath(t.Root);
                if (tRoot == null || SafetyValidator.IsDriveRoot(tRoot)) continue;
                if (SafetyValidator.IsStrictlyUnder(full, tRoot)) insideSomeRoot = true;
                if (!CleanCategories.MatchesTargetRule(full, t, tRoot)) continue;
                if (best == null || tRoot.Length > bestRoot.Length) { best = t; bestRoot = tRoot; }
            }
            if (best != null)
            {
                matchedRoot = bestRoot;
                return best;
            }
            reasonCode = insideSomeRoot ? SkipReasons.RuleMismatch : SkipReasons.OutsideScope;
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileDispositionInfo
        {
            public byte DeleteFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint Low;
            public uint High;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public FILETIME CreationTime;
            public FILETIME LastAccessTime;
            public FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION lpFileInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle fileHandle, int fileInformationClass, ref FileDispositionInfo fileInformation, uint bufferSize);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandleRaw(SafeFileHandle fileHandle, int fileInformationClass, IntPtr buffer, uint bufferSize);

        /// <summary>
        /// 在同一个带 DELETE 权限的独占句柄上完成：占用检查 → 内核最终路径复核 → 目标规则复核 → 非重解析/非系统属性复核 →
        /// 白名单与保护区全量守卫 → 大小与修改时间快照比对。成功后调用方拥有 handle 所有权。
        /// </summary>
        private string OpenVerifiedExclusive(FileCandidate candidate, string allowedRoot, ScanTarget target, SafetyValidator validator,
            HashSet<string> verifiedAncestors, out SafeFileHandle handle, out string finalNorm, out long verifiedLength, out bool vanished)
        {
            handle = null;
            finalNorm = null;
            verifiedLength = 0;
            vanished = false;
            string path = SafetyValidator.NormalizePath(candidate.Path);
            string rootNorm = SafetyValidator.NormalizePath(allowedRoot);
            if (path == null || rootNorm == null || SafetyValidator.IsDriveRoot(rootNorm) || !SafetyValidator.IsStrictlyUnder(path, rootNorm)) return SkipReasons.OutsideScope;

            string ancestor = CheckAncestors(path, rootNorm, verifiedAncestors);
            if (ancestor != null) return ancestor;

            SafeFileHandle h = CreateFileW(path, DELETE | GENERIC_READ, FILE_SHARE_NONE, IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (h == null || h.IsInvalid)
            {
                int openErr = Marshal.GetLastWin32Error();
                if (h != null) h.Dispose();
                return MapWin32Error(openErr, out vanished);
            }

            string checkReason = null;
            try
            {
                string finalPath = GetFinalPath(h);
                finalNorm = SafetyValidator.NormalizePath(finalPath);
                if (finalNorm == null || !SafetyValidator.IsStrictlyUnder(finalNorm, rootNorm)) checkReason = SkipReasons.OutsideScope;
                else if (!CleanCategories.MatchesTargetRule(finalNorm, target, rootNorm)) checkReason = SkipReasons.RuleMismatch;
                else
                {
                    BY_HANDLE_FILE_INFORMATION fi;
                    if (!GetFileInformationByHandle(h, out fi)) checkReason = SkipReasons.Other;
                    else
                    {
                        FileAttributes attrs = (FileAttributes)fi.FileAttributes;
                        if ((attrs & FileAttributes.Directory) != 0) checkReason = SkipReasons.NotRegular;
                        else if ((attrs & FileAttributes.ReparsePoint) != 0) checkReason = SkipReasons.Reparse;
                        else if ((attrs & FileAttributes.System) != 0) checkReason = SkipReasons.SystemAttr;
                        else
                        {
                            string finalCheck = validator.CheckFile(finalNorm, rootNorm, true, candidate.LastWriteUtc, attrs);
                            if (finalCheck != null) checkReason = finalCheck;
                            else
                            {
                                long length = ((long)fi.FileSizeHigh << 32) | (long)fi.FileSizeLow;
                                DateTime mtime = DateTime.FromFileTimeUtc(((long)fi.LastWriteTime.High << 32) | (long)fi.LastWriteTime.Low);
                                if (length != candidate.Length || mtime != candidate.LastWriteUtc.ToUniversalTime())
                                    checkReason = SkipReasons.ChangedAfterScan;
                                else verifiedLength = length;
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                checkReason = SkipReasons.Other;
            }

            if (checkReason != null)
            {
                h.Dispose();
                return checkReason;
            }
            handle = h;
            return null;
        }

        /// <summary>
        /// 在同一个带 DELETE 权限的独占句柄上完成标记删除，关闭句柄时由内核原子删除。
        /// 返回值 null 表示成功或文件已不存在（vanished=true）。
        /// </summary>
        private string TryDeleteExclusive(FileCandidate candidate, string allowedRoot, ScanTarget target, SafetyValidator validator, HashSet<string> verifiedAncestors, out bool vanished)
        {
            SafeFileHandle h;
            string finalNorm;
            long verifiedLength;
            string openReason = OpenVerifiedExclusive(candidate, allowedRoot, target, validator, verifiedAncestors, out h, out finalNorm, out verifiedLength, out vanished);
            if (openReason != null) return openReason;

            using (h)
            {
                FileDispositionInfo info = new FileDispositionInfo();
                info.DeleteFile = 1;
                bool marked = false;
                int markErr = 0;
                try
                {
                    marked = SetFileInformationByHandle(h, FileDispositionInfoClass, ref info, (uint)Marshal.SizeOf(typeof(FileDispositionInfo)));
                    if (!marked) markErr = Marshal.GetLastWin32Error();
                }
                catch { marked = false; markErr = -1; }
                if (marked) return null; // Dispose 关闭句柄时由内核删除该文件对象

                if (!(markErr == 1 || markErr == 50 || markErr == 87 || markErr == 124)) return MapWin32Error(markErr, out vanished);
            }

            // 安全策略：文件系统不支持按句柄标记删除时直接跳过并记录原因。
            // 不再回退到按路径的 File.Delete：句柄关闭后若祖先目录被替换为 junction，按路径删除存在残余 TOCTOU 风险。
            return SkipReasons.HandleDeleteUnsupported;
        }

        /// <summary>
        /// 按句柄原子重命名（FILE_RENAME_INFO，ReplaceIfExists=false，RootDirectory=NULL，完整 NT 路径）。
        /// 被重命名的对象就是句柄指向的、已完成全部安全复核的那个内核文件对象，不可能被替换或指向 junction 目标。
        /// </summary>
        private static bool TryRenameByHandle(SafeFileHandle h, string dstFullPath, out int error)
        {
            error = 0;
            if (string.IsNullOrEmpty(dstFullPath)) { error = 87; return false; }
            string ntPath = "\\??\\" + dstFullPath;
            byte[] nameBytes = Encoding.Unicode.GetBytes(ntPath);
            int offsetRoot = IntPtr.Size;
            int offsetLength = offsetRoot + IntPtr.Size;
            int offsetName = offsetLength + 4;
            // 额外预留 2 字节 UTF-16 结尾 NUL：实测缺少该 NUL 时内核会把文件名缓冲区后的内存当作名字尾部，
            // 生成形如 “xxx.qdatal…” 的错误文件名（严重时会导致索引与实体文件名不一致）。
            int total = offsetName + nameBytes.Length + 2;
            IntPtr buf = Marshal.AllocHGlobal(total);
            try
            {
                byte[] zeros = new byte[total];
                Marshal.Copy(zeros, 0, buf, total);
                Marshal.WriteByte(buf, 0, 0); // ReplaceIfExists = FALSE：目标已存在则失败，绝不覆盖
                Marshal.WriteIntPtr(buf, offsetRoot, IntPtr.Zero);
                Marshal.WriteInt32(buf, offsetLength, nameBytes.Length);
                Marshal.Copy(nameBytes, 0, IntPtr.Add(buf, offsetName), nameBytes.Length);
                bool ok = SetFileInformationByHandleRaw(h, FileRenameInfoClass, buf, (uint)total);
                if (!ok) error = Marshal.GetLastWin32Error();
                return ok;
            }
            catch
            {
                error = -1;
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        /// <summary>
        /// 可恢复清理：在独占句柄复核后移入隔离区。
        /// 同盘：优先内核按句柄重命名（零拷贝瞬时完成）；文件系统不支持该句柄操作时回退到“复核后 File.Move”（仍绝不覆盖、绝不永久删除）。
        /// 跨盘：在独占句柄下复制到 .partial 并校验大小 → 写预写索引 → 原子改名为 .qdata → 同一独占句柄标记源文件删除；任一步失败只回滚副本，绝不动原文件。
        /// 风险与回滚说明：若全部隔离路径均不可用，直接返回跳过原因，绝不回退到永久删除。
        /// </summary>
        private string TryMoveToQuarantineExclusive(FileCandidate candidate, string allowedRoot, ScanTarget target, SafetyValidator validator,
            HashSet<string> verifiedAncestors, string opId, out bool vanished, out bool quarantinedOne)
        {
            vanished = false;
            quarantinedOne = false;
            QuarantineService qs = Quarantine;
            if (qs == null) return SkipReasons.QuarantineFailed;

            SafeFileHandle h;
            string finalNorm;
            long verifiedLength;
            string openReason = OpenVerifiedExclusive(candidate, allowedRoot, target, validator, verifiedAncestors, out h, out finalNorm, out verifiedLength, out vanished);
            if (openReason != null) return openReason;

            using (h)
            {
                try
                {
                    if (SafetyValidator.IsSameOrUnder(finalNorm, qs.RootDirectory)) return SkipReasons.OutsideScope;

                    string reserveReason;
                    QuarantineReservation slot = qs.Reserve(opId, finalNorm, verifiedLength, out reserveReason);
                    if (slot == null) return reserveReason ?? SkipReasons.QuarantineFailed;

                    if (!slot.CrossVolume)
                    {
                        // 在独占句柄上计算内容摘要（源文件仍被句柄锁定，无法被替换）。
                        string srcHash;
                        try { srcHash = HashHandleHex(h); }
                        catch { qs.AbortUnplaced(slot); return SkipReasons.QuarantineFailed; }

                        // 先写索引（预写日志，含原始修改时间与内容摘要），再原子重命名：任何时刻崩溃都不会产生“无记录的孤儿文件”。
                        string indexErr;
                        if (!qs.RegisterIndexEntry(slot, DateTime.UtcNow, candidate.LastWriteUtc, srcHash, out indexErr))
                        {
                            qs.AbortUnplaced(slot);
                            return SkipReasons.QuarantineFailed;
                        }

                        int renameErr;
                        if (TryRenameByHandle(h, slot.QuarantinePath, out renameErr))
                        {
                            quarantinedOne = true;
                            return null; // using 结束关闭句柄，文件已在新位置
                        }

                        // 修复（T4）：不再回退到关句柄后按路径 File.Move——那会在“关闭已验证句柄→按路径移动”之间留下
                        // 祖先目录被替换为 junction 的 TOCTOU 窗口。句柄重命名失败一律保持失败闭锁：撤销预留、保留原文件并跳过。
                        qs.AbortUnplaced(slot);
                        string mapped = MapWin32Error(renameErr, out vanished);
                        return mapped ?? SkipReasons.QuarantineFailed;
                    }

                    // 跨盘路径：复制到 .partial（源句柄仍独占持有，无法被篡改；边复制边算摘要）→ 校验长度与摘要 → 原子改名 .qdata → 原句柄标记删除。
                    string dstTmp = slot.PartialPath;
                    string copyHashHex;
                    try
                    {
                        ulong fnv = 14695981039346656037UL;
                        using (SafeFileHandle nonOwning = new SafeFileHandle(h.DangerousGetHandle(), false))
                        using (FileStream src = new FileStream(nonOwning, FileAccess.Read, 65536))
                        using (FileStream dst = new FileStream(dstTmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                        {
                            byte[] buf = new byte[65536];
                            int n;
                            while ((n = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                for (int i = 0; i < n; i++) { fnv ^= buf[i]; fnv *= 1099511628211UL; }
                                dst.Write(buf, 0, n);
                            }
                            dst.Flush(true);
                        }
                        copyHashHex = fnv.ToString("x16");
                        long copiedLen = new FileInfo(dstTmp).Length;
                        if (copiedLen != verifiedLength) throw new IOException("隔离副本大小不一致");
                        // 内容摘要二次核对：长度一致但内容损坏/被篡改也能发现。
                        string recheck = QuarantineService.ComputeHash(dstTmp);
                        if (!string.Equals(recheck, copyHashHex, StringComparison.OrdinalIgnoreCase)) throw new IOException("隔离副本内容校验不一致");
                        if (File.Exists(slot.QuarantinePath)) throw new IOException("隔离目标已存在");
                    }
                    catch
                    {
                        qs.AbortUnplaced(slot);
                        return SkipReasons.QuarantineFailed;
                    }

                    // WAL 顺序：.partial 校验完整后，先写索引落盘（含原始修改时间与摘要），再原子改名为 .qdata，最后标记源文件删除。
                    string idxErr2;
                    if (!qs.RegisterIndexEntry(slot, DateTime.UtcNow, candidate.LastWriteUtc, copyHashHex, out idxErr2))
                    {
                        qs.AbortUnplaced(slot);
                        return SkipReasons.QuarantineFailed;
                    }
                    try
                    {
                        File.Move(dstTmp, slot.QuarantinePath);
                    }
                    catch
                    {
                        qs.AbortUnplaced(slot);
                        return SkipReasons.QuarantineFailed;
                    }

                    FileDispositionInfo delInfo = new FileDispositionInfo();
                    delInfo.DeleteFile = 1;
                    bool marked = false;
                    int markErr = 0;
                    try
                    {
                        marked = SetFileInformationByHandle(h, FileDispositionInfoClass, ref delInfo, (uint)Marshal.SizeOf(typeof(FileDispositionInfo)));
                        if (!marked) markErr = Marshal.GetLastWin32Error();
                    }
                    catch { marked = false; markErr = -1; }

                    if (marked)
                    {
                        quarantinedOne = true;
                        return null; // h 关闭时内核删除源文件
                    }

                    bool van2;
                    string mr = MapWin32Error(markErr, out van2);
                    if (van2)
                    {
                        // 源文件已被外部从目录中移除：数据已在隔离区妥善保存，仍按已移入隔离区处理。
                        quarantinedOne = true;
                        return null;
                    }

                    // 源文件未能删除（例如杀软短暂加锁）：回滚隔离副本，保留原文件，返回跳过原因。
                    // 若 .qdata 因被占用删不掉，AbortUnplaced 会保留索引，保证这份副本日后仍可被还原或过期清理。
                    try { File.Delete(slot.QuarantinePath); } catch { }
                    qs.AbortUnplaced(slot);
                    return mr ?? SkipReasons.QuarantineFailed;
                }
                catch (Exception)
                {
                    return SkipReasons.QuarantineFailed;
                }
            }
        }

        private string CheckAncestors(string fullPath, string rootNorm, HashSet<string> verifiedAncestors)
        {
            string dir = Path.GetDirectoryName(fullPath);
            while (!string.IsNullOrEmpty(dir) && SafetyValidator.IsSameOrUnder(dir, rootNorm))
            {
                if (!verifiedAncestors.Contains(dir))
                {
                    try
                    {
                        FileAttributes a = File.GetAttributes(dir);
                        if ((a & FileAttributes.ReparsePoint) != 0) return SkipReasons.Reparse;
                        if ((a & FileAttributes.Directory) == 0) return SkipReasons.NotRegular;
                        verifiedAncestors.Add(dir);
                    }
                    catch (DirectoryNotFoundException) { return SkipReasons.ChangedAfterScan; }
                    catch (FileNotFoundException) { return SkipReasons.ChangedAfterScan; }
                    catch (Exception) { return SkipReasons.Other; }
                }
                dir = Path.GetDirectoryName(dir);
            }
            return null;
        }

        /// <summary>在已验证的独占句柄上计算 FNV-1a 64 位内容摘要（十六进制），与 QuarantineService.ComputeHash 算法一致。</summary>
        private static string HashHandleHex(SafeFileHandle h)
        {
            ulong fnv = 14695981039346656037UL;
            using (SafeFileHandle nonOwning = new SafeFileHandle(h.DangerousGetHandle(), false))
            using (FileStream fs = new FileStream(nonOwning, FileAccess.Read, 65536))
            {
                byte[] buf = new byte[65536];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    for (int i = 0; i < n; i++) { fnv ^= buf[i]; fnv *= 1099511628211UL; }
                }
            }
            return fnv.ToString("x16");
        }

        private static string GetFinalPath(SafeFileHandle h)
        {
            try
            {
                StringBuilder sb = new StringBuilder(512);
                uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                if (n == 0) return null;
                if (n >= sb.Capacity)
                {
                    sb = new StringBuilder((int)n + 2);
                    n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                    if (n == 0 || n >= sb.Capacity) return null;
                }
                string s = sb.ToString();
                if (s.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase)) s = "\\\\" + s.Substring(8);
                else if (s.StartsWith("\\\\?\\", StringComparison.Ordinal)) s = s.Substring(4);
                return s;
            }
            catch { return null; }
        }

        private static string MapWin32Error(int err, out bool vanished)
        {
            vanished = false;
            if (err == 2 || err == 3) { vanished = true; return null; }
            if (err == 5) return SkipReasons.NoPermission;
            if (err == 32 || err == 33) return SkipReasons.InUse;
            if (err == 145) return SkipReasons.NotRegular; // ERROR_DIR_NOT_EMPTY
            return SkipReasons.Other;
        }

        private static string CheckNotInUse(string path, out bool vanished)
        {
            vanished = false;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.None))
                {
                    // 能独占打开说明当前没有其他进程持有句柄。
                }
                return null;
            }
            catch (UnauthorizedAccessException) { return SkipReasons.NoPermission; }
            catch (FileNotFoundException) { vanished = true; return null; }
            catch (DirectoryNotFoundException) { vanished = true; return null; }
            catch (PathTooLongException) { return SkipReasons.PathTooLong; }
            catch (IOException) { return SkipReasons.InUse; }
            catch (Exception) { return SkipReasons.Other; }
        }

        private static void Audit(IAuditSink sink, string line)
        {
            if (sink != null) sink.Write(line);
        }

        /// <summary>审计写入是否已失败（仅对实现了 HasWriteError 的 IAuditSink 生效；自研 sink 默认 false）。</summary>
        private static bool AuditFailed(IAuditSink sink)
        {
            if (sink == null) return false;
            try { return sink.HasWriteError; } catch { return false; }
        }

        private static void AddSkip(CategoryCleanResult result, string reason, int count)
        {
            if (count <= 0) return;
            result.SkippedCount += count;
            int cur;
            result.SkippedReasons.TryGetValue(reason, out cur);
            result.SkippedReasons[reason] = cur + count;
        }

        private static void Accumulate(CleanReport report, CategoryCleanResult result, CategoryScanResult cat)
        {
            if (!result.Selected) return;
            report.TotalCleanedCount += result.CleanedCount;
            report.TotalCleanedBytes += result.CleanedBytes;
            report.QuarantinedCount += result.QuarantinedCount;
            report.QuarantinedBytes += result.QuarantinedBytes;
            foreach (KeyValuePair<string, int> kv in result.SkippedReasons)
            {
                int cur;
                report.SkippedReasons.TryGetValue(kv.Key, out cur);
                report.SkippedReasons[kv.Key] = cur + kv.Value;
            }
            // SkippedCount 可能包含未分原因的数量，因此直接累加结果中的总数。
            report.TotalSkippedCount += result.SkippedCount;
        }

        // 进度节流：避免每个文件都向 UI 线程投递消息。状态由单次 Execute 的 ProgressThrottle 持有。
        private static void ReportProgressThrottled(IProgress<CleanProgress> progress, CategoryDefinition def, int processed, int total,
            CategoryCleanResult result, string path, double weightDone, double catWeight, double totalWeight, bool dryRun, bool force, ProgressThrottle throttle)
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            if (!force && nowTicks - throttle.LastTicks < 500000L && processed != total) return;
            throttle.LastTicks = nowTicks;
            double within = total <= 0 ? 1.0 : (double)processed / total;
            double fraction = totalWeight <= 0 ? 1.0 : (weightDone + catWeight * within) / totalWeight;
            Report(progress, def, processed, total, result, path, Math.Min(1.0, fraction), dryRun);
        }

        private static void Report(IProgress<CleanProgress> progress, CategoryDefinition def, int processed, int total,
            CategoryCleanResult result, string path, double fraction, bool dryRun)
        {
            if (progress == null) return;
            CleanProgress p = new CleanProgress();
            p.Kind = def.Kind;
            p.CategoryName = def.Name;
            p.ProcessedCount = processed;
            p.TotalCount = total;
            p.CleanedCount = result.CleanedCount;
            p.CleanedBytes = result.CleanedBytes;
            p.CurrentPath = path ?? "";
            p.Fraction = fraction;
            p.DryRun = dryRun;
            progress.Report(p);
        }
    }
}