using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using PushToTalkMic.Core;

namespace PushToTalkMic.UI
{
    public sealed class SettingsForm : Form
    {
        private static readonly Color PageBackColor = Color.FromArgb(243, 244, 246);
        private static readonly Color CardBackColor = Color.FromArgb(255, 255, 255);
        private static readonly Color CardBorderColor = Color.FromArgb(226, 232, 240);
        private static readonly Color TextPrimaryColor = Color.FromArgb(17, 24, 39);
        private static readonly Color TextSecondaryColor = Color.FromArgb(75, 85, 99);
        private static readonly Color AccentBlueColor = Color.FromArgb(37, 99, 235);
        private static readonly Color CaptureIdleBackColor = Color.FromArgb(248, 250, 252);
        private static readonly Color CaptureIdleBorderColor = Color.FromArgb(203, 213, 225);
        private static readonly Color CaptureActiveBackColor = Color.FromArgb(239, 246, 255);
        private static readonly Color CaptureActiveBorderColor = Color.FromArgb(37, 99, 235);
        private static readonly Color NoticeBackColor = Color.FromArgb(254, 252, 232);
        private static readonly Color NoticeBorderColor = Color.FromArgb(253, 230, 138);
        private static readonly Color NoticeTextColor = Color.FromArgb(113, 63, 18);

        private readonly PushToTalkController _controller;
        private readonly ToolTip _toolTip;
        private readonly Timer _sessionRefreshTimer;
        private readonly Icon _formIcon;
        private readonly Font _fontRegular;
        private readonly Font _fontSmall;
        private readonly Font _fontSectionTitle;
        private readonly Font _fontBold;
        private readonly Font _fontBadge;
        private readonly Font _fontKeyCap;

        private bool _allowRealClose;
        private bool _isUpdatingUi;
        private bool _isCapturing;
        private MicControlState _currentState = MicControlState.Disabled;

        // Status card controls
        private Panel _pnlStatusBadge;
        private Label _lblDeviceName;
        private Label _lblActiveSessions;
        private Label _lblLatency;

        // Master switch
        private CheckBox _chkMasterEnabled;

        // Key binding controls
        private Label _lblCurrentBinding;
        private Button _btnCaptureKey;
        private Label _lblCaptureHint;

        // Mode controls
        private RadioButton _rbHoldToTalk;
        private RadioButton _rbToggle;

        // Advanced & residency controls
        private CheckBox _chkControlAllMics;
        private CheckBox _chkInterceptOriginalKey;
        private CheckBox _chkShowOverlay;
        private ComboBox _cmbOverlayCorner;
        private CheckBox _chkAutoStart;

        public SettingsForm(PushToTalkController controller)
        {
            if (controller == null)
            {
                throw new ArgumentNullException("controller");
            }

            _controller = controller;
            _toolTip = new ToolTip();
            _sessionRefreshTimer = new Timer();
            _sessionRefreshTimer.Interval = 1500;
            _sessionRefreshTimer.Tick += OnSessionRefreshTimerTick;
            _formIcon = TrayIconFactory.CreateAppIcon();

            _fontRegular = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
            _fontSmall = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            _fontSectionTitle = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _fontBold = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _fontBadge = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _fontKeyCap = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold);

            InitializeLayout();
            SyncFromController();
        }

        public void ForceClose()
        {
            _allowRealClose = true;
            _sessionRefreshTimer.Stop();
            CancelCaptureIfActive();
            if (!IsDisposed)
            {
                Close();
            }
        }

        public void SyncFromController()
        {
            if (IsDisposed)
            {
                return;
            }

            AppConfig snapshot = _controller.GetConfigSnapshot();
            RefreshConfig(snapshot);
            RefreshStatus(
                _controller.CurrentState,
                _controller.CurrentDeviceName,
                _controller.HasDevice,
                _controller.LastSwitchLatencyMs,
                _controller.MaxSwitchLatencyMs,
                _controller.SwitchCount,
                _controller.ControlledDevicesSummary);

            if (Visible)
            {
                RefreshActiveSessions();
            }
        }

        public void RefreshStatus(
            MicControlState state,
            string deviceName,
            bool hasDevice,
            double lastLatencyMs,
            double maxLatencyMs,
            long switchCount)
        {
            RefreshStatus(
                state,
                deviceName,
                hasDevice,
                lastLatencyMs,
                maxLatencyMs,
                switchCount,
                _controller.ControlledDevicesSummary);
        }

        public void RefreshStatus(
            MicControlState state,
            string deviceName,
            bool hasDevice,
            double lastLatencyMs,
            double maxLatencyMs,
            long switchCount,
            string controlledDevicesSummary)
        {
            if (IsDisposed)
            {
                return;
            }

            _currentState = state;
            _pnlStatusBadge.Invalidate();

            string displayScope;
            if (!hasDevice)
            {
                displayScope = "控制范围：未检测到可用麦克风";
                _lblDeviceName.ForeColor = Color.FromArgb(185, 28, 28);
            }
            else if (!string.IsNullOrWhiteSpace(controlledDevicesSummary))
            {
                displayScope = "控制范围：" + controlledDevicesSummary;
                _lblDeviceName.ForeColor = TextPrimaryColor;
            }
            else if (!string.IsNullOrWhiteSpace(deviceName))
            {
                displayScope = "控制范围：" + deviceName;
                _lblDeviceName.ForeColor = TextPrimaryColor;
            }
            else
            {
                displayScope = "控制范围：未检测到可用麦克风";
                _lblDeviceName.ForeColor = Color.FromArgb(185, 28, 28);
            }

            _lblDeviceName.Text = displayScope;
            _toolTip.SetToolTip(_lblDeviceName, displayScope);

            if (switchCount > 0)
            {
                _lblLatency.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "最近切换延迟：{0:0.0} ms（峰值 {1:0.0} ms，已切换 {2} 次）",
                    lastLatencyMs,
                    maxLatencyMs,
                    switchCount);
            }
            else
            {
                _lblLatency.Text = "最近切换延迟：尚未触发按键切换";
            }
        }

        private void RefreshActiveSessions()
        {
            if (IsDisposed)
            {
                return;
            }

            string sessions = _controller.GetActiveCaptureSessionsSummary();
            if (string.IsNullOrWhiteSpace(sessions))
            {
                _lblActiveSessions.Text = "当前无应用正在录音";
                _lblActiveSessions.ForeColor = TextSecondaryColor;
                _toolTip.SetToolTip(_lblActiveSessions, "当前未检测到正在采集音频的应用程序");
            }
            else
            {
                string display = "当前正在录音：" + sessions;
                _lblActiveSessions.Text = display;
                _lblActiveSessions.ForeColor = AccentBlueColor;
                _toolTip.SetToolTip(_lblActiveSessions, display);
            }
        }

        public void RefreshConfig(AppConfig config)
        {
            if (IsDisposed || config == null)
            {
                return;
            }

            _isUpdatingUi = true;
            try
            {
                _chkMasterEnabled.Checked = config.MasterEnabled;

                string bindingName = (config.Binding != null && !string.IsNullOrWhiteSpace(config.Binding.DisplayName))
                    ? config.Binding.DisplayName
                    : "鼠标侧键 1 (Mouse4)";
                _lblCurrentBinding.Text = bindingName;

                if (config.Mode == PushToTalkMode.Toggle)
                {
                    _rbToggle.Checked = true;
                }
                else
                {
                    _rbHoldToTalk.Checked = true;
                }

                _chkControlAllMics.Checked = (config.ControlScope == MicControlScope.AllActiveMicrophones);
                _chkInterceptOriginalKey.Checked = config.InterceptOriginalKey;
                _chkShowOverlay.Checked = config.ShowOverlay;
                SelectOverlayCorner(config.OverlayCorner);
                _cmbOverlayCorner.Enabled = config.ShowOverlay;
                _chkAutoStart.Checked = config.AutoStart;
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        public void HandleKeyCaptured(InputCapturedEventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            SetCaptureVisualState(false);

            if (e != null && !e.Cancelled && e.Binding != null)
            {
                _lblCurrentBinding.Text = e.Binding.DisplayName;
                _lblCaptureHint.Text = "已成功绑定：" + e.Binding.DisplayName;
                _lblCaptureHint.ForeColor = Color.FromArgb(21, 128, 61);
            }
            else
            {
                _lblCaptureHint.Text = "已取消按键绑定（支持鼠标侧键/中键及任意键盘键，不支持鼠标左/右键）";
                _lblCaptureHint.ForeColor = TextSecondaryColor;
            }
        }

        private void InitializeLayout()
        {
            SuspendLayout();

            Text = "按键麦克风 (PushToTalk-Mic) v1.0.1 - 设置";
            Icon = _formIcon;
            Font = _fontRegular;
            BackColor = PageBackColor;
            ForeColor = TextPrimaryColor;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(590, 694);
            KeyPreview = true;

            int marginX = 16;
            int cardWidth = ClientSize.Width - marginX * 2;
            int y = 14;

            // 1. Top Status Card
            Panel cardStatus = CreateCardPanel(marginX, y, cardWidth, 120);
            _pnlStatusBadge = new Panel();
            _pnlStatusBadge.Name = "pnlStatusBadge";
            _pnlStatusBadge.Location = new Point(16, 12);
            _pnlStatusBadge.Size = new Size(124, 30);
            _pnlStatusBadge.BackColor = CardBackColor;
            _pnlStatusBadge.Paint += OnStatusBadgePaint;

            Label lblStatusTitle = new Label();
            lblStatusTitle.Text = "实时状态监控";
            lblStatusTitle.Font = _fontSectionTitle;
            lblStatusTitle.ForeColor = TextPrimaryColor;
            lblStatusTitle.AutoSize = true;
            lblStatusTitle.Location = new Point(150, 18);

            _lblDeviceName = new Label();
            _lblDeviceName.Name = "lblDeviceName";
            _lblDeviceName.Font = _fontRegular;
            _lblDeviceName.ForeColor = TextPrimaryColor;
            _lblDeviceName.AutoEllipsis = true;
            _lblDeviceName.Location = new Point(16, 48);
            _lblDeviceName.Size = new Size(cardWidth - 32, 20);

            _lblActiveSessions = new Label();
            _lblActiveSessions.Name = "lblActiveSessions";
            _lblActiveSessions.Text = "当前无应用正在录音";
            _lblActiveSessions.Font = _fontSmall;
            _lblActiveSessions.ForeColor = TextSecondaryColor;
            _lblActiveSessions.AutoEllipsis = true;
            _lblActiveSessions.Location = new Point(16, 70);
            _lblActiveSessions.Size = new Size(cardWidth - 32, 20);

            _lblLatency = new Label();
            _lblLatency.Name = "lblLatency";
            _lblLatency.Font = _fontSmall;
            _lblLatency.ForeColor = TextSecondaryColor;
            _lblLatency.AutoEllipsis = true;
            _lblLatency.Location = new Point(16, 92);
            _lblLatency.Size = new Size(cardWidth - 32, 18);

            cardStatus.Controls.Add(_pnlStatusBadge);
            cardStatus.Controls.Add(lblStatusTitle);
            cardStatus.Controls.Add(_lblDeviceName);
            cardStatus.Controls.Add(_lblActiveSessions);
            cardStatus.Controls.Add(_lblLatency);
            Controls.Add(cardStatus);
            y += cardStatus.Height + 10;

            // 2. Master Switch Card
            Panel cardMaster = CreateCardPanel(marginX, y, cardWidth, 52);
            _chkMasterEnabled = new CheckBox();
            _chkMasterEnabled.Name = "chkMasterEnabled";
            _chkMasterEnabled.Text = "启用按键麦克风（关闭后立即恢复麦克风正常收音）";
            _chkMasterEnabled.Font = _fontBold;
            _chkMasterEnabled.ForeColor = TextPrimaryColor;
            _chkMasterEnabled.AutoSize = false;
            _chkMasterEnabled.Location = new Point(16, 12);
            _chkMasterEnabled.Size = new Size(cardWidth - 32, 28);
            _chkMasterEnabled.CheckedChanged += OnMasterEnabledChanged;
            cardMaster.Controls.Add(_chkMasterEnabled);
            Controls.Add(cardMaster);
            y += cardMaster.Height + 10;

            // 3. Key Binding Card
            Panel cardBinding = CreateCardPanel(marginX, y, cardWidth, 124);
            Label lblBindingTitle = new Label();
            lblBindingTitle.Text = "绑定按键";
            lblBindingTitle.Font = _fontSectionTitle;
            lblBindingTitle.ForeColor = TextPrimaryColor;
            lblBindingTitle.AutoSize = true;
            lblBindingTitle.Location = new Point(16, 12);

            Label lblBindingPrefix = new Label();
            lblBindingPrefix.Text = "当前已绑定：";
            lblBindingPrefix.Font = _fontRegular;
            lblBindingPrefix.ForeColor = TextSecondaryColor;
            lblBindingPrefix.AutoSize = true;
            lblBindingPrefix.Location = new Point(96, 13);

            _lblCurrentBinding = new Label();
            _lblCurrentBinding.Name = "lblCurrentBinding";
            _lblCurrentBinding.Font = _fontKeyCap;
            _lblCurrentBinding.ForeColor = AccentBlueColor;
            _lblCurrentBinding.BackColor = Color.FromArgb(239, 246, 255);
            _lblCurrentBinding.AutoSize = true;
            _lblCurrentBinding.Padding = new Padding(8, 2, 8, 2);
            _lblCurrentBinding.Location = new Point(182, 10);

            _btnCaptureKey = new Button();
            _btnCaptureKey.Name = "btnCaptureKey";
            _btnCaptureKey.Text = "点击此处，然后按任意键或鼠标键完成绑定";
            _btnCaptureKey.Font = _fontBold;
            _btnCaptureKey.FlatStyle = FlatStyle.Flat;
            _btnCaptureKey.BackColor = CaptureIdleBackColor;
            _btnCaptureKey.ForeColor = TextPrimaryColor;
            _btnCaptureKey.FlatAppearance.BorderColor = CaptureIdleBorderColor;
            _btnCaptureKey.FlatAppearance.BorderSize = 1;
            _btnCaptureKey.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
            _btnCaptureKey.FlatAppearance.MouseDownBackColor = Color.FromArgb(226, 232, 240);
            _btnCaptureKey.Cursor = Cursors.Hand;
            _btnCaptureKey.Location = new Point(16, 42);
            _btnCaptureKey.Size = new Size(cardWidth - 32, 44);
            _btnCaptureKey.Click += OnCaptureButtonClick;

            _lblCaptureHint = new Label();
            _lblCaptureHint.Name = "lblCaptureHint";
            _lblCaptureHint.Text = "支持鼠标侧键（Mouse4 / Mouse5）、鼠标中键及任意键盘按键";
            _lblCaptureHint.Font = _fontSmall;
            _lblCaptureHint.ForeColor = TextSecondaryColor;
            _lblCaptureHint.AutoEllipsis = true;
            _lblCaptureHint.Location = new Point(16, 94);
            _lblCaptureHint.Size = new Size(cardWidth - 32, 20);

            cardBinding.Controls.Add(lblBindingTitle);
            cardBinding.Controls.Add(lblBindingPrefix);
            cardBinding.Controls.Add(_lblCurrentBinding);
            cardBinding.Controls.Add(_btnCaptureKey);
            cardBinding.Controls.Add(_lblCaptureHint);
            Controls.Add(cardBinding);
            y += cardBinding.Height + 10;

            // 4. Mode Card
            Panel cardMode = CreateCardPanel(marginX, y, cardWidth, 92);
            Label lblModeTitle = new Label();
            lblModeTitle.Text = "工作模式";
            lblModeTitle.Font = _fontSectionTitle;
            lblModeTitle.ForeColor = TextPrimaryColor;
            lblModeTitle.AutoSize = true;
            lblModeTitle.Location = new Point(16, 10);

            _rbHoldToTalk = new RadioButton();
            _rbHoldToTalk.Name = "rbHoldToTalk";
            _rbHoldToTalk.Text = "按住说话（默认，Discord 风格：按住开麦，松开即静音）";
            _rbHoldToTalk.Font = _fontRegular;
            _rbHoldToTalk.ForeColor = TextPrimaryColor;
            _rbHoldToTalk.AutoSize = false;
            _rbHoldToTalk.Location = new Point(18, 34);
            _rbHoldToTalk.Size = new Size(cardWidth - 36, 24);
            _rbHoldToTalk.CheckedChanged += OnModeRadioChanged;

            _rbToggle = new RadioButton();
            _rbToggle.Name = "rbToggle";
            _rbToggle.Text = "按一下切换（按一下开麦，再按一下静音）";
            _rbToggle.Font = _fontRegular;
            _rbToggle.ForeColor = TextPrimaryColor;
            _rbToggle.AutoSize = false;
            _rbToggle.Location = new Point(18, 60);
            _rbToggle.Size = new Size(cardWidth - 36, 24);
            _rbToggle.CheckedChanged += OnModeRadioChanged;

            cardMode.Controls.Add(lblModeTitle);
            cardMode.Controls.Add(_rbHoldToTalk);
            cardMode.Controls.Add(_rbToggle);
            Controls.Add(cardMode);
            y += cardMode.Height + 10;

            // 5. Advanced & Residency Card
            Panel cardAdvanced = CreateCardPanel(marginX, y, cardWidth, 162);
            Label lblAdvTitle = new Label();
            lblAdvTitle.Text = "高级与常驻选项";
            lblAdvTitle.Font = _fontSectionTitle;
            lblAdvTitle.ForeColor = TextPrimaryColor;
            lblAdvTitle.AutoSize = true;
            lblAdvTitle.Location = new Point(16, 10);

            _chkControlAllMics = new CheckBox();
            _chkControlAllMics.Name = "chkControlAllMics";
            _chkControlAllMics.Text = "控制全部活动麦克风（推荐：兼容 Chrome / Muse 等自选非默认麦的应用）";
            _chkControlAllMics.Font = _fontRegular;
            _chkControlAllMics.ForeColor = TextPrimaryColor;
            _chkControlAllMics.AutoSize = false;
            _chkControlAllMics.Location = new Point(18, 34);
            _chkControlAllMics.Size = new Size(cardWidth - 36, 26);
            _chkControlAllMics.CheckedChanged += OnControlAllMicsChanged;

            _chkInterceptOriginalKey = new CheckBox();
            _chkInterceptOriginalKey.Name = "chkInterceptOriginalKey";
            _chkInterceptOriginalKey.Text = "拦截按键原功能（默认不勾选；勾选后可阻止鼠标侧键在浏览器前进/后退）";
            _chkInterceptOriginalKey.Font = _fontRegular;
            _chkInterceptOriginalKey.ForeColor = TextPrimaryColor;
            _chkInterceptOriginalKey.AutoSize = false;
            _chkInterceptOriginalKey.Location = new Point(18, 64);
            _chkInterceptOriginalKey.Size = new Size(cardWidth - 36, 26);
            _chkInterceptOriginalKey.CheckedChanged += OnInterceptChanged;

            _chkShowOverlay = new CheckBox();
            _chkShowOverlay.Name = "chkShowOverlay";
            _chkShowOverlay.Text = "显示屏幕角落悬浮指示";
            _chkShowOverlay.Font = _fontRegular;
            _chkShowOverlay.ForeColor = TextPrimaryColor;
            _chkShowOverlay.AutoSize = false;
            _chkShowOverlay.Location = new Point(18, 94);
            _chkShowOverlay.Size = new Size(196, 26);
            _chkShowOverlay.CheckedChanged += OnShowOverlayChanged;

            Label lblCorner = new Label();
            lblCorner.Text = "位置：";
            lblCorner.Font = _fontRegular;
            lblCorner.ForeColor = TextSecondaryColor;
            lblCorner.AutoSize = true;
            lblCorner.Location = new Point(228, 98);

            _cmbOverlayCorner = new ComboBox();
            _cmbOverlayCorner.Name = "cmbOverlayCorner";
            _cmbOverlayCorner.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbOverlayCorner.Font = _fontRegular;
            _cmbOverlayCorner.Location = new Point(276, 93);
            _cmbOverlayCorner.Size = new Size(116, 26);
            _cmbOverlayCorner.Items.Add("右下角");
            _cmbOverlayCorner.Items.Add("右上角");
            _cmbOverlayCorner.Items.Add("左上角");
            _cmbOverlayCorner.Items.Add("左下角");
            _cmbOverlayCorner.SelectedIndex = 0;
            _cmbOverlayCorner.SelectedIndexChanged += OnOverlayCornerChanged;

            _chkAutoStart = new CheckBox();
            _chkAutoStart.Name = "chkAutoStart";
            _chkAutoStart.Text = "开机自动启动（在启动文件夹创建快捷方式，不写注册表）";
            _chkAutoStart.Font = _fontRegular;
            _chkAutoStart.ForeColor = TextPrimaryColor;
            _chkAutoStart.AutoSize = false;
            _chkAutoStart.Location = new Point(18, 126);
            _chkAutoStart.Size = new Size(cardWidth - 36, 26);
            _chkAutoStart.CheckedChanged += OnAutoStartChanged;

            cardAdvanced.Controls.Add(lblAdvTitle);
            cardAdvanced.Controls.Add(_chkControlAllMics);
            cardAdvanced.Controls.Add(_chkInterceptOriginalKey);
            cardAdvanced.Controls.Add(_chkShowOverlay);
            cardAdvanced.Controls.Add(lblCorner);
            cardAdvanced.Controls.Add(_cmbOverlayCorner);
            cardAdvanced.Controls.Add(_chkAutoStart);
            Controls.Add(cardAdvanced);
            y += cardAdvanced.Height + 10;

            // 6. Footer Notice Banner
            Panel pnlNotice = new Panel();
            pnlNotice.Location = new Point(marginX, y);
            pnlNotice.Size = new Size(cardWidth, 66);
            pnlNotice.BackColor = NoticeBackColor;
            pnlNotice.Paint += OnNoticePanelPaint;

            Label lblNotice = new Label();
            lblNotice.Text = "提示：正常退出程序或关闭总开关时，会自动取消麦克风静音。若程序异常崩溃或被强杀，麦克风可能保持静音，在 Windows 系统声音设置中手动取消静音即可。";
            lblNotice.Font = _fontSmall;
            lblNotice.ForeColor = NoticeTextColor;
            lblNotice.BackColor = Color.Transparent;
            lblNotice.Location = new Point(12, 10);
            lblNotice.Size = new Size(cardWidth - 24, 48);
            pnlNotice.Controls.Add(lblNotice);
            Controls.Add(pnlNotice);

            Deactivate += OnFormDeactivate;
            VisibleChanged += OnFormVisibleChanged;
            FormClosing += OnSettingsFormClosing;

            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(false);
            PerformLayout();
        }

        private Panel CreateCardPanel(int x, int y, int width, int height)
        {
            Panel panel = new Panel();
            panel.Location = new Point(x, y);
            panel.Size = new Size(width, height);
            panel.BackColor = CardBackColor;
            panel.Paint += OnCardPanelPaint;
            return panel;
        }

        private void OnCardPanelPaint(object sender, PaintEventArgs e)
        {
            Panel p = sender as Panel;
            if (p == null)
            {
                return;
            }

            using (Pen borderPen = new Pen(CardBorderColor, 1f))
            {
                e.Graphics.DrawRectangle(borderPen, 0, 0, p.Width - 1, p.Height - 1);
            }
        }

        private void OnNoticePanelPaint(object sender, PaintEventArgs e)
        {
            Panel p = sender as Panel;
            if (p == null)
            {
                return;
            }

            using (Pen borderPen = new Pen(NoticeBorderColor, 1f))
            {
                e.Graphics.DrawRectangle(borderPen, 0, 0, p.Width - 1, p.Height - 1);
            }
        }

        private void OnStatusBadgePaint(object sender, PaintEventArgs e)
        {
            Panel p = sender as Panel;
            if (p == null)
            {
                return;
            }

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bgColor;
            Color dotColor;
            Color textColor;
            string label;

            switch (_currentState)
            {
                case MicControlState.Muted:
                    bgColor = Color.FromArgb(254, 226, 226);
                    dotColor = Color.FromArgb(220, 38, 38);
                    textColor = Color.FromArgb(153, 27, 27);
                    label = "静音中";
                    break;
                case MicControlState.Talking:
                    bgColor = Color.FromArgb(220, 252, 231);
                    dotColor = Color.FromArgb(22, 163, 74);
                    textColor = Color.FromArgb(22, 101, 52);
                    label = "正在说话";
                    break;
                default:
                    bgColor = Color.FromArgb(229, 231, 235);
                    dotColor = Color.FromArgb(107, 114, 128);
                    textColor = Color.FromArgb(55, 65, 81);
                    label = "已关闭";
                    break;
            }

            RectangleF rect = new RectangleF(0.5f, 0.5f, p.Width - 1.5f, p.Height - 1.5f);
            float radius = rect.Height / 2f;

            using (GraphicsPath path = CreatePillPath(rect, radius))
            using (SolidBrush bgBrush = new SolidBrush(bgColor))
            {
                g.FillPath(bgBrush, path);
            }

            float scale = p.Height / 30.0f;
            if (scale < 1.0f) scale = 1.0f;
            float dotSize = 9f * scale;
            float dotX = 14f * scale;
            float dotY = (p.Height - dotSize) / 2f;
            using (SolidBrush dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);
            }

            int textLeft = (int)Math.Round(dotX + dotSize + 7f * scale);
            Rectangle textRect = new Rectangle(textLeft, 0, Math.Max(10, p.Width - textLeft - 6), p.Height);
            TextRenderer.DrawText(
                g,
                label,
                _fontBadge,
                textRect,
                textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private static GraphicsPath CreatePillPath(RectangleF rect, float radius)
        {
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;

            GraphicsPath path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private void OnCaptureButtonClick(object sender, EventArgs e)
        {
            if (_isCapturing)
            {
                CancelCaptureIfActive();
                _lblCaptureHint.Text = "已取消按键绑定";
                _lblCaptureHint.ForeColor = TextSecondaryColor;
                return;
            }

            SetCaptureVisualState(true);
            _lblCaptureHint.Text = "等待按键输入中...（点击此框或按 Esc 可随时取消）";
            _lblCaptureHint.ForeColor = AccentBlueColor;
            _controller.BeginKeyCapture();
        }

        private void SetCaptureVisualState(bool capturing)
        {
            _isCapturing = capturing;
            if (capturing)
            {
                _btnCaptureKey.Text = "请按下键盘任意键或鼠标侧键（按 Esc 取消）...";
                _btnCaptureKey.BackColor = CaptureActiveBackColor;
                _btnCaptureKey.ForeColor = Color.FromArgb(29, 78, 216);
                _btnCaptureKey.FlatAppearance.BorderColor = CaptureActiveBorderColor;
                _btnCaptureKey.FlatAppearance.BorderSize = 2;
                _btnCaptureKey.FlatAppearance.MouseOverBackColor = Color.FromArgb(219, 234, 254);
            }
            else
            {
                _btnCaptureKey.Text = "点击此处，然后按任意键或鼠标键完成绑定";
                _btnCaptureKey.BackColor = CaptureIdleBackColor;
                _btnCaptureKey.ForeColor = TextPrimaryColor;
                _btnCaptureKey.FlatAppearance.BorderColor = CaptureIdleBorderColor;
                _btnCaptureKey.FlatAppearance.BorderSize = 1;
                _btnCaptureKey.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
            }
        }

        private void CancelCaptureIfActive()
        {
            if (_isCapturing || _controller.IsCapturingKey)
            {
                SetCaptureVisualState(false);
                _controller.CancelKeyCapture();
            }
        }

        private void OnMasterEnabledChanged(object sender, EventArgs e)
        {
            if (_isUpdatingUi)
            {
                return;
            }

            _controller.SetMasterEnabled(_chkMasterEnabled.Checked);
        }

        private void OnModeRadioChanged(object sender, EventArgs e)
        {
            if (_isUpdatingUi)
            {
                return;
            }

            RadioButton rb = sender as RadioButton;
            if (rb == null || !rb.Checked)
            {
                return;
            }

            PushToTalkMode mode = _rbToggle.Checked ? PushToTalkMode.Toggle : PushToTalkMode.HoldToTalk;
            _controller.SetMode(mode);
        }

        private void OnControlAllMicsChanged(object sender, EventArgs e)
        {
            if (_isUpdatingUi)
            {
                return;
            }

            MicControlScope scope = _chkControlAllMics.Checked
                ? MicControlScope.AllActiveMicrophones
                : MicControlScope.DefaultDeviceOnly;
            _controller.SetControlScope(scope);
        }

        private void OnSessionRefreshTimerTick(object sender, EventArgs e)
        {
            if (IsDisposed || !Visible)
            {
                _sessionRefreshTimer.Stop();
                return;
            }

            RefreshActiveSessions();
        }

        private void OnInterceptChanged(object sender, EventArgs e)
        {
            if (_isUpdatingUi)
            {
                return;
            }

            _controller.SetInterceptOriginalKey(_chkInterceptOriginalKey.Checked);
        }

        private void OnShowOverlayChanged(object sender, EventArgs e)
        {
            if (_isUpdatingUi)
            {
                return;
            }

            _cmbOverlayCorner.Enabled = _chkShowOverlay.Checked;
            _controller.SetShowOverlay(_chkShowOverlay.Checked);
        }

        private void OnOverlayCornerChanged(object sender, EventArgs e)
        {
            if (_isUpdatingUi)
            {
                return;
            }

            OverlayCorner corner = GetSelectedOverlayCorner();
            _controller.SetOverlayCorner(corner);
        }

        private void OnAutoStartChanged(object sender, EventArgs e)
        {
            if (_isUpdatingUi)
            {
                return;
            }

            _controller.SetAutoStart(_chkAutoStart.Checked);
        }

        private void SelectOverlayCorner(OverlayCorner corner)
        {
            int index;
            switch (corner)
            {
                case OverlayCorner.TopRight:
                    index = 1;
                    break;
                case OverlayCorner.TopLeft:
                    index = 2;
                    break;
                case OverlayCorner.BottomLeft:
                    index = 3;
                    break;
                default:
                    index = 0;
                    break;
            }

            if (_cmbOverlayCorner.SelectedIndex != index)
            {
                _cmbOverlayCorner.SelectedIndex = index;
            }
        }

        private OverlayCorner GetSelectedOverlayCorner()
        {
            switch (_cmbOverlayCorner.SelectedIndex)
            {
                case 1:
                    return OverlayCorner.TopRight;
                case 2:
                    return OverlayCorner.TopLeft;
                case 3:
                    return OverlayCorner.BottomLeft;
                default:
                    return OverlayCorner.BottomRight;
            }
        }

        private void OnFormDeactivate(object sender, EventArgs e)
        {
            CancelCaptureIfActive();
        }

        private void OnFormVisibleChanged(object sender, EventArgs e)
        {
            if (!Visible)
            {
                _sessionRefreshTimer.Stop();
                CancelCaptureIfActive();
            }
            else
            {
                SyncFromController();
                _sessionRefreshTimer.Start();
            }
        }

        private void OnSettingsFormClosing(object sender, FormClosingEventArgs e)
        {
            CancelCaptureIfActive();

            if (!_allowRealClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                _sessionRefreshTimer.Stop();
                Hide();
            }
            else
            {
                _sessionRefreshTimer.Stop();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _sessionRefreshTimer.Stop();
                _sessionRefreshTimer.Dispose();
                _toolTip.Dispose();
                _formIcon.Dispose();
                _fontRegular.Dispose();
                _fontSmall.Dispose();
                _fontSectionTitle.Dispose();
                _fontBold.Dispose();
                _fontBadge.Dispose();
                _fontKeyCap.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
