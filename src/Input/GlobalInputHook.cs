using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using PushToTalkMic.Core;

namespace PushToTalkMic.Input
{
    public sealed class GlobalInputHook : IDisposable
    {
        private const int WhKeyboardLl = 13;
        private const int WhMouseLl = 14;

        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmSysKeyDown = 0x0104;
        private const int WmSysKeyUp = 0x0105;

        private const int WmMButtonDown = 0x0207;
        private const int WmMButtonUp = 0x0208;
        private const int WmXButtonDown = 0x020B;
        private const int WmXButtonUp = 0x020C;

        private const uint LlkhfExtended = 0x01;

        private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private readonly object _stateLock = new object();
        private readonly object _hookLifecycleLock = new object();

        // Keep strong references to hook delegates so GC never collects them while installed.
        private readonly LowLevelHookProc _keyboardProc;
        private readonly LowLevelHookProc _mouseProc;

        private IntPtr _keyboardHookHandle = IntPtr.Zero;
        private IntPtr _mouseHookHandle = IntPtr.Zero;
        private bool _disposed;

        // Active binding configuration snapshot (read inside hook callback under tiny lock).
        private bool _hasBinding;
        private InputBindingKind _bindingKind;
        private int _bindingCode;
        private bool _isEnabled;
        private bool _interceptOriginalKey;

        // Capture mode state.
        private bool _isCapturing;
        private bool _hasSwallowedCaptureKey;
        private InputBindingKind _swallowedCaptureKind;
        private int _swallowedCaptureCode;

        // Swallowed bound-key tracking to avoid leaving orphan key-up events in other apps.
        private bool _swallowedKeyDown;
        private InputBindingKind _swallowedKeyKind;
        private int _swallowedKeyCode;

        // Ultra-lightweight callback invoked directly from hook path (must do zero IO/UI blocking).
        private Action<bool, long> _boundInputCallback;

        public event EventHandler<InputCapturedEventArgs> KeyCaptured;

        public GlobalInputHook()
        {
            _keyboardProc = new LowLevelHookProc(KeyboardHookCallback);
            _mouseProc = new LowLevelHookProc(MouseHookCallback);
        }

        public Action<bool, long> BoundInputCallback
        {
            get
            {
                lock (_stateLock)
                {
                    return _boundInputCallback;
                }
            }
            set
            {
                lock (_stateLock)
                {
                    _boundInputCallback = value;
                }
            }
        }

        public bool IsInstalled
        {
            get
            {
                lock (_hookLifecycleLock)
                {
                    return _keyboardHookHandle != IntPtr.Zero && _mouseHookHandle != IntPtr.Zero;
                }
            }
        }

        public bool IsCapturing
        {
            get
            {
                lock (_stateLock)
                {
                    return _isCapturing;
                }
            }
        }

        public void UpdateBindingSettings(InputBinding binding, bool enabled, bool interceptOriginalKey)
        {
            lock (_stateLock)
            {
                bool bindingChanged = false;
                if (binding != null && KeyNameHelper.IsSupportedBinding(binding.Kind, binding.Code))
                {
                    int normalizedCode = binding.Kind == InputBindingKind.Keyboard
                        ? KeyNameHelper.NormalizeVirtualKey(binding.Code)
                        : binding.Code;

                    if (!_hasBinding || _bindingKind != binding.Kind || _bindingCode != normalizedCode)
                    {
                        bindingChanged = true;
                    }

                    _hasBinding = true;
                    _bindingKind = binding.Kind;
                    _bindingCode = normalizedCode;
                }
                else
                {
                    if (_hasBinding)
                    {
                        bindingChanged = true;
                    }
                    _hasBinding = false;
                    _bindingKind = InputBindingKind.Mouse;
                    _bindingCode = 0;
                }

                _isEnabled = enabled;
                _interceptOriginalKey = interceptOriginalKey;

                // Keep _swallowedKeyDown intact until the matching key-up arrives so we swallow
                // the orphan key-up for an already-swallowed key-down; if no key was swallowed,
                // ensure state stays clean.
                if (bindingChanged && !_swallowedKeyDown)
                {
                    _swallowedKeyKind = InputBindingKind.Mouse;
                    _swallowedKeyCode = 0;
                }
            }
        }

        public void BeginCapture()
        {
            lock (_stateLock)
            {
                _isCapturing = true;
                _hasSwallowedCaptureKey = false;
            }
        }

        public bool CancelCapture()
        {
            bool wasCapturing;
            lock (_stateLock)
            {
                wasCapturing = _isCapturing;
                _isCapturing = false;
            }
            return wasCapturing;
        }

        public void Install()
        {
            lock (_hookLifecycleLock)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException("GlobalInputHook");
                }

                if (_keyboardHookHandle != IntPtr.Zero && _mouseHookHandle != IntPtr.Zero)
                {
                    return;
                }

                IntPtr moduleHandle = GetModuleHandle(null);

                if (_keyboardHookHandle == IntPtr.Zero)
                {
                    _keyboardHookHandle = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, moduleHandle, 0);
                    if (_keyboardHookHandle == IntPtr.Zero)
                    {
                        int error = Marshal.GetLastWin32Error();
                        throw new Win32Exception(error, "安装全局键盘钩子 (WH_KEYBOARD_LL) 失败。");
                    }
                }

                if (_mouseHookHandle == IntPtr.Zero)
                {
                    _mouseHookHandle = SetWindowsHookEx(WhMouseLl, _mouseProc, moduleHandle, 0);
                    if (_mouseHookHandle == IntPtr.Zero)
                    {
                        int error = Marshal.GetLastWin32Error();
                        UnhookWindowsHookEx(_keyboardHookHandle);
                        _keyboardHookHandle = IntPtr.Zero;
                        throw new Win32Exception(error, "安装全局鼠标钩子 (WH_MOUSE_LL) 失败。");
                    }
                }
            }
        }

        public void Uninstall()
        {
            lock (_hookLifecycleLock)
            {
                if (_keyboardHookHandle != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_keyboardHookHandle);
                    _keyboardHookHandle = IntPtr.Zero;
                }

                if (_mouseHookHandle != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_mouseHookHandle);
                    _mouseHookHandle = IntPtr.Zero;
                }
            }

            lock (_stateLock)
            {
                _isCapturing = false;
                _hasSwallowedCaptureKey = false;
                _swallowedKeyDown = false;
            }
        }

        public void Dispose()
        {
            lock (_hookLifecycleLock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
            }

            Uninstall();
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = (msg == WmKeyDown || msg == WmSysKeyDown);
                bool isUp = !isDown && (msg == WmKeyUp || msg == WmSysKeyUp);

                if (isDown || isUp)
                {
                    try
                    {
                        // Note: Intentionally do NOT filter LLKHF_INJECTED so gaming mouse drivers
                        // and Win32 SendInput automation work reliably.
                        KBDLLHOOKSTRUCT info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        bool isExtended = (info.flags & LlkhfExtended) != 0;
                        int vk = KeyNameHelper.NormalizeVirtualKey((int)info.vkCode, (int)info.scanCode, isExtended);

                        if (ProcessInputEvent(InputBindingKind.Keyboard, vk, isDown))
                        {
                            return (IntPtr)1;
                        }
                    }
                    catch
                    {
                        // Never allow an exception to escape a native hook callback.
                    }
                }
            }

            return CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();

                // Fast-path skip WM_MOUSEMOVE, left/right click, wheel, etc. with zero marshaling.
                if (msg == WmXButtonDown || msg == WmXButtonUp || msg == WmMButtonDown || msg == WmMButtonUp)
                {
                    try
                    {
                        bool isDown = (msg == WmXButtonDown || msg == WmMButtonDown);
                        int mouseCode = 0;

                        if (msg == WmMButtonDown || msg == WmMButtonUp)
                        {
                            mouseCode = KeyNameHelper.MouseButtonMiddle;
                        }
                        else
                        {
                            // Note: Intentionally do NOT filter LLMHF_INJECTED.
                            MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                            int xButton = (int)((info.mouseData >> 16) & 0xFFFF);
                            if (xButton == KeyNameHelper.MouseButtonX1 || xButton == KeyNameHelper.MouseButtonX2)
                            {
                                mouseCode = xButton;
                            }
                        }

                        if (mouseCode != 0)
                        {
                            if (ProcessInputEvent(InputBindingKind.Mouse, mouseCode, isDown))
                            {
                                return (IntPtr)1;
                            }
                        }
                    }
                    catch
                    {
                        // Never allow an exception to escape a native hook callback.
                    }
                }
            }

            return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        /// <summary>
        /// Ultra-lightweight event dispatch inside hook callback. Returns true if event should be swallowed.
        /// Zero file IO, zero UI calls, zero blocking waits.
        /// </summary>
        private bool ProcessInputEvent(InputBindingKind kind, int code, bool isDown)
        {
            long timestampTicks = Stopwatch.GetTimestamp();
            bool swallow = false;
            bool notifyBinding = false;
            Action<bool, long> callbackToInvoke = null;
            InputCapturedEventArgs capturedArgs = null;

            lock (_stateLock)
            {
                // 1. Handle trailing key-up (or key-repeat down) of a key just swallowed by capture mode.
                if (_hasSwallowedCaptureKey)
                {
                    if (_swallowedCaptureKind == kind && _swallowedCaptureCode == code)
                    {
                        if (!isDown)
                        {
                            _hasSwallowedCaptureKey = false;
                        }
                        return true;
                    }
                    else if (isDown)
                    {
                        // A different key was pressed; clear stale swallowed capture state in case up was lost.
                        _hasSwallowedCaptureKey = false;
                    }
                }

                // 2. Capture mode: intercept the next valid keyboard key or mouse side/middle button down.
                if (_isCapturing)
                {
                    if (isDown)
                    {
                        if (kind == InputBindingKind.Keyboard && code == KeyNameHelper.VkEscape)
                        {
                            _isCapturing = false;
                            _hasSwallowedCaptureKey = true;
                            _swallowedCaptureKind = kind;
                            _swallowedCaptureCode = code;
                            capturedArgs = new InputCapturedEventArgs(true, null);
                            swallow = true;
                        }
                        else if (KeyNameHelper.IsSupportedBinding(kind, code))
                        {
                            _isCapturing = false;
                            _hasSwallowedCaptureKey = true;
                            _swallowedCaptureKind = kind;
                            _swallowedCaptureCode = code;
                            string displayName = KeyNameHelper.GetDisplayName(kind, code);
                            InputBinding captured = new InputBinding(kind, code, displayName);
                            capturedArgs = new InputCapturedEventArgs(false, captured);
                            swallow = true;
                        }
                    }
                    else
                    {
                        // Release any previously swallowed bound key cleanly if up arrives during capture.
                        if (_swallowedKeyDown && _swallowedKeyKind == kind && _swallowedKeyCode == code)
                        {
                            _swallowedKeyDown = false;
                            swallow = true;
                        }
                    }
                }
                else
                {
                    // 3. Normal mode: match active binding and manage swallowing cleanly.
                    bool matchesActiveBinding = _isEnabled && _hasBinding && _bindingKind == kind && _bindingCode == code;

                    if (isDown)
                    {
                        if (matchesActiveBinding)
                        {
                            notifyBinding = true;
                            callbackToInvoke = _boundInputCallback;

                            if (_interceptOriginalKey)
                            {
                                _swallowedKeyDown = true;
                                _swallowedKeyKind = kind;
                                _swallowedKeyCode = code;
                                swallow = true;
                            }
                            else if (_swallowedKeyDown && _swallowedKeyKind == kind && _swallowedKeyCode == code)
                            {
                                // Intercept was disabled before an earlier up arrived; clear stale tracking.
                                _swallowedKeyDown = false;
                            }
                        }
                        else if (_swallowedKeyDown && _swallowedKeyKind == kind && _swallowedKeyCode == code)
                        {
                            // Master switch turned off or binding changed and the same key is pressed anew;
                            // clear stale tracking so it passes through cleanly.
                            _swallowedKeyDown = false;
                        }
                    }
                    else
                    {
                        if (matchesActiveBinding)
                        {
                            notifyBinding = true;
                            callbackToInvoke = _boundInputCallback;
                        }

                        // Always swallow the matching key-up for a previously swallowed key-down
                        // even if master switch or intercept flag changed mid-hold, preventing orphan up events.
                        if (_swallowedKeyDown && _swallowedKeyKind == kind && _swallowedKeyCode == code)
                        {
                            _swallowedKeyDown = false;
                            swallow = true;
                        }
                    }
                }
            }

            if (capturedArgs != null)
            {
                InputCapturedEventArgs argsCopy = capturedArgs;
                ThreadPool.QueueUserWorkItem(new WaitCallback(DispatchKeyCaptured), argsCopy);
            }
            else if (notifyBinding && callbackToInvoke != null)
            {
                callbackToInvoke(isDown, timestampTicks);
            }

            return swallow;
        }

        private void DispatchKeyCaptured(object state)
        {
            InputCapturedEventArgs args = state as InputCapturedEventArgs;
            if (args == null)
            {
                return;
            }

            EventHandler<InputCapturedEventArgs> handler = KeyCaptured;
            if (handler != null)
            {
                handler(this, args);
            }
        }
    }
}
