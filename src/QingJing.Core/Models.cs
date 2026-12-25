using System;
using System.Collections.Generic;
using System.Linq;

namespace QingJing.Core
{
    public enum RiskLevel
    {
        Low = 0,
        Medium = 1,
        High = 2
    }

    public enum CategoryKind
    {
        SystemTemp = 0,
        UserTemp = 1,
        BrowserCache = 2,
        ThumbnailCache = 3,
        LogFiles = 4,
        UpdateLeftover = 5,
        RecycleBin = 6
    }

    public static class RiskText
    {
        public static string Short(RiskLevel level)
        {
            switch (level)
            {
                case RiskLevel.Medium: return "需确认";
                case RiskLevel.High: return "高风险";
                default: return "低风险";
            }
        }

        public static string Plain(RiskLevel level)
        {
            switch (level)
            {
                case RiskLevel.Medium: return "中风险（需确认）";
                case RiskLevel.High: return "高风险（默认不勾选）";
                default: return "低风险";
            }
        }
    }

    public static class SkipReasons
    {
        public const string Recent = "7 天内修改";
        public const string InUse = "正在使用或被占用";
        public const string NoPermission = "没有访问权限";
        public const string GitRepo = "位于 Git 仓库";
        public const string Whitelist = "位于排除目录（白名单）";
        public const string UserProtected = "个人文件保护区";
        public const string Cloud = "云同步目录";
        public const string ProgramDir = "程序安装目录";
        public const string SystemDir = "系统关键目录";
        public const string Vendor = "联想电脑管家/厂商目录（不触碰）";
        public const string AppSelf = "轻净自身的数据目录";
        public const string Reparse = "符号链接/重解析点";
        public const string SystemAttr = "系统属性文件";
        public const string ChangedAfterScan = "扫描后文件已变化";
        public const string HighRiskUnconfirmed = "高风险项未二次确认";
        public const string ScanLimit = "超过单类扫描上限";
        public const string PathTooLong = "路径过长（超过 260 字符限制）";
        public const string InvalidPath = "路径格式无效（特殊字符或结尾句点/空格）";
        public const string RuleMismatch = "不符合该类别的筛选规则";
        public const string Duplicate = "与其他类别重叠（已去重）";
        public const string OutsideScope = "超出允许的路径范围";
        public const string HandleDeleteUnsupported = "文件系统不支持按句柄安全删除（已跳过）";
        public const string NotRegular = "非常规本地文件";
        public const string RecycleFailed = "回收站操作未完成";
        public const string ScanTruncated = "扫描达到上限，其余未纳入";
        public const string QuarantineFailed = "移入隔离区失败（已保留原文件，未删除）";
        public const string QuarantineTooLarge = "超出隔离区容量或单文件上限（已保留原文件，未删除）";
        public const string Other = "其他原因";
    }

    public class CategoryDefinition
    {
        public CategoryKind Kind { get; set; }
        public string Name { get; set; }
        public string ShortName { get; set; }
        public string Description { get; set; }
        public RiskLevel Risk { get; set; }
        public string RiskNote { get; set; }
        public string SourceNote { get; set; }
        public string IconKey { get; set; }
        public bool IsRecycleBin { get; set; }
    }

    public class ScanTarget
    {
        public string Root { get; set; }
        public string Pattern { get; set; }
        public bool Recursive { get; set; }
        public string Label { get; set; }
        public string FileNameFilter { get; set; }

        public ScanTarget()
        {
            Pattern = "*";
        }
    }

    public class FileCandidate
    {
        public string Path { get; set; }
        public long Length { get; set; }
        public DateTime LastWriteUtc { get; set; }
    }

    public class CategoryScanResult
    {
        public CategoryDefinition Definition { get; set; }
        public List<ScanTarget> Targets { get; set; }
        public List<FileCandidate> Files { get; set; }
        public long TotalBytes { get; set; }
        public int TotalCount { get; set; }
        public Dictionary<string, int> SkippedReasons { get; set; }
        public bool Truncated { get; set; }
        public bool IsRecycleBin { get; set; }
        public string Error { get; set; }

        public CategoryScanResult()
        {
            Targets = new List<ScanTarget>();
            Files = new List<FileCandidate>();
            SkippedReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        public int TotalSkipped
        {
            get { return SkippedReasons.Values.Sum(); }
        }

        public bool HasCleanable
        {
            get { return TotalCount > 0 && TotalBytes >= 0 && string.IsNullOrEmpty(Error); }
        }

        public string TopSkipReason
        {
            get
            {
                if (SkippedReasons.Count == 0) return null;
                KeyValuePair<string, int> top = SkippedReasons.OrderByDescending(x => x.Value).First();
                return top.Key + " " + top.Value + " 项";
            }
        }
    }

    public class ScanReport
    {
        public DateTime ScannedAt { get; set; }
        public List<CategoryScanResult> Categories { get; set; }

        public ScanReport()
        {
            Categories = new List<CategoryScanResult>();
        }

        public long TotalBytes
        {
            get { return Categories.Sum(c => c.TotalBytes); }
        }

        public int TotalCount
        {
            get { return Categories.Sum(c => c.TotalCount); }
        }

        public int CleanableCategoryCount
        {
            get { return Categories.Count(c => c.HasCleanable); }
        }

        public int TotalSkipped
        {
            get { return Categories.Sum(c => c.TotalSkipped); }
        }

        public Dictionary<string, int> AggregateSkippedReasons()
        {
            Dictionary<string, int> agg = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (CategoryScanResult c in Categories)
            {
                foreach (KeyValuePair<string, int> kv in c.SkippedReasons)
                {
                    int cur;
                    agg.TryGetValue(kv.Key, out cur);
                    agg[kv.Key] = cur + kv.Value;
                }
            }
            return agg;
        }

        public CategoryScanResult Find(CategoryKind kind)
        {
            return Categories.FirstOrDefault(c => c.Definition.Kind == kind);
        }
    }

    public static class SelectionPolicy
    {
        /// <summary>
        /// 默认只勾选低风险且有可清理内容的类别；中高风险项永远不默认勾选。
        /// </summary>
        public static HashSet<CategoryKind> GetDefaultSelection(ScanReport report)
        {
            HashSet<CategoryKind> set = new HashSet<CategoryKind>();
            if (report == null) return set;
            foreach (CategoryScanResult c in report.Categories)
            {
                if (c.Definition.Risk == RiskLevel.Low && c.HasCleanable && c.TotalCount > 0)
                {
                    set.Add(c.Definition.Kind);
                }
            }
            return set;
        }
    }

    public class ScanProgress
    {
        public CategoryKind Kind { get; set; }
        public string CategoryName { get; set; }
        public int FilesFound { get; set; }
        public long BytesFound { get; set; }
        public string CurrentPath { get; set; }
        public double Fraction { get; set; }
        public CategoryScanResult Completed { get; set; }
    }

    public class CleanProgress
    {
        public CategoryKind Kind { get; set; }
        public string CategoryName { get; set; }
        public int ProcessedCount { get; set; }
        public int TotalCount { get; set; }
        public long CleanedBytes { get; set; }
        public int CleanedCount { get; set; }
        public string CurrentPath { get; set; }
        public double Fraction { get; set; }
        public bool DryRun { get; set; }
    }

    public class CleanRequest
    {
        public HashSet<CategoryKind> SelectedKinds { get; set; }
        public bool DryRun { get; set; }
        public bool UserConfirmed { get; set; }
        public bool HighRiskAcknowledged { get; set; }
        public DateTime Now { get; set; }
        public List<string> Whitelist { get; set; }
        /// <summary>可恢复清理：非回收站文件移入隔离区而非立即永久删除；开启后若隔离失败一律跳过，绝不回退永久删除。</summary>
        public bool UseQuarantine { get; set; }

        public CleanRequest()
        {
            SelectedKinds = new HashSet<CategoryKind>();
            Now = DateTime.Now;
            Whitelist = new List<string>();
            UseQuarantine = false;
        }
    }

    public class CategoryCleanResult
    {
        public CategoryDefinition Definition { get; set; }
        public bool Selected { get; set; }
        public int CleanedCount { get; set; }
        public long CleanedBytes { get; set; }
        public int SkippedCount { get; set; }
        public Dictionary<string, int> SkippedReasons { get; set; }
        public List<string> SamplePaths { get; set; }
        public string Error { get; set; }
        public bool WouldClean { get; set; }
        /// <summary>其中已移入隔离区（可还原）的文件数与字节数；包含在 CleanedCount / CleanedBytes 内。</summary>
        public int QuarantinedCount { get; set; }
        public long QuarantinedBytes { get; set; }

        public CategoryCleanResult()
        {
            SkippedReasons = new Dictionary<string, int>(StringComparer.Ordinal);
            SamplePaths = new List<string>();
        }
    }

    public class CleanReport
    {
        public DateTime StartedAt { get; set; }
        public DateTime FinishedAt { get; set; }
        public bool DryRun { get; set; }
        public string OperationId { get; set; }
        public long TotalCleanedBytes { get; set; }
        public int TotalCleanedCount { get; set; }
        public int TotalSkippedCount { get; set; }
        public Dictionary<string, int> SkippedReasons { get; set; }
        public List<CategoryCleanResult> Categories { get; set; }
        /// <summary>是否在处理过程中收到取消请求（部分完成的统计仍然保留并计入报告）。</summary>
        public bool Cancelled { get; set; }
        /// <summary>审计日志写入中途失败：部分操作可能没有审计记录，结果页必须明确提示“审计不完整”，不得宣称已完整写入。</summary>
        public bool AuditIncomplete { get; set; }
        public int QuarantinedCount { get; set; }
        public long QuarantinedBytes { get; set; }
        public int CleanedCategoryCount
        {
            get { return Categories.Count(c => c.Selected && c.CleanedCount > 0); }
        }

        public CleanReport()
        {
            SkippedReasons = new Dictionary<string, int>(StringComparer.Ordinal);
            Categories = new List<CategoryCleanResult>();
        }
    }

    public class MemorySnapshot
    {
        public long TotalBytes { get; set; }
        public long AvailableBytes { get; set; }
        public long UsedBytes { get; set; }
        public double UsedPercent { get; set; }
        public long CommittedBytes { get; set; }
    }

    public class MemoryReleaseResult
    {
        public MemorySnapshot Before { get; set; }
        public MemorySnapshot After { get; set; }
        public long FreedBytes { get; set; }
        public bool AdminMode { get; set; }
        public int TrimmedProcesses { get; set; }
        public int SkippedProcesses { get; set; }
        public bool StandbyListPurged { get; set; }
        public bool FileCacheTrimmed { get; set; }
        public DateTime Timestamp { get; set; }
        public string Note { get; set; }
        public bool Cancelled { get; set; }
    }

    /// <summary>可供内存整理的后台进程（仅整理工作集，不结束进程）。</summary>
    public class MemoryCandidate
    {
        public int ProcessId { get; set; }
        public string Name { get; set; }
        /// <summary>进程创建时间（UTC Ticks），用于执行前防止 PID 复用误伤新进程。</summary>
        public long CreatedUtcTicks { get; set; }
        public long WorkingSetBytes { get; set; }
    }

    /// <summary>释放前的候选计划：只包含无顶层窗口（含托盘/隐藏窗口）且非内置保护后台程序的工作集。</summary>
    public class MemoryPlan
    {
        public List<MemoryCandidate> Candidates { get; set; }
        public long CandidateWorkingSetBytes { get; set; }
        public long EstimatedBytes { get; set; }
        public int ForegroundProtected { get; set; }
        public int VisibleWindowProtected { get; set; }
        public int CriticalProtected { get; set; }
        public int WhitelistProtected { get; set; }
        public int Inaccessible { get; set; }
        public DateTime BuiltAt { get; set; }

        public MemoryPlan()
        {
            Candidates = new List<MemoryCandidate>();
            BuiltAt = DateTime.Now;
        }

        public int CandidateCount { get { return Candidates.Count; } }

        public int TotalProtected
        {
            get { return ForegroundProtected + VisibleWindowProtected + CriticalProtected + WhitelistProtected + Inaccessible; }
        }
    }

    // ---------- 可序列化的本地设置与历史记录 ----------

    public class SettingsData
    {
        public string Theme { get; set; }
        public bool DryRun { get; set; }
        public List<string> Whitelist { get; set; }
        public List<string> ProtectedProcesses { get; set; }
        public bool TrayMode { get; set; }
        /// <summary>界面字号：normal / large / xlarge（默认 large，比旧版更清晰）。</summary>
        public string FontScale { get; set; }
        /// <summary>可恢复清理（默认开启）：清理垃圾时先移入隔离区，7 天内可一键还原；旧配置缺少该字段时构造默认值仍为 true。</summary>
        public bool RecoverableClean { get; set; }

        public SettingsData()
        {
            Theme = "system";
            DryRun = false;
            Whitelist = new List<string>();
            ProtectedProcesses = new List<string>();
            TrayMode = false;
            FontScale = "large";
            RecoverableClean = true;
        }
    }

    public class HistoryCategory
    {
        public string Name { get; set; }
        public int Risk { get; set; }
        public bool Selected { get; set; }
        public int CleanedCount { get; set; }
        public long CleanedBytes { get; set; }
        public int QuarantinedCount { get; set; }
        public long QuarantinedBytes { get; set; }
        public int SkippedCount { get; set; }
        public Dictionary<string, int> SkippedReasons { get; set; }
        public List<string> SamplePaths { get; set; }
        public string Error { get; set; }

        public HistoryCategory()
        {
            SkippedReasons = new Dictionary<string, int>();
            SamplePaths = new List<string>();
        }
    }

    public class HistoryEntry
    {
        public string Type { get; set; }       // "clean" | "memory"
        public string Id { get; set; }
        public string Time { get; set; }       // yyyy-MM-dd HH:mm:ss
        public bool DryRun { get; set; }
        public int CleanedCount { get; set; }
        public long CleanedBytes { get; set; }
        public int QuarantinedCount { get; set; }
        public long QuarantinedBytes { get; set; }
        public int SkippedCount { get; set; }
        public Dictionary<string, int> SkippedReasons { get; set; }
        public List<HistoryCategory> Categories { get; set; }
        public long FreedBytes { get; set; }
        public long BeforeAvailable { get; set; }
        public long AfterAvailable { get; set; }
        public long BeforeUsed { get; set; }
        public long AfterUsed { get; set; }
        public long TotalMemory { get; set; }
        public int TrimmedProcesses { get; set; }
        public bool AdminMode { get; set; }
        public string Mode { get; set; }
        public string Note { get; set; }
        public bool Cancelled { get; set; }

        public HistoryEntry()
        {
            SkippedReasons = new Dictionary<string, int>();
            Categories = new List<HistoryCategory>();
            Mode = "";
            Note = "";
        }

        public static HistoryEntry FromClean(CleanReport report)
        {
            HistoryEntry e = new HistoryEntry();
            e.Type = "clean";
            e.Id = report.OperationId;
            e.Time = report.FinishedAt.ToString("yyyy-MM-dd HH:mm:ss");
            e.DryRun = report.DryRun;
            e.Cancelled = report.Cancelled;
            e.CleanedCount = report.TotalCleanedCount;
            e.CleanedBytes = report.TotalCleanedBytes;
            e.QuarantinedCount = report.QuarantinedCount;
            e.QuarantinedBytes = report.QuarantinedBytes;
            e.SkippedCount = report.TotalSkippedCount;
            e.SkippedReasons = new Dictionary<string, int>(report.SkippedReasons);
            foreach (CategoryCleanResult c in report.Categories)
            {
                HistoryCategory hc = new HistoryCategory();
                hc.Name = c.Definition.Name;
                hc.Risk = (int)c.Definition.Risk;
                hc.Selected = c.Selected;
                hc.CleanedCount = c.CleanedCount;
                hc.CleanedBytes = c.CleanedBytes;
                hc.QuarantinedCount = c.QuarantinedCount;
                hc.QuarantinedBytes = c.QuarantinedBytes;
                hc.SkippedCount = c.SkippedCount;
                hc.SkippedReasons = new Dictionary<string, int>(c.SkippedReasons);
                hc.SamplePaths = new List<string>(c.SamplePaths);
                hc.Error = c.Error;
                e.Categories.Add(hc);
            }
            return e;
        }

        public static HistoryEntry FromMemory(MemoryReleaseResult r)
        {
            HistoryEntry e = new HistoryEntry();
            e.Type = "memory";
            // 同一秒内多次释放也要有唯一 ID，避免历史记录/审计出现重复主键。
            e.Id = "M-" + r.Timestamp.ToString("yyyyMMdd-HHmmss") + "-" +
                   Guid.NewGuid().ToString("N").Substring(0, 4).ToUpperInvariant();
            e.Time = r.Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
            e.FreedBytes = r.FreedBytes;
            e.BeforeAvailable = r.Before.AvailableBytes;
            e.AfterAvailable = r.After.AvailableBytes;
            e.BeforeUsed = r.Before.UsedBytes;
            e.AfterUsed = r.After.UsedBytes;
            e.TotalMemory = r.After.TotalBytes;
            e.TrimmedProcesses = r.TrimmedProcesses;
            e.AdminMode = r.AdminMode;
            e.Mode = r.AdminMode ? "管理员深度模式" : "普通模式";
            e.Note = r.Note ?? "";
            e.Cancelled = r.Cancelled;
            return e;
        }
    }
}