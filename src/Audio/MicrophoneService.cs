using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using PushToTalkMic.Core;

namespace PushToTalkMic.Audio
{
    public sealed class MicrophoneService : IMicrophoneService
    {
        private const string NoDeviceDisplayName = "未检测到麦克风";
        private const string FallbackDeviceDisplayName = "默认麦克风";
        private const int InitTimeoutMs = 5000;
        private const int QueryTimeoutMs = 500;
        private const int ScopeSyncTimeoutMs = 1500;
        private const int DisposeJoinTimeoutMs = 3000;
        private const int ExternalCorrectionWindowMs = 2000;
        private const int MaxExternalCorrectionsPerWindow = 5;
        private static readonly int[] DeviceSwitchSettleDelaysMs = new int[] { 120, 300, 600 };

        // Non-empty unique event context GUID to distinguish our own SetMute calls from external apps.
        private readonly Guid _appEventContext = Guid.NewGuid();

        private readonly object _stateLock = new object();
        private readonly AutoResetEvent _wakeEvent = new AutoResetEvent(false);
        private readonly ManualResetEvent _initEvent = new ManualResetEvent(false);

        private readonly List<SyncWaiter> _syncWaiters = new List<SyncWaiter>();
        private readonly List<SyncWaiter> _scopeWaiters = new List<SyncWaiter>();
        private readonly Queue<QueryRequest> _queryQueue = new Queue<QueryRequest>();

        private readonly object _eventQueueLock = new object();
        private readonly Queue<Action> _eventQueue = new Queue<Action>();
        private readonly WaitCallback _drainEventsCallback;
        private bool _eventDrainScheduled;

        private readonly Thread _workerThread;
        private readonly NotificationClient _notificationClient;

        private int _disposedFlag;
        private bool _stopRequested;
        private bool _controlActive;
        private bool _desiredMuted;
        private long _desiredRequestTicks;
        private long _desiredSequence;
        private bool _mutePending;
        private bool _deviceRefreshPending;
        private bool _externalCorrectionPending;

        private MicControlScope _controlScope = MicControlScope.AllActiveMicrophones;
        private long _scopeSequence;

        private string _currentDeviceId;
        private string _currentDeviceName = NoDeviceDisplayName;
        private bool _hasDevice;
        private int _controlledDeviceCount;
        private string _controlledDevicesSummary = "未检测到可用麦克风";

        // COM objects and worker-side state are exclusively owned and accessed on _workerThread (MTA).
        private IMMDeviceEnumerator _enumerator;
        private bool _callbackRegistered;
        private readonly List<BoundEndpoint> _boundEndpoints = new List<BoundEndpoint>();
        private MicControlScope _workerAppliedScope = MicControlScope.AllActiveMicrophones;
        private bool _workerHasAppliedControl;
        private readonly long[] _settleCheckDeadlines = new long[3];
        private int _settleCheckCount;
        private int _settleCheckIndex;
        private readonly Queue<long> _correctionTimestamps = new Queue<long>();

        public event EventHandler<DeviceChangedEventArgs> DefaultDeviceChanged;
        public event EventHandler<MuteAppliedEventArgs> MuteApplied;

        public MicrophoneService()
        {
            _drainEventsCallback = new WaitCallback(DrainEventsWorker);
            _notificationClient = new NotificationClient(this);

            _workerThread = new Thread(AudioWorkerLoop);
            _workerThread.Name = "PushToTalk-AudioWorker";
            _workerThread.IsBackground = true;
            _workerThread.Priority = ThreadPriority.AboveNormal;
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();

            _initEvent.WaitOne(InitTimeoutMs);
        }

        public string CurrentDeviceId
        {
            get
            {
                lock (_stateLock)
                {
                    return _currentDeviceId;
                }
            }
        }

        public string CurrentDeviceName
        {
            get
            {
                lock (_stateLock)
                {
                    return _currentDeviceName;
                }
            }
        }

        public bool HasDevice
        {
            get
            {
                lock (_stateLock)
                {
                    return _hasDevice;
                }
            }
        }

        public MicControlScope ControlScope
        {
            get
            {
                lock (_stateLock)
                {
                    return _controlScope;
                }
            }
        }

        public int ControlledDeviceCount
        {
            get
            {
                lock (_stateLock)
                {
                    return _controlledDeviceCount;
                }
            }
        }

        public string ControlledDevicesSummary
        {
            get
            {
                lock (_stateLock)
                {
                    return _controlledDevicesSummary;
                }
            }
        }

        public void SetControlScope(MicControlScope scope)
        {
            if (IsDisposed())
            {
                return;
            }

            MicControlScope normalizedScope = Enum.IsDefined(typeof(MicControlScope), scope)
                ? scope
                : MicControlScope.AllActiveMicrophones;

            if (Thread.CurrentThread == _workerThread)
            {
                lock (_stateLock)
                {
                    if (_stopRequested)
                    {
                        return;
                    }
                    _controlScope = normalizedScope;
                    _scopeSequence++;
                }
                RefreshEndpointsOnWorker(false, true);
                return;
            }

            SyncWaiter waiter = null;
            lock (_stateLock)
            {
                if (_stopRequested)
                {
                    return;
                }

                if (_controlScope == normalizedScope && !_deviceRefreshPending && _scopeWaiters.Count == 0)
                {
                    return;
                }

                _controlScope = normalizedScope;
                _scopeSequence++;
                _deviceRefreshPending = true;

                waiter = new SyncWaiter(_scopeSequence);
                _scopeWaiters.Add(waiter);
                SignalWakeEventSafe();
            }

            waiter.Wait(ScopeSyncTimeoutMs);

            lock (_stateLock)
            {
                _scopeWaiters.Remove(waiter);
                waiter.DisposeUnderLock();
            }
        }

        public string GetActiveCaptureSessionsSummary()
        {
            if (IsDisposed())
            {
                return string.Empty;
            }

            try
            {
                if (Thread.CurrentThread == _workerThread)
                {
                    return ReadActiveCaptureSessionsSummaryOnWorker();
                }

                QueryRequest request = new QueryRequest(QueryKind.GetActiveSessions);
                lock (_stateLock)
                {
                    if (_stopRequested)
                    {
                        request.DisposeUnderLock();
                        return string.Empty;
                    }
                    _queryQueue.Enqueue(request);
                    SignalWakeEventSafe();
                }

                request.Wait(QueryTimeoutMs);

                lock (_stateLock)
                {
                    bool completed = request.Completed;
                    string result = request.StringResult;
                    request.DisposeUnderLock();
                    return (completed && result != null) ? result : string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        public bool? TryGetMuteState()
        {
            if (IsDisposed())
            {
                return null;
            }

            if (Thread.CurrentThread == _workerThread)
            {
                return ReadMuteStateOnWorker();
            }

            QueryRequest request = new QueryRequest(QueryKind.GetMute);
            lock (_stateLock)
            {
                if (_stopRequested)
                {
                    request.DisposeUnderLock();
                    return null;
                }
                _queryQueue.Enqueue(request);
                SignalWakeEventSafe();
            }

            request.Wait(QueryTimeoutMs);

            lock (_stateLock)
            {
                bool completed = request.Completed;
                bool? result = request.MuteResult;
                request.DisposeUnderLock();
                return completed ? result : null;
            }
        }

        public float TryGetPeakLevel()
        {
            if (IsDisposed())
            {
                return 0f;
            }

            if (Thread.CurrentThread == _workerThread)
            {
                return ReadPeakLevelOnWorker();
            }

            QueryRequest request = new QueryRequest(QueryKind.GetPeak);
            lock (_stateLock)
            {
                if (_stopRequested)
                {
                    request.DisposeUnderLock();
                    return 0f;
                }
                _queryQueue.Enqueue(request);
                SignalWakeEventSafe();
            }

            request.Wait(QueryTimeoutMs);

            lock (_stateLock)
            {
                bool completed = request.Completed;
                float result = request.PeakResult;
                request.DisposeUnderLock();
                return completed ? result : 0f;
            }
        }

        public void RequestMute(bool muted, long requestTimestampTicks)
        {
            if (IsDisposed())
            {
                return;
            }

            long effectiveTicks = requestTimestampTicks > 0 ? requestTimestampTicks : Stopwatch.GetTimestamp();

            lock (_stateLock)
            {
                if (_stopRequested)
                {
                    return;
                }

                _controlActive = true;
                _desiredMuted = muted;
                _desiredRequestTicks = effectiveTicks;
                _desiredSequence++;
                _mutePending = true;
                _externalCorrectionPending = false;
                SignalWakeEventSafe();
            }
        }

        public bool SetMuteSync(bool muted, int timeoutMs)
        {
            return EnqueueMuteAndWait(true, muted, timeoutMs);
        }

        public bool RestoreUnmutedSync(int timeoutMs)
        {
            return EnqueueMuteAndWait(false, false, timeoutMs);
        }

        private bool EnqueueMuteAndWait(bool controlActive, bool muted, int timeoutMs)
        {
            if (IsDisposed())
            {
                return false;
            }

            int waitMs = timeoutMs < 0 ? Timeout.Infinite : timeoutMs;
            long nowTicks = Stopwatch.GetTimestamp();
            SyncWaiter waiter;

            lock (_stateLock)
            {
                if (_stopRequested)
                {
                    return false;
                }

                _controlActive = controlActive;
                _desiredMuted = muted;
                _desiredRequestTicks = nowTicks;
                _desiredSequence++;
                _mutePending = true;
                _externalCorrectionPending = false;

                waiter = new SyncWaiter(_desiredSequence);
                _syncWaiters.Add(waiter);
                SignalWakeEventSafe();
            }

            waiter.Wait(waitMs);

            lock (_stateLock)
            {
                _syncWaiters.Remove(waiter);
                bool succeeded = waiter.Completed && waiter.Succeeded;
                waiter.DisposeUnderLock();
                return succeeded;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
            {
                return;
            }

            lock (_stateLock)
            {
                _stopRequested = true;
                SignalWakeEventSafe();
            }

            bool workerExited = true;
            if (_workerThread != null && Thread.CurrentThread != _workerThread)
            {
                workerExited = _workerThread.Join(DisposeJoinTimeoutMs);
            }

            if (workerExited)
            {
                try
                {
                    _wakeEvent.Dispose();
                }
                catch
                {
                }

                try
                {
                    _initEvent.Dispose();
                }
                catch
                {
                }
            }
        }

        private bool IsDisposed()
        {
            return Interlocked.CompareExchange(ref _disposedFlag, 0, 0) != 0;
        }

        private void SignalWakeEventSafe()
        {
            try
            {
                _wakeEvent.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        internal void OnExternalDeviceNotification()
        {
            if (IsDisposed())
            {
                return;
            }

            lock (_stateLock)
            {
                if (_stopRequested)
                {
                    return;
                }

                _deviceRefreshPending = true;
                SignalWakeEventSafe();
            }
        }

        internal void OnExternalVolumeNotify(Guid eventContext, bool observedMuted)
        {
            if (IsDisposed())
            {
                return;
            }

            if (eventContext == _appEventContext)
            {
                return;
            }

            lock (_stateLock)
            {
                if (_stopRequested || !_controlActive)
                {
                    return;
                }

                if (observedMuted != _desiredMuted)
                {
                    _externalCorrectionPending = true;
                    SignalWakeEventSafe();
                }
            }
        }

        private void AudioWorkerLoop()
        {
            try
            {
                InitializeComOnWorker();
                RefreshEndpointsOnWorker(false, false);
            }
            catch
            {
                // Graceful degradation when audio service or devices are unavailable.
            }
            finally
            {
                try
                {
                    _initEvent.Set();
                }
                catch
                {
                }
            }

            try
            {
                while (true)
                {
                    bool shouldStop;
                    bool needRefresh;
                    bool needMute;
                    bool needExternalCorrection;
                    bool hasQuery;

                    lock (_stateLock)
                    {
                        shouldStop = _stopRequested;
                        needRefresh = _deviceRefreshPending;
                        if (needRefresh)
                        {
                            _deviceRefreshPending = false;
                        }
                        needMute = _mutePending;
                        needExternalCorrection = _externalCorrectionPending;
                        if (needExternalCorrection && !needRefresh && !needMute)
                        {
                            _externalCorrectionPending = false;
                        }
                        hasQuery = _queryQueue.Count > 0;
                    }

                    if (shouldStop)
                    {
                        break;
                    }

                    if (needRefresh)
                    {
                        RefreshEndpointsOnWorker(false, true);
                        continue;
                    }

                    if (needMute)
                    {
                        ApplyPendingMuteOnWorker();
                        continue;
                    }

                    if (needExternalCorrection)
                    {
                        PerformExternalCorrectionOnWorker();
                        continue;
                    }

                    if (hasQuery)
                    {
                        ProcessNextQueryOnWorker();
                        continue;
                    }

                    if (IsSettleCheckDueOnWorker())
                    {
                        PerformSettleVerifyOnWorker();
                        continue;
                    }

                    int waitTimeoutMs = GetNextWaitTimeoutMsOnWorker();
                    _wakeEvent.WaitOne(waitTimeoutMs);
                }
            }
            catch
            {
                // Guard worker loop against unexpected COM/runtime errors.
            }
            finally
            {
                CleanupOnWorkerExit();
            }
        }

        private void InitializeComOnWorker()
        {
            try
            {
                object enumeratorObj = new MMDeviceEnumeratorComObject();
                _enumerator = enumeratorObj as IMMDeviceEnumerator;
                if (_enumerator != null)
                {
                    int hr = _enumerator.RegisterEndpointNotificationCallback(_notificationClient);
                    _callbackRegistered = (hr >= 0);
                }
            }
            catch
            {
                CoreAudioHelpers.SafeReleaseComObject(ref _enumerator);
                _callbackRegistered = false;
            }
        }

        private void RefreshEndpointsOnWorker(bool forceRebind, bool raiseEvent)
        {
            MicControlScope targetScope;
            long targetScopeSeq;
            bool wasControlActive;

            lock (_stateLock)
            {
                targetScope = _controlScope;
                targetScopeSeq = _scopeSequence;
                wasControlActive = _controlActive;
            }

            if (_enumerator == null)
            {
                InitializeComOnWorker();
                if (_enumerator == null)
                {
                    TransitionToNoDeviceOnWorker(targetScope, targetScopeSeq, raiseEvent);
                    return;
                }
            }

            string defaultDeviceId;
            string defaultDeviceName;
            List<DeviceCandidate> candidates = EnumerateTargetCandidatesOnWorker(
                targetScope,
                out defaultDeviceId,
                out defaultDeviceName);

            if (candidates.Count == 0)
            {
                TransitionToNoDeviceOnWorker(targetScope, targetScopeSeq, raiseEvent);
                return;
            }

            HashSet<string> targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                targetIds.Add(candidates[i].DeviceId);
            }

            bool shouldUnmuteLeaving = wasControlActive || _workerHasAppliedControl;
            Dictionary<string, BoundEndpoint> reusableById = new Dictionary<string, BoundEndpoint>(StringComparer.OrdinalIgnoreCase);
            bool setChanged = (targetScope != _workerAppliedScope) || forceRebind;

            // Step 1 & 2: Unmute endpoints leaving the controlled set (when active), unregister callbacks, release COM.
            for (int i = 0; i < _boundEndpoints.Count; i++)
            {
                BoundEndpoint existing = _boundEndpoints[i];
                bool staysInTarget = targetIds.Contains(existing.DeviceId);

                if (!staysInTarget)
                {
                    setChanged = true;
                    if (shouldUnmuteLeaving && existing.Volume != null)
                    {
                        TrySetMuteWithHr(existing.Volume, false);
                    }
                    ReleaseBoundEndpoint(existing);
                    continue;
                }

                if (!forceRebind && IsBoundEndpointHealthy(existing))
                {
                    reusableById[existing.DeviceId] = existing;
                }
                else
                {
                    setChanged = true;
                    ReleaseBoundEndpoint(existing);
                }
            }

            _boundEndpoints.Clear();

            // Step 3: Bind new controlled endpoints and register IAudioEndpointVolumeCallback on newly bound ones.
            List<BoundEndpoint> newlyBound = new List<BoundEndpoint>();
            for (int i = 0; i < candidates.Count; i++)
            {
                DeviceCandidate cand = candidates[i];
                BoundEndpoint reused;
                if (reusableById.TryGetValue(cand.DeviceId, out reused))
                {
                    reused.DeviceName = cand.DeviceName;
                    _boundEndpoints.Add(reused);
                    IMMDevice dupDevice = cand.Device;
                    cand.Device = null;
                    CoreAudioHelpers.SafeReleaseComObject(ref dupDevice);
                    continue;
                }

                BoundEndpoint bound = TryBindCandidateOnWorker(cand);
                if (bound != null)
                {
                    _boundEndpoints.Add(bound);
                    newlyBound.Add(bound);
                    setChanged = true;
                }
            }

            _workerAppliedScope = targetScope;

            if (_boundEndpoints.Count == 0)
            {
                TransitionToNoDeviceOnWorker(targetScope, targetScopeSeq, raiseEvent);
                return;
            }

            if (string.IsNullOrEmpty(defaultDeviceId))
            {
                defaultDeviceId = _boundEndpoints[0].DeviceId;
                defaultDeviceName = _boundEndpoints[0].DeviceName;
            }
            if (string.IsNullOrEmpty(defaultDeviceName))
            {
                defaultDeviceName = FallbackDeviceDisplayName;
            }

            string summary = BuildControlledDevicesSummary(targetScope, _boundEndpoints.Count, defaultDeviceName);

            bool stateVisibleChanged;
            bool defaultDeviceChanged;
            bool controlActiveNow;
            bool desiredMutedNow;

            lock (_stateLock)
            {
                defaultDeviceChanged = !string.Equals(_currentDeviceId, defaultDeviceId, StringComparison.OrdinalIgnoreCase);
                stateVisibleChanged = defaultDeviceChanged
                    || !_hasDevice
                    || _controlledDeviceCount != _boundEndpoints.Count
                    || !string.Equals(_currentDeviceName, defaultDeviceName, StringComparison.Ordinal)
                    || !string.Equals(_controlledDevicesSummary, summary, StringComparison.Ordinal);

                _currentDeviceId = defaultDeviceId;
                _currentDeviceName = defaultDeviceName;
                _hasDevice = true;
                _controlledDeviceCount = _boundEndpoints.Count;
                _controlledDevicesSummary = summary;

                controlActiveNow = _controlActive;
                desiredMutedNow = _desiredMuted;
            }

            // Step 4: If control is active, apply desired mute to new/refreshed endpoints and schedule settle verification.
            if (controlActiveNow)
            {
                _workerHasAppliedControl = true;
                if (forceRebind || defaultDeviceChanged || setChanged)
                {
                    if (forceRebind || defaultDeviceChanged)
                    {
                        for (int i = 0; i < _boundEndpoints.Count; i++)
                        {
                            TrySetMuteWithHr(_boundEndpoints[i].Volume, desiredMutedNow);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < newlyBound.Count; i++)
                        {
                            TrySetMuteWithHr(newlyBound[i].Volume, desiredMutedNow);
                        }
                    }

                    ScheduleSettleChecksOnWorker();
                }
                else if (raiseEvent)
                {
                    ScheduleSettleChecksOnWorker();
                }
            }
            else
            {
                ClearSettleChecksOnWorker();
            }

            CompleteScopeWaitersUnderLock(targetScopeSeq, true);

            if (raiseEvent && stateVisibleChanged)
            {
                RaiseDefaultDeviceChanged(defaultDeviceId, defaultDeviceName, true);
            }
        }

        private List<DeviceCandidate> EnumerateTargetCandidatesOnWorker(
            MicControlScope scope,
            out string defaultDeviceId,
            out string defaultDeviceName)
        {
            defaultDeviceId = null;
            defaultDeviceName = null;

            List<DeviceCandidate> result = new List<DeviceCandidate>();
            HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Always inspect default eConsole capture device first for display identity & ordering.
            IMMDevice consoleDefault = TryGetDefaultCaptureEndpointOnWorker(ERole.eConsole);
            if (consoleDefault != null)
            {
                string id = TryGetDeviceId(consoleDefault);
                string name = TryGetFriendlyNameOrFallback(consoleDefault);
                if (!string.IsNullOrEmpty(id))
                {
                    defaultDeviceId = id;
                    defaultDeviceName = name;
                    seenIds.Add(id);
                    result.Add(new DeviceCandidate(id, name, consoleDefault));
                }
                else
                {
                    CoreAudioHelpers.SafeReleaseComObject(ref consoleDefault);
                }
            }

            if (scope == MicControlScope.DefaultDeviceOnly)
            {
                ERole[] extraRoles = new ERole[] { ERole.eMultimedia, ERole.eCommunications };
                for (int r = 0; r < extraRoles.Length; r++)
                {
                    IMMDevice roleDevice = TryGetDefaultCaptureEndpointOnWorker(extraRoles[r]);
                    if (roleDevice == null)
                    {
                        continue;
                    }

                    string id = TryGetDeviceId(roleDevice);
                    if (string.IsNullOrEmpty(id) || seenIds.Contains(id))
                    {
                        CoreAudioHelpers.SafeReleaseComObject(ref roleDevice);
                        continue;
                    }

                    string name = TryGetFriendlyNameOrFallback(roleDevice);
                    seenIds.Add(id);
                    result.Add(new DeviceCandidate(id, name, roleDevice));

                    if (string.IsNullOrEmpty(defaultDeviceId))
                    {
                        defaultDeviceId = id;
                        defaultDeviceName = name;
                    }
                }

                return result;
            }

            // AllActiveMicrophones: enumerate all DEVICE_STATE_ACTIVE capture endpoints.
            IMMDeviceCollection collection = null;
            try
            {
                int hr = _enumerator.EnumAudioEndpoints(
                    EDataFlow.eCapture,
                    CoreAudioConstants.DEVICE_STATE_ACTIVE,
                    out collection);

                if (hr >= 0 && collection != null)
                {
                    uint count;
                    if (collection.GetCount(out count) >= 0)
                    {
                        for (uint i = 0; i < count; i++)
                        {
                            IMMDevice dev = null;
                            try
                            {
                                if (collection.Item(i, out dev) < 0 || dev == null)
                                {
                                    CoreAudioHelpers.SafeReleaseComObject(ref dev);
                                    continue;
                                }

                                string id = TryGetDeviceId(dev);
                                if (string.IsNullOrEmpty(id) || seenIds.Contains(id))
                                {
                                    CoreAudioHelpers.SafeReleaseComObject(ref dev);
                                    continue;
                                }

                                string name = TryGetFriendlyNameOrFallback(dev);
                                seenIds.Add(id);
                                result.Add(new DeviceCandidate(id, name, dev));

                                if (string.IsNullOrEmpty(defaultDeviceId))
                                {
                                    defaultDeviceId = id;
                                    defaultDeviceName = name;
                                }
                            }
                            catch
                            {
                                CoreAudioHelpers.SafeReleaseComObject(ref dev);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                CoreAudioHelpers.SafeReleaseComObject(ref collection);
            }

            return result;
        }

        private IMMDevice TryGetDefaultCaptureEndpointOnWorker(ERole role)
        {
            if (_enumerator == null)
            {
                return null;
            }

            IMMDevice device = null;
            try
            {
                int hr = _enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, role, out device);
                if (hr < 0 || device == null)
                {
                    CoreAudioHelpers.SafeReleaseComObject(ref device);
                    return null;
                }
                return device;
            }
            catch
            {
                CoreAudioHelpers.SafeReleaseComObject(ref device);
                return null;
            }
        }

        private BoundEndpoint TryBindCandidateOnWorker(DeviceCandidate candidate)
        {
            IMMDevice device = candidate.Device;
            candidate.Device = null;

            if (device == null)
            {
                return null;
            }

            IAudioEndpointVolume volume = null;
            IAudioMeterInformation meter = null;
            try
            {
                Guid iidVolume = CoreAudioGuids.IID_IAudioEndpointVolume;
                object volumeObj;
                int hrVol = device.Activate(ref iidVolume, CoreAudioConstants.CLSCTX_ALL, IntPtr.Zero, out volumeObj);
                if (hrVol >= 0 && volumeObj != null)
                {
                    volume = volumeObj as IAudioEndpointVolume;
                    if (volume == null)
                    {
                        CoreAudioHelpers.SafeReleaseComObject(ref volumeObj);
                    }
                }

                Guid iidMeter = CoreAudioGuids.IID_IAudioMeterInformation;
                object meterObj;
                int hrMeter = device.Activate(ref iidMeter, CoreAudioConstants.CLSCTX_ALL, IntPtr.Zero, out meterObj);
                if (hrMeter >= 0 && meterObj != null)
                {
                    meter = meterObj as IAudioMeterInformation;
                    if (meter == null)
                    {
                        CoreAudioHelpers.SafeReleaseComObject(ref meterObj);
                    }
                }
            }
            catch
            {
                CoreAudioHelpers.SafeReleaseComObject(ref meter);
                CoreAudioHelpers.SafeReleaseComObject(ref volume);
            }

            if (volume == null)
            {
                CoreAudioHelpers.SafeReleaseComObject(ref meter);
                CoreAudioHelpers.SafeReleaseComObject(ref device);
                return null;
            }

            EndpointVolumeCallback callback = new EndpointVolumeCallback(this);
            bool callbackRegistered = false;
            try
            {
                int hrReg = volume.RegisterControlChangeNotify(callback);
                callbackRegistered = (hrReg >= 0);
            }
            catch
            {
                callbackRegistered = false;
            }

            BoundEndpoint bound = new BoundEndpoint();
            bound.DeviceId = candidate.DeviceId;
            bound.DeviceName = candidate.DeviceName;
            bound.Device = device;
            bound.Volume = volume;
            bound.Meter = meter;
            bound.Callback = callback;
            bound.CallbackRegistered = callbackRegistered;
            return bound;
        }

        private static bool IsBoundEndpointHealthy(BoundEndpoint endpoint)
        {
            if (endpoint == null || endpoint.Device == null || endpoint.Volume == null)
            {
                return false;
            }

            try
            {
                uint state;
                int hrState = endpoint.Device.GetState(out state);
                if (hrState < 0 || (state & CoreAudioConstants.DEVICE_STATE_ACTIVE) == 0)
                {
                    return false;
                }

                bool muted;
                int hrMute = endpoint.Volume.GetMute(out muted);
                return hrMute >= 0;
            }
            catch
            {
                return false;
            }
        }

        private void TransitionToNoDeviceOnWorker(MicControlScope scope, long targetScopeSeq, bool raiseEvent)
        {
            bool wasControlActive;
            lock (_stateLock)
            {
                wasControlActive = _controlActive;
            }

            if ((wasControlActive || _workerHasAppliedControl) && _boundEndpoints.Count > 0)
            {
                for (int i = 0; i < _boundEndpoints.Count; i++)
                {
                    TrySetMuteWithHr(_boundEndpoints[i].Volume, false);
                }
            }

            ReleaseAllBoundEndpoints();
            ClearSettleChecksOnWorker();
            _workerAppliedScope = scope;

            string summary = BuildControlledDevicesSummary(scope, 0, NoDeviceDisplayName);
            bool stateChanged;
            lock (_stateLock)
            {
                stateChanged = _hasDevice
                    || _controlledDeviceCount != 0
                    || _currentDeviceId != null
                    || !string.Equals(_currentDeviceName, NoDeviceDisplayName, StringComparison.Ordinal)
                    || !string.Equals(_controlledDevicesSummary, summary, StringComparison.Ordinal);

                _currentDeviceId = null;
                _currentDeviceName = NoDeviceDisplayName;
                _hasDevice = false;
                _controlledDeviceCount = 0;
                _controlledDevicesSummary = summary;
            }

            CompleteScopeWaitersUnderLock(targetScopeSeq, true);

            if (raiseEvent && stateChanged)
            {
                RaiseDefaultDeviceChanged(null, NoDeviceDisplayName, false);
            }
        }

        private void ApplyPendingMuteOnWorker()
        {
            long targetSeq;
            bool targetMuted;
            bool controlActive;
            long requestTicks;
            string deviceName;

            lock (_stateLock)
            {
                if (!_mutePending)
                {
                    return;
                }

                _mutePending = false;
                _externalCorrectionPending = false;
                targetSeq = _desiredSequence;
                targetMuted = _desiredMuted;
                controlActive = _controlActive;
                requestTicks = _desiredRequestTicks;
                deviceName = _currentDeviceName;
            }

            // Fresh explicit command resets external-correction rate-limit window.
            _correctionTimestamps.Clear();

            if (!controlActive)
            {
                ClearSettleChecksOnWorker();
            }

            if (_boundEndpoints.Count == 0)
            {
                RefreshEndpointsOnWorker(false, true);
                lock (_stateLock)
                {
                    deviceName = _currentDeviceName;
                }
            }

            bool succeeded;
            string errorMessage = null;

            if (_boundEndpoints.Count == 0)
            {
                succeeded = !controlActive;
                if (!succeeded)
                {
                    errorMessage = "未检测到可用录音设备";
                }
                if (!controlActive)
                {
                    _workerHasAppliedControl = false;
                }
            }
            else
            {
                int total = _boundEndpoints.Count;
                int successCount;
                int lastFailHr;
                bool anyInvalidated;

                ApplyMuteToBoundEndpointsOnWorker(targetMuted, out successCount, out lastFailHr, out anyInvalidated);

                if (anyInvalidated || successCount < total)
                {
                    // One or more endpoints may have been invalidated right before notification arrived.
                    RefreshEndpointsOnWorker(true, true);
                    lock (_stateLock)
                    {
                        deviceName = _currentDeviceName;
                    }

                    total = _boundEndpoints.Count;
                    if (total > 0)
                    {
                        ApplyMuteToBoundEndpointsOnWorker(targetMuted, out successCount, out lastFailHr, out anyInvalidated);
                    }
                    else
                    {
                        successCount = 0;
                    }
                }

                if (total == 0)
                {
                    succeeded = !controlActive;
                    if (!succeeded)
                    {
                        errorMessage = "录音设备不可用";
                    }
                }
                else if (successCount == total)
                {
                    succeeded = true;
                }
                else
                {
                    succeeded = false;
                    errorMessage = string.Format(
                        "设置麦克风静音失败 (成功 {0}/{1}, HRESULT=0x{2:X8})",
                        successCount,
                        total,
                        lastFailHr);
                }

                _workerHasAppliedControl = controlActive;
            }

            long completedTicks = Stopwatch.GetTimestamp();
            double latencyMs = 0.0;
            if (requestTicks > 0 && completedTicks >= requestTicks)
            {
                latencyMs = (completedTicks - requestTicks) * 1000.0 / Stopwatch.Frequency;
            }

            lock (_stateLock)
            {
                for (int i = _syncWaiters.Count - 1; i >= 0; i--)
                {
                    SyncWaiter waiter = _syncWaiters[i];
                    if (waiter.TargetSequence <= targetSeq)
                    {
                        _syncWaiters.RemoveAt(i);
                        waiter.CompleteUnderLock(succeeded);
                    }
                }
            }

            RaiseMuteApplied(targetMuted, latencyMs, deviceName, errorMessage);
        }

        private void ApplyMuteToBoundEndpointsOnWorker(
            bool targetMuted,
            out int successCount,
            out int lastFailHr,
            out bool anyInvalidated)
        {
            successCount = 0;
            lastFailHr = CoreAudioConstants.S_OK;
            anyInvalidated = false;

            for (int i = 0; i < _boundEndpoints.Count; i++)
            {
                BoundEndpoint ep = _boundEndpoints[i];
                int hr = TrySetMuteWithHr(ep.Volume, targetMuted);
                if (hr >= 0)
                {
                    successCount++;
                }
                else
                {
                    lastFailHr = hr;
                    if (hr == CoreAudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        anyInvalidated = true;
                    }
                }
            }
        }

        private void PerformExternalCorrectionOnWorker()
        {
            bool controlActive;
            bool desiredMuted;
            bool skip;

            lock (_stateLock)
            {
                controlActive = _controlActive;
                desiredMuted = _desiredMuted;
                skip = _stopRequested || _mutePending || _deviceRefreshPending;
            }

            if (skip || !controlActive || _boundEndpoints.Count == 0)
            {
                return;
            }

            List<BoundEndpoint> mismatched = null;
            bool anyInvalidated = false;

            for (int i = 0; i < _boundEndpoints.Count; i++)
            {
                BoundEndpoint ep = _boundEndpoints[i];
                if (ep.Volume == null)
                {
                    continue;
                }

                try
                {
                    bool actualMuted;
                    int hr = ep.Volume.GetMute(out actualMuted);
                    if (hr >= 0)
                    {
                        if (actualMuted != desiredMuted)
                        {
                            if (mismatched == null)
                            {
                                mismatched = new List<BoundEndpoint>();
                            }
                            mismatched.Add(ep);
                        }
                    }
                    else if (hr == CoreAudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        anyInvalidated = true;
                    }
                }
                catch
                {
                }
            }

            if (anyInvalidated)
            {
                lock (_stateLock)
                {
                    _deviceRefreshPending = true;
                }
            }

            if (mismatched == null || mismatched.Count == 0)
            {
                return;
            }

            // Anti-oscillation sliding-window rate limit: max 5 corrections per 2 seconds.
            long now = Stopwatch.GetTimestamp();
            long windowTicks = MsToStopwatchTicks(ExternalCorrectionWindowMs);
            while (_correctionTimestamps.Count > 0 && (now - _correctionTimestamps.Peek()) > windowTicks)
            {
                _correctionTimestamps.Dequeue();
            }

            if (_correctionTimestamps.Count >= MaxExternalCorrectionsPerWindow)
            {
                return;
            }

            // Re-check latest desired state under lock right before writing.
            lock (_stateLock)
            {
                if (_stopRequested || _mutePending || _deviceRefreshPending || !_controlActive)
                {
                    return;
                }
                desiredMuted = _desiredMuted;
            }

            _correctionTimestamps.Enqueue(now);

            for (int i = 0; i < mismatched.Count; i++)
            {
                int hr = TrySetMuteWithHr(mismatched[i].Volume, desiredMuted);
                if (hr < 0)
                {
                    lock (_stateLock)
                    {
                        _deviceRefreshPending = true;
                    }
                }
            }
        }

        private void ProcessNextQueryOnWorker()
        {
            QueryRequest request = null;
            lock (_stateLock)
            {
                if (_queryQueue.Count > 0)
                {
                    request = _queryQueue.Dequeue();
                }
            }

            if (request == null)
            {
                return;
            }

            if (request.Kind == QueryKind.GetMute)
            {
                bool? mute = ReadMuteStateOnWorker();
                lock (_stateLock)
                {
                    request.CompleteMuteUnderLock(mute);
                }
            }
            else if (request.Kind == QueryKind.GetPeak)
            {
                float peak = ReadPeakLevelOnWorker();
                lock (_stateLock)
                {
                    request.CompletePeakUnderLock(peak);
                }
            }
            else
            {
                string summary = ReadActiveCaptureSessionsSummaryOnWorker();
                lock (_stateLock)
                {
                    request.CompleteStringUnderLock(summary);
                }
            }
        }

        private bool? ReadMuteStateOnWorker()
        {
            if (_boundEndpoints.Count == 0)
            {
                return null;
            }

            bool retriedAfterRefresh = false;

            while (true)
            {
                int readableCount = 0;
                bool anyInvalidated = false;

                for (int i = 0; i < _boundEndpoints.Count; i++)
                {
                    BoundEndpoint ep = _boundEndpoints[i];
                    if (ep.Volume == null)
                    {
                        continue;
                    }

                    try
                    {
                        bool muted;
                        int hr = ep.Volume.GetMute(out muted);
                        if (hr >= 0)
                        {
                            readableCount++;
                            if (!muted)
                            {
                                return false;
                            }
                        }
                        else if (hr == CoreAudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                        {
                            anyInvalidated = true;
                        }
                    }
                    catch
                    {
                    }
                }

                if (anyInvalidated && !retriedAfterRefresh)
                {
                    retriedAfterRefresh = true;
                    RefreshEndpointsOnWorker(true, true);
                    if (_boundEndpoints.Count == 0)
                    {
                        return null;
                    }
                    continue;
                }

                if (readableCount == 0)
                {
                    return null;
                }

                return true;
            }
        }

        private float ReadPeakLevelOnWorker()
        {
            if (_boundEndpoints.Count == 0)
            {
                return 0f;
            }

            float maxPeak = 0f;
            bool anyInvalidated = false;

            for (int i = 0; i < _boundEndpoints.Count; i++)
            {
                BoundEndpoint ep = _boundEndpoints[i];
                if (ep.Meter == null)
                {
                    continue;
                }

                try
                {
                    float peak;
                    int hr = ep.Meter.GetPeakValue(out peak);
                    if (hr >= 0)
                    {
                        if (peak < 0f)
                        {
                            peak = 0f;
                        }
                        else if (peak > 1f)
                        {
                            peak = 1f;
                        }

                        if (peak > maxPeak)
                        {
                            maxPeak = peak;
                        }
                    }
                    else if (hr == CoreAudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        anyInvalidated = true;
                    }
                }
                catch
                {
                }
            }

            if (anyInvalidated)
            {
                lock (_stateLock)
                {
                    _deviceRefreshPending = true;
                }
            }

            return maxPeak;
        }

        private string ReadActiveCaptureSessionsSummaryOnWorker()
        {
            if (_enumerator == null)
            {
                return string.Empty;
            }

            IMMDeviceCollection collection = null;
            List<string> deviceEntries = new List<string>();

            try
            {
                int hrEnum = _enumerator.EnumAudioEndpoints(
                    EDataFlow.eCapture,
                    CoreAudioConstants.DEVICE_STATE_ACTIVE,
                    out collection);

                if (hrEnum < 0 || collection == null)
                {
                    return string.Empty;
                }

                uint deviceCount;
                if (collection.GetCount(out deviceCount) < 0 || deviceCount == 0)
                {
                    return string.Empty;
                }

                for (uint i = 0; i < deviceCount; i++)
                {
                    IMMDevice device = null;
                    IAudioSessionManager2 sessionManager = null;
                    IAudioSessionEnumerator sessionEnum = null;

                    try
                    {
                        if (collection.Item(i, out device) < 0 || device == null)
                        {
                            continue;
                        }

                        Guid iidSessionMgr = CoreAudioGuids.IID_IAudioSessionManager2;
                        object mgrObj;
                        int hrAct = device.Activate(ref iidSessionMgr, CoreAudioConstants.CLSCTX_ALL, IntPtr.Zero, out mgrObj);
                        if (hrAct < 0 || mgrObj == null)
                        {
                            CoreAudioHelpers.SafeReleaseComObject(ref mgrObj);
                            continue;
                        }

                        sessionManager = mgrObj as IAudioSessionManager2;
                        if (sessionManager == null)
                        {
                            CoreAudioHelpers.SafeReleaseComObject(ref mgrObj);
                            continue;
                        }

                        int hrSe = sessionManager.GetSessionEnumerator(out sessionEnum);
                        if (hrSe < 0 || sessionEnum == null)
                        {
                            continue;
                        }

                        int sessionCount;
                        if (sessionEnum.GetCount(out sessionCount) < 0 || sessionCount <= 0)
                        {
                            continue;
                        }

                        bool hasActive = false;
                        List<string> procNames = new List<string>();
                        HashSet<string> procSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        for (int s = 0; s < sessionCount; s++)
                        {
                            IAudioSessionControl sessionControl = null;
                            try
                            {
                                if (sessionEnum.GetSession(s, out sessionControl) < 0 || sessionControl == null)
                                {
                                    continue;
                                }

                                int state;
                                if (sessionControl.GetState(out state) < 0 || state != CoreAudioConstants.AudioSessionStateActive)
                                {
                                    continue;
                                }

                                hasActive = true;

                                // Note: sessionControl2 shares the same RCW as sessionControl; only release sessionControl.
                                IAudioSessionControl2 sessionControl2 = sessionControl as IAudioSessionControl2;
                                string procLabel = null;
                                if (sessionControl2 != null)
                                {
                                    uint pid;
                                    if (sessionControl2.GetProcessId(out pid) >= 0 && pid > 0)
                                    {
                                        procLabel = TryGetProcessNameById(pid);
                                    }
                                    if (string.IsNullOrEmpty(procLabel) && sessionControl2.IsSystemSoundsSession() == CoreAudioConstants.S_OK)
                                    {
                                        procLabel = "系统";
                                    }
                                }

                                if (!string.IsNullOrEmpty(procLabel) && procSeen.Add(procLabel))
                                {
                                    procNames.Add(procLabel);
                                }
                            }
                            catch
                            {
                            }
                            finally
                            {
                                CoreAudioHelpers.SafeReleaseComObject(ref sessionControl);
                            }
                        }

                        if (hasActive)
                        {
                            string devName = TryGetFriendlyNameOrFallback(device);
                            if (procNames.Count > 0)
                            {
                                deviceEntries.Add(string.Format("{0} [{1}]", devName, string.Join(", ", procNames.ToArray())));
                            }
                            else
                            {
                                deviceEntries.Add(devName);
                            }
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        CoreAudioHelpers.SafeReleaseComObject(ref sessionEnum);
                        CoreAudioHelpers.SafeReleaseComObject(ref sessionManager);
                        CoreAudioHelpers.SafeReleaseComObject(ref device);
                    }
                }
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                CoreAudioHelpers.SafeReleaseComObject(ref collection);
            }

            if (deviceEntries.Count == 0)
            {
                return string.Empty;
            }

            return string.Join("；", deviceEntries.ToArray());
        }

        private static string TryGetProcessNameById(uint pid)
        {
            if (pid == 0 || pid > int.MaxValue)
            {
                return null;
            }

            try
            {
                using (Process proc = Process.GetProcessById((int)pid))
                {
                    return proc.ProcessName;
                }
            }
            catch
            {
                return null;
            }
        }

        private int TrySetMuteWithHr(IAudioEndpointVolume endpointVolume, bool muted)
        {
            if (endpointVolume == null)
            {
                return CoreAudioConstants.E_NOTFOUND;
            }

            try
            {
                // Strictly mute-only: NEVER call SetMasterVolumeLevelScalar or alter endpoint volume scalar.
                Guid eventContext = _appEventContext;
                return endpointVolume.SetMute(muted, ref eventContext);
            }
            catch (COMException ex)
            {
                return ex.ErrorCode;
            }
            catch
            {
                return unchecked((int)0x80004005);
            }
        }

        private static string TryGetDeviceId(IMMDevice device)
        {
            if (device == null)
            {
                return null;
            }

            try
            {
                string id;
                int hr = device.GetId(out id);
                return hr >= 0 ? id : null;
            }
            catch
            {
                return null;
            }
        }

        private static string TryGetFriendlyNameOrFallback(IMMDevice device)
        {
            string name = CoreAudioHelpers.TryGetDeviceFriendlyName(device);
            return string.IsNullOrEmpty(name) ? FallbackDeviceDisplayName : name;
        }

        private static string BuildControlledDevicesSummary(MicControlScope scope, int count, string defaultDeviceName)
        {
            if (count <= 0)
            {
                return "未检测到可用麦克风";
            }

            string safeDefault = string.IsNullOrEmpty(defaultDeviceName) ? FallbackDeviceDisplayName : defaultDeviceName;

            if (scope == MicControlScope.AllActiveMicrophones)
            {
                return string.Format("全部 {0} 个活动麦克风（默认：{1}）", count, safeDefault);
            }

            if (count == 1)
            {
                return string.Format("仅默认麦克风（{0}）", safeDefault);
            }

            return string.Format("仅默认麦克风（共 {0} 个默认角色设备，主默认：{1}）", count, safeDefault);
        }

        private static void ReleaseBoundEndpoint(BoundEndpoint endpoint)
        {
            if (endpoint == null)
            {
                return;
            }

            if (endpoint.Volume != null && endpoint.Callback != null && endpoint.CallbackRegistered)
            {
                try
                {
                    endpoint.Volume.UnregisterControlChangeNotify(endpoint.Callback);
                }
                catch
                {
                }
                endpoint.CallbackRegistered = false;
            }

            endpoint.Callback = null;
            CoreAudioHelpers.SafeReleaseComObject(ref endpoint.Meter);
            CoreAudioHelpers.SafeReleaseComObject(ref endpoint.Volume);
            CoreAudioHelpers.SafeReleaseComObject(ref endpoint.Device);
        }

        private void ReleaseAllBoundEndpoints()
        {
            for (int i = 0; i < _boundEndpoints.Count; i++)
            {
                ReleaseBoundEndpoint(_boundEndpoints[i]);
            }
            _boundEndpoints.Clear();
        }

        private void CompleteScopeWaitersUnderLock(long completedSeq, bool succeeded)
        {
            lock (_stateLock)
            {
                for (int i = _scopeWaiters.Count - 1; i >= 0; i--)
                {
                    SyncWaiter waiter = _scopeWaiters[i];
                    if (waiter.TargetSequence <= completedSeq)
                    {
                        _scopeWaiters.RemoveAt(i);
                        waiter.CompleteUnderLock(succeeded);
                    }
                }
            }
        }

        private void CleanupOnWorkerExit()
        {
            bool restoreBeforeExit;
            lock (_stateLock)
            {
                restoreBeforeExit = _controlActive || _workerHasAppliedControl;
                _controlActive = false;

                for (int i = 0; i < _syncWaiters.Count; i++)
                {
                    _syncWaiters[i].CompleteUnderLock(false);
                }
                _syncWaiters.Clear();

                for (int i = 0; i < _scopeWaiters.Count; i++)
                {
                    _scopeWaiters[i].CompleteUnderLock(false);
                }
                _scopeWaiters.Clear();

                while (_queryQueue.Count > 0)
                {
                    QueryRequest req = _queryQueue.Dequeue();
                    if (req.Kind == QueryKind.GetMute)
                    {
                        req.CompleteMuteUnderLock(null);
                    }
                    else if (req.Kind == QueryKind.GetPeak)
                    {
                        req.CompletePeakUnderLock(0f);
                    }
                    else
                    {
                        req.CompleteStringUnderLock(string.Empty);
                    }
                }
            }

            if (restoreBeforeExit && _boundEndpoints.Count > 0)
            {
                for (int i = 0; i < _boundEndpoints.Count; i++)
                {
                    TrySetMuteWithHr(_boundEndpoints[i].Volume, false);
                }
            }
            _workerHasAppliedControl = false;

            // Always unregister all callbacks before releasing COM objects.
            ReleaseAllBoundEndpoints();

            if (_enumerator != null && _notificationClient != null && _callbackRegistered)
            {
                try
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_notificationClient);
                }
                catch
                {
                }
                _callbackRegistered = false;
            }

            ClearSettleChecksOnWorker();
            _correctionTimestamps.Clear();
            CoreAudioHelpers.SafeReleaseComObject(ref _enumerator);
        }

        private void ScheduleSettleChecksOnWorker()
        {
            long now = Stopwatch.GetTimestamp();
            int count = DeviceSwitchSettleDelaysMs.Length;
            for (int i = 0; i < count; i++)
            {
                _settleCheckDeadlines[i] = now + MsToStopwatchTicks(DeviceSwitchSettleDelaysMs[i]);
            }
            _settleCheckCount = count;
            _settleCheckIndex = 0;
        }

        private void ClearSettleChecksOnWorker()
        {
            _settleCheckCount = 0;
            _settleCheckIndex = 0;
        }

        private bool IsSettleCheckDueOnWorker()
        {
            if (_settleCheckIndex >= _settleCheckCount)
            {
                return false;
            }

            return Stopwatch.GetTimestamp() >= _settleCheckDeadlines[_settleCheckIndex];
        }

        private int GetNextWaitTimeoutMsOnWorker()
        {
            if (_settleCheckIndex >= _settleCheckCount)
            {
                return Timeout.Infinite;
            }

            long remainingTicks = _settleCheckDeadlines[_settleCheckIndex] - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0)
            {
                return 0;
            }

            double remainingMs = remainingTicks * 1000.0 / Stopwatch.Frequency;
            int waitMs = (int)Math.Ceiling(remainingMs);
            if (waitMs < 1)
            {
                waitMs = 1;
            }
            return waitMs;
        }

        private void PerformSettleVerifyOnWorker()
        {
            long now = Stopwatch.GetTimestamp();
            while (_settleCheckIndex < _settleCheckCount && _settleCheckDeadlines[_settleCheckIndex] <= now)
            {
                _settleCheckIndex++;
            }

            bool controlActive;
            bool desiredMuted;
            bool skipBecausePending;
            lock (_stateLock)
            {
                controlActive = _controlActive;
                desiredMuted = _desiredMuted;
                skipBecausePending = _stopRequested || _mutePending || _deviceRefreshPending;
            }

            if (skipBecausePending)
            {
                return;
            }

            if (!controlActive || _boundEndpoints.Count == 0)
            {
                ClearSettleChecksOnWorker();
                return;
            }

            for (int i = 0; i < _boundEndpoints.Count; i++)
            {
                BoundEndpoint ep = _boundEndpoints[i];
                if (ep.Volume == null)
                {
                    continue;
                }

                bool needReapply = false;
                try
                {
                    bool actualMuted;
                    int hrGet = ep.Volume.GetMute(out actualMuted);
                    if (hrGet < 0 || actualMuted != desiredMuted)
                    {
                        needReapply = true;
                    }
                }
                catch
                {
                    needReapply = true;
                }

                if (needReapply)
                {
                    lock (_stateLock)
                    {
                        if (_stopRequested || _mutePending || _deviceRefreshPending || !_controlActive)
                        {
                            return;
                        }
                        desiredMuted = _desiredMuted;
                    }

                    int hrSet = TrySetMuteWithHr(ep.Volume, desiredMuted);
                    if (hrSet < 0)
                    {
                        lock (_stateLock)
                        {
                            _deviceRefreshPending = true;
                        }
                    }
                }
            }
        }

        private static long MsToStopwatchTicks(int milliseconds)
        {
            return (long)((milliseconds * (double)Stopwatch.Frequency) / 1000.0);
        }

        private void RaiseDefaultDeviceChanged(string deviceId, string deviceName, bool hasDevice)
        {
            EventHandler<DeviceChangedEventArgs> handler = DefaultDeviceChanged;
            if (handler == null)
            {
                return;
            }

            DeviceChangedEventArgs args = new DeviceChangedEventArgs(deviceId, deviceName, hasDevice);
            EnqueueEvent(delegate
            {
                EventHandler<DeviceChangedEventArgs> current = DefaultDeviceChanged;
                if (current != null)
                {
                    current(this, args);
                }
            });
        }

        private void RaiseMuteApplied(bool isMuted, double latencyMs, string deviceName, string errorMessage)
        {
            EventHandler<MuteAppliedEventArgs> handler = MuteApplied;
            if (handler == null)
            {
                return;
            }

            MuteAppliedEventArgs args = new MuteAppliedEventArgs(isMuted, latencyMs, deviceName, errorMessage);
            EnqueueEvent(delegate
            {
                EventHandler<MuteAppliedEventArgs> current = MuteApplied;
                if (current != null)
                {
                    current(this, args);
                }
            });
        }

        private void EnqueueEvent(Action action)
        {
            if (action == null)
            {
                return;
            }

            lock (_eventQueueLock)
            {
                _eventQueue.Enqueue(action);
                if (!_eventDrainScheduled)
                {
                    _eventDrainScheduled = true;
                    ThreadPool.QueueUserWorkItem(_drainEventsCallback);
                }
            }
        }

        private void DrainEventsWorker(object state)
        {
            while (true)
            {
                Action next = null;
                lock (_eventQueueLock)
                {
                    if (_eventQueue.Count == 0)
                    {
                        _eventDrainScheduled = false;
                        return;
                    }
                    next = _eventQueue.Dequeue();
                }

                try
                {
                    next();
                }
                catch
                {
                    // Prevent subscriber exception from breaking event dispatch queue.
                }
            }
        }

        private enum QueryKind
        {
            GetMute = 0,
            GetPeak = 1,
            GetActiveSessions = 2
        }

        private sealed class DeviceCandidate
        {
            public string DeviceId;
            public string DeviceName;
            public IMMDevice Device;

            public DeviceCandidate(string deviceId, string deviceName, IMMDevice device)
            {
                DeviceId = deviceId;
                DeviceName = deviceName;
                Device = device;
            }
        }

        private sealed class BoundEndpoint
        {
            public string DeviceId;
            public string DeviceName;
            public IMMDevice Device;
            public IAudioEndpointVolume Volume;
            public IAudioMeterInformation Meter;
            public EndpointVolumeCallback Callback;
            public bool CallbackRegistered;
        }

        private sealed class SyncWaiter
        {
            private readonly long _targetSequence;
            private readonly ManualResetEvent _event;
            private bool _completed;
            private bool _succeeded;
            private bool _disposed;

            public SyncWaiter(long targetSequence)
            {
                _targetSequence = targetSequence;
                _event = new ManualResetEvent(false);
            }

            public long TargetSequence
            {
                get { return _targetSequence; }
            }

            public bool Completed
            {
                get { return _completed; }
            }

            public bool Succeeded
            {
                get { return _succeeded; }
            }

            public void Wait(int timeoutMs)
            {
                try
                {
                    _event.WaitOne(timeoutMs);
                }
                catch (ObjectDisposedException)
                {
                }
            }

            public void CompleteUnderLock(bool succeeded)
            {
                if (_disposed || _completed)
                {
                    return;
                }

                _succeeded = succeeded;
                _completed = true;
                _event.Set();
            }

            public void DisposeUnderLock()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _event.Dispose();
            }
        }

        private sealed class QueryRequest
        {
            private readonly QueryKind _kind;
            private readonly ManualResetEvent _event;
            private bool _completed;
            private bool _disposed;
            private bool? _muteResult;
            private float _peakResult;
            private string _stringResult;

            public QueryRequest(QueryKind kind)
            {
                _kind = kind;
                _event = new ManualResetEvent(false);
            }

            public QueryKind Kind
            {
                get { return _kind; }
            }

            public bool Completed
            {
                get { return _completed; }
            }

            public bool? MuteResult
            {
                get { return _muteResult; }
            }

            public float PeakResult
            {
                get { return _peakResult; }
            }

            public string StringResult
            {
                get { return _stringResult; }
            }

            public void Wait(int timeoutMs)
            {
                try
                {
                    _event.WaitOne(timeoutMs);
                }
                catch (ObjectDisposedException)
                {
                }
            }

            public void CompleteMuteUnderLock(bool? mute)
            {
                if (_disposed || _completed)
                {
                    return;
                }

                _muteResult = mute;
                _completed = true;
                _event.Set();
            }

            public void CompletePeakUnderLock(float peak)
            {
                if (_disposed || _completed)
                {
                    return;
                }

                _peakResult = peak;
                _completed = true;
                _event.Set();
            }

            public void CompleteStringUnderLock(string value)
            {
                if (_disposed || _completed)
                {
                    return;
                }

                _stringResult = value;
                _completed = true;
                _event.Set();
            }

            public void DisposeUnderLock()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _event.Dispose();
            }
        }

        [ComVisible(true)]
        [ClassInterface(ClassInterfaceType.None)]
        private sealed class EndpointVolumeCallback : IAudioEndpointVolumeCallback
        {
            private readonly MicrophoneService _owner;

            public EndpointVolumeCallback(MicrophoneService owner)
            {
                _owner = owner;
            }

            // NEVER call COM synchronously inside IAudioEndpointVolumeCallback.OnNotify (deadlock/re-entrancy hazard).
            public int OnNotify(IntPtr pNotify)
            {
                try
                {
                    if (pNotify == IntPtr.Zero)
                    {
                        return CoreAudioConstants.S_OK;
                    }

                    AUDIO_VOLUME_NOTIFICATION_DATA data =
                        (AUDIO_VOLUME_NOTIFICATION_DATA)Marshal.PtrToStructure(
                            pNotify,
                            typeof(AUDIO_VOLUME_NOTIFICATION_DATA));

                    _owner.OnExternalVolumeNotify(data.guidEventContext, data.bMuted != 0);
                }
                catch
                {
                }
                return CoreAudioConstants.S_OK;
            }
        }

        [ComVisible(true)]
        [ClassInterface(ClassInterfaceType.None)]
        private sealed class NotificationClient : IMMNotificationClient
        {
            private readonly MicrophoneService _owner;

            public NotificationClient(MicrophoneService owner)
            {
                _owner = owner;
            }

            // NEVER call COM synchronously inside IMMNotificationClient callbacks (deadlock hazard).
            public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
            {
                try
                {
                    _owner.OnExternalDeviceNotification();
                }
                catch
                {
                }
                return CoreAudioConstants.S_OK;
            }

            public int OnDeviceAdded(string pwstrDeviceId)
            {
                try
                {
                    _owner.OnExternalDeviceNotification();
                }
                catch
                {
                }
                return CoreAudioConstants.S_OK;
            }

            public int OnDeviceRemoved(string pwstrDeviceId)
            {
                try
                {
                    _owner.OnExternalDeviceNotification();
                }
                catch
                {
                }
                return CoreAudioConstants.S_OK;
            }

            public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)
            {
                try
                {
                    // Listen to ALL capture roles (eConsole, eMultimedia, eCommunications).
                    if (flow == EDataFlow.eCapture)
                    {
                        _owner.OnExternalDeviceNotification();
                    }
                }
                catch
                {
                }
                return CoreAudioConstants.S_OK;
            }

            public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key)
            {
                try
                {
                    if (key.pid == CoreAudioGuids.PKEY_Device_FriendlyName.pid
                        && key.fmtid == CoreAudioGuids.PKEY_Device_FriendlyName.fmtid)
                    {
                        _owner.OnExternalDeviceNotification();
                    }
                }
                catch
                {
                }
                return CoreAudioConstants.S_OK;
            }
        }
    }
}
