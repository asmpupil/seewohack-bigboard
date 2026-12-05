using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SeewoHack.Gui
{
    /// <summary>与注入模块共享的配置结构（字段名必须与 patch-config.json 一致）。</summary>
    internal sealed class HackConfig
    {
        public double penThickness { get; set; } = 600;
        public bool eraserEnabled { get; set; } = true;
        public double eraserWidth { get; set; } = 1100;
        public double eraserHeight { get; set; } = 1100;
        public bool eraserFullScreen { get; set; }
        public bool shapeSolid { get; set; } = true;
        public double shapeScale { get; set; } = 0.85;
        public double geometry3DSize { get; set; } = 8;
        public double geometry3DScale { get; set; } = 0.85;
        public bool solid3D { get; set; } = true;
        public double rulerScale { get; set; } = 4;
        public Dictionary<string, double> rulerScales { get; set; } = new Dictionary<string, double>();
        public bool rulerFit { get; set; }
        public double gridScale { get; set; } = 0.95;
        public double ruledPaperScale { get; set; } = 0.9;
        public double pinyinScale { get; set; } = 0.9;
        public bool discover { get; set; }
        public bool diagnose { get; set; }
        public bool selfTest { get; set; }
        public int selfTestDelayMs { get; set; } = 12000;

        /// <summary>强制识别为希沃一体机：启动直接进黑板。</summary>
        public bool forceIwb { get; set; }

        /// <summary>使用新版 BIG 启动动画。</summary>
        public bool bigSplash { get; set; }

        /// <summary>去除顶部「激活专业版」运营横幅。</summary>
        public bool hideActivationBanner { get; set; } = true;

        /// <summary>去除「升级专业版」等付费引导入口。</summary>
        public bool hideUpgradeEntry { get; set; }
    }

    internal static class Core
    {
        public static string Root => AppDomain.CurrentDomain.BaseDirectory;
        public static string HookDll => Path.Combine(Root, "SeewoHack.Hook.dll");
        public static string ConfigPath => Path.Combine(Root, "patch-config.json");
        public static string LogPath => Path.Combine(Root, "patch.log");

        public static string EasiNoteExe
        {
            get
            {
                // 允许用户手动指定
                var overridePath = Environment.GetEnvironmentVariable("SEEWOHACK_EASINOTE");
                if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return overridePath;

                var candidates = new List<string>();
                foreach (var basePath in new[]
                         {
                             @"C:\Program Files (x86)\Seewo\EasiNote5",
                             @"C:\Program Files\Seewo\EasiNote5",
                             @"D:\Program Files (x86)\Seewo\EasiNote5",
                             @"D:\Program Files\Seewo\EasiNote5"
                         })
                {
                    if (!Directory.Exists(basePath)) continue;
                    try
                    {
                        foreach (var dir in Directory.GetDirectories(basePath, "EasiNote5_*"))
                        {
                            var exe = Path.Combine(dir, "Main", "EasiNote.exe");
                            if (File.Exists(exe)) candidates.Add(exe);
                        }
                    }
                    catch { }
                }

                candidates.Sort((a, b) => string.CompareOrdinal(b, a));
                return candidates.Count > 0 ? candidates[0] : null;
            }
        }

        public static HackConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var cfg = JsonSerializer.Deserialize<HackConfig>(json, Options);
                    if (cfg != null)
                    {
                        if (cfg.rulerScales == null) cfg.rulerScales = new Dictionary<string, double>();
                        return cfg;
                    }
                }
            }
            catch { }
            return new HackConfig();
        }

        public static void Save(HackConfig cfg)
        {
            var json = JsonSerializer.Serialize(cfg, Options);
            File.WriteAllText(ConfigPath, json, new UTF8Encoding(false));
        }

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>结束已在运行的希沃（不动被希沃驱动保护的僵尸进程）。</summary>
        public static int KillRunning()
        {
            int killed = 0;
            foreach (var p in Process.GetProcessesByName("EasiNote"))
            {
                try
                {
                    if (p.Id == 6716 || p.Id == 18836) continue;
                    p.Kill();
                    killed++;
                }
                catch { }
            }
            if (killed > 0) System.Threading.Thread.Sleep(2500);
            return killed;
        }

        public static Process Launch(string exe)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty
            };
            psi.Environment["DOTNET_STARTUP_HOOKS"] = HookDll;
            psi.Environment["SEEWOHACK_DATA"] = Root;
            psi.Environment["SEEWOHACK_CFG"] = ConfigPath;
            psi.Environment["SEEWOHACK_LOG"] = LogPath;
            return Process.Start(psi);
        }

        public static string TailLog(int lines)
        {
            try
            {
                if (!File.Exists(LogPath)) return "（还没有日志）";
                var all = File.ReadAllLines(LogPath);
                int start = Math.Max(0, all.Length - lines);
                return string.Join(Environment.NewLine, all, start, all.Length - start);
            }
            catch (Exception ex) { return "读取失败: " + ex.Message; }
        }
    }
}
