using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace QingJing.Core
{
    /// <summary>逐文件审计输出。UI 在后台清理线程中写入，避免在内存里累积全部路径。</summary>
    public interface IAuditSink
    {
        void Write(string line);
        /// <summary>是否已发生写入失败；真实修改路径在继续下一项前必须检查并中止后续真实操作。</summary>
        bool HasWriteError { get; }
    }

    public class FileAuditSink : IAuditSink, IDisposable
    {
        private readonly object _lockObj = new object();
        private StreamWriter _writer;

        /// <summary>日志文件是否成功打开。真实删除（非 DryRun）前必须确认其为 true，否则禁止执行删除。</summary>
        public bool IsAvailable { get { return _writer != null; } }
        public string ErrorMessage { get; private set; }
        public bool HasWriteError { get; private set; }

        public FileAuditSink(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                ConfigStore.RotateAuditIfNeeded(path, ConfigStore.MaxAuditBytes);
                // FileShare.ReadWrite 允许并发读取日志与其它审计追加，不再因为自身共享限制导致写入失败。
                FileStream fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(fs, new UTF8Encoding(false));
                _writer.AutoFlush = true;
            }
            catch (Exception ex)
            {
                _writer = null;
                ErrorMessage = ex.Message;
            }
        }

        public void Write(string line)
        {
            if (_writer == null || string.IsNullOrEmpty(line)) return;
            lock (_lockObj)
            {
                try
                {
                    if (_writer == null) { HasWriteError = true; return; }
                    string stamped = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + line.Replace("\r", " ").Replace("\n", " ");
                    _writer.WriteLine(stamped);
                }
                catch { HasWriteError = true; }
            }
        }

        public void Dispose()
        {
            lock (_lockObj)
            {
                try { if (_writer != null) _writer.Dispose(); } catch { }
                _writer = null;
            }
        }
    }

    /// <summary>
    /// 本地持久化：设置、历史记录、审计日志。全部保存在程序旁的 QingJing-data 目录；
    /// 若程序目录不可写，则退回 %LOCALAPPDATA%\QingJing\data。不写注册表、不联网。
    /// </summary>
    public class ConfigStore
    {
        public const int MaxHistoryEntries = 100;
        public const long MaxAuditBytes = 8L * 1024L * 1024L;
        private static readonly object _auditRotateLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private readonly object _fileLock = new object();

        public string DataDirectory { get; private set; }
        public string SettingsPath { get { return Path.Combine(DataDirectory, "settings.json"); } }
        public string HistoryPath { get { return Path.Combine(DataDirectory, "history.json"); } }
        public string AuditPath { get { return Path.Combine(DataDirectory, "audit.log"); } }

        /// <summary>已有配置文件但读取/解析失败（fail-closed）：调用方必须禁止真实清理与内存整理，不得静默使用空保护名单。</summary>
        public bool SettingsLoadFailed { get; private set; }

        static ConfigStore()
        {
            Json.MaxJsonLength = int.MaxValue;
            Json.RecursionLimit = 100;
        }

        public ConfigStore(string dataDirectory)
        {
            if (string.IsNullOrEmpty(dataDirectory)) throw new ArgumentNullException("dataDirectory");
            DataDirectory = dataDirectory;
        }

        public static string ResolvePortableDirectory(string appDirectory)
        {
            string preferred = Path.Combine(appDirectory, "QingJing-data");
            if (TryPrepareWritableDirectory(preferred)) return preferred;
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QingJing", "data");
            if (TryPrepareWritableDirectory(fallback)) return fallback;
            return preferred;
        }

        private static bool TryPrepareWritableDirectory(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok", Utf8NoBom);
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        public SettingsData LoadSettings()
        {
            SettingsData s = null;
            bool settingsExisted = File.Exists(SettingsPath);
            bool readFailed = false;
            lock (_fileLock)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        if (File.Exists(SettingsPath))
                        {
                            string json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                            try
                            {
                                s = Json.Deserialize<SettingsData>(json);
                            }
                            catch (Exception)
                            {
                                // 只有确认 JSON 内容本身损坏才隔离；隔离后优先从保留的 .bak 恢复白名单与保护进程。
                                QuarantineFile(SettingsPath);
                                s = TryReadSettingsBackup(SettingsPath + ".bak");
                                if (s != null)
                                    AppendAudit("CONFIG_RECOVERED\t从 settings.json.bak 恢复设置与白名单");
                            }
                        }
                        break; // 已成功读取文件（或文件不存在），不再重试
                    }
                    catch (IOException)
                    {
                        readFailed = true;
                        // 文件被另一实例或杀毒软件短暂占用：绝不重命名用户的好设置文件，稍后重试。
                        if (attempt < 2) Thread.Sleep(60);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        readFailed = true;
                        if (attempt < 2) Thread.Sleep(60);
                    }
                }
            }
            // 配置文件确实存在但读取/解析失败：标记 fail-closed，由调用方禁止真实操作；不在这里静默当作空名单。
            SettingsLoadFailed = readFailed && settingsExisted && s == null;
            if (s == null) s = new SettingsData();
            if (string.IsNullOrEmpty(s.Theme) || (s.Theme != "light" && s.Theme != "dark" && s.Theme != "system")) s.Theme = "system";
            if (s.FontScale != "normal" && s.FontScale != "large" && s.FontScale != "xlarge") s.FontScale = "large";
            if (s.Whitelist == null) s.Whitelist = new List<string>();
            List<string> cleaned = new List<string>();
            foreach (string w in s.Whitelist)
            {
                string n = SafetyValidator.NormalizePath(w);
                if (n != null && !ContainsIgnoreCase(cleaned, n)) cleaned.Add(n);
            }
            s.Whitelist = cleaned;
            if (s.ProtectedProcesses == null) s.ProtectedProcesses = new List<string>();
            List<string> procs = new List<string>();
            foreach (string raw in s.ProtectedProcesses)
            {
                string canonical;
                if (!MemoryReleaser.TryNormalizeProtectedProcess(raw, out canonical)) continue;
                if (!ContainsIgnoreCase(procs, canonical)) procs.Add(canonical);
            }
            s.ProtectedProcesses = procs;
            return s;
        }

        public void SaveSettings(SettingsData settings)
        {
            if (settings == null) return;
            lock (_fileLock)
            {
                EnsureDirectory();
                WriteAtomic(SettingsPath, Json.Serialize(settings));
            }
        }

        private static SettingsData TryReadSettingsBackup(string bakPath)
        {
            try
            {
                if (!File.Exists(bakPath)) return null;
                string json = File.ReadAllText(bakPath, Encoding.UTF8);
                return Json.Deserialize<SettingsData>(json);
            }
            catch { return null; }
        }

        public List<HistoryEntry> LoadHistory()
        {
            lock (_fileLock)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        if (!File.Exists(HistoryPath)) return new List<HistoryEntry>();
                        string json = File.ReadAllText(HistoryPath, Encoding.UTF8);
                        List<HistoryEntry> list;
                        try
                        {
                            list = Json.Deserialize<List<HistoryEntry>>(json);
                        }
                        catch (Exception)
                        {
                            QuarantineFile(HistoryPath);
                            return new List<HistoryEntry>();
                        }
                        if (list == null) return new List<HistoryEntry>();
                        foreach (HistoryEntry e in list)
                        {
                            if (e == null) continue;
                            if (e.SkippedReasons == null) e.SkippedReasons = new Dictionary<string, int>();
                            if (e.Categories == null) e.Categories = new List<HistoryCategory>();
                            foreach (HistoryCategory c in e.Categories)
                            {
                                if (c == null) continue;
                                if (c.SkippedReasons == null) c.SkippedReasons = new Dictionary<string, int>();
                                if (c.SamplePaths == null) c.SamplePaths = new List<string>();
                            }
                        }
                        list.RemoveAll(delegate(HistoryEntry x) { return x == null; });
                        if (list.Count > ConfigStore.MaxHistoryEntries)
                            list.RemoveRange(ConfigStore.MaxHistoryEntries, list.Count - ConfigStore.MaxHistoryEntries);
                        return list;
                    }
                    catch (IOException)
                    {
                        // 瞬时文件占用：返回空列表供本次展示，但不移动、不删除用户的 history.json。
                        if (attempt < 2) Thread.Sleep(60);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (attempt < 2) Thread.Sleep(60);
                    }
                }
                return new List<HistoryEntry>();
            }
        }

        public void SaveHistory(List<HistoryEntry> entries)
        {
            lock (_fileLock)
            {
                EnsureDirectory();
                List<HistoryEntry> trimmed = entries ?? new List<HistoryEntry>();
                if (trimmed.Count > MaxHistoryEntries) trimmed = trimmed.GetRange(0, MaxHistoryEntries);
                WriteAtomic(HistoryPath, Json.Serialize(trimmed));
            }
        }

        public void AppendAudit(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (_fileLock)
            {
                try
                {
                    EnsureDirectory();
                    RotateAuditIfNeeded(AuditPath, MaxAuditBytes);
                    string stamped = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + line.Replace("\r", " ").Replace("\n", " ") + Environment.NewLine;
                    File.AppendAllText(AuditPath, stamped, Utf8NoBom);
                }
                catch { /* 审计日志写入失败不应中断清理流程的收尾 */ }
            }
        }

        /// <summary>
        /// 审计日志体积保护：超过阈值时滚动到 audit.log.1（最多保留当前 + 上一份，合计约 2×阈值）。
        /// 防止长期逐文件记录 DELETED/SKIP 让 audit.log 涨到几百 MB，反而变成磁盘负担。
        /// </summary>
        public static bool RotateAuditIfNeeded(string path, long maxBytes)
        {
            if (string.IsNullOrEmpty(path) || maxBytes <= 0) return false;
            lock (_auditRotateLock)
            {
                try
                {
                    if (!File.Exists(path)) return false;
                    if (new FileInfo(path).Length < maxBytes) return false;
                    string rotated = path + ".1";
                    if (File.Exists(rotated)) File.Delete(rotated);
                    File.Move(path, rotated);
                    return true;
                }
                catch { return false; }
            }
        }

        private void EnsureDirectory()
        {
            if (!string.IsNullOrEmpty(DataDirectory)) Directory.CreateDirectory(DataDirectory);
        }

        private static void WriteAtomic(string path, string content)
        {
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            File.WriteAllText(tmp, content, Utf8NoBom);
            string bak = path + ".bak";
            try
            {
                if (!File.Exists(path))
                {
                    File.Move(tmp, path);
                }
                else
                {
                    // 原子替换并保留一份 .bak 副本（不再删除 .bak，供 settings 损坏恢复）。
                    bool replaced = false;
                    for (int attempt = 0; attempt < 3 && !replaced; attempt++)
                    {
                        try { File.Replace(tmp, path, bak, true); replaced = true; }
                        catch (FileNotFoundException) { break; }
                        catch (PlatformNotSupportedException) { break; } // FAT32 / exFAT 不支持 ReplaceFile
                        catch (IOException) { if (attempt < 2) Thread.Sleep(60); }
                    }
                    if (!replaced && File.Exists(tmp))
                    {
                        // exFAT 移动硬盘等不支持原子替换的文件系统：保留旧内容到 .bak，再重试覆盖复制。
                        try { if (File.Exists(path) && !File.Exists(bak)) File.Copy(path, bak, true); } catch { }
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            try { File.Copy(tmp, path, true); break; }
                            catch (IOException) { if (attempt < 2) Thread.Sleep(60); else throw; }
                        }
                    }
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static void QuarantineFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                string bad = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Move(path, bad);
            }
            catch { }
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            foreach (string s in list) if (string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}