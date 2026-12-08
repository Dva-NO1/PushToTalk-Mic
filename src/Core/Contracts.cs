using System;
using System.Runtime.Serialization;

namespace PushToTalkMic.Core
{
    public enum InputBindingKind
    {
        Mouse = 0,
        Keyboard = 1
    }

    public enum PushToTalkMode
    {
        HoldToTalk = 0,
        Toggle = 1
    }

    public enum MicControlState
    {
        Disabled = 0,
        Muted = 1,
        Talking = 2
    }

    public enum OverlayCorner
    {
        BottomRight = 0,
        TopRight = 1,
        TopLeft = 2,
        BottomLeft = 3
    }

    public enum MicControlScope
    {
        AllActiveMicrophones = 0,
        DefaultDeviceOnly = 1
    }

    [DataContract]
    public sealed class InputBinding
    {
        [DataMember]
        public InputBindingKind Kind { get; set; }

        [DataMember]
        public int Code { get; set; }

        [DataMember]
        public string DisplayName { get; set; }

        public InputBinding()
        {
        }

        public InputBinding(InputBindingKind kind, int code, string displayName)
        {
            Kind = kind;
            Code = code;
            DisplayName = displayName;
        }

        public InputBinding Clone()
        {
            return new InputBinding
            {
                Kind = Kind,
                Code = Code,
                DisplayName = DisplayName
            };
        }

        public bool Matches(InputBindingKind kind, int code)
        {
            return Kind == kind && Code == code;
        }

        public static InputBinding CreateDefault()
        {
            return new InputBinding
            {
                Kind = InputBindingKind.Mouse,
                Code = 1,
                DisplayName = "鼠标侧键 1 (Mouse4)"
            };
        }
    }

    [DataContract]
    public sealed class AppConfig
    {
        [DataMember]
        public InputBinding Binding { get; set; }

        [DataMember]
        public PushToTalkMode Mode { get; set; }

        [DataMember]
        public bool MasterEnabled { get; set; }

        [DataMember]
        public bool InterceptOriginalKey { get; set; }

        [DataMember]
        public bool ShowOverlay { get; set; }

        [DataMember]
        public OverlayCorner OverlayCorner { get; set; }

        [DataMember]
        public bool AutoStart { get; set; }

        [DataMember]
        public MicControlScope ControlScope { get; set; }

        public AppConfig Clone()
        {
            return new AppConfig
            {
                Binding = Binding != null ? Binding.Clone() : InputBinding.CreateDefault(),
                Mode = Mode,
                MasterEnabled = MasterEnabled,
                InterceptOriginalKey = InterceptOriginalKey,
                ShowOverlay = ShowOverlay,
                OverlayCorner = OverlayCorner,
                AutoStart = AutoStart,
                ControlScope = Enum.IsDefined(typeof(MicControlScope), ControlScope)
                    ? ControlScope
                    : MicControlScope.AllActiveMicrophones
            };
        }

        public static AppConfig CreateDefault()
        {
            return new AppConfig
            {
                Binding = InputBinding.CreateDefault(),
                Mode = PushToTalkMode.HoldToTalk,
                MasterEnabled = true,
                InterceptOriginalKey = false,
                ShowOverlay = false,
                OverlayCorner = OverlayCorner.BottomRight,
                AutoStart = false,
                ControlScope = MicControlScope.AllActiveMicrophones
            };
        }
    }

    public sealed class DeviceChangedEventArgs : EventArgs
    {
        private readonly string _deviceId;
        private readonly string _deviceName;
        private readonly bool _hasDevice;

        public DeviceChangedEventArgs(string deviceId, string deviceName, bool hasDevice)
        {
            _deviceId = deviceId;
            _deviceName = deviceName;
            _hasDevice = hasDevice;
        }

        public string DeviceId
        {
            get { return _deviceId; }
        }

        public string DeviceName
        {
            get { return _deviceName; }
        }

        public bool HasDevice
        {
            get { return _hasDevice; }
        }
    }

    public sealed class MuteAppliedEventArgs : EventArgs
    {
        private readonly bool _isMuted;
        private readonly double _latencyMs;
        private readonly string _deviceName;
        private readonly string _errorMessage;

        public MuteAppliedEventArgs(bool isMuted, double latencyMs, string deviceName, string errorMessage)
        {
            _isMuted = isMuted;
            _latencyMs = latencyMs;
            _deviceName = deviceName;
            _errorMessage = errorMessage;
        }

        public bool IsMuted
        {
            get { return _isMuted; }
        }

        public double LatencyMs
        {
            get { return _latencyMs; }
        }

        public string DeviceName
        {
            get { return _deviceName; }
        }

        public string ErrorMessage
        {
            get { return _errorMessage; }
        }
    }

    public sealed class StateChangedEventArgs : EventArgs
    {
        private readonly MicControlState _state;
        private readonly string _deviceName;
        private readonly double _lastLatencyMs;

        public StateChangedEventArgs(MicControlState state, string deviceName, double lastLatencyMs)
        {
            _state = state;
            _deviceName = deviceName;
            _lastLatencyMs = lastLatencyMs;
        }

        public MicControlState State
        {
            get { return _state; }
        }

        public string DeviceName
        {
            get { return _deviceName; }
        }

        public double LastLatencyMs
        {
            get { return _lastLatencyMs; }
        }
    }

    public sealed class InputCapturedEventArgs : EventArgs
    {
        private readonly bool _cancelled;
        private readonly InputBinding _binding;

        public InputCapturedEventArgs(bool cancelled, InputBinding binding)
        {
            _cancelled = cancelled;
            _binding = binding;
        }

        public bool Cancelled
        {
            get { return _cancelled; }
        }

        public InputBinding Binding
        {
            get { return _binding; }
        }
    }

    public interface IMicrophoneService : IDisposable
    {
        string CurrentDeviceId { get; }
        string CurrentDeviceName { get; }
        bool HasDevice { get; }
        MicControlScope ControlScope { get; }
        int ControlledDeviceCount { get; }
        string ControlledDevicesSummary { get; }

        bool? TryGetMuteState();
        float TryGetPeakLevel();

        void SetControlScope(MicControlScope scope);
        string GetActiveCaptureSessionsSummary();

        void RequestMute(bool muted, long requestTimestampTicks);
        bool SetMuteSync(bool muted, int timeoutMs);
        bool RestoreUnmutedSync(int timeoutMs);

        event EventHandler<DeviceChangedEventArgs> DefaultDeviceChanged;
        event EventHandler<MuteAppliedEventArgs> MuteApplied;
    }
}
