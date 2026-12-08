using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using PushToTalkMic.Core;

namespace PushToTalkMic.UI
{
    public sealed class TrayApplicationContext : ApplicationContext
    {
        private const int MaxNotifyIconTextLength = 63;
        private const int WM_CLOSE = 0x0010;
        private const int WM_QUERYENDSESSION = 0x0011;
        private const int WM_ENDSESSION = 0x0016;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private sealed class BroadcastMessageWindow : NativeWindow, IDisposable
        {
            private readonly uint _wmShowSettings;
            private readonly Action _onShowSettings;
            private readonly Action _onEndSession;
            private readonly Action _onGracefulExit;

            public BroadcastMessageWindow(
                uint wmShowSettings,
                Action onShowSettings,
                Action onEndSession,
                Action onGracefulExit)
            {
                _wmShowSettings = wmShowSettings;
                _onShowSettings = onShowSettings;
                _onEndSession = onEndSession;
                _onGracefulExit = onGracefulExit;

                CreateParams cp = new CreateParams();
                cp.Caption = "PushToTalkMic_MessageHost";
                cp.Parent = IntPtr.Zero;
                cp.Style = 0;
                cp.ExStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                cp.X = 0;
                cp.Y = 0;
                cp.Width = 0;
                cp.Height = 0;
                CreateHandle(cp);
            }

            protected override void WndProc(ref Message m)
            {
                if (_wmShowSettings != 0 && (uint)m.Msg == _wmShowSettings)
                {
                    if (_onShowSettings != null)
                    {
                        _onShowSettings();
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }

                if (m.Msg == WM_CLOSE)
                {
                    if (_onGracefulExit != null)
                    {
                        _onGracefulExit();
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }

                if (m.Msg == WM_QUERYENDSESSION)
                {
                    m.Result = new IntPtr(1);
                    return;
                }

                if (m.Msg == WM_ENDSESSION)
                {
                    if (m.WParam != IntPtr.Zero && _onEndSession != null)
                    {
                        _onEndSession();
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }

                base.WndProc(ref m);
            }

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    DestroyHandle();
                }
            }
        }

        private readonly PushToTalkController _controller;
        private readonly BroadcastMessageWindow _messageWindow;
        private readonly Control _uiDispatcher;
        private readonly Icon _iconDisabled;
        private readonly Icon _iconMuted;
        private readonly Icon _iconTalking;
        private readonly Font _menuFont;
        private readonly Font _menuBoldFont;
        private readonly ContextMenuStrip _contextMenu;
        private readonly NotifyIcon _notifyIcon;

        private readonly ToolStripMenuItem _miStatus;
        private readonly ToolStripMenuItem _miMasterEnabled;
        private readonly ToolStripMenuItem _miControlAllMics;
        private readonly ToolStripMenuItem _miModeHold;
        private readonly ToolStripMenuItem _miModeToggle;
        private readonly ToolStripMenuItem _miShowOverlay;
        private readonly ToolStripMenuItem _miSettings;
        private readonly ToolStripMenuItem _miExit;

        private StatusOverlayForm _overlayForm;
        private SettingsForm _settingsForm;
        private int _shutdownCalled;
        private bool _disposed;

        public TrayApplicationContext(
            PushToTalkController controller,
            uint wmShowSettings,
            bool startMinimized,
            bool openSettings)
        {
            if (controller == null)
            {
                throw new ArgumentNullException("controller");
            }

            _controller = controller;
            _uiDispatcher = new Control();
            IntPtr unusedHandle = _uiDispatcher.Handle;
            if (unusedHandle == IntPtr.Zero)
            {
                throw new InvalidOperationException("Failed to initialize UI dispatcher handle.");
            }
            _messageWindow = new BroadcastMessageWindow(
                wmShowSettings,
                ShowSettingsWindow,
                ShutdownControllerSafe,
                ExitApplication);

            _iconDisabled = TrayIconFactory.CreateTrayIcon(MicControlState.Disabled);
            _iconMuted = TrayIconFactory.CreateTrayIcon(MicControlState.Muted);
            _iconTalking = TrayIconFactory.CreateTrayIcon(MicControlState.Talking);

            _menuFont = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
            _menuBoldFont = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold);

            _contextMenu = new ContextMenuStrip();
            _contextMenu.Font = _menuFont;

            _miStatus = new ToolStripMenuItem("v1.0.1 | 状态：初始化中...");
            _miStatus.Enabled = false;

            _miMasterEnabled = new ToolStripMenuItem("启用按键麦（总开关）");
            _miMasterEnabled.Click += OnToggleMasterClick;

            _miControlAllMics = new ToolStripMenuItem("控制全部活动麦克风");
            _miControlAllMics.Click += OnToggleControlAllMicsClick;

            ToolStripMenuItem miModeRoot = new ToolStripMenuItem("工作模式");
            _miModeHold = new ToolStripMenuItem("按住说话");
            _miModeHold.Click += OnModeHoldClick;
            _miModeToggle = new ToolStripMenuItem("按一下切换");
            _miModeToggle.Click += OnModeToggleClick;
            miModeRoot.DropDownItems.Add(_miModeHold);
            miModeRoot.DropDownItems.Add(_miModeToggle);

            _miShowOverlay = new ToolStripMenuItem("显示悬浮指示");
            _miShowOverlay.Click += OnToggleOverlayClick;

            _miSettings = new ToolStripMenuItem("设置...");
            _miSettings.Font = _menuBoldFont;
            _miSettings.Click += OnOpenSettingsClick;

            _miExit = new ToolStripMenuItem("退出（恢复麦克风）");
            _miExit.Click += OnExitClick;

            _contextMenu.Items.Add(_miStatus);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add(_miMasterEnabled);
            _contextMenu.Items.Add(_miControlAllMics);
            _contextMenu.Items.Add(miModeRoot);
            _contextMenu.Items.Add(_miShowOverlay);
            _contextMenu.Items.Add(_miSettings);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add(_miExit);

            _notifyIcon = new NotifyIcon();
            _notifyIcon.Icon = _iconDisabled;
            _notifyIcon.ContextMenuStrip = _contextMenu;
            _notifyIcon.Text = "按键麦克风";
            _notifyIcon.MouseDoubleClick += OnTrayMouseDoubleClick;
            _notifyIcon.Visible = true;

            _overlayForm = new StatusOverlayForm();

            _controller.StateChanged += OnControllerStateChanged;
            _controller.ConfigChanged += OnControllerConfigChanged;
            _controller.KeyCaptured += OnControllerKeyCaptured;
            _controller.ErrorOccurred += OnControllerErrorOccurred;

            SystemEvents.SessionEnding += OnSessionEnding;
            Application.ApplicationExit += OnApplicationExit;

            _controller.Start();
            SyncAllUi();

            if (openSettings)
            {
                ShowSettingsWindow();
            }
            else if (!startMinimized)
            {
                ShowStartupBalloon();
            }
        }

        private void PostToUi(Action action)
        {
            if (_disposed || action == null || _uiDispatcher == null || _uiDispatcher.IsDisposed || !_uiDispatcher.IsHandleCreated)
            {
                return;
            }

            try
            {
                _uiDispatcher.BeginInvoke(action);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void OnControllerStateChanged(object sender, StateChangedEventArgs e)
        {
            PostToUi(new Action(SyncAllUi));
        }

        private void OnControllerConfigChanged(object sender, AppConfig e)
        {
            PostToUi(new Action(SyncAllUi));
        }

        private void OnControllerKeyCaptured(object sender, InputCapturedEventArgs e)
        {
            InputCapturedEventArgs args = e;
            PostToUi(delegate
            {
                if (_disposed)
                {
                    return;
                }

                if (_settingsForm != null && !_settingsForm.IsDisposed)
                {
                    _settingsForm.HandleKeyCaptured(args);
                }

                SyncAllUi();
            });
        }

        private void OnControllerErrorOccurred(object sender, string errorMessage)
        {
            string message = errorMessage;
            PostToUi(delegate
            {
                if (_disposed)
                {
                    return;
                }

                SyncAllUi();

                if (!string.IsNullOrWhiteSpace(message) && _notifyIcon != null && _notifyIcon.Visible)
                {
                    _notifyIcon.ShowBalloonTip(3500, "按键麦克风提示", message, ToolTipIcon.Warning);
                }
            });
        }

        private void SyncAllUi()
        {
            if (_disposed)
            {
                return;
            }

            AppConfig config = _controller.GetConfigSnapshot();
            MicControlState state = _controller.CurrentState;
            string deviceName = _controller.CurrentDeviceName;
            bool hasDevice = _controller.HasDevice;
            string stateLabel = GetStateLabel(state);

            Icon targetIcon;
            switch (state)
            {
                case MicControlState.Muted:
                    targetIcon = _iconMuted;
                    break;
                case MicControlState.Talking:
                    targetIcon = _iconTalking;
                    break;
                default:
                    targetIcon = _iconDisabled;
                    break;
            }

            if (_notifyIcon.Icon != targetIcon)
            {
                _notifyIcon.Icon = targetIcon;
            }

            string bindingName = (config != null && config.Binding != null && !string.IsNullOrWhiteSpace(config.Binding.DisplayName))
                ? config.Binding.DisplayName
                : "未绑定";

            string tooltip = string.Format("按键麦克风 v1.0.1 - {0}\n按键：{1}", stateLabel, bindingName);
            _notifyIcon.Text = TruncateTooltip(tooltip);

            string scopeSummary = _controller.ControlledDevicesSummary;
            string shortScope = hasDevice && !string.IsNullOrWhiteSpace(scopeSummary)
                ? TruncateText(scopeSummary, 40)
                : "无录音设备";
            _miStatus.Text = string.Format("v1.0.1 | 状态：{0} | {1}", stateLabel, shortScope);

            if (config != null)
            {
                _miMasterEnabled.Checked = config.MasterEnabled;
                _miControlAllMics.Checked = (config.ControlScope == MicControlScope.AllActiveMicrophones);
                _miModeHold.Checked = (config.Mode == PushToTalkMode.HoldToTalk);
                _miModeToggle.Checked = (config.Mode == PushToTalkMode.Toggle);
                _miShowOverlay.Checked = config.ShowOverlay;

                if (_overlayForm != null && !_overlayForm.IsDisposed)
                {
                    _overlayForm.UpdateDisplay(state, config.OverlayCorner, config.ShowOverlay);
                }
            }

            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                _settingsForm.RefreshConfig(config);
                _settingsForm.RefreshStatus(
                    state,
                    deviceName,
                    hasDevice,
                    _controller.LastSwitchLatencyMs,
                    _controller.MaxSwitchLatencyMs,
                    _controller.SwitchCount,
                    scopeSummary);
            }
        }

        private void ShowStartupBalloon()
        {
            if (_disposed || _notifyIcon == null || !_notifyIcon.Visible)
            {
                return;
            }

            AppConfig config = _controller.GetConfigSnapshot();
            string stateLabel = GetStateLabel(_controller.CurrentState);
            string bindingName = (config != null && config.Binding != null && !string.IsNullOrWhiteSpace(config.Binding.DisplayName))
                ? config.Binding.DisplayName
                : "鼠标侧键 1 (Mouse4)";
            string modeLabel = (config != null && config.Mode == PushToTalkMode.Toggle) ? "按一下切换" : "按住说话";

            string body = string.Format(
                "当前状态：{0}\n模式：{1} | 按键：{2}\n双击托盘图标可打开设置。",
                stateLabel,
                modeLabel,
                bindingName);

            _notifyIcon.ShowBalloonTip(3000, "按键麦克风已在托盘运行", body, ToolTipIcon.Info);
        }

        private void ShowSettingsWindow()
        {
            if (_disposed)
            {
                return;
            }

            if (_settingsForm == null || _settingsForm.IsDisposed)
            {
                _settingsForm = new SettingsForm(_controller);
            }

            _settingsForm.SyncFromController();

            if (!_settingsForm.Visible)
            {
                _settingsForm.Show();
            }

            if (_settingsForm.WindowState == FormWindowState.Minimized)
            {
                _settingsForm.WindowState = FormWindowState.Normal;
            }

            _settingsForm.TopMost = true;
            _settingsForm.TopMost = false;
            _settingsForm.BringToFront();
            _settingsForm.Activate();
        }

        private void OnToggleMasterClick(object sender, EventArgs e)
        {
            AppConfig config = _controller.GetConfigSnapshot();
            bool nextEnabled = (config == null) ? true : !config.MasterEnabled;
            _controller.SetMasterEnabled(nextEnabled);
        }

        private void OnToggleControlAllMicsClick(object sender, EventArgs e)
        {
            AppConfig config = _controller.GetConfigSnapshot();
            MicControlScope nextScope = (config != null && config.ControlScope == MicControlScope.AllActiveMicrophones)
                ? MicControlScope.DefaultDeviceOnly
                : MicControlScope.AllActiveMicrophones;
            _controller.SetControlScope(nextScope);
        }

        private void OnModeHoldClick(object sender, EventArgs e)
        {
            _controller.SetMode(PushToTalkMode.HoldToTalk);
        }

        private void OnModeToggleClick(object sender, EventArgs e)
        {
            _controller.SetMode(PushToTalkMode.Toggle);
        }

        private void OnToggleOverlayClick(object sender, EventArgs e)
        {
            AppConfig config = _controller.GetConfigSnapshot();
            bool nextShow = (config == null) ? true : !config.ShowOverlay;
            _controller.SetShowOverlay(nextShow);
        }

        private void OnOpenSettingsClick(object sender, EventArgs e)
        {
            ShowSettingsWindow();
        }

        private void OnTrayMouseDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowSettingsWindow();
            }
        }

        private void OnExitClick(object sender, EventArgs e)
        {
            ExitApplication();
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            ShutdownControllerSafe();
        }

        private void OnApplicationExit(object sender, EventArgs e)
        {
            ShutdownControllerSafe();
        }

        public void ExitApplication()
        {
            CleanupAndShutdown();
            ExitThread();
        }

        public void ShutdownControllerSafe()
        {
            if (Interlocked.Exchange(ref _shutdownCalled, 1) != 0)
            {
                return;
            }

            try
            {
                _controller.Shutdown();
            }
            catch
            {
            }
        }

        private void CleanupAndShutdown()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            SystemEvents.SessionEnding -= OnSessionEnding;
            Application.ApplicationExit -= OnApplicationExit;

            _controller.StateChanged -= OnControllerStateChanged;
            _controller.ConfigChanged -= OnControllerConfigChanged;
            _controller.KeyCaptured -= OnControllerKeyCaptured;
            _controller.ErrorOccurred -= OnControllerErrorOccurred;

            try
            {
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                }
            }
            catch
            {
            }

            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                try
                {
                    _settingsForm.ForceClose();
                    _settingsForm.Dispose();
                }
                catch
                {
                }
                _settingsForm = null;
            }

            if (_overlayForm != null && !_overlayForm.IsDisposed)
            {
                try
                {
                    _overlayForm.Hide();
                    _overlayForm.Close();
                    _overlayForm.Dispose();
                }
                catch
                {
                }
                _overlayForm = null;
            }

            ShutdownControllerSafe();

            try { _notifyIcon.Dispose(); } catch { }
            try { _contextMenu.Dispose(); } catch { }
            try { _iconDisabled.Dispose(); } catch { }
            try { _iconMuted.Dispose(); } catch { }
            try { _iconTalking.Dispose(); } catch { }
            try { _menuFont.Dispose(); } catch { }
            try { _menuBoldFont.Dispose(); } catch { }
            try { _messageWindow.Dispose(); } catch { }
            try { _uiDispatcher.Dispose(); } catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CleanupAndShutdown();
            }

            base.Dispose(disposing);
        }

        private static string GetStateLabel(MicControlState state)
        {
            switch (state)
            {
                case MicControlState.Muted:
                    return "静音中";
                case MicControlState.Talking:
                    return "正在说话";
                default:
                    return "已关闭";
            }
        }

        private static string TruncateTooltip(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "按键麦克风";
            }

            if (text.Length <= MaxNotifyIconTextLength)
            {
                return text;
            }

            return text.Substring(0, MaxNotifyIconTextLength - 3) + "...";
        }

        private static string TruncateText(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
            {
                return text;
            }

            return text.Substring(0, maxLength - 3) + "...";
        }
    }
}
