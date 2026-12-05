using System;
using System.IO;

namespace SeewoHack.Patch
{
    /// <summary>
    /// 路径解析：优先环境变量，其次程序目录（可写时，比如测试副本），
    /// 最后退回 %LOCALAPPDATA%\SeewoHack（原版安装在 Program Files 里是只读的）。
    /// </summary>
    public static class Paths
    {
        private static string _dir;
        private static bool _resolved;

        public static string DataDir
        {
            get
            {
                if (_resolved) return _dir;
                _resolved = true;
                _dir = ResolveDir();
                return _dir;
            }
        }

        public static string Log
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("SEEWOHACK_LOG");
                if (!string.IsNullOrWhiteSpace(env)) return env;
                return Path.Combine(DataDir, "patch.log");
            }
        }

        public static string Config
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("SEEWOHACK_CFG");
                if (!string.IsNullOrWhiteSpace(env)) return env;
                var local = Path.Combine(AppContext.BaseDirectory, "patch-config.json");
                if (File.Exists(local)) return local;
                return Path.Combine(DataDir, "patch-config.json");
            }
        }

        private static string ResolveDir()
        {
            var env = Environment.GetEnvironmentVariable("SEEWOHACK_DATA");
            if (!string.IsNullOrWhiteSpace(env))
            {
                try { Directory.CreateDirectory(env); return env; } catch { }
            }

            var baseDir = AppContext.BaseDirectory;
            if (CanWrite(baseDir)) return baseDir;

            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SeewoHack");
            try { Directory.CreateDirectory(appData); return appData; } catch { }
            return baseDir;
        }

        private static bool CanWrite(string dir)
        {
            try
            {
                var probe = Path.Combine(dir, ".seewohack_write_probe");
                using (var fs = File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch { return false; }
        }
    }
}
