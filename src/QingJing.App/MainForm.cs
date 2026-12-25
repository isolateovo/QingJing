using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using QingJing.Core;

namespace QingJing.App
{
    public class MainForm : Form
    {
        private readonly ShellCanvas _canvas;
        private NotifyIcon _tray;
        private ContextMenuStrip _trayMenu;
        private bool _exitRequested;
        private bool _trayTipShown;
        private readonly EventWaitHandle _activateEvent;
        private readonly EventWaitHandle _exitForElevationEvent;
        private ManualResetEvent _stopListenerEvent;
        private Thread _listenerThread;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public MainForm(ConfigStore store, SettingsData settings, string page)
            : this(store, settings, page, null, null)
        {
        }

        public MainForm(ConfigStore store, SettingsData settings, string page, EventWaitHandle activateEvent, EventWaitHandle exitForElevationEvent)
        {
            _activateEvent = activateEvent;
            _exitForElevationEvent = exitForElevationEvent;
            Text = "轻净控制台";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            BackColor = Color.FromArgb(243, 243, 243);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _canvas = new ShellCanvas(store, settings, page);
            _canvas.Dock = DockStyle.Fill;
            _canvas.OnRequestMinimize = delegate { WindowState = FormWindowState.Minimized; };
            _canvas.OnRequestMaximize = ToggleMaximize;
            _canvas.OnRequestClose = delegate { Close(); };
            _canvas.OnRequestQuit = delegate { _exitRequested = true; Close(); };
            _canvas.OnTrayPreferenceChanged = SyncTray;
            _canvas.IsMaximizedFunc = delegate { return WindowState == FormWindowState.Maximized; };
            Controls.Add(_canvas);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = 2; // DWMWCP_ROUND：Windows 11 原生窗口圆角
                DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            }
            catch { }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            float s = UiMetrics.ScaleForDpi(DeviceDpi);
            if (s <= 0) s = 1.45f;
            int minW = (int)Math.Round(1080 * s);
            int minH = (int)Math.Round(660 * s);
            // 默认窗口更宽大：大屏上自动放大到约 1300×840 逻辑像素，避免显得过小。
            Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
            float wantLogicalW = wa.Width >= 2200 * s ? 1300f : 1220f;
            float wantLogicalH = wa.Height >= 1300 * s ? 840f : 800f;
            int wantW = (int)Math.Round(wantLogicalW * s);
            int wantH = (int)Math.Round(wantLogicalH * s);
            MinimumSize = new Size(Math.Min(minW, wa.Width), Math.Min(minH, wa.Height));
            int w = Math.Min(wantW, wa.Width - 32);
            int h = Math.Min(wantH, wa.Height - 32);
            if (w < MinimumSize.Width) w = MinimumSize.Width;
            if (h < MinimumSize.Height) h = MinimumSize.Height;
            Location = new Point(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2);
            Size = new Size(w, h);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StartInstanceListener();
            _canvas.OnFormVisibilityChanged();
            SyncTray();
        }

        // ---------------- 单实例事件监听（零轮询，纯阻塞等待系统事件） ----------------

        private void StartInstanceListener()
        {
            if (_listenerThread != null) return;
            if (_activateEvent == null && _exitForElevationEvent == null) return;
            _stopListenerEvent = new ManualResetEvent(false);

            int activateIdx = _activateEvent != null ? 0 : -1;
            int exitIdx = _exitForElevationEvent != null ? (_activateEvent != null ? 1 : 0) : -1;
            List<WaitHandle> handlesList = new List<WaitHandle>();
            if (_activateEvent != null) handlesList.Add(_activateEvent);
            if (_exitForElevationEvent != null) handlesList.Add(_exitForElevationEvent);
            int stopIdx = handlesList.Count;
            handlesList.Add(_stopListenerEvent);
            WaitHandle[] handles = handlesList.ToArray();

            _listenerThread = new Thread(delegate()
            {
                while (true)
                {
                    int idx;
                    try { idx = WaitHandle.WaitAny(handles); }
                    catch { break; }
                    if (idx == stopIdx) break;
                    if (idx == activateIdx) SafeBeginInvoke(delegate { ShowFromTray(); });
                    else if (idx == exitIdx) SafeBeginInvoke(delegate { TryCloseForElevation(); });
                }
            });
            _listenerThread.IsBackground = true;
            _listenerThread.Name = "QingJing.SingleInstance.Listener";
            _listenerThread.Start();
        }

        private void SafeBeginInvoke(MethodInvoker action)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(action);
            }
            catch { }
        }

        private void TryCloseForElevation()
        {
            try
            {
                if (IsDisposed) return;
                if (_canvas.IsCriticalBusy)
                {
                    // 正在清理或释放内存时拒绝为提权让路，防止留下半截操作。
                    _canvas.NotifyBusyCloseBlocked();
                    return;
                }
                _exitRequested = true;
                Close();
            }
            catch { }
        }

        private void ToggleMaximize()
        {
            if (WindowState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
            }
            else
            {
                Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
                MaximizedBounds = wa;
                WindowState = FormWindowState.Maximized;
            }
            _canvas.OnFormVisibilityChanged();
            Invalidate(true);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_canvas != null) _canvas.OnFormVisibilityChanged();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            // 托盘隐藏 / 重新显示时同步内存页定时刷新，隐藏期间不枚举进程、不刷新计划
            if (_canvas != null) _canvas.OnFormVisibilityChanged();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                if (_canvas.HandleEscape()) e.Handled = true;
            }
            else if (e.KeyCode == Keys.F5)
            {
                _canvas.HandleF5();
                e.Handled = true;
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            float s = UiMetrics.ScaleForDpi(e.DeviceDpiNew);
            Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
            MinimumSize = new Size(Math.Min((int)Math.Round(1080 * s), wa.Width), Math.Min((int)Math.Round(660 * s), wa.Height));
            Invalidate(true);
        }

        // ---------------- 可选托盘模式（默认关闭；由用户在“记录与设置”中显式开启） ----------------

        private void SyncTray()
        {
            if (_canvas.Settings.TrayMode)
            {
                EnsureTray();
                if (_tray != null) _tray.Visible = true;
            }
            else
            {
                if (_tray != null) _tray.Visible = false;
            }
        }

        private void EnsureTray()
        {
            if (_tray != null) return;
            _trayMenu = new ContextMenuStrip();
            ToolStripMenuItem open = new ToolStripMenuItem("打开轻净");
            open.Font = new Font(open.Font, FontStyle.Bold);
            open.Click += delegate { ShowFromTray(); };
            ToolStripMenuItem quit = new ToolStripMenuItem("完全退出");
            quit.Click += delegate { _exitRequested = true; Close(); };
            _trayMenu.Items.Add(open);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(quit);

            _tray = new NotifyIcon();
            _tray.Icon = Icon ?? SystemIcons.Application;
            _tray.Text = "轻净控制台";
            _tray.ContextMenuStrip = _trayMenu;
            _tray.DoubleClick += delegate { ShowFromTray(); };
        }

        private void ShowFromTray()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            _canvas.OnFormVisibilityChanged();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 清理或内存释放执行中，无论是标题栏关闭、托盘“完全退出”还是提权重启，都不能直接退出进程。
            if (e.CloseReason == CloseReason.UserClosing && _canvas.IsCriticalBusy)
            {
                e.Cancel = true;
                if (!Visible) Show();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                _canvas.NotifyBusyCloseBlocked();
                return;
            }
            if (!_exitRequested && e.CloseReason == CloseReason.UserClosing)
            {
                if (_canvas.Settings.TrayMode)
                {
                    e.Cancel = true;
                    Hide();
                    EnsureTray();
                    if (_tray != null) _tray.Visible = true;
                    if (!_trayTipShown && _tray != null)
                    {
                        _trayTipShown = true;
                        try { _tray.ShowBalloonTip(1800, "轻净仍在托盘运行", "双击图标可重新打开；右键选择“完全退出”即可结束进程。", ToolTipIcon.Info); } catch { }
                    }
                    _canvas.OnFormVisibilityChanged();
                    return;
                }
            }
            if (_stopListenerEvent != null) try { _stopListenerEvent.Set(); } catch { }
            DisposeTray();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try
            {
                if (_listenerThread != null && _listenerThread.IsAlive) _listenerThread.Join(500);
                if (_stopListenerEvent != null) _stopListenerEvent.Dispose();
            }
            catch { }
            _stopListenerEvent = null;
            base.OnFormClosed(e);
        }

        private void DisposeTray()
        {
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
            try { if (_trayMenu != null) _trayMenu.Dispose(); } catch { }
            _tray = null;
            _trayMenu = null;
        }
    }
}