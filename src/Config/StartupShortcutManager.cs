using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace PushToTalkMic.Config
{
    public sealed class StartupShortcutManager
    {
        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkCoClass
        {
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out ushort pwHotkey);
            void SetHotkey(ushort wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        private readonly string _appName;
        private readonly string _executablePath;
        private readonly string _arguments;
        private readonly string _shortcutPath;

        public StartupShortcutManager(string appName, string executablePath, string arguments)
        {
            string safeAppName = SanitizeFileName(appName);
            if (string.IsNullOrWhiteSpace(safeAppName))
            {
                safeAppName = "PushToTalk-Mic";
            }

            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new ArgumentException("可执行文件路径不能为空。", "executablePath");
            }

            _appName = safeAppName;
            _executablePath = Path.GetFullPath(executablePath);
            _arguments = arguments ?? string.Empty;

            string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            _shortcutPath = Path.Combine(startupFolder, _appName + ".lnk");
        }

        public string ShortcutPath
        {
            get { return _shortcutPath; }
        }

        public bool IsEnabled()
        {
            return File.Exists(_shortcutPath);
        }

        public void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                CreateShortcut();
            }
            else
            {
                DeleteShortcut();
            }
        }

        private void CreateShortcut()
        {
            string directory = Path.GetDirectoryName(_shortcutPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            object shellLinkObj = null;
            try
            {
                shellLinkObj = new ShellLinkCoClass();
                IShellLinkW shellLink = (IShellLinkW)shellLinkObj;

                shellLink.SetPath(_executablePath);

                string workingDir = Path.GetDirectoryName(_executablePath);
                if (!string.IsNullOrEmpty(workingDir))
                {
                    shellLink.SetWorkingDirectory(workingDir);
                }

                shellLink.SetArguments(_arguments);
                shellLink.SetDescription(_appName);
                shellLink.SetIconLocation(_executablePath, 0);

                IPersistFile persistFile = (IPersistFile)shellLinkObj;
                persistFile.Save(_shortcutPath, false);
            }
            finally
            {
                if (shellLinkObj != null && Marshal.IsComObject(shellLinkObj))
                {
                    Marshal.ReleaseComObject(shellLinkObj);
                }
            }
        }

        private void DeleteShortcut()
        {
            if (File.Exists(_shortcutPath))
            {
                File.Delete(_shortcutPath);
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            char[] invalidChars = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char ch = name[i];
                bool isInvalid = false;
                for (int j = 0; j < invalidChars.Length; j++)
                {
                    if (ch == invalidChars[j])
                    {
                        isInvalid = true;
                        break;
                    }
                }

                if (!isInvalid)
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString().Trim();
        }
    }
}
