using System;
using System.Diagnostics;
using System.Threading;
using PushToTalkMic.Config;
using PushToTalkMic.Input;

namespace PushToTalkMic.Core
{
    public sealed class PushToTalkController : IDisposable
    {
        private const int SyncAudioTimeoutMs = 1500;

        private readonly IMicrophoneService _micService;
        private readonly ConfigStore _configStore;
        private readonly StartupShortcutManager _startupManager;
        private readonly GlobalInputHook _inputHook;
        private readonly object _stateLock = new object();

        private AppConfig _config;
        private MicControlState _currentState;
        private bool _isBindingHeld;
        private bool _isStarted;
        private bool _isShutdown;

        private double _lastSwitchLatencyMs;
        private double _maxSwitchLatencyMs;
        private long _switchCount;

        public event EventHandler<StateChangedEventArgs> StateChanged;
        public event EventHandler<AppConfig> ConfigChanged;
        public event EventHandler<InputCapturedEventArgs> KeyCaptured;
        public event EventHandler<string> ErrorOccurred;

        public PushToTalkController(
            IMicrophoneService micService,
            ConfigStore configStore,
            StartupShortcutManager startupManager)
        {
            if (micService == null)
            {
                throw new ArgumentNullException("micService");
            }
            if (configStore == null)
            {
                throw new ArgumentNullException("configStore");
            }

            _micService = micService;
            _configStore = configStore;
            _startupManager = startupManager;
            _inputHook = new GlobalInputHook();

            _config = _configStore.Load();
            if (_startupManager != null)
            {
                try
                {
                    _config.AutoStart = _startupManager.IsEnabled();
                }
                catch
                {
                    // Ignore startup folder read failures during initialization.
                }
            }

            _currentState = _config.MasterEnabled ? MicControlState.Muted : MicControlState.Disabled;
            _isBindingHeld = false;
        }

        public MicControlState CurrentState
        {
            get
            {
                lock (_stateLock)
                {
                    return _currentState;
                }
            }
        }

        public string CurrentDeviceName
        {
            get { return _micService.CurrentDeviceName; }
        }

        public bool HasDevice
        {
            get { return _micService.HasDevice; }
        }

        public int ControlledDeviceCount
        {
            get { return _micService.ControlledDeviceCount; }
        }

        public string ControlledDevicesSummary
        {
            get { return _micService.ControlledDevicesSummary; }
        }

        public string GetActiveCaptureSessionsSummary()
        {
            try
            {
                string summary = _micService.GetActiveCaptureSessionsSummary();
                return summary ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public double LastSwitchLatencyMs
        {
            get
            {
                lock (_stateLock)
                {
                    return _lastSwitchLatencyMs;
                }
            }
        }

        public double MaxSwitchLatencyMs
        {
            get
            {
                lock (_stateLock)
                {
                    return _maxSwitchLatencyMs;
                }
            }
        }

        public long SwitchCount
        {
            get
            {
                lock (_stateLock)
                {
                    return _switchCount;
                }
            }
        }

        public bool IsCapturingKey
        {
            get { return _inputHook.IsCapturing; }
        }

        public AppConfig GetConfigSnapshot()
        {
            lock (_stateLock)
            {
                return _config.Clone();
            }
        }

        public void Start()
        {
            AppConfig snapshot;
            MicControlState initialState;

            lock (_stateLock)
            {
                if (_isStarted || _isShutdown)
                {
                    return;
                }

                _isStarted = true;
                _isBindingHeld = false;
                _currentState = _config.MasterEnabled ? MicControlState.Muted : MicControlState.Disabled;
                initialState = _currentState;
                snapshot = _config.Clone();
            }

            _micService.DefaultDeviceChanged += OnDefaultDeviceChanged;
            _micService.MuteApplied += OnMuteApplied;

            _inputHook.BoundInputCallback = new Action<bool, long>(OnBoundInputStateChanged);
            _inputHook.KeyCaptured += OnHookKeyCaptured;
            _inputHook.UpdateBindingSettings(snapshot.Binding, snapshot.MasterEnabled, snapshot.InterceptOriginalKey);

            try
            {
                _inputHook.Install();
            }
            catch (Exception ex)
            {
                RaiseError("安装全局按键监听钩子失败：" + ex.Message);
            }

            try
            {
                _micService.SetControlScope(snapshot.ControlScope);
            }
            catch (Exception ex)
            {
                RaiseError("初始化麦克风控制范围失败：" + ex.Message);
            }

            try
            {
                if (snapshot.MasterEnabled)
                {
                    _micService.SetMuteSync(true, SyncAudioTimeoutMs);
                }
                else
                {
                    _micService.RestoreUnmutedSync(SyncAudioTimeoutMs);
                }
            }
            catch (Exception ex)
            {
                RaiseError("初始化麦克风状态失败：" + ex.Message);
            }

            RaiseConfigChanged(snapshot);
            RaiseStateChangedSync(initialState, _micService.CurrentDeviceName, LastSwitchLatencyMs);
        }

        public void Shutdown()
        {
            AppConfig snapshotToSave;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _isShutdown = true;
                _isStarted = false;
                _isBindingHeld = false;
                _currentState = MicControlState.Disabled;
                snapshotToSave = _config.Clone();
            }

            // 1. Always uninstall global input hooks first so no callbacks fire during teardown.
            try
            {
                _inputHook.KeyCaptured -= OnHookKeyCaptured;
                _inputHook.BoundInputCallback = null;
                _inputHook.Uninstall();
                _inputHook.Dispose();
            }
            catch
            {
            }

            // 2. Detach audio callbacks.
            try
            {
                _micService.DefaultDeviceChanged -= OnDefaultDeviceChanged;
                _micService.MuteApplied -= OnMuteApplied;
            }
            catch
            {
            }

            // 3. Synchronously restore microphone to unmuted state before exit.
            try
            {
                _micService.RestoreUnmutedSync(SyncAudioTimeoutMs);
            }
            catch
            {
            }

            // 4. Persist latest configuration safely.
            try
            {
                _configStore.Save(snapshotToSave);
            }
            catch
            {
            }

            // 5. Dispose microphone service resources.
            try
            {
                _micService.Dispose();
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            Shutdown();
        }

        public void SetMasterEnabled(bool enabled)
        {
            AppConfig snapshot;
            MicControlState newState;
            double lastLatency;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _config.MasterEnabled = enabled;
                _isBindingHeld = false;
                _currentState = enabled ? MicControlState.Muted : MicControlState.Disabled;
                newState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
                snapshot = _config.Clone();
            }

            _inputHook.UpdateBindingSettings(snapshot.Binding, snapshot.MasterEnabled, snapshot.InterceptOriginalKey);

            try
            {
                if (enabled)
                {
                    _micService.SetMuteSync(true, SyncAudioTimeoutMs);
                }
                else
                {
                    _micService.RestoreUnmutedSync(SyncAudioTimeoutMs);
                }
            }
            catch (Exception ex)
            {
                RaiseError("切换总开关时更新麦克风状态失败：" + ex.Message);
            }

            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
            RaiseStateChangedSync(newState, _micService.CurrentDeviceName, lastLatency);
        }

        public void SetMode(PushToTalkMode mode)
        {
            if (!Enum.IsDefined(typeof(PushToTalkMode), mode))
            {
                RaiseError("无效的工作模式。");
                return;
            }

            AppConfig snapshot;
            MicControlState newState;
            double lastLatency;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _config.Mode = mode;
                _isBindingHeld = false;
                _currentState = _config.MasterEnabled ? MicControlState.Muted : MicControlState.Disabled;
                newState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
                snapshot = _config.Clone();
            }

            if (snapshot.MasterEnabled)
            {
                _micService.RequestMute(true, Stopwatch.GetTimestamp());
            }

            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
            RaiseStateChangedSync(newState, _micService.CurrentDeviceName, lastLatency);
        }

        public void SetBinding(InputBinding binding)
        {
            if (binding == null)
            {
                RaiseError("绑定按键不能为空。");
                return;
            }

            int normalizedCode = binding.Kind == InputBindingKind.Keyboard
                ? KeyNameHelper.NormalizeVirtualKey(binding.Code)
                : binding.Code;

            if (!KeyNameHelper.IsSupportedBinding(binding.Kind, normalizedCode))
            {
                RaiseError("不支持绑定鼠标左键或右键，请选择鼠标侧键、中键或键盘按键。");
                return;
            }

            string displayName = KeyNameHelper.GetDisplayName(binding.Kind, normalizedCode);
            InputBinding normalizedBinding = new InputBinding(binding.Kind, normalizedCode, displayName);

            AppConfig snapshot;
            MicControlState newState;
            double lastLatency;
            bool wasAlreadySameSafeState = false;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                MicControlState targetSafeState = _config.MasterEnabled ? MicControlState.Muted : MicControlState.Disabled;
                if (_config.Binding != null &&
                    _config.Binding.Matches(normalizedBinding.Kind, normalizedBinding.Code) &&
                    string.Equals(_config.Binding.DisplayName, normalizedBinding.DisplayName, StringComparison.Ordinal) &&
                    !_isBindingHeld &&
                    _currentState == targetSafeState)
                {
                    wasAlreadySameSafeState = true;
                }

                _config.Binding = normalizedBinding;
                _isBindingHeld = false;
                _currentState = targetSafeState;
                newState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
                snapshot = _config.Clone();
            }

            _inputHook.UpdateBindingSettings(snapshot.Binding, snapshot.MasterEnabled, snapshot.InterceptOriginalKey);

            if (wasAlreadySameSafeState)
            {
                return;
            }

            if (snapshot.MasterEnabled)
            {
                _micService.RequestMute(true, Stopwatch.GetTimestamp());
            }

            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
            RaiseStateChangedSync(newState, _micService.CurrentDeviceName, lastLatency);
        }

        public void SetControlScope(MicControlScope scope)
        {
            if (!Enum.IsDefined(typeof(MicControlScope), scope))
            {
                RaiseError("无效的麦克风控制范围。");
                return;
            }

            AppConfig snapshot;
            MicControlState currentState;
            double lastLatency;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _config.ControlScope = scope;
                currentState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
                snapshot = _config.Clone();
            }

            try
            {
                _micService.SetControlScope(scope);
            }
            catch (Exception ex)
            {
                RaiseError("切换麦克风控制范围失败：" + ex.Message);
            }

            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
            RaiseStateChangedSync(currentState, _micService.CurrentDeviceName, lastLatency);
        }

        public void SetInterceptOriginalKey(bool intercept)
        {
            AppConfig snapshot;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _config.InterceptOriginalKey = intercept;
                snapshot = _config.Clone();
            }

            _inputHook.UpdateBindingSettings(snapshot.Binding, snapshot.MasterEnabled, snapshot.InterceptOriginalKey);
            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
        }

        public void SetShowOverlay(bool show)
        {
            AppConfig snapshot;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _config.ShowOverlay = show;
                snapshot = _config.Clone();
            }

            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
        }

        public void SetOverlayCorner(OverlayCorner corner)
        {
            if (!Enum.IsDefined(typeof(OverlayCorner), corner))
            {
                RaiseError("无效的悬浮指示位置。");
                return;
            }

            AppConfig snapshot;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _config.OverlayCorner = corner;
                snapshot = _config.Clone();
            }

            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
        }

        public void SetAutoStart(bool autoStart)
        {
            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }
            }

            bool effectiveAutoStart = autoStart;
            if (_startupManager != null)
            {
                try
                {
                    _startupManager.SetEnabled(autoStart);
                    effectiveAutoStart = _startupManager.IsEnabled();
                }
                catch (Exception ex)
                {
                    try
                    {
                        effectiveAutoStart = _startupManager.IsEnabled();
                    }
                    catch
                    {
                        effectiveAutoStart = false;
                    }

                    RaiseError("设置开机自启动快捷方式失败：" + ex.Message);
                }
            }

            AppConfig snapshot;
            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                _config.AutoStart = effectiveAutoStart;
                snapshot = _config.Clone();
            }

            SaveConfigSafe(snapshot);
            RaiseConfigChanged(snapshot);
        }

        public void BeginKeyCapture()
        {
            bool shouldMuteForSafety = false;
            MicControlState newState = MicControlState.Disabled;
            double lastLatency = 0.0;

            lock (_stateLock)
            {
                if (_isShutdown || !_isStarted)
                {
                    return;
                }

                _isBindingHeld = false;
                if (_config.MasterEnabled &&
                    _config.Mode == PushToTalkMode.HoldToTalk &&
                    _currentState == MicControlState.Talking)
                {
                    _currentState = MicControlState.Muted;
                    shouldMuteForSafety = true;
                }

                newState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
            }

            if (shouldMuteForSafety)
            {
                _micService.RequestMute(true, Stopwatch.GetTimestamp());
                RaiseStateChangedSync(newState, _micService.CurrentDeviceName, lastLatency);
            }

            _inputHook.BeginCapture();
        }

        public void CancelKeyCapture()
        {
            if (_inputHook.CancelCapture())
            {
                RaiseKeyCaptured(new InputCapturedEventArgs(true, null));
            }
        }

        /// <summary>
        /// Invoked directly from GlobalInputHook callback thread.
        /// Must stay ultra-fast: updates in-memory state machine, signals audio thread non-blockingly,
        /// and dispatches UI notifications asynchronously via ThreadPool.
        /// </summary>
        private void OnBoundInputStateChanged(bool isDown, long timestampTicks)
        {
            bool shouldRequestMute = false;
            bool targetMuted = true;
            bool stateChanged = false;
            MicControlState newState = MicControlState.Disabled;
            double lastLatency = 0.0;

            lock (_stateLock)
            {
                if (!_isStarted || _isShutdown || !_config.MasterEnabled)
                {
                    _isBindingHeld = false;
                    return;
                }

                if (isDown)
                {
                    // Ignore OS keyboard auto-repeat WM_KEYDOWN while binding is already held.
                    if (_isBindingHeld)
                    {
                        return;
                    }

                    _isBindingHeld = true;

                    if (_config.Mode == PushToTalkMode.HoldToTalk)
                    {
                        if (_currentState != MicControlState.Talking)
                        {
                            _currentState = MicControlState.Talking;
                            stateChanged = true;
                        }
                        shouldRequestMute = true;
                        targetMuted = false;
                    }
                    else
                    {
                        if (_currentState == MicControlState.Talking)
                        {
                            _currentState = MicControlState.Muted;
                            targetMuted = true;
                        }
                        else
                        {
                            _currentState = MicControlState.Talking;
                            targetMuted = false;
                        }
                        stateChanged = true;
                        shouldRequestMute = true;
                    }
                }
                else
                {
                    bool wasHeld = _isBindingHeld;
                    _isBindingHeld = false;

                    if (_config.Mode == PushToTalkMode.HoldToTalk)
                    {
                        if (wasHeld || _currentState == MicControlState.Talking)
                        {
                            if (_currentState != MicControlState.Muted)
                            {
                                _currentState = MicControlState.Muted;
                                stateChanged = true;
                            }
                            shouldRequestMute = true;
                            targetMuted = true;
                        }
                    }
                }

                newState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
            }

            if (shouldRequestMute)
            {
                _micService.RequestMute(targetMuted, timestampTicks);
            }

            if (stateChanged)
            {
                RaiseStateChangedAsync(newState, _micService.CurrentDeviceName, lastLatency);
            }
        }

        private void OnHookKeyCaptured(object sender, InputCapturedEventArgs e)
        {
            if (e == null)
            {
                return;
            }

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }
            }

            if (!e.Cancelled && e.Binding != null)
            {
                SetBinding(e.Binding);
            }

            RaiseKeyCaptured(e);
        }

        private void OnDefaultDeviceChanged(object sender, DeviceChangedEventArgs e)
        {
            MicControlState currentState;
            double lastLatency;

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }
                currentState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
            }

            string deviceName = e != null ? e.DeviceName : _micService.CurrentDeviceName;
            RaiseStateChangedSync(currentState, deviceName, lastLatency);
        }

        private void OnMuteApplied(object sender, MuteAppliedEventArgs e)
        {
            if (e == null)
            {
                return;
            }

            MicControlState currentState;
            double lastLatency;
            bool hasError = !string.IsNullOrEmpty(e.ErrorMessage);

            lock (_stateLock)
            {
                if (_isShutdown)
                {
                    return;
                }

                if (!hasError && e.LatencyMs >= 0.0)
                {
                    _lastSwitchLatencyMs = e.LatencyMs;
                    if (e.LatencyMs > _maxSwitchLatencyMs)
                    {
                        _maxSwitchLatencyMs = e.LatencyMs;
                    }
                    _switchCount++;
                }

                currentState = _currentState;
                lastLatency = _lastSwitchLatencyMs;
            }

            if (hasError)
            {
                RaiseError("设置麦克风静音状态失败：" + e.ErrorMessage);
            }

            string deviceName = !string.IsNullOrEmpty(e.DeviceName) ? e.DeviceName : _micService.CurrentDeviceName;
            RaiseStateChangedSync(currentState, deviceName, lastLatency);
        }

        private void SaveConfigSafe(AppConfig snapshot)
        {
            try
            {
                _configStore.Save(snapshot);
            }
            catch (Exception ex)
            {
                RaiseError("保存配置文件失败：" + ex.Message);
            }
        }

        private void RaiseStateChangedAsync(MicControlState state, string deviceName, double lastLatencyMs)
        {
            StateChangedEventArgs args = new StateChangedEventArgs(state, deviceName, lastLatencyMs);
            ThreadPool.QueueUserWorkItem(new WaitCallback(DispatchStateChanged), args);
        }

        private void DispatchStateChanged(object state)
        {
            StateChangedEventArgs args = state as StateChangedEventArgs;
            if (args == null)
            {
                return;
            }

            EventHandler<StateChangedEventArgs> handler = StateChanged;
            if (handler != null)
            {
                handler(this, args);
            }
        }

        private void RaiseStateChangedSync(MicControlState state, string deviceName, double lastLatencyMs)
        {
            EventHandler<StateChangedEventArgs> handler = StateChanged;
            if (handler != null)
            {
                handler(this, new StateChangedEventArgs(state, deviceName, lastLatencyMs));
            }
        }

        private void RaiseConfigChanged(AppConfig snapshot)
        {
            EventHandler<AppConfig> handler = ConfigChanged;
            if (handler != null)
            {
                handler(this, snapshot);
            }
        }

        private void RaiseKeyCaptured(InputCapturedEventArgs args)
        {
            EventHandler<InputCapturedEventArgs> handler = KeyCaptured;
            if (handler != null)
            {
                handler(this, args);
            }
        }

        private void RaiseError(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            EventHandler<string> handler = ErrorOccurred;
            if (handler != null)
            {
                handler(this, message);
            }
        }
    }
}
