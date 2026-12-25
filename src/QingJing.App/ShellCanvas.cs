using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic;
using QingJing.Core;

namespace QingJing.App
{
    public enum Page { Clean, Memory, Records }
    public enum CleanPhase { Idle, Scanning, Preview, Cleaning, Result }
    public enum MemoryPhase { Ready, Releasing, Done }
    public enum ModalKind { None, ConfirmClean, CategoryDetail, AdminInfo, SafetyInfo, MemoryPlan, RecordDetail, ConfirmClearHistory, AdminPurgeConfirm, Quarantine, ConfirmClearQuarantine }

    public partial class ShellCanvas : Control
    {
        private class Hit
        {
            public string Id;
            public RectangleF Rect;
            public Action Action;
            public bool Enabled;
            public bool Hand;
        }

        private class LiveScanInfo
        {
            public int FilesFound;
            public long BytesFound;
            public CategoryScanResult Completed;
        }

        private static readonly List<CategoryDefinition> AllDefinitions = CleanCategories.BuildDefinitions();

        private readonly ConfigStore _store;
        private SettingsData _settings;
        private Palette _pal;
        private string _resolvedTheme = "light";
        private Page _page = Page.Clean;
        private CleanPhase _cleanPhase = CleanPhase.Idle;
        private MemoryPhase _memPhase = MemoryPhase.Ready;
        private ModalKind _modal = ModalKind.None;

        private readonly List<Hit> _hits = new List<Hit>();
        private string _hoverId = "";
        private string _pressedId = "";
        private PointF _mouse;
        private RectangleF? _hitClip;

        private UiPainter _ui;
        private readonly Dictionary<string, Font> _fontCache = new Dictionary<string, Font>();
        private float _w, _h, _s;
        private float _scaleOverride;
        private DateTime _now = DateTime.UtcNow;

        // 垃圾清理状态
        private ScanReport _scanReport;
        private HashSet<CategoryKind> _selected = new HashSet<CategoryKind>();
        private bool _pendingDryRun;
        private bool _ackHighRisk;
        private bool _activeDryRun;
        private CancellationTokenSource _scanCts;
        private int _scanGen;
        private int _cleanGen;
        private string _scanCatName = "";
        private string _scanPath = "";
        private double _scanFraction;
        private int _scanFiles;
        private long _scanBytes;
        private readonly Dictionary<CategoryKind, LiveScanInfo> _liveScan = new Dictionary<CategoryKind, LiveScanInfo>();
        private CleanReport _lastClean;
        private double _cleanFraction;
        private string _cleanCatName = "";
        private string _cleanPath = "";
        private int _cleanDone;
        private int _cleanTotal;
        private long _cleanBytes;
        private double _cleanScroll;
        private double _cleanScrollMax;

        // 内存状态
        private readonly MemoryReleaser _releaser = new MemoryReleaser();
        private MemorySnapshot _memSnap;
        private MemoryReleaseResult _lastMem;
        private bool _memBusy;
        private bool _adminPurgeApproved;
        private CancellationTokenSource _memCts;
        private bool _memCancelRequested;
        private CancellationTokenSource _cleanCts;
        private bool _cleanCancelRequested;
        private QuarantineSummary _quarantineSummary;
        private bool _quarantineBusy;
        private int _quarantinePage;

        private string QuarantineDirectory
        {
            get { return Path.Combine(_store.DataDirectory, "Quarantine"); }
        }

        private QuarantineService _quarantineService;
        private readonly object _quarantineServiceGate = new object();

        /// <summary>UI 侧共享同一隔离区服务实例：摘要读取与还原/清空动作共用内部锁，避免跨实例并发重写索引。</summary>
        private QuarantineService GetQuarantineService()
        {
            lock (_quarantineServiceGate)
            {
                if (_quarantineService == null)
                    _quarantineService = new QuarantineService(QuarantineDirectory, delegate(string line) { _store.AppendAudit(line); });
                return _quarantineService;
            }
        }

        // 记录与设置
        private List<HistoryEntry> _history = new List<HistoryEntry>();
        private string _recordFilter = "all";
        private double _recordsScroll;
        private double _recordsScrollMax;
        private double _whiteScroll;
        private double _whiteScrollMax;
        private double _settingsScroll;
        private double _settingsScrollMax;
        private double _memScroll;
        private double _memScrollMax;
        private bool _modalFitActive;
        private float _modalFitK = 1f, _modalFitOffX, _modalFitOffY;
        private GraphicsState _modalFitState;
        private CategoryScanResult _detailCat;
        private HistoryEntry _detailEntry;

        // 动画
        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer _memTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer _trimTimer = new System.Windows.Forms.Timer();
        private double _ringCur;
        private double _ringFrom;
        private double _ringTo;
        private bool _ringAnimating;
        private DateTime _ringStart = DateTime.MinValue;
        private double _ringMs = 480;
        private string _toastText = "";
        private DateTime _toastUntil = DateTime.MinValue;
        private DateTime _toastStart = DateTime.MinValue;

        // macOS 风格侧边栏与滑动选中指示条
        private const float SidebarW = 200f;
        private const float ContentX = 224f;
        private double _navIndY = 92;
        private double _navFromY = 118;
        private double _navToY = 118;
        private DateTime _navStart = DateTime.MinValue;
        private bool _navAnimating;

        // 内存释放候选计划
        private MemoryPlan _memPlan;
        private bool _memPlanBusy;
        private bool _memPlanPending;
        private int _planGen;
        private int _memTickCount;
        private int _whiteTab; // 0 = 排除目录，1 = 保护进程

        // 供 MainForm 调用
        public Action OnRequestMinimize;
        public Action OnRequestMaximize;
        public Action OnRequestClose;
        public Action OnRequestQuit;
        public Action OnTrayPreferenceChanged;
        public Func<bool> IsMaximizedFunc;
        public Action OnUserActivity;

        public SettingsData Settings { get { return _settings; } }

        public ShellCanvas(ConfigStore store, SettingsData settings, string initialPage)
        {
            _store = store;
            _settings = settings ?? new SettingsData();
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Opaque | ControlStyles.Selectable, true);
            UpdateStyles();
            BackColor = Color.FromArgb(248, 250, 253);
            TabStop = false;

            _resolvedTheme = ThemeManager.Resolve(_settings.Theme);
            _pal = ThemeManager.PaletteFor(_resolvedTheme);
            _page = ParsePage(initialPage);
            _navIndY = NavItemY(_page);
            _navFromY = _navIndY;
            _navToY = _navIndY;

            try { _history = _store.LoadHistory(); } catch { _history = new List<HistoryEntry>(); }
            try { _memSnap = MemoryReleaser.GetSnapshot(); } catch { _memSnap = null; }
            if (_memSnap != null) _ringCur = _memSnap.UsedPercent / 100.0;

            _uiTimer.Interval = 33;
            _uiTimer.Tick += delegate { OnUiTick(); };
            _memTimer.Interval = 4000;
            _memTimer.Tick += delegate { OnMemTick(); };
            _trimTimer.Interval = 1600;
            _trimTimer.Tick += delegate
            {
                _trimTimer.Stop();
                // 仅在自身工作集明显偏大（超过 64MB）时才在空闲后整理，避免普通占用下把界面代码页换出造成点击卡顿。
                MemoryReleaser.TrimSelfWorkingSetIfLarge(64L * 1024 * 1024);
            };
            ScheduleSelfTrim();
        }

        /// <summary>界面首次绘制或切换页面后，稍等片刻把已不再使用的临时页面归还系统（只整理本进程自身）。</summary>
        private void ScheduleSelfTrim()
        {
            try { _trimTimer.Stop(); _trimTimer.Interval = 1600; _trimTimer.Start(); } catch { }
        }

        private static Page ParsePage(string s)
        {
            if (string.Equals(s, "memory", StringComparison.OrdinalIgnoreCase)) return Page.Memory;
            if (string.Equals(s, "records", StringComparison.OrdinalIgnoreCase)) return Page.Records;
            return Page.Clean;
        }

        public Page CurrentPage { get { return _page; } }
        public bool IsBusy { get { return _cleanPhase == CleanPhase.Cleaning || _memBusy; } }
        public bool IsCriticalBusy { get { return _cleanPhase == CleanPhase.Cleaning || _memBusy; } }

        public void NotifyBusyCloseBlocked()
        {
            if (_cleanPhase == CleanPhase.Cleaning) ShowToast("正在清理中，请等待完成后再关闭窗口");
            else if (_memBusy) ShowToast("正在释放内存，请等待完成后再关闭窗口");
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { _uiTimer.Stop(); _uiTimer.Dispose(); } catch { }
            try { _memTimer.Stop(); _memTimer.Dispose(); } catch { }
            try { _trimTimer.Stop(); _trimTimer.Dispose(); } catch { }
            try { DisposeCts(ref _scanCts); } catch { }
            try { DisposeCts(ref _cleanCts); } catch { }
            try { DisposeCts(ref _memCts); } catch { }
            ClearFontCache();
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _uiTimer.Dispose(); _memTimer.Dispose(); _trimTimer.Dispose(); } catch { }
                ClearFontCache();
            }
            base.Dispose(disposing);
        }

        private void ClearFontCache()
        {
            try
            {
                foreach (Font f in _fontCache.Values) { try { f.Dispose(); } catch { } }
                _fontCache.Clear();
            }
            catch { }
        }

        private static void DisposeCts(ref CancellationTokenSource cts)
        {
            if (cts == null) return;
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
            cts = null;
        }

        // ---------------- 定时器与动画 ----------------

        private void KickUi()
        {
            if (!_uiTimer.Enabled) _uiTimer.Start();
        }

        private bool NeedsUiTick(DateTime now)
        {
            if (_cleanPhase == CleanPhase.Scanning || _cleanPhase == CleanPhase.Cleaning || _memBusy) return true;
            if (_ringAnimating || _navAnimating) return true;
            if (_toastUntil > now) return true;
            return false;
        }

        private void OnUiTick()
        {
            DateTime now = DateTime.UtcNow;
            AdvanceAnimations(now);
            Invalidate();
            if (!NeedsUiTick(now)) _uiTimer.Stop();
        }

        private void AdvanceAnimations(DateTime now)
        {
            if (_ringAnimating)
            {
                double t = (now - _ringStart).TotalMilliseconds / Math.Max(1.0, _ringMs);
                if (t >= 1.0)
                {
                    _ringCur = _ringTo;
                    _ringAnimating = false;
                }
                else
                {
                    if (t < 0) t = 0;
                    double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                    _ringCur = _ringFrom + (_ringTo - _ringFrom) * ease;
                }
            }
            if (_navAnimating)
            {
                double t = (now - _navStart).TotalMilliseconds / 280.0;
                if (t >= 1.0)
                {
                    _navIndY = _navToY;
                    _navAnimating = false;
                }
                else
                {
                    if (t < 0) t = 0;
                    double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
                    _navIndY = _navFromY + (_navToY - _navFromY) * ease;
                }
            }
            if (!string.IsNullOrEmpty(_toastText) && _toastUntil <= now)
            {
                _toastText = "";
            }
        }

        private float NavItemY(Page p)
        {
            int i = p == Page.Clean ? 0 : (p == Page.Memory ? 1 : 2);
            return 92 + i * 42;
        }

        private void AnimateNav(Page p)
        {
            double target = NavItemY(p);
            if (Math.Abs(target - _navIndY) < 0.5) { _navIndY = target; return; }
            _navFromY = _navIndY;
            _navToY = target;
            _navStart = DateTime.UtcNow;
            _navAnimating = true;
        }

        private void AnimateRingTo(double target, double ms)
        {
            if (target < 0) target = 0;
            if (target > 1) target = 1;
            _ringFrom = _ringCur;
            _ringTo = target;
            _ringMs = Math.Max(60, ms);
            _ringStart = DateTime.UtcNow;
            _ringAnimating = true;
            KickUi();
        }

        private void SetRingNow(double value)
        {
            if (value < 0) value = 0;
            if (value > 1) value = 1;
            _ringCur = value;
            _ringTo = value;
            _ringFrom = value;
            _ringAnimating = false;
        }

        private void ShowToast(string text)
        {
            _toastText = text ?? "";
            _toastStart = DateTime.UtcNow;
            _toastUntil = _toastStart.AddMilliseconds(2800);
            KickUi();
            Invalidate();
        }

        // ---------------- 主题、设置、页面 ----------------

        private void SaveSettingsSafe()
        {
            // 本次启动时配置文件读取失败（fail-closed）：内存里只是默认空名单，绝不能用它覆盖用户磁盘上的原配置
            // （否则一次主题/字号切换就会把原有白名单与保护名单永久清空）。
            if (_store.SettingsLoadFailed)
            {
                ShowToast("设置文件本次读取失败，为避免覆盖原配置，本次修改不会保存");
                return;
            }
            try { _store.SaveSettings(_settings); }
            catch (Exception ex) { ShowToast("设置保存失败：" + ex.Message); }
        }

        private void ApplyTheme()
        {
            _resolvedTheme = ThemeManager.Resolve(_settings.Theme);
            _pal = ThemeManager.PaletteFor(_resolvedTheme);
            BackColor = _pal.Bg1;
            Invalidate();
        }

        private void ToggleQuickTheme()
        {
            _settings.Theme = _resolvedTheme == "light" ? "dark" : "light";
            SaveSettingsSafe();
            ApplyTheme();
        }

        private void SetThemeSetting(string value)
        {
            if (_settings.Theme == value) return;
            _settings.Theme = value;
            SaveSettingsSafe();
            ApplyTheme();
        }

        private void SetFontScaleSetting(string mode)
        {
            if (_settings.FontScale == mode) return;
            _settings.FontScale = mode;
            UiMetrics.SetFontScale(mode);
            ClearFontCache();
            SaveSettingsSafe();
            ShowToast("界面字号已调整为" + (mode == "normal" ? "标准" : mode == "xlarge" ? "更大" : "大"));
            Invalidate();
        }

        private void ToggleDryRunSetting()
        {
            _settings.DryRun = !_settings.DryRun;
            SaveSettingsSafe();
            Invalidate();
        }

        private void ToggleTraySetting()
        {
            _settings.TrayMode = !_settings.TrayMode;
            SaveSettingsSafe();
            if (OnTrayPreferenceChanged != null) OnTrayPreferenceChanged();
            ShowToast(_settings.TrayMode ? "已开启托盘：关闭窗口后会留在通知区域" : "已关闭托盘：关闭窗口即完全退出");
            Invalidate();
        }

        private void ToggleRecoverableSetting()
        {
            _settings.RecoverableClean = !_settings.RecoverableClean;
            SaveSettingsSafe();
            ShowToast(_settings.RecoverableClean
                ? "已开启可恢复清理：垃圾先移入隔离区，7 天内可还原"
                : "已关闭可恢复清理：垃圾文件将直接永久删除（不可还原），请谨慎");
            Invalidate();
        }

        // ---------------- 隔离区与还原管理 ----------------

        private void RefreshQuarantineSummaryAsync()
        {
            QuarantineService qs = GetQuarantineService();
            Task.Run(delegate
            {
                QuarantineSummary summary = null;
                try { summary = qs.GetSummary(); } catch { }
                PostToUi(delegate
                {
                    if (summary != null) _quarantineSummary = summary;
                    Invalidate();
                });
            });
        }

        private void OpenQuarantineManager()
        {
            if (_cleanPhase == CleanPhase.Cleaning || _memBusy)
            {
                ShowToast("正在执行清理或内存整理，请完成或停止后再操作隔离区");
                return;
            }
            _quarantinePage = 0;
            OpenModal(ModalKind.Quarantine);
            RefreshQuarantineSummaryAsync();
        }

        private void RunQuarantineAction(string mode, string arg)
        {
            if (_quarantineBusy) return;
            if (_cleanPhase == CleanPhase.Cleaning || _memBusy) { ShowToast("清理或内存整理进行中，暂不能操作隔离区"); return; }
            _quarantineBusy = true;
            QuarantineService qs = GetQuarantineService();
            Task.Run(delegate
            {
                QuarantineRestoreResult rr = null;
                QuarantinePurgeResult pr = null;
                QuarantineSummary after = null;
                try
                {
                    if (mode == "clear") pr = qs.ClearAll();
                    else if (mode == "batch") rr = qs.RestoreBatch(arg);
                    else if (mode == "one") rr = qs.RestoreById(arg);
                    else rr = qs.RestoreAll();
                    after = qs.GetSummary();
                }
                catch (Exception ex)
                {
                    PostToUi(delegate
                    {
                        _quarantineBusy = false;
                        ShowToast("隔离区操作未完成：" + Fmt.Elide(ex.Message, 32));
                        Invalidate();
                    });
                    return;
                }
                PostToUi(delegate
                {
                    _quarantineBusy = false;
                    if (after != null) _quarantineSummary = after;
                    if (mode == "clear")
                    {
                        OpenModal(ModalKind.Quarantine);
                        ShowToast(pr != null && pr.RemovedCount > 0 ? "已永久清空隔离区副本，释放 " + Fmt.Bytes(pr.FreedBytes) : "隔离区已清空");
                    }
                    else
                    {
                        ShowToast(rr != null ? rr.ToSummaryText() : "还原未完成");
                    }
                    Invalidate();
                });
            });
        }

        private void CancelClean()
        {
            if (_cleanPhase != CleanPhase.Cleaning || _cleanCancelRequested) return;
            _cleanCancelRequested = true;
            try { if (_cleanCts != null) _cleanCts.Cancel(); } catch { }
            ShowToast("正在安全停止清理：已处理的项保留记录，未处理的不再继续");
            Invalidate();
        }

        private void CancelMemoryRelease()
        {
            if (!_memBusy || _memCancelRequested) return;
            _memCancelRequested = true;
            try { if (_memCts != null) _memCts.Cancel(); } catch { }
            ShowToast("正在停止剩余内存整理…");
            Invalidate();
        }

        private void SwitchPage(Page p)
        {
            if (IsBusy) return;
            if (_page == p) return;
            AnimateNav(p);
            _page = p;
            _hoverId = "";
            _pressedId = "";
            _cleanScroll = 0;
            _recordsScroll = 0;
            _whiteScroll = 0;
            _settingsScroll = 0;
            _memScroll = 0;
            _whiteTab = 0;
            if (p == Page.Records)
            {
                try { _history = _store.LoadHistory(); } catch { }
                RefreshQuarantineSummaryAsync();
            }
            if (p == Page.Memory)
            {
                RefreshMemoryImmediate();
                RefreshMemoryPlanAsync();
            }
            if (p == Page.Clean)
            {
                SyncRingForClean(false);
            }
            EnsureMemTimer();
            ScheduleSelfTrim();
            KickUi();
            Invalidate();
        }

        private void EnsureMemTimer()
        {
            bool run = _page == Page.Memory && Visible && !_memBusy && FindForm() != null && FindForm().WindowState != FormWindowState.Minimized;
            if (run) { if (!_memTimer.Enabled) _memTimer.Start(); }
            else { if (_memTimer.Enabled) _memTimer.Stop(); }
        }

        public void OnFormVisibilityChanged()
        {
            bool wasRunning = _memTimer.Enabled;
            EnsureMemTimer();
            // 从最小化 / 托盘恢复时立刻刷新一次快照，并让下一拍（4 秒后）补齐候选计划，而不是最多空等 12 秒。
            if (!wasRunning && _memTimer.Enabled)
            {
                RefreshMemoryImmediate();
                _memTickCount = 2;
                Invalidate();
            }
        }

        private void RefreshMemoryImmediate()
        {
            try
            {
                MemorySnapshot s = MemoryReleaser.GetSnapshot();
                _memSnap = s;
                if (!_ringAnimating) SetRingNow(s.UsedPercent / 100.0);
            }
            catch { }
        }

        private void RefreshMemoryPlanAsync()
        {
            // 上一轮规划还没结束时只记下“需要再来一次”，等它收尾后补刷，避免白名单/保护名单更新被吞掉。
            if (_memPlanBusy) { _memPlanPending = true; return; }
            _memPlanBusy = true;
            _memPlanPending = false;
            _planGen++;
            int gen = _planGen;
            List<string> wl = _settings.ProtectedProcesses != null ? new List<string>(_settings.ProtectedProcesses) : new List<string>();
            Task.Run<MemoryPlan>(delegate
            {
                MemoryPlan built = _releaser.BuildPlan(wl);
                // 规划过程会临时枚举全部进程；只有自身工作集超过 20MB 时才做一次回收，避免每 12 秒强制 GC 造成抖动。
                MemoryReleaser.TrimSelfWorkingSetIfLarge(20L * 1024 * 1024);
                return built;
            })
                .ContinueWith(delegate(Task<MemoryPlan> t)
                {
                    PostToUi(delegate
                    {
                        _memPlanBusy = false;
                        if (gen == _planGen && !_memPlanPending)
                        {
                            if (!t.IsFaulted && t.Result != null)
                            {
                                _memPlan = t.Result;
                                if (_page == Page.Memory && !_memBusy) Invalidate();
                            }
                            else if (t.Exception != null)
                            {
                                // 观察后台异常，避免未观察任务异常污染进程；候选计划下次自动重试。
                                GC.KeepAlive(t.Exception);
                            }
                        }
                        if (_memPlanPending && _page == Page.Memory && !_memBusy)
                        {
                            _memPlanPending = false;
                            RefreshMemoryPlanAsync();
                        }
                        else if (_page != Page.Memory) _memPlanPending = false;
                    });
                });
        }

        private void OnMemTick()
        {
            if (_page != Page.Memory || _memBusy || _ringAnimating) return;
            try
            {
                MemorySnapshot s = MemoryReleaser.GetSnapshot();
                bool changed = _memSnap == null
                    || Math.Abs(s.UsedPercent - _memSnap.UsedPercent) >= 0.004
                    || Math.Abs(s.AvailableBytes - _memSnap.AvailableBytes) >= 16L * 1024 * 1024;
                if (changed)
                {
                    _memSnap = s;
                    SetRingNow(s.UsedPercent / 100.0);
                    Invalidate();
                }
            }
            catch { }
            if (!_memPlanBusy)
            {
                _memTickCount++;
                // 快照每 4 秒刷新；候选进程计划约每 12 秒刷新一次，减少枚举进程带来的内存与 CPU 抖动。
                if (_memTickCount % 3 == 0) RefreshMemoryPlanAsync();
            }
        }

        // ---------------- 命中区域与鼠标 ----------------

        private void AddHit(string id, float x, float y, float w, float h, Action action, bool enabled, bool hand)
        {
            Hit hit = new Hit();
            hit.Id = id;
            if (_modalFitActive && _modalFitK < 0.999f)
            {
                hit.Rect = new RectangleF(x * _modalFitK + _modalFitOffX, y * _modalFitK + _modalFitOffY, w * _modalFitK, h * _modalFitK);
            }
            else hit.Rect = new RectangleF(x, y, w, h);
            // 可滚动区域只把当前可见部分纳入命中，避免滚出视口的按钮仍能被点到
            if (_hitClip.HasValue)
            {
                RectangleF clip = _hitClip.Value;
                float left = Math.Max(hit.Rect.Left, clip.Left);
                float top = Math.Max(hit.Rect.Top, clip.Top);
                float right = Math.Min(hit.Rect.Right, clip.Right);
                float bottom = Math.Min(hit.Rect.Bottom, clip.Bottom);
                if (right <= left || bottom <= top) return;
                hit.Rect = new RectangleF(left, top, right - left, bottom - top);
            }
            hit.Action = action;
            hit.Enabled = enabled;
            hit.Hand = hand;
            _hits.Add(hit);
        }

        /// <summary>设置当前命中裁剪区域（逻辑坐标）；返回上一级区域，由调用方恢复。</summary>
        private RectangleF? PushHitClip(float x, float y, float w, float h)
        {
            RectangleF? old = _hitClip;
            _hitClip = new RectangleF(x, y, w, h);
            return old;
        }

        private void PopHitClip(RectangleF? old)
        {
            _hitClip = old;
        }

        private void AddHit(string id, float x, float y, float w, float h, Action action)
        {
            AddHit(id, x, y, w, h, action, true, true);
        }

        private Hit HitAt(PointF p)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                Hit hit = _hits[i];
                if (hit.Rect.Contains(p)) return hit;
            }
            return null;
        }

        private PointF ToLogical(Point pt)
        {
            float s = CurrentScale;
            return new PointF(pt.X / s, pt.Y / s);
        }

        private float CurrentScale
        {
            get { return _scaleOverride > 0 ? _scaleOverride : UiMetrics.ComputeScale(DeviceDpi, ClientSize.Width, ClientSize.Height); }
        }

        private void UpdateHover(PointF p)
        {
            Hit h = HitAt(p);
            string newHover = h != null && h.Enabled ? h.Id : "";
            Cursor newCursor = h != null && h.Enabled && h.Hand ? Cursors.Hand : Cursors.Default;
            if (Cursor != newCursor) Cursor = newCursor;
            if (newHover != _hoverId)
            {
                _hoverId = newHover;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = ToLogical(e.Location);
            UpdateHover(_mouse);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverId != "")
            {
                _hoverId = "";
                Invalidate();
            }
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            _mouse = ToLogical(e.Location);
            Hit hit = HitAt(_mouse);
            if (hit != null && hit.Enabled)
            {
                _pressedId = hit.Id;
                return;
            }
            _pressedId = "";
            // 空白标题栏区域：拖动窗口；双击最大化/还原。
            bool inTitleZone = _mouse.Y < 46 || (_mouse.X < SidebarW && _mouse.Y < _h - 150);
            if (hit == null && inTitleZone && _modal == ModalKind.None)
            {
                if (e.Clicks == 2)
                {
                    if (OnRequestMaximize != null) OnRequestMaximize();
                }
                else
                {
                    NativeMethodsShim.ReleaseCaptureCall();
                    NativeMethodsShim.SendMessageCall(Handle, 0x00A1, (IntPtr)2, IntPtr.Zero);
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            PointF p = ToLogical(e.Location);
            Hit hit = HitAt(p);
            string pressed = _pressedId;
            _pressedId = "";
            if (hit != null && hit.Enabled && hit.Id == pressed && hit.Action != null)
            {
                try { hit.Action(); }
                catch (Exception ex) { ShowToast("操作没有完成：" + ex.Message); }
                // 动作可能切换页面或打开弹窗，旧的热区与悬停状态已经失效；清空后由下一次鼠标移动重新计算。
                _hoverId = "";
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_modal != ModalKind.None) return;
            HandleWheelLogical(ToLogical(e.Location), Math.Sign(e.Delta));
        }

        private void HandleWheelLogical(PointF p, int dir)
        {
            if (dir == 0) return;
            if (_page == Page.Clean && p.Y > 180 && p.Y < _h - 80 && p.X > ContentX + 324)
            {
                if (_cleanScrollMax > 0)
                {
                    _cleanScroll = Clamp(_cleanScroll - dir * 62.0, 0, _cleanScrollMax);
                    Invalidate();
                }
            }
            else if (_page == Page.Memory && p.X > ContentX + 324 && _memScrollMax > 0)
            {
                _memScroll = Clamp(_memScroll - dir * 56.0, 0, _memScrollMax);
                Invalidate();
            }
            else if (_page == Page.Records)
            {
                float rightEdge = _w - 24 - 372;
                if (p.X < rightEdge - 8 && p.X > ContentX - 16 && _recordsScrollMax > 0)
                {
                    _recordsScroll = Clamp(_recordsScroll - dir * 70.0, 0, _recordsScrollMax);
                    Invalidate();
                }
                else if (p.X >= rightEdge - 8)
                {
                    if (_whiteScrollMax > 0 && p.Y < 390)
                    {
                        _whiteScroll = Clamp(_whiteScroll - dir * 38.0, 0, _whiteScrollMax);
                        Invalidate();
                    }
                    else if (_settingsScrollMax > 0)
                    {
                        _settingsScroll = Clamp(_settingsScroll - dir * 56.0, 0, _settingsScrollMax);
                        Invalidate();
                    }
                }
            }
        }

        private static double Clamp(double v, double lo, double hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        public bool HandleEscape()
        {
            if (_modal != ModalKind.None) { CloseModal(); return true; }
            if (_page == Page.Clean && _cleanPhase == CleanPhase.Scanning) { CancelScan(); return true; }
            return false;
        }

        public void HandleF5()
        {
            if (_modal == ModalKind.None && _page == Page.Clean && (_cleanPhase == CleanPhase.Idle || _cleanPhase == CleanPhase.Preview || _cleanPhase == CleanPhase.Result))
                StartScan();
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x0084;
            if (m.Msg == WM_NCHITTEST)
            {
                bool max = IsMaximizedFunc != null && IsMaximizedFunc();
                Form form = FindForm();
                if (!max && form != null)
                {
                    long lp = m.LParam.ToInt64();
                    int sx = unchecked((short)(lp & 0xFFFF));
                    int sy = unchecked((short)((lp >> 16) & 0xFFFF));
                    Rectangle b = form.Bounds;
                    int dpi = DeviceDpi;
                    int edge = Math.Max(5, (int)Math.Round(7 * dpi / 96f));
                    bool inX = sx >= b.Left && sx < b.Right;
                    bool inY = sy >= b.Top && sy < b.Bottom;
                    if (inX && inY)
                    {
                        bool left = sx < b.Left + edge;
                        bool right = sx >= b.Right - edge;
                        bool top = sy < b.Top + edge;
                        bool bottom = sy >= b.Bottom - edge;
                        if (left && top) { m.Result = (IntPtr)13; return; }
                        if (right && top) { m.Result = (IntPtr)14; return; }
                        if (left && bottom) { m.Result = (IntPtr)16; return; }
                        if (right && bottom) { m.Result = (IntPtr)17; return; }
                        if (left) { m.Result = (IntPtr)10; return; }
                        if (right) { m.Result = (IntPtr)11; return; }
                        if (top) { m.Result = (IntPtr)12; return; }
                        if (bottom) { m.Result = (IntPtr)15; return; }
                    }
                }
            }
            base.WndProc(ref m);
        }

        // ---------------- 垃圾清理：扫描与清理流程 ----------------

        private CategoryScanResult FindScan(CategoryKind kind)
        {
            if (_scanReport == null) return null;
            return _scanReport.Find(kind);
        }

        private double SelectedRatio()
        {
            if (_scanReport == null || _scanReport.TotalBytes <= 0) return 0;
            return (double)SelectedBytes() / _scanReport.TotalBytes;
        }

        private long SelectedBytes()
        {
            if (_scanReport == null) return 0;
            long sum = 0;
            foreach (CategoryScanResult c in _scanReport.Categories)
                if (_selected.Contains(c.Definition.Kind)) sum += c.TotalBytes;
            return sum;
        }

        private int SelectedCategoryCount()
        {
            if (_scanReport == null) return 0;
            int n = 0;
            foreach (CategoryScanResult c in _scanReport.Categories)
                if (_selected.Contains(c.Definition.Kind) && c.HasCleanable) n++;
            return n;
        }

        private int SelectedFileCount()
        {
            if (_scanReport == null) return 0;
            int n = 0;
            foreach (CategoryScanResult c in _scanReport.Categories)
                if (_selected.Contains(c.Definition.Kind)) n += c.TotalCount;
            return n;
        }

        private bool HasSelectedHighRisk()
        {
            if (_scanReport == null) return false;
            foreach (CategoryScanResult c in _scanReport.Categories)
                if (_selected.Contains(c.Definition.Kind) && c.Definition.Risk == RiskLevel.High && c.TotalCount > 0) return true;
            return false;
        }

        private void SyncRingForClean(bool animate)
        {
            double ratio = SelectedRatio();
            if (animate) AnimateRingTo(ratio, 460);
            else SetRingNow(ratio);
        }

        private void StartScan()
        {
            if (_cleanPhase == CleanPhase.Scanning || _cleanPhase == CleanPhase.Cleaning) return;
            _scanGen++;
            int gen = _scanGen;
            _cleanPhase = CleanPhase.Scanning;
            _scanReport = null;
            _selected.Clear();
            _liveScan.Clear();
            _lastClean = null;
            _cleanScroll = 0;
            _scanCatName = "准备扫描";
            _scanPath = "";
            _scanFraction = 0;
            _scanFiles = 0;
            _scanBytes = 0;
            SetRingNow(0);
            _scanCts = new CancellationTokenSource();
            CancellationToken ct = _scanCts.Token;
            KickUi();
            Invalidate();

            SafetyEnvironment env = SafetyEnvironment.CreateDefault(AppDomain.CurrentDomain.BaseDirectory, _store.DataDirectory);
            SafetyValidator validator = new SafetyValidator(env, _settings.Whitelist, DateTime.Now);
            ScanEngine engine = new ScanEngine(validator, new WindowsRecycleBinService(), ScanEngine.DefaultMaxFilesPerCategory);
            Progress<ScanProgress> progress = new Progress<ScanProgress>(delegate(ScanProgress p) { OnScanProgress(gen, p); });
            Task.Run<ScanReport>(delegate { return engine.ScanAll(progress, ct); })
                .ContinueWith(delegate(Task<ScanReport> t) { PostToUi(delegate { OnScanCompleted(gen, t); }); });
        }

        private void PostToUi(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch { }
        }

        private void OnScanProgress(int gen, ScanProgress p)
        {
            if (gen != _scanGen || _cleanPhase != CleanPhase.Scanning) return;
            LiveScanInfo info;
            if (!_liveScan.TryGetValue(p.Kind, out info))
            {
                info = new LiveScanInfo();
                _liveScan[p.Kind] = info;
            }
            if (p.Completed != null) info.Completed = p.Completed;
            info.FilesFound = p.FilesFound;
            info.BytesFound = p.BytesFound;
            _scanCatName = p.CategoryName;
            if (!string.IsNullOrEmpty(p.CurrentPath)) _scanPath = p.CurrentPath;
            _scanFraction = p.Fraction;
            _scanFiles = p.FilesFound;
            _scanBytes = p.BytesFound;
            Invalidate();
        }

        private void OnScanCompleted(int gen, Task<ScanReport> t)
        {
            if (gen != _scanGen || _cleanPhase != CleanPhase.Scanning) return;
            if (t.IsCanceled || (t.IsFaulted && t.Exception != null && t.Exception.GetBaseException() is OperationCanceledException))
            {
                _cleanPhase = CleanPhase.Idle;
                SetRingNow(0);
                Invalidate();
                return;
            }
            if (t.IsFaulted)
            {
                _cleanPhase = CleanPhase.Idle;
                SetRingNow(0);
                string msg = t.Exception != null ? t.Exception.GetBaseException().Message : "未知错误";
                ShowToast("扫描没有完成：" + Fmt.Elide(msg, 40));
                Invalidate();
                return;
            }
            _scanReport = t.Result;
            _selected = SelectionPolicy.GetDefaultSelection(_scanReport);
            _liveScan.Clear();
            _scanPath = "";
            _cleanPhase = CleanPhase.Preview;
            _ringCur = 0;
            AnimateRingTo(SelectedRatio(), 520);
            if (_scanReport.TotalCount == 0) ShowToast("扫描完成，没有找到可清理的缓存或临时文件");
            ScheduleSelfTrim();
            Invalidate();
            KickUi();
        }

        private void CancelScan()
        {
            if (_cleanPhase != CleanPhase.Scanning) return;
            _scanGen++;
            try { if (_scanCts != null) _scanCts.Cancel(); } catch { }
            _cleanPhase = CleanPhase.Idle;
            _scanReport = null;
            _selected.Clear();
            _liveScan.Clear();
            _scanCatName = "";
            _scanPath = "";
            _scanFraction = 0;
            SetRingNow(0);
            Invalidate();
        }

        private void ToggleCategory(CategoryKind kind)
        {
            if (_cleanPhase != CleanPhase.Preview || _scanReport == null) return;
            CategoryScanResult c = _scanReport.Find(kind);
            if (c == null || !c.HasCleanable || c.TotalCount <= 0) return;
            if (_selected.Contains(kind)) _selected.Remove(kind); else _selected.Add(kind);
            SyncRingForClean(true);
            Invalidate();
            KickUi();
        }

        private void ResetDefaultSelection()
        {
            if (_cleanPhase != CleanPhase.Preview || _scanReport == null) return;
            _selected = SelectionPolicy.GetDefaultSelection(_scanReport);
            SyncRingForClean(true);
            ShowToast("已恢复默认选择：只勾选低风险项");
            Invalidate();
            KickUi();
        }

        private void OpenModal(ModalKind kind)
        {
            _modal = kind;
            _hoverId = "";
            _pressedId = "";
            Cursor = Cursors.Default;
            Invalidate();
        }

        private void CloseModal()
        {
            _modal = ModalKind.None;
            _ackHighRisk = false;
            _hoverId = "";
            _pressedId = "";
            Cursor = Cursors.Default;
            Invalidate();
        }

        private void OpenConfirmClean()
        {
            if (_cleanPhase != CleanPhase.Preview || _scanReport == null) return;
            if (SelectedCategoryCount() == 0)
            {
                ShowToast("请先勾选至少一个要清理的项目");
                return;
            }
            _pendingDryRun = _settings.DryRun;
            _ackHighRisk = false;
            OpenModal(ModalKind.ConfirmClean);
        }

        private void ConfirmCleanExecute()
        {
            if (_modal != ModalKind.ConfirmClean) return;
            if (HasSelectedHighRisk() && !_ackHighRisk) return;
            bool dry = _pendingDryRun;
            bool ack = _ackHighRisk;
            CloseModal();
            StartClean(dry, ack);
        }

        private void StartClean(bool dryRun, bool highAck)
        {
            if (_cleanPhase != CleanPhase.Preview || _scanReport == null) return;

            // 配置读取失败（fail-closed）：白名单/保护区设置无法确认，禁止任何真实清理；试运行只读不拦。
            if (!dryRun && _store.SettingsLoadFailed)
            {
                ShowToast("设置文件读取失败，已禁止真实清理（白名单与保护设置无法确认）。请检查数据目录后重启软件");
                return;
            }

            // 真实删除前的预检：若审计日志因权限/占用/只读等原因无法写入，则拒绝执行删除并留在预览页。
            // 这样“可追溯”不会在静默失败的情况下失效（DryRun 不删除任何文件，不要求审计可写）。
            if (!dryRun)
            {
                using (FileAuditSink probe = new FileAuditSink(_store.AuditPath))
                {
                    if (!probe.IsAvailable)
                    {
                        ShowToast("审计日志无法写入，为保证可追溯已取消清理（未删除任何文件）");
                        return;
                    }
                }
            }

            _activeDryRun = dryRun;
            _cleanPhase = CleanPhase.Cleaning;
            _cleanCancelRequested = false;
            _cleanGen++;
            int gen = _cleanGen;
            CancellationTokenSource cleanCts = new CancellationTokenSource();
            _cleanCts = cleanCts;
            _cleanFraction = 0;
            _cleanCatName = "准备清理";
            _cleanPath = "";
            _cleanDone = 0;
            _cleanTotal = SelectedFileCount();
            _cleanBytes = 0;
            SetRingNow(0);
            KickUi();
            Invalidate();

            ScanReport report = _scanReport;
            SafetyEnvironment env = SafetyEnvironment.CreateDefault(AppDomain.CurrentDomain.BaseDirectory, _store.DataDirectory);
            SafetyValidator validator = new SafetyValidator(env, _settings.Whitelist, DateTime.Now);
            CleanEngine engine = new CleanEngine(validator, new WindowsRecycleBinService());
            // 与 UI 侧隔离区页面共享同一服务实例（进程内单例 + 跨进程互斥），避免清理引擎与还原/清空并发重写索引。
            engine.Quarantine = GetQuarantineService();
            CleanRequest request = new CleanRequest();
            request.SelectedKinds = new HashSet<CategoryKind>(_selected);
            request.DryRun = dryRun;
            request.UserConfirmed = true;
            request.HighRiskAcknowledged = highAck;
            request.Now = DateTime.Now;
            request.Whitelist = _settings.Whitelist != null ? new List<string>(_settings.Whitelist) : new List<string>();
            request.UseQuarantine = !dryRun && _settings.RecoverableClean;

            Progress<CleanProgress> progress = new Progress<CleanProgress>(delegate(CleanProgress p) { OnCleanProgress(gen, p); });
            string auditPath = _store.AuditPath;
            List<HistoryEntry> updatedHistory = null;
            string historyError = null;
            Task<CleanReport> cleanTask = Task.Run<CleanReport>(delegate
            {
                CleanReport r;
                try
                {
                    using (FileAuditSink sink = new FileAuditSink(auditPath))
                    {
                        if (!dryRun && !sink.IsAvailable)
                            throw new System.IO.IOException("审计日志无法写入：" + (sink.ErrorMessage ?? "文件被占用或目录只读"));
                        sink.Write("OP\t" + "clean" + "\tdryRun=" + dryRun + "\tselected=" + request.SelectedKinds.Count);
                        r = engine.Execute(report, request, progress, cleanCts.Token, sink);
                    }
                    // 过期隔离副本清理放在 FileAuditSink 关闭之后执行（其内部通过 _store.AppendAudit 写 PURGE 日志，
                    // 若与打开的 FileAuditSink 同时进行会因 File.AppendAllText 共享冲突被静默吞掉）。只清理隔离区内部 .qdata。
                    if (request.UseQuarantine)
                    {
                        try { engine.Quarantine.PruneExpired(DateTime.UtcNow); } catch { }
                    }
                }
                finally
                {
                    try { cleanCts.Dispose(); } catch { }
                }
                // 历史记录序列化与磁盘写入放在后台线程完成，避免完成瞬间在 UI 线程阻塞造成卡顿。
                try
                {
                    HistoryEntry entry = HistoryEntry.FromClean(r);
                    List<HistoryEntry> list = _store.LoadHistory();
                    list.Insert(0, entry);
                    if (list.Count > ConfigStore.MaxHistoryEntries) list.RemoveRange(ConfigStore.MaxHistoryEntries, list.Count - ConfigStore.MaxHistoryEntries);
                    _store.SaveHistory(list);
                    updatedHistory = list;
                    _store.AppendAudit("RESULT\t" + r.OperationId + "\t" + (r.Cancelled ? "CANCELLED" : (dryRun ? "DRY_RUN" : "CLEANED")) +
                        "\tcategories=" + r.CleanedCategoryCount + "\titems=" + r.TotalCleanedCount + "\tbytes=" + r.TotalCleanedBytes + "\tskipped=" + r.TotalSkippedCount);
                }
                catch (Exception ex) { historyError = ex.Message; }
                return r;
            });
            cleanTask.ContinueWith(delegate(Task<CleanReport> t) { PostToUi(delegate { OnCleanCompleted(gen, t, dryRun, updatedHistory, historyError); }); });
        }

        private void OnCleanProgress(int gen, CleanProgress p)
        {
            if (gen != _cleanGen || _cleanPhase != CleanPhase.Cleaning) return;
            _cleanFraction = p.Fraction;
            _cleanCatName = p.CategoryName;
            if (!string.IsNullOrEmpty(p.CurrentPath)) _cleanPath = p.CurrentPath;
            _cleanDone = p.ProcessedCount;
            _cleanTotal = p.TotalCount;
            _cleanBytes = p.CleanedBytes;
            Invalidate();
        }

        private void OnCleanCompleted(int gen, Task<CleanReport> t, bool dryRun, List<HistoryEntry> updatedHistory, string historyError)
        {
            if (gen != _cleanGen || _cleanPhase != CleanPhase.Cleaning) return;
            _cleanCts = null;
            _cleanCancelRequested = false;
            if (t.IsFaulted)
            {
                _cleanPhase = CleanPhase.Idle;
                string msg = t.Exception != null ? t.Exception.GetBaseException().Message : "未知错误";
                ShowToast("清理没有完成：" + Fmt.Elide(msg, 40));
                Invalidate();
                return;
            }
            CleanReport report = t.Result;
            _lastClean = report;
            _scanReport = null;
            _selected.Clear();
            _liveScan.Clear();
            _cleanScroll = 0;
            _cleanPhase = CleanPhase.Result;
            _ringCur = 1.0;
            _ringAnimating = false;
            if (updatedHistory != null) _history = updatedHistory;
            if (!string.IsNullOrEmpty(historyError))
                ShowToast("清理已完成，但记录保存失败：" + Fmt.Elide(historyError, 30));
            else if (report.AuditIncomplete)
                ShowToast("审计日志写入中途失败：已立即停止后续清理，本次审计记录不完整");
            else if (report.Cancelled)
                ShowToast("清理已取消：已完成部分的结果已保留并写入审计日志");
            ScheduleSelfTrim();
            Invalidate();
            KickUi();
        }

        // ---------------- 内存释放流程 ----------------

        private void StartMemoryRelease()
        {
            if (_memBusy) return;
            // 配置读取失败（fail-closed）：保护名单/排除目录无法确认，禁止真实内存整理，避免误伤受保护程序。
            if (_store.SettingsLoadFailed)
            {
                ShowToast("设置文件读取失败，已禁止真实内存整理（保护名单无法确认）。请检查数据目录后重启软件");
                return;
            }
            // 管理员模式会向系统请求清空备用列表与文件缓存（影响全系统缓存，但不会结束进程），必须先单独确认
            if (MemoryReleaser.IsElevated() && !_adminPurgeApproved)
            {
                OpenModal(ModalKind.AdminPurgeConfirm);
                return;
            }
            _adminPurgeApproved = false;
            if (_memSnap == null) RefreshMemoryImmediate();
            _memBusy = true;
            _memPhase = MemoryPhase.Releasing;
            _ringAnimating = false;
            KickUi();
            Invalidate();

            bool elevated = MemoryReleaser.IsElevated();
            List<string> wl = _settings.ProtectedProcesses != null ? new List<string>(_settings.ProtectedProcesses) : new List<string>();
            List<HistoryEntry> updatedHistory = null;
            string historyError = null;
            _memCancelRequested = false;
            CancellationTokenSource memCts = new CancellationTokenSource();
            _memCts = memCts;
            Task<MemoryReleaseResult> memTask = Task.Run<MemoryReleaseResult>(delegate
            {
                // Release 内部已在采样后完成临时对象回收，这里不再重复全量 GC 或强制换页自身工作集
                MemoryReleaseResult r;
                try { r = _releaser.Release(elevated, wl, memCts.Token); }
                finally { try { memCts.Dispose(); } catch { } }
                try
                {
                    HistoryEntry entry = HistoryEntry.FromMemory(r);
                    List<HistoryEntry> list = _store.LoadHistory();
                    list.Insert(0, entry);
                    if (list.Count > ConfigStore.MaxHistoryEntries) list.RemoveRange(ConfigStore.MaxHistoryEntries, list.Count - ConfigStore.MaxHistoryEntries);
                    _store.SaveHistory(list);
                    updatedHistory = list;
                    _store.AppendAudit("RESULT\t" + entry.Id + "\tMEMORY\tmode=" + (r.AdminMode ? "admin" : "normal") +
                        "\tbeforeAvail=" + r.Before.AvailableBytes + "\tafterAvail=" + r.After.AvailableBytes + "\tfreed=" + r.FreedBytes +
                        "\ttrimmed=" + r.TrimmedProcesses + "\tstandbyPurged=" + r.StandbyListPurged + "\tfileCacheTrimmed=" + r.FileCacheTrimmed);
                }
                catch (Exception ex) { historyError = ex.Message; }
                return r;
            });
            memTask.ContinueWith(delegate(Task<MemoryReleaseResult> t) { PostToUi(delegate { OnMemoryCompleted(t, updatedHistory, historyError); }); });
        }

        private void OnMemoryCompleted(Task<MemoryReleaseResult> t, List<HistoryEntry> updatedHistory, string historyError)
        {
            _memBusy = false;
            _memCts = null;
            _memCancelRequested = false;
            if (t.IsFaulted)
            {
                _memPhase = MemoryPhase.Ready;
                string msg = t.Exception != null ? t.Exception.GetBaseException().Message : "未知错误";
                ShowToast("内存释放没有完成：" + Fmt.Elide(msg, 40));
                Invalidate();
                return;
            }
            MemoryReleaseResult r = t.Result;
            _lastMem = r;
            _memPhase = MemoryPhase.Done;
            _memSnap = r.After;
            double beforeRatio = r.Before.UsedPercent / 100.0;
            double afterRatio = r.After.UsedPercent / 100.0;
            _ringCur = beforeRatio;
            AnimateRingTo(afterRatio, 620);
            if (updatedHistory != null) _history = updatedHistory;
            if (!string.IsNullOrEmpty(historyError))
                ShowToast("内存释放已完成，但记录保存失败：" + Fmt.Elide(historyError, 30));
            else if (r.Cancelled)
                ShowToast("已取消剩余整理（本次已整理 " + r.TrimmedProcesses + " 个进程）");
            else if (r.FreedBytes > 0) ShowToast("已释放 " + Fmt.Bytes(r.FreedBytes) + " 可用内存");
            else ShowToast("整理完成，系统同时有新的内存分配");
            EnsureMemTimer();
            RefreshMemoryPlanAsync();
            Invalidate();
            KickUi();
        }

        private void RequestAdminMode()
        {
            if (MemoryReleaser.IsElevated())
            {
                CloseModal();
                ShowToast("当前已处于管理员深度模式");
                return;
            }
            CloseModal();
            string exe = null;
            try { exe = Process.GetCurrentProcess().MainModule.FileName; } catch { }
            if (string.IsNullOrEmpty(exe)) exe = Application.ExecutablePath;
            try
            {
                string args = "--page memory --from-elevate";
                try { if (!string.IsNullOrEmpty(_store.DataDirectory)) args += " --data-dir \"" + _store.DataDirectory + "\""; } catch { }
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                if (OnRequestQuit != null) OnRequestQuit();
                else if (OnRequestClose != null) OnRequestClose();
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) ShowToast("已取消管理员授权，继续使用普通模式");
                else ShowToast("未能以管理员身份启动：" + Fmt.Elide(ex.Message, 34));
            }
            catch (Exception ex)
            {
                ShowToast("未能以管理员身份启动：" + Fmt.Elide(ex.Message, 34));
            }
        }

        // ---------------- 记录与设置操作 ----------------

        private void OpenRecordDetail(HistoryEntry e)
        {
            _detailEntry = e;
            OpenModal(ModalKind.RecordDetail);
        }

        private void AddWhitelistFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择永远不要被清理的目录（包含其所有子目录）";
                dlg.ShowNewFolderButton = false;
                Form owner = FindForm();
                DialogResult r = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
                if (r != DialogResult.OK) return;
                string norm = SafetyValidator.NormalizePath(dlg.SelectedPath);
                if (norm == null) { ShowToast("这个路径无法加入排除目录"); return; }
                foreach (string w in _settings.Whitelist)
                {
                    if (string.Equals(w, norm, StringComparison.OrdinalIgnoreCase)) { ShowToast("该目录已在排除列表中"); return; }
                }
                _settings.Whitelist.Add(norm);
                SaveSettingsSafe();
                _whiteScroll = 0;
                OnWhiteListChanged();
                ShowToast("已加入排除目录：" + Fmt.Elide(norm, 36));
                Invalidate();
            }
        }

        private void RemoveWhitelistAt(int index)
        {
            if (index < 0 || index >= _settings.Whitelist.Count) return;
            string removed = _settings.Whitelist[index];
            _settings.Whitelist.RemoveAt(index);
            SaveSettingsSafe();
            OnWhiteListChanged();
            ShowToast("已移出排除目录：" + Fmt.Elide(removed, 34));
            Invalidate();
        }

        private void AddProtectedProcess()
        {
            Form owner = FindForm();
            string input = "";
            try
            {
                input = Interaction.InputBox(
                    "输入要保护的程序名，例如 cs2.exe 或 VALORANT-Win64-Shipping.exe。\n内存释放时不会整理它的工作集，更不会结束它。",
                    "添加内存保护程序", "", -1, -1);
            }
            catch { return; }
            if (string.IsNullOrEmpty(input)) return;
            string canonical;
            if (!MemoryReleaser.TryNormalizeProtectedProcess(input, out canonical) || canonical.Length > 69) { ShowToast("程序名无效，请输入例如 cs2.exe"); return; }
            foreach (string existing in _settings.ProtectedProcesses)
            {
                if (string.Equals(existing, canonical, StringComparison.OrdinalIgnoreCase)) { ShowToast("该程序已在保护名单中"); return; }
            }
            _settings.ProtectedProcesses.Add(canonical);
            SaveSettingsSafe();
            _whiteScroll = 0;
            OnWhiteListChanged();
            ShowToast("已保护程序：" + canonical);
            Invalidate();
        }

        private void RemoveProtectedProcessAt(int index)
        {
            if (index < 0 || index >= _settings.ProtectedProcesses.Count) return;
            string removed = _settings.ProtectedProcesses[index];
            _settings.ProtectedProcesses.RemoveAt(index);
            SaveSettingsSafe();
            OnWhiteListChanged();
            ShowToast("已移出保护名单：" + removed);
            Invalidate();
        }

        private void OnWhiteListChanged()
        {
            if (_page == Page.Memory) RefreshMemoryPlanAsync();
        }

        private void OpenDataDirectory()
        {
            try
            {
                System.IO.Directory.CreateDirectory(_store.DataDirectory);
                Process.Start("explorer.exe", "\"" + _store.DataDirectory + "\"");
            }
            catch (Exception ex) { ShowToast("无法打开数据目录：" + Fmt.Elide(ex.Message, 30)); }
        }

        private void ConfirmClearHistory()
        {
            int count = _history.Count;
            try
            {
                _store.SaveHistory(new List<HistoryEntry>());
                _history.Clear();
                _store.AppendAudit("HISTORY_CLEARED\tentries=" + count + "\tnote=audit.log retained");
                _recordsScroll = 0;
                CloseModal();
                ShowToast("历史记录已清空，审计日志已保留");
                Invalidate();
            }
            catch (Exception ex)
            {
                CloseModal();
                ShowToast("清空历史失败：" + Fmt.Elide(ex.Message, 32));
            }
        }

        // ---------------- 通用页头 ----------------

        private void DrawBackground(UiPainter ui)
        {
            RectangleF full = new RectangleF(0, 0, ui.Px(_w), ui.Px(_h));
            using (LinearGradientBrush bg = new LinearGradientBrush(full, _pal.Bg1, _pal.Bg2, 70f))
                ui.G.FillRectangle(bg, full);
            // 克制的柔和光晕，保持中性灰的干净感
            ui.Glow(_w * 0.72f, 30, 380, _pal.Glow1);
            ui.Glow(_w - 120, _h - 10, 280, _pal.Glow2);
        }

        private void DrawHeader(UiPainter ui, string title, string subtitle)
        {
            ui.Text(title, 28, true, _pal.TextPrimary, ContentX, 50, _w - ContentX - 300, 40, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text(subtitle, 13, false, _pal.TextSecondary, ContentX, 92, _w - ContentX - 300, 22, HAlign.Left, VAlign.Middle, true, false, false);
        }

        private void DrawStepIndicator(UiPainter ui, int activeIndex)
        {
            string[] labels = new string[] { "扫描", "确认", "完成" };
            float[] widths = new float[] { 54, 54, 54 };
            float gap = 24;
            float total = widths[0] + widths[1] + widths[2] + gap * 2;
            float x = _w - 24 - total;
            float y = 62;
            for (int i = 0; i < 3; i++)
            {
                bool done = i < activeIndex;
                bool active = i == activeIndex;
                float cx = x + 10;
                float cy = y + 12;
                Color circleBg = active ? _pal.Accent : (done ? _pal.SuccessSoft : _pal.TrackSoft);
                ui.FillCircle(cx, cy, 10, circleBg);
                if (done) Icons.Draw(ui.G, "check", cx - 6, cy - 6, 12, _pal.Success, _s, 1.8f);
                else
                {
                    string num = (i + 1).ToString();
                    ui.Text(num, 11, true, active ? _pal.TextOnAccent : _pal.TextTertiary, cx - 8, cy - 8, 16, 16, HAlign.Center, VAlign.Middle, false, false, true);
                }
                ui.Text(labels[i], 12, active, active ? _pal.TextPrimary : (done ? _pal.TextSecondary : _pal.TextTertiary),
                    x + 25, y, widths[i] - 25, 24, HAlign.Left, VAlign.Middle, false, false, false);
                if (i < 2)
                {
                    float lx1 = x + widths[i] + 2;
                    ui.Line(lx1, cy, lx1 + gap - 8, cy, done ? _pal.AccentBorder : _pal.Divider, 1.5f);
                }
                x += widths[i] + gap;
            }
        }

        private void DrawPill(UiPainter ui, string text, string icon, Color bg, Color fg, float x, float y, float h, float fontPx, bool bold)
        {
            float tw = ui.TextWidth(text, fontPx, bold, false);
            float iconW = string.IsNullOrEmpty(icon) ? 0 : 15;
            float w = 12 + iconW + (iconW > 0 ? 5 : 0) + tw + 12;
            ui.FillRound(x, y, w, h, h / 2f, bg);
            float cx = x + 12;
            if (iconW > 0)
            {
                Icons.Draw(ui.G, icon, cx, y + (h - 13) / 2f, 13, fg, _s, 1.7f);
                cx += iconW + 5;
            }
            ui.Text(text, fontPx, bold, fg, cx, y, tw + 4, h, HAlign.Left, VAlign.Middle, false, false, false);
        }

        private float PillWidth(UiPainter ui, string text, string icon, float h, float fontPx, bool bold)
        {
            float tw = ui.TextWidth(text, fontPx, bold, false);
            float iconW = string.IsNullOrEmpty(icon) ? 0 : 15;
            return 12 + iconW + (iconW > 0 ? 5 : 0) + tw + 12;
        }

        // ---------------- 绘制入口 ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            _s = CurrentScale;
            _w = ClientSize.Width / _s;
            _h = ClientSize.Height / _s;
            PaintAll(e.Graphics);
        }

        internal void PaintForTest(Graphics graphics, float logicalW, float logicalH, float scale)
        {
            _scaleOverride = scale > 0 ? scale : 1f;
            _s = _scaleOverride;
            _w = logicalW;
            _h = logicalH;
            PaintAll(graphics);
        }

        internal int HitCountForTest { get { return _hits.Count; } }

        internal bool HasHitForTest(string id)
        {
            for (int i = 0; i < _hits.Count; i++)
                if (_hits[i].Id == id && _hits[i].Enabled) return true;
            return false;
        }

        internal bool ClickHitForTest(string id)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                Hit h = _hits[i];
                if (h.Id != id || !h.Enabled || h.Action == null) continue;
                h.Action();
                _hoverId = "";
                _pressedId = "";
                return true;
            }
            return false;
        }

        internal bool HitCenterInsideViewportForTest(string id)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                Hit h = _hits[i];
                if (h.Id != id) continue;
                float cx = h.Rect.Left + h.Rect.Width / 2f;
                float cy = h.Rect.Top + h.Rect.Height / 2f;
                return h.Rect.Width > 1f && h.Rect.Height > 1f && cx > 0 && cy > 0 && cx < _w && cy < _h;
            }
            return false;
        }

        internal void WheelLogicalForTest(float x, float y, int dir)
        {
            HandleWheelLogical(new PointF(x, y), dir);
        }

        internal void StopForTest()
        {
            try { _uiTimer.Stop(); } catch { }
            try { _memTimer.Stop(); } catch { }
            try { _trimTimer.Stop(); } catch { }
            try { if (_scanCts != null) _scanCts.Cancel(); } catch { }
        }

        internal void SimulateCleaningBusyForTest()
        {
            _page = Page.Clean;
            _cleanPhase = CleanPhase.Cleaning;
            _cleanCancelRequested = false;
            if (_cleanCts == null || _cleanCts.IsCancellationRequested)
            {
                try { if (_cleanCts != null) _cleanCts.Dispose(); } catch { }
                _cleanCts = new CancellationTokenSource();
            }
        }
        internal bool CleanCancelTriggeredForTest { get { return _cleanCancelRequested && (_cleanCts == null || _cleanCts.IsCancellationRequested); } }
        internal void SimulateMemBusyForTest()
        {
            _page = Page.Memory;
            _memBusy = true;
            _memCancelRequested = false;
            if (_memCts == null || _memCts.IsCancellationRequested)
            {
                try { if (_memCts != null) _memCts.Dispose(); } catch { }
                _memCts = new CancellationTokenSource();
            }
        }
        internal bool MemCancelTriggeredForTest { get { return _memCancelRequested && (_memCts == null || _memCts.IsCancellationRequested); } }
        internal void ResetBusySimulationForTest()
        {
            _cleanPhase = CleanPhase.Idle;
            _cleanCancelRequested = false;
            try { if (_cleanCts != null) { _cleanCts.Dispose(); _cleanCts = null; } } catch { }
            _memBusy = false;
            _memCancelRequested = false;
            _toastUntil = DateTime.MinValue;
        }

        internal void PaintAll(Graphics graphics)
        {
            _now = DateTime.UtcNow;
            _hits.Clear();
            _hitClip = null;
            _cleanScrollMax = 0;
            _recordsScrollMax = 0;
            _whiteScrollMax = 0;
            _settingsScrollMax = 0;
            _memScrollMax = 0;
            if (_ringAnimating) AdvanceAnimations(_now);

            _ui = new UiPainter(graphics, _pal, _s, _fontCache);
            try
            {
                DrawBackground(_ui);
                DrawSidebar(_ui);
                if (_page == Page.Clean) DrawCleanPage(_ui);
                else if (_page == Page.Memory) DrawMemoryPage(_ui);
                else DrawRecordsPage(_ui);
                DrawTitleButtons(_ui);

                if (_modal != ModalKind.None)
                {
                    // 页面已经绘制完毕；丢弃页面命中区域，只保留弹窗自身的命中区域。
                    _hits.Clear();
                    DrawModal(_ui);
                }
                DrawToast(_ui);
            }
            finally
            {
                _ui.Dispose();
            }
        }

        private void DrawSidebar(UiPainter ui)
        {
            float sw = SidebarW;
            ui.FillRect(0, 0, sw, _h, _pal.Sidebar1);
            ui.Line(sw, 0, sw, _h, _pal.SidebarBorder, 1f);

            // 应用标志与名称（Windows 11 导航栏风格）
            Color logoA = _pal.IsDark ? Palette.Hex("#7CC7FF") : Palette.Hex("#2B88D8");
            Color logoB = _pal.IsDark ? Palette.Hex("#3A8FD6") : Palette.Hex("#0067C0");
            Icons.DrawLogo(ui.G, 16, 20, 30, _s, logoA, logoB);
            ui.Text("轻净控制台", 15.5f, true, _pal.TextPrimary, 54, 14, 138, 28, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("本地清理与内存工具", 10, false, _pal.TextTertiary, 54, 42, 138, 16, HAlign.Left, VAlign.Middle, false, false, false);

            string[] ids = new string[] { "clean", "memory", "records" };
            string[] labels = new string[] { "垃圾清理", "内存释放", "记录与设置" };
            string[] icons = new string[] { "sparkle", "gauge", "history" };
            Page[] pages = new Page[] { Page.Clean, Page.Memory, Page.Records };
            float lx = 10, lw = sw - 20, lh = 40;

            // 选中底块 + 左侧强调色指示条（Windows 11 NavigationView 选中样式）
            ui.FillRound(lx, (float)_navIndY, lw, lh, 6, _pal.SidebarActive);
            ui.FillRound(lx, (float)_navIndY + 11, 3, lh - 22, 1.5f, _pal.Accent);

            for (int i = 0; i < 3; i++)
            {
                bool active = _page == pages[i];
                Page targetPage = pages[i]; // C# 5 中 for 循环变量 i 被闭包共享，必须先捕获取值再交给委托
                string id = "nav-" + ids[i];
                bool hover = _hoverId == id;
                float y = NavItemY(pages[i]);
                if (hover && !active && !IsBusy)
                    ui.FillRound(lx, y, lw, lh, 6, UiPainter.Alpha(_pal.Card, _pal.IsDark ? 18 : 150));
                Color ic = active ? _pal.Accent : _pal.TextSecondary;
                Color lc = active ? _pal.TextPrimary : _pal.TextSecondary;
                Icons.Draw(ui.G, icons[i], lx + 16, y + 11, 18, ic, _s, 1.8f);
                ui.Text(labels[i], 13.5f, active, lc, lx + 46, y, lw - 52, lh, HAlign.Left, VAlign.Middle, false, false, false);
                AddHit(id, lx, y, lw, lh, delegate { SwitchPage(targetPage); }, !IsBusy, true);
            }

            // 快捷切换外观
            float ty = _h - 138;
            bool th = _hoverId == "theme";
            ui.FillRound(lx, ty, lw, 36, 6, th ? _pal.Track : _pal.Card);
            ui.StrokeRound(lx, ty, lw, 36, 6, _pal.CardBorder, 1f);
            Icons.Draw(ui.G, _resolvedTheme == "light" ? "moon" : "sun", lx + 16, ty + 10, 16, _pal.TextSecondary, _s, 1.8f);
            ui.Text(_resolvedTheme == "light" ? "切换为深色" : "切换为浅色", 12, false, _pal.TextPrimary, lx + 42, ty, lw - 48, 36, HAlign.Left, VAlign.Middle, false, false, false);
            AddHit("theme", lx, ty, lw, 36, delegate { ToggleQuickTheme(); }, true, true);

            // 底部本地运行标识
            float by = _h - 92;
            ui.FillRound(lx, by, lw, 56, 8, _pal.Card);
            ui.StrokeRound(lx, by, lw, 56, 8, _pal.CardBorder, 1f);
            ui.FillCircle(lx + 19, by + 21, 4.5f, _pal.Card);
            ui.FillCircle(lx + 19, by + 21, 3.2f, _pal.Success);
            ui.Text("仅本地运行", 11.5f, true, _pal.TextPrimary, lx + 31, by + 9, lw - 38, 20, HAlign.Left, VAlign.Middle, false, false, false);
            ui.Text("不联网 · 无遥测 · 不常驻", 10, false, _pal.TextTertiary, lx + 14, by + 30, lw - 22, 18, HAlign.Left, VAlign.Middle, true, false, false);
        }

        private void DrawTitleButtons(UiPainter ui)
        {
            // Windows 11 风格窗口按钮：右上角最小化 / 最大化 / 关闭，每个 46×34。
            Form form = FindForm();
            bool activeWindow = form == null || Form.ActiveForm == form || form.ContainsFocus;
            bool maximized = IsMaximizedFunc != null && IsMaximizedFunc();
            float bw = 46f, bh = 34f, top = 0f;
            float xMin = _w - bw * 3f, xMax = xMin + bw, xClose = xMax + bw;
            Color glyph = activeWindow ? _pal.TextPrimary : _pal.TextTertiary;
            Color hoverBg = _pal.IsDark ? Palette.Hex("#2E2E2E") : Palette.Hex("#E5E5E5");
            float cy = top + bh / 2f;

            // 最小化
            if (_hoverId == "win-min") ui.FillRect(xMin, top, bw, bh, hoverBg);
            ui.Line(xMin + bw / 2f - 5, cy, xMin + bw / 2f + 5, cy, glyph, 1.2f);
            AddHit("win-min", xMin, top, bw, bh, delegate { if (OnRequestMinimize != null) OnRequestMinimize(); }, true, true);

            // 最大化 / 还原
            if (_hoverId == "win-max") ui.FillRect(xMax, top, bw, bh, hoverBg);
            float mx = xMax + bw / 2f, my = cy;
            if (maximized)
            {
                ui.StrokePoly(new float[] { mx - 5, my - 3, mx + 3, my - 3, mx + 3, my + 5, mx - 5, my + 5 }, glyph, 1.15f, true);
                ui.StrokePoly(new float[] { mx - 3, my - 5, mx + 5, my - 5, mx + 5, my + 3 }, glyph, 1.15f, false);
            }
            else
            {
                ui.StrokePoly(new float[] { mx - 5, my - 5, mx + 5, my - 5, mx + 5, my + 5, mx - 5, my + 5 }, glyph, 1.15f, true);
            }
            AddHit("win-max", xMax, top, bw, bh, delegate { if (OnRequestMaximize != null) OnRequestMaximize(); }, true, true);

            // 关闭
            bool hClose = _hoverId == "win-close";
            if (hClose) ui.FillRect(xClose, top, bw, bh, Palette.Hex("#C42B1C"));
            Color closeGlyph = hClose ? Color.White : glyph;
            float cx = xClose + bw / 2f;
            ui.Line(cx - 5, cy - 5, cx + 5, cy + 5, closeGlyph, 1.2f);
            ui.Line(cx + 5, cy - 5, cx - 5, cy + 5, closeGlyph, 1.2f);
            AddHit("win-close", xClose, top, bw, bh, delegate { if (OnRequestClose != null) OnRequestClose(); }, true, true);
        }

        private void DrawToast(UiPainter ui)
        {
            if (string.IsNullOrEmpty(_toastText)) return;
            double elapsed = (_now - _toastStart).TotalMilliseconds;
            double remain = (_toastUntil - _now).TotalMilliseconds;
            double alpha = 1.0;
            if (elapsed < 160) alpha = elapsed / 160.0;
            if (remain < 260) alpha = Math.Min(alpha, remain / 260.0);
            if (alpha < 0) alpha = 0;
            if (alpha > 1) alpha = 1;
            float px = 13;
            float tw = ui.TextWidth(_toastText, px, false, false);
            float w = Math.Min(_w - 80, tw + 44);
            float h = 38;
            float x = (_w - w) / 2f;
            float y = _h - 64 + (float)((1.0 - alpha) * 8);
            Color baseBg = _pal.IsDark ? Palette.Hex("#F2F2F7") : Palette.Hex("#2C2C2E");
            Color baseFg = _pal.IsDark ? Palette.Hex("#1D1D1F") : Color.White;
            int a = (int)Math.Round(242 * alpha);
            if (a > 0)
            {
                ui.Shadow(x, y, w, h, 19, 6, 46);
                ui.FillRound(x, y, w, h, 19, Color.FromArgb(a, baseBg.R, baseBg.G, baseBg.B));
                Font toastFont = ui.Font(px, false, false);
                using (SolidBrush br = new SolidBrush(Color.FromArgb((int)Math.Round(255 * alpha), baseFg.R, baseFg.G, baseFg.B)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    ui.G.DrawString(_toastText, toastFont, br, new RectangleF((x + 12) * _s, y * _s, (w - 24) * _s, h * _s), sf);
                }
            }
        }
    }

    /// <summary>避免 App 层直接依赖 Core 的 internal NativeMethods。</summary>
    internal static class NativeMethodsShim
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool ReleaseCapture();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public static void ReleaseCaptureCall() { ReleaseCapture(); }

        public static void SendMessageCall(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam) { SendMessage(hWnd, msg, wParam, lParam); }
    }
}