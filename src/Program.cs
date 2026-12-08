using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PushToTalkMic.Audio;
using PushToTalkMic.Config;
using PushToTalkMic.Core;
using PushToTalkMic.UI;

namespace PushToTalkMic
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\PushToTalkMic_SingleInstance_v1";
        private const string ShowSettingsMessageName = "PushToTalkMic_ShowSettings_v1";
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private static PushToTalkController _activeController;
        private static int _emergencyShutdownCalled;

        [STAThread]
        private static void Main(string[] args)
        {
            bool startMinimized = false;
            bool openSettings = false;
            string customConfigPath = null;

            ParseArguments(args, out startMinimized, out openSettings, out customConfigPath);

            uint wmShowSettings = RegisterWindowMessage(ShowSettingsMessageName);

            bool createdNew;
            using (Mutex singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (wmShowSettings != 0)
                    {
                        PostMessage(HWND_BROADCAST, wmShowSettings, IntPtr.Zero, IntPtr.Zero);
                    }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

                Application.ThreadException += OnApplicationThreadException;
                AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

                MicrophoneService micService = null;
                PushToTalkController controller = null;
                TrayApplicationContext appContext = null;

                try
                {
                    micService = new MicrophoneService();
                    ConfigStore configStore = string.IsNullOrWhiteSpace(customConfigPath)
                        ? new ConfigStore()
                        : new ConfigStore(customConfigPath);
                    StartupShortcutManager startupManager = new StartupShortcutManager(
                        "PushToTalk-Mic",
                        Application.ExecutablePath,
                        "--minimized");

                    controller = new PushToTalkController(micService, configStore, startupManager);
                    _activeController = controller;

                    appContext = new TrayApplicationContext(
                        controller,
                        wmShowSettings,
                        startMinimized,
                        openSettings);

                    Application.Run(appContext);
                }
                catch (Exception ex)
                {
                    TryEmergencyShutdown();
                    MessageBox.Show(
                        "按键麦克风发生异常并已退出：\n" + ex.Message + "\n\n程序已尝试恢复麦克风状态；若麦克风仍为静音，请在 Windows 系统声音设置中手动取消静音。",
                        "按键麦克风 - 异常提示",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                finally
                {
                    Application.ThreadException -= OnApplicationThreadException;
                    AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;

                    if (appContext != null)
                    {
                        try
                        {
                            appContext.Dispose();
                        }
                        catch
                        {
                        }
                    }

                    TryEmergencyShutdown();
                    _activeController = null;

                    if (micService != null)
                    {
                        try
                        {
                            micService.Dispose();
                        }
                        catch
                        {
                        }
                    }

                    try
                    {
                        singleInstanceMutex.ReleaseMutex();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static void ParseArguments(
            string[] args,
            out bool startMinimized,
            out bool openSettings,
            out string customConfigPath)
        {
            startMinimized = false;
            openSettings = false;
            customConfigPath = null;

            if (args == null)
            {
                return;
            }

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.IsNullOrEmpty(arg))
                {
                    continue;
                }

                if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                {
                    startMinimized = true;
                }
                else if (string.Equals(arg, "--open-settings", StringComparison.OrdinalIgnoreCase))
                {
                    openSettings = true;
                }
                else if (arg.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
                {
                    customConfigPath = arg.Substring("--config=".Length).Trim('"');
                }
                else if (string.Equals(arg, "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    customConfigPath = args[++i];
                }
            }
        }

        private static void OnApplicationThreadException(object sender, ThreadExceptionEventArgs e)
        {
            TryEmergencyShutdown();

            string detail = (e != null && e.Exception != null) ? e.Exception.Message : "未知错误";
            try
            {
                MessageBox.Show(
                    "按键麦克风遇到未处理的界面异常，程序将立即退出以保护您的麦克风状态。\n\n错误信息：" + detail + "\n\n如麦克风仍处于静音状态，请在 Windows 系统声音设置中手动取消静音。",
                    "按键麦克风 - 错误",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch
            {
            }

            Application.Exit();
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            TryEmergencyShutdown();
        }

        private static void TryEmergencyShutdown()
        {
            if (Interlocked.Exchange(ref _emergencyShutdownCalled, 1) != 0)
            {
                return;
            }

            PushToTalkController controller = _activeController;
            if (controller != null)
            {
                try
                {
                    controller.Shutdown();
                }
                catch
                {
                }
            }
        }
    }
}
