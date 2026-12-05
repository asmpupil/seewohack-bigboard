using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SeewoHack.Gui
{
    /// <summary>
    /// 希沃的配置文件是简单的「> 键 / 值 / >」文本格式（%APPDATA%\Seewo\EasiNote5\Data\Configs.fkv）。
    ///
    /// 直接进入黑板的关键：
    ///   DeviceInfoStartup 里判断
    ///     FeatureEntryControllerFactory...IsStartupInDisplay || DeviceInfoConfiguration.Type == "228756AD-..."
    ///   命中就把 HardwareRecognizer.SetIsIwb(true) —— 即"当成希沃一体机"，直接进黑板。
    ///   所以把 DeviceInfo.Type 设成这个 GUID 即可，无需 Hook、不会崩。
    /// </summary>
    internal static class DeviceConfig
    {
        public const string DisplayGuid = "228756AD-0620-497E-94FB-4022DB99C853";   // IWB：进黑板
        public const string PcGuid = "07BFE486-A99E-430C-8CCE-8A9955417614";        // PC：弹登录

        public static string ConfigFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                         "Seewo", "EasiNote5", "Data", "Configs.fkv");

        public static string BackupDir => Path.Combine(Core.Root, "backup");
        public static string BackupFile => Path.Combine(BackupDir, "Configs.fkv.bak");

        private static List<KeyValuePair<string, string>> Read()
        {
            var list = new List<KeyValuePair<string, string>>();
            var text = File.ReadAllText(ConfigFile, Encoding.UTF8);
            var lines = text.Replace("\r\n", "\n").Split('\n');
            int i = 0;
            while (i < lines.Length)
            {
                var line = lines[i];
                if (line.StartsWith(">", StringComparison.Ordinal))
                {
                    i++;
                    continue;
                }
                var key = line.Trim();
                if (key.Length == 0) { i++; continue; }
                var value = (i + 1 < lines.Length) ? lines[i + 1] : string.Empty;
                list.Add(new KeyValuePair<string, string>(key, value));
                // 跳过 ">" 分隔符
                i += 2;
                if (i < lines.Length && lines[i].Trim() == ">") i++;
            }
            return list;
        }

        private static void Write(List<KeyValuePair<string, string>> items)
        {
            var sb = new StringBuilder();
            sb.Append("> 配置文件\n> 版本 1.0\n");
            foreach (var kv in items)
            {
                sb.Append(kv.Key).Append('\n');
                sb.Append(kv.Value).Append('\n');
                sb.Append(">\n");
            }
            var dir = Path.GetDirectoryName(ConfigFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(ConfigFile, sb.ToString(), new UTF8Encoding(false));
        }

        private static void EnsureBackup()
        {
            try
            {
                if (!File.Exists(BackupFile))
                {
                    Directory.CreateDirectory(BackupDir);
                    File.Copy(ConfigFile, BackupFile, true);
                }
            }
            catch { }
        }

        private static void Set(string key, string value)
        {
            var items = Read();
            bool found = false;
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    items[i] = new KeyValuePair<string, string>(items[i].Key, value);
                    found = true;
                    break;
                }
            }
            if (!found) items.Add(new KeyValuePair<string, string>(key, value));
            Write(items);
        }

        private static string Get(string key)
        {
            try
            {
                return Read().FirstOrDefault(kv =>
                    string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
            }
            catch { return null; }
        }

        /// <summary>当前是否处于「强制进黑板」状态。</summary>
        public static bool IsForceIwbActive()
        {
            var v = Get("DeviceInfo.Type");
            return string.Equals(v?.Trim(), DisplayGuid, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>当前是否处于「强制走登录页」状态（PC 模式）。</summary>
        public static bool IsForceLoginActive()
        {
            var v = Get("DeviceInfo.Type");
            return string.Equals(v?.Trim(), PcGuid, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 切换启动行为。
        ///  force == true  → DeviceInfo.Type = IWB GUID，希沃无条件 SetIsIwb(true)  → 进黑板
        ///  force == false → DeviceInfo.Type = PC  GUID，希沃无条件 SetIsIwb(false) → 弹登录
        ///                  （哪怕本机真的是希沃一体机，也会走登录，满足"一律适用这条规则"）
        /// </summary>
        public static string Apply(bool force)
        {
            try
            {
                if (!File.Exists(ConfigFile))
                    return "找不到希沃配置文件：" + ConfigFile;

                EnsureBackup();

                if (force)
                {
                    Set("DeviceInfo.Type", DisplayGuid);
                    Set("DeviceCache.IsIwb", "True");
                    return "启动行为：直接进入黑板（已开启）";
                }

                Set("DeviceInfo.Type", PcGuid);
                Set("DeviceCache.IsIwb", "False");
                return "启动行为：走登录页（已强制，本机是一体机也生效）";
            }
            catch (Exception ex)
            {
                return "设置失败：" + ex.Message;
            }
        }

        /// <summary>完全恢复成备份里的原始值（卸载/还原用）。</summary>
        public static string Restore()
        {
            try
            {
                if (!File.Exists(BackupFile)) return "没有备份，无法恢复";
                File.Copy(BackupFile, ConfigFile, true);
                return "已恢复原始配置";
            }
            catch (Exception ex)
            {
                return "恢复失败：" + ex.Message;
            }
        }

        private static string GetBackupValue(string key)
        {
            try
            {
                if (!File.Exists(BackupFile)) return null;
                var text = File.ReadAllText(BackupFile, Encoding.UTF8).Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < text.Length - 1; i++)
                {
                    if (string.Equals(text[i].Trim(), key, StringComparison.OrdinalIgnoreCase))
                        return text[i + 1];
                }
            }
            catch { }
            return null;
        }
    }
}
