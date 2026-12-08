using System;
using System.Runtime.InteropServices;

namespace PushToTalkMic.Audio
{
    internal enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2
    }

    internal enum ERole
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2
    }

    internal static class CoreAudioConstants
    {
        public const int S_OK = 0;
        public const int E_NOTFOUND = unchecked((int)0x80070490);
        public const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);

        public const uint CLSCTX_INPROC_SERVER = 0x1;
        public const uint CLSCTX_INPROC_HANDLER = 0x2;
        public const uint CLSCTX_LOCAL_SERVER = 0x4;
        public const uint CLSCTX_REMOTE_SERVER = 0x10;
        public const uint CLSCTX_ALL = CLSCTX_INPROC_SERVER | CLSCTX_INPROC_HANDLER | CLSCTX_LOCAL_SERVER | CLSCTX_REMOTE_SERVER;

        public const uint STGM_READ = 0x00000000;

        public const uint DEVICE_STATE_ACTIVE = 0x00000001;
        public const uint DEVICE_STATE_DISABLED = 0x00000002;
        public const uint DEVICE_STATE_NOTPRESENT = 0x00000004;
        public const uint DEVICE_STATE_UNPLUGGED = 0x00000008;
        public const uint DEVICE_STATEMASK_ALL = 0x0000000F;

        public const ushort VT_EMPTY = 0;
        public const ushort VT_BSTR = 8;
        public const ushort VT_LPWSTR = 31;

        public const int AudioSessionStateInactive = 0;
        public const int AudioSessionStateActive = 1;
        public const int AudioSessionStateExpired = 2;
    }

    internal static class CoreAudioGuids
    {
        public static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        public static readonly Guid IID_IMMDeviceEnumerator = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
        public static readonly Guid IID_IMMDevice = new Guid("D666063F-1587-4E43-81F1-B948E807363F");
        public static readonly Guid IID_IMMNotificationClient = new Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0");
        public static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        public static readonly Guid IID_IAudioEndpointVolumeCallback = new Guid("657804FA-D6AD-4496-8A60-352752AF4F89");
        public static readonly Guid IID_IAudioMeterInformation = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        public static readonly Guid IID_IPropertyStore = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
        public static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        public static readonly Guid IID_IAudioSessionEnumerator = new Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8");
        public static readonly Guid IID_IAudioSessionControl = new Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD");
        public static readonly Guid IID_IAudioSessionControl2 = new Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");

        public static readonly PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = 14
        };
    }

    /// <summary>
    /// AUDIO_VOLUME_NOTIFICATION_DATA (endpointvolume.h)
    /// Fixed 32-byte blittable prefix before variable-length afChannelVolumes[].
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct AUDIO_VOLUME_NOTIFICATION_DATA
    {
        public Guid guidEventContext;
        public int bMuted;
        public float fMasterVolume;
        public uint nChannels;
        public float afChannelVolume0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    /// <summary>
    /// PROPVARIANT layout matching Windows x86 (16 bytes) and x64 (24 bytes).
    /// Always release with NativeMethods.PropVariantClear after IPropertyStore.GetValue.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr pointerValue;
        public IntPtr pointerValue2;
    }

    internal static class CoreAudioNativeMethods
    {
        [DllImport("ole32.dll")]
        public static extern int PropVariantClear(ref PROPVARIANT pvar);
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject
    {
    }

    /// <summary>
    /// IMMDeviceCollection (mmdeviceapi.h)
    /// </summary>
    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount([Out] out uint pcDevices);

        [PreserveSig]
        int Item([In] uint nDevice, [Out, MarshalAs(UnmanagedType.Interface)] out IMMDevice ppDevice);
    }

    /// <summary>
    /// IMMDeviceEnumerator (mmdeviceapi.h)
    /// vtable order: EnumAudioEndpoints, GetDefaultAudioEndpoint, GetDevice,
    /// RegisterEndpointNotificationCallback, UnregisterEndpointNotificationCallback.
    /// </summary>
    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(
            [In] EDataFlow dataFlow,
            [In] uint dwStateMask,
            [Out, MarshalAs(UnmanagedType.Interface)] out IMMDeviceCollection ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(
            [In] EDataFlow dataFlow,
            [In] ERole role,
            [Out, MarshalAs(UnmanagedType.Interface)] out IMMDevice ppEndpoint);

        [PreserveSig]
        int GetDevice(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pwstrId,
            [Out, MarshalAs(UnmanagedType.Interface)] out IMMDevice ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(
            [In, MarshalAs(UnmanagedType.Interface)] IMMNotificationClient pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(
            [In, MarshalAs(UnmanagedType.Interface)] IMMNotificationClient pClient);
    }

    /// <summary>
    /// IMMDevice (mmdeviceapi.h)
    /// vtable order: Activate, OpenPropertyStore, GetId, GetState.
    /// </summary>
    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            [In] ref Guid iid,
            [In] uint dwClsCtx,
            [In] IntPtr pActivationParams,
            [Out, MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

        [PreserveSig]
        int OpenPropertyStore(
            [In] uint stgmAccess,
            [Out, MarshalAs(UnmanagedType.Interface)] out IPropertyStore ppProperties);

        [PreserveSig]
        int GetId(
            [Out, MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

        [PreserveSig]
        int GetState(
            [Out] out uint pdwState);
    }

    /// <summary>
    /// IMMNotificationClient (mmdeviceapi.h)
    /// vtable order: OnDeviceStateChanged, OnDeviceAdded, OnDeviceRemoved,
    /// OnDefaultDeviceChanged, OnPropertyValueChanged.
    /// </summary>
    [ComImport]
    [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMNotificationClient
    {
        [PreserveSig]
        int OnDeviceStateChanged(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId,
            [In] uint dwNewState);

        [PreserveSig]
        int OnDeviceAdded(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

        [PreserveSig]
        int OnDeviceRemoved(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

        [PreserveSig]
        int OnDefaultDeviceChanged(
            [In] EDataFlow flow,
            [In] ERole role,
            [In, MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);

        [PreserveSig]
        int OnPropertyValueChanged(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId,
            [In] PROPERTYKEY key);
    }

    /// <summary>
    /// IPropertyStore (propsys.h)
    /// vtable order: GetCount, GetAt, GetValue, SetValue, Commit.
    /// </summary>
    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig]
        int GetCount([Out] out uint cProps);

        [PreserveSig]
        int GetAt([In] uint iProp, [Out] out PROPERTYKEY pkey);

        [PreserveSig]
        int GetValue([In] ref PROPERTYKEY key, [Out] out PROPVARIANT pv);

        [PreserveSig]
        int SetValue([In] ref PROPERTYKEY key, [In] ref PROPVARIANT propvar);

        [PreserveSig]
        int Commit();
    }

    /// <summary>
    /// IAudioEndpointVolumeCallback (endpointvolume.h)
    /// </summary>
    [ComImport]
    [Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolumeCallback
    {
        [PreserveSig]
        int OnNotify([In] IntPtr pNotify);
    }

    /// <summary>
    /// IAudioEndpointVolume (endpointvolume.h)
    /// All 18 vtable slots in exact SDK order.
    /// </summary>
    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(
            [In, MarshalAs(UnmanagedType.Interface)] IAudioEndpointVolumeCallback pNotify);

        [PreserveSig]
        int UnregisterControlChangeNotify(
            [In, MarshalAs(UnmanagedType.Interface)] IAudioEndpointVolumeCallback pNotify);

        [PreserveSig]
        int GetChannelCount([Out] out uint pnChannelCount);

        [PreserveSig]
        int SetMasterVolumeLevel([In] float fLevelDB, [In] ref Guid pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar([In] float fLevel, [In] ref Guid pguidEventContext);

        [PreserveSig]
        int GetMasterVolumeLevel([Out] out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar([Out] out float pfLevel);

        [PreserveSig]
        int SetChannelVolumeLevel([In] uint nChannel, [In] float fLevelDB, [In] ref Guid pguidEventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar([In] uint nChannel, [In] float fLevel, [In] ref Guid pguidEventContext);

        [PreserveSig]
        int GetChannelVolumeLevel([In] uint nChannel, [Out] out float pfLevelDB);

        [PreserveSig]
        int GetChannelVolumeLevelScalar([In] uint nChannel, [Out] out float pfLevel);

        [PreserveSig]
        int SetMute([In, MarshalAs(UnmanagedType.Bool)] bool bMute, [In] ref Guid pguidEventContext);

        [PreserveSig]
        int GetMute([Out, MarshalAs(UnmanagedType.Bool)] out bool pbMute);

        [PreserveSig]
        int GetVolumeStepInfo([Out] out uint pnStep, [Out] out uint pnStepCount);

        [PreserveSig]
        int VolumeStepUp([In] ref Guid pguidEventContext);

        [PreserveSig]
        int VolumeStepDown([In] ref Guid pguidEventContext);

        [PreserveSig]
        int QueryHardwareSupport([Out] out uint pdwHardwareSupportMask);

        [PreserveSig]
        int GetVolumeRange(
            [Out] out float pflVolumeMindB,
            [Out] out float pflVolumeMaxdB,
            [Out] out float pflVolumeIncrementdB);
    }

    /// <summary>
    /// IAudioMeterInformation (endpointvolume.h)
    /// All 4 vtable slots in exact SDK order.
    /// </summary>
    [ComImport]
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioMeterInformation
    {
        [PreserveSig]
        int GetPeakValue([Out] out float pfPeak);

        [PreserveSig]
        int GetMeteringChannelCount([Out] out uint pnChannelCount);

        [PreserveSig]
        int GetChannelsPeakValues(
            [In] uint u32ChannelCount,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] afPeakValues);

        [PreserveSig]
        int QueryHardwareSupport([Out] out uint pdwHardwareSupportMask);
    }

    /// <summary>
    /// IAudioSessionControl (audiopolicy.h)
    /// All 9 vtable slots in exact SDK order.
    /// </summary>
    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl
    {
        [PreserveSig]
        int GetState([Out] out int pRetVal);

        [PreserveSig]
        int GetDisplayName([Out, MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

        [PreserveSig]
        int SetDisplayName([In, MarshalAs(UnmanagedType.LPWStr)] string Value, [In] ref Guid EventContext);

        [PreserveSig]
        int GetIconPath([Out, MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

        [PreserveSig]
        int SetIconPath([In, MarshalAs(UnmanagedType.LPWStr)] string Value, [In] ref Guid EventContext);

        [PreserveSig]
        int GetGroupingParam([Out] out Guid pRetVal);

        [PreserveSig]
        int SetGroupingParam([In] ref Guid Override, [In] ref Guid EventContext);

        [PreserveSig]
        int RegisterAudioSessionNotification([In] IntPtr NewNotifications);

        [PreserveSig]
        int UnregisterAudioSessionNotification([In] IntPtr NewNotifications);
    }

    /// <summary>
    /// IAudioSessionControl2 (audiopolicy.h)
    /// Inherits IAudioSessionControl (9 slots) + 5 slots = 14 vtable slots in exact SDK order.
    /// </summary>
    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig]
        int GetState([Out] out int pRetVal);

        [PreserveSig]
        int GetDisplayName([Out, MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

        [PreserveSig]
        int SetDisplayName([In, MarshalAs(UnmanagedType.LPWStr)] string Value, [In] ref Guid EventContext);

        [PreserveSig]
        int GetIconPath([Out, MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

        [PreserveSig]
        int SetIconPath([In, MarshalAs(UnmanagedType.LPWStr)] string Value, [In] ref Guid EventContext);

        [PreserveSig]
        int GetGroupingParam([Out] out Guid pRetVal);

        [PreserveSig]
        int SetGroupingParam([In] ref Guid Override, [In] ref Guid EventContext);

        [PreserveSig]
        int RegisterAudioSessionNotification([In] IntPtr NewNotifications);

        [PreserveSig]
        int UnregisterAudioSessionNotification([In] IntPtr NewNotifications);

        [PreserveSig]
        int GetSessionIdentifier([Out, MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

        [PreserveSig]
        int GetSessionInstanceIdentifier([Out, MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

        [PreserveSig]
        int GetProcessId([Out] out uint pRetVal);

        [PreserveSig]
        int IsSystemSoundsSession();

        [PreserveSig]
        int SetDuckingPreference([In, MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    /// <summary>
    /// IAudioSessionEnumerator (audiopolicy.h)
    /// </summary>
    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount([Out] out int SessionCount);

        [PreserveSig]
        int GetSession([In] int SessionIndex, [Out, MarshalAs(UnmanagedType.Interface)] out IAudioSessionControl Session);
    }

    /// <summary>
    /// IAudioSessionManager2 (audiopolicy.h)
    /// Inherits IAudioSessionManager (2 slots) + 5 slots = 7 vtable slots in exact SDK order.
    /// Read-only usage for active capture session diagnostics.
    /// </summary>
    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig]
        int GetAudioSessionControl(
            [In] IntPtr AudioSessionGuid,
            [In] uint StreamFlags,
            [Out, MarshalAs(UnmanagedType.Interface)] out IAudioSessionControl SessionControl);

        [PreserveSig]
        int GetSimpleAudioVolume(
            [In] IntPtr AudioSessionGuid,
            [In] uint StreamFlags,
            [Out] out IntPtr AudioVolume);

        [PreserveSig]
        int GetSessionEnumerator(
            [Out, MarshalAs(UnmanagedType.Interface)] out IAudioSessionEnumerator SessionEnum);

        [PreserveSig]
        int RegisterSessionNotification([In] IntPtr SessionNotification);

        [PreserveSig]
        int UnregisterSessionNotification([In] IntPtr SessionNotification);

        [PreserveSig]
        int RegisterDuckNotification(
            [In, MarshalAs(UnmanagedType.LPWStr)] string sessionID,
            [In] IntPtr duckNotification);

        [PreserveSig]
        int UnregisterDuckNotification([In] IntPtr duckNotification);
    }

    internal static class CoreAudioHelpers
    {
        public static string TryGetDeviceFriendlyName(IMMDevice device)
        {
            if (device == null)
            {
                return null;
            }

            IPropertyStore propertyStore = null;
            try
            {
                int hr = device.OpenPropertyStore(CoreAudioConstants.STGM_READ, out propertyStore);
                if (hr < 0 || propertyStore == null)
                {
                    return null;
                }

                PROPERTYKEY key = CoreAudioGuids.PKEY_Device_FriendlyName;
                PROPVARIANT propVariant = new PROPVARIANT();
                try
                {
                    hr = propertyStore.GetValue(ref key, out propVariant);
                    if (hr < 0)
                    {
                        return null;
                    }

                    if (propVariant.vt == CoreAudioConstants.VT_LPWSTR && propVariant.pointerValue != IntPtr.Zero)
                    {
                        return Marshal.PtrToStringUni(propVariant.pointerValue);
                    }

                    if (propVariant.vt == CoreAudioConstants.VT_BSTR && propVariant.pointerValue != IntPtr.Zero)
                    {
                        return Marshal.PtrToStringBSTR(propVariant.pointerValue);
                    }

                    return null;
                }
                finally
                {
                    CoreAudioNativeMethods.PropVariantClear(ref propVariant);
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                SafeReleaseComObject(ref propertyStore);
            }
        }

        public static void SafeReleaseComObject<T>(ref T comObject) where T : class
        {
            T instance = comObject;
            comObject = null;
            if (instance == null)
            {
                return;
            }

            try
            {
                if (Marshal.IsComObject(instance))
                {
                    Marshal.ReleaseComObject(instance);
                }
            }
            catch
            {
                // Ignore COM release failures during teardown or device invalidation.
            }
        }
    }
}
