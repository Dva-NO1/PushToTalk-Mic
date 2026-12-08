using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using PushToTalkMic.Core;
using PushToTalkMic.Input;

namespace PushToTalkMic.Config
{
    public sealed class ConfigStore
    {
        private const string DefaultFileName = "config.json";
        private const string FallbackFolderName = "PushToTalk-Mic";

        private readonly object _ioLock = new object();
        private readonly bool _isCustomPath;
        private string _configFilePath;

        public ConfigStore()
            : this(null)
        {
        }

        public ConfigStore(string customConfigPath)
        {
            if (!string.IsNullOrWhiteSpace(customConfigPath))
            {
                _isCustomPath = true;
                _configFilePath = Path.GetFullPath(customConfigPath);
            }
            else
            {
                _isCustomPath = false;
                _configFilePath = ResolveDefaultConfigPath();
            }
        }

        public string ConfigFilePath
        {
            get
            {
                lock (_ioLock)
                {
                    return _configFilePath;
                }
            }
        }

        public AppConfig Load()
        {
            lock (_ioLock)
            {
                string path = _configFilePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return AppConfig.CreateDefault();
                }

                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        if (fs.Length == 0)
                        {
                            return AppConfig.CreateDefault();
                        }

                        DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppConfig));
                        AppConfig loaded = serializer.ReadObject(fs) as AppConfig;
                        return SanitizeConfig(loaded);
                    }
                }
                catch
                {
                    return AppConfig.CreateDefault();
                }
            }
        }

        public void Save(AppConfig config)
        {
            AppConfig sanitized = SanitizeConfig(config);

            lock (_ioLock)
            {
                try
                {
                    WriteAtomic(_configFilePath, sanitized);
                }
                catch (Exception ex)
                {
                    if (!_isCustomPath && IsAccessOrIoError(ex))
                    {
                        string fallbackPath = GetAppDataConfigPath();
                        if (!string.Equals(_configFilePath, fallbackPath, StringComparison.OrdinalIgnoreCase))
                        {
                            _configFilePath = fallbackPath;
                            WriteAtomic(_configFilePath, sanitized);
                            return;
                        }
                    }

                    throw;
                }
            }
        }

        private static string ResolveDefaultConfigPath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string primaryPath = Path.Combine(baseDir, DefaultFileName);

            if (IsDirectoryWritable(baseDir))
            {
                return primaryPath;
            }

            return GetAppDataConfigPath();
        }

        private static string GetAppDataConfigPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(Path.Combine(appData, FallbackFolderName), DefaultFileName);
        }

        private static bool IsDirectoryWritable(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return false;
            }

            string probePath = Path.Combine(directoryPath, ".ptt_write_probe_" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                if (!Directory.Exists(directoryPath))
                {
                    Directory.CreateDirectory(directoryPath);
                }

                using (FileStream fs = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.WriteByte(0);
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(probePath))
                    {
                        File.Delete(probePath);
                    }
                }
                catch
                {
                }
            }
        }

        private static bool IsAccessOrIoError(Exception ex)
        {
            return ex is UnauthorizedAccessException || ex is IOException;
        }

        private static void WriteAtomic(string targetPath, AppConfig config)
        {
            string directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = targetPath + ".tmp";

            try
            {
                using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    using (XmlDictionaryWriter writer = JsonReaderWriterFactory.CreateJsonWriter(fs, Encoding.UTF8, false, true, "  "))
                    {
                        DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppConfig));
                        serializer.WriteObject(writer, config);
                        writer.Flush();
                    }
                    fs.Flush(true);
                }

                if (File.Exists(targetPath))
                {
                    try
                    {
                        File.Replace(tempPath, targetPath, null, true);
                    }
                    catch (IOException)
                    {
                        File.Copy(tempPath, targetPath, true);
                        File.Delete(tempPath);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        File.Copy(tempPath, targetPath, true);
                        File.Delete(tempPath);
                    }
                }
                else
                {
                    File.Move(tempPath, targetPath);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                }
            }
        }

        private static AppConfig SanitizeConfig(AppConfig source)
        {
            if (source == null)
            {
                return AppConfig.CreateDefault();
            }

            AppConfig sanitized = source.Clone();

            if (sanitized.Binding == null || !KeyNameHelper.IsSupportedBinding(sanitized.Binding.Kind, sanitized.Binding.Code))
            {
                sanitized.Binding = InputBinding.CreateDefault();
            }
            else
            {
                if (sanitized.Binding.Kind == InputBindingKind.Keyboard)
                {
                    sanitized.Binding.Code = KeyNameHelper.NormalizeVirtualKey(sanitized.Binding.Code);
                }

                if (string.IsNullOrWhiteSpace(sanitized.Binding.DisplayName))
                {
                    sanitized.Binding.DisplayName = KeyNameHelper.GetDisplayName(sanitized.Binding.Kind, sanitized.Binding.Code);
                }
            }

            if (!Enum.IsDefined(typeof(PushToTalkMode), sanitized.Mode))
            {
                sanitized.Mode = PushToTalkMode.HoldToTalk;
            }

            if (!Enum.IsDefined(typeof(OverlayCorner), sanitized.OverlayCorner))
            {
                sanitized.OverlayCorner = OverlayCorner.BottomRight;
            }

            return sanitized;
        }
    }
}
