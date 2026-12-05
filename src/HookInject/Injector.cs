using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using HarmonyLib;
using SeewoHack.Patch;

namespace SeewoHack.Hook
{
    internal static class Injector
    {
        private static readonly HashSet<string> Done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static Harmony _harmony;

        public static void Start()
        {
            if (!IsEasiNote()) return;

            var dir = Path.GetDirectoryName(typeof(Injector).Assembly.Location) ?? AppContext.BaseDirectory;

            Hooks.Log("===== 运行时注入启动 pid=" + Environment.ProcessId + " =====");
            Hooks.Log("配置: " + Paths.Config);
            var cfg = Hooks.Cfg;
            Hooks.Log("参数: pen=" + cfg.PenThickness + " eraser=" + cfg.EraserWidth + "x" + cfg.EraserHeight +
                      " solid=" + cfg.ShapeSolid + "/" + cfg.Solid3D + " ruler=" + cfg.RulerScale);

            var harmonyPath = Path.Combine(dir, "0Harmony.dll");
            if (!File.Exists(harmonyPath))
            {
                Hooks.Log("缺少 0Harmony.dll: " + harmonyPath);
                return;
            }
            AssemblyLoadContext.Default.LoadFromAssemblyPath(harmonyPath);

            _harmony = new Harmony("com.seewohack.runtime");
            Hooks.Log("Harmony 已创建");

            if (Environment.GetEnvironmentVariable("SEEWOHACK_NOPATCH") == "1")
            {
                Hooks.Log("诊断模式 SEEWOHACK_NOPATCH=1：只加载 Harmony，不打任何补丁");
                return;
            }

            AppDomain.CurrentDomain.AssemblyLoad += (s, e) =>
            {
                try { Dispatch(e.LoadedAssembly); }
                catch (Exception ex) { Hooks.Log("AssemblyLoad 钩子异常: " + ex.Message); }
            };

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { Dispatch(asm); } catch { }
            }

            ArmRetry(1500);
            ArmRetry(5000);
            ArmRetry(15000);
        }

        private static bool IsEasiNote()
        {
            try
            {
                return string.Equals(Process.GetCurrentProcess().ProcessName, "EasiNote",
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void ArmRetry(int ms)
        {
            var timer = new Timer(_ =>
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try { Dispatch(asm); } catch { }
                }
            }, null, ms, Timeout.Infinite);
            GC.KeepAlive(timer);
        }

        private static void Dispatch(Assembly asm)
        {
            string name;
            try { name = asm.GetName().Name; } catch { return; }
            if (string.IsNullOrEmpty(name)) return;

            var enable = Environment.GetEnvironmentVariable("SEEWOHACK_GROUPS") ?? "shell,framework,extension,iwb,ui";

            switch (name)
            {
                case "Cvte.Paint.Shell":
                    if (Has(enable, "shell")) Once("shell", () => PatchShell(asm));
                    break;
                case "Cvte.Paint.Framework":
                    if (Has(enable, "framework")) Once("framework", () => PatchFramework(asm));
                    break;
                case "EasiNote.Extension":
                    if (Has(enable, "extension")) Once("extension", () => PatchExtension(asm));
                    break;
                case "EasiNote.Utils":
                    if (Has(enable, "iwb")) Once("iwb", () => PatchHardware(asm));
                    break;
                case "EasiNote.Customs":
                    if (Has(enable, "ui")) Once("ui", () => PatchFeatureEntry(asm));
                    break;
            }
        }

        private static bool Has(string list, string key)
        {
            foreach (var part in list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(part.Trim(), key, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static void Once(string key, Action action)
        {
            lock (Done) { if (Done.Contains(key)) return; }
            try
            {
                action();
                lock (Done) { Done.Add(key); }
                Hooks.Log("补丁组完成: " + key);
            }
            catch (Exception ex)
            {
                Hooks.Log("补丁组失败(将重试) " + key + ": " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- 各组补丁
        /// <summary>
        /// 笔宽：不挂钩 InkBoardSettings.get_InkThickness。
        /// 该 getter 被渲染线程高频调用，Harmony detour 会把执行引擎搞崩（0x80150/80131506）。
        /// 改为"设置实例属性值"——和橡皮同一套思路：在笔模式创建后，把当前 InkBoardSettings 的
        /// InkThickness 改成目标值（属性 setter 会触发 PropertyChanged，渲染链路正常工作）。
        /// </summary>
        private static void PatchShell(Assembly asm)
        {
            var t = asm.GetType("Cvte.Paint.Settings.InkBoardSettings", false);
            if (t == null) { Hooks.Log("未找到 InkBoardSettings"); return; }

            // 只挂钩 set_InkThickness（低频、只在切换笔时调用）来拿实例引用，
            // 绝不挂 get_InkThickness —— 那个被渲染线程高频调用，detour 会把执行引擎搞崩。
            var setter = t.GetProperty("InkThickness",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetSetMethod(true);

            if (setter != null)
            {
                _harmony.Patch(setter,
                    prefix: new HarmonyMethod(typeof(Postfixes).GetMethod(nameof(Postfixes.InkThicknessSet))));
                Hooks.Log("已挂钩 InkBoardSettings.set_InkThickness（仅用于登记实例）");
            }

            // EraserMode.StartErasing 不挂钩 —— 它位于输入链路里，Harmony detour 会崩执行引擎。
            // 橡皮尺寸完全交给后台线程：从视觉树 / 已登记的笔设置实例旁路找到 EraserMode 再改。
            Hooks.StartPenSetter(asm);
            Hooks.StartEraserLoop();
            Hooks.StartUpgradeScan();
            Hooks.Log("笔宽 / 橡皮改用属性与实例设置方式");
        }

        private static void PatchFramework(Assembly asm)
        {
            var t = asm.GetType("Cvte.Paint.Framework.Slide", false);
            if (t == null) { Hooks.Log("未找到 Slide 类型"); return; }

            MethodInfo add = null;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.Name != "Add" || m.GetParameters().Length != 1) continue;
                var pt = m.GetParameters()[0].ParameterType;
                if (pt.Name == "Element") { add = m; break; }
            }
            if (add == null) { Hooks.Log("未找到 Slide.Add(Element)"); return; }

            _harmony.Patch(add,
                postfix: new HarmonyMethod(typeof(Postfixes).GetMethod(nameof(Postfixes.ElementAdded))));
            Hooks.Log("已挂钩 Slide.Add(Element)");
        }

        // ---------------------------------------------------------------- 一体机识别
        /// <summary>
        /// 希沃的判断链：HardwareRecognizer.IsRealSeewoIwb（硬件探测）
        ///   → IsIwb（带缓存）→ DeviceCacheConfiguration.IsIwb（持久化配置）
        ///   → DeviceInfoStartup 用它覆盖硬件判断 → 主窗口决定"直接进黑板"还是"弹登录"。
        ///
        /// 注意：不要挂钩 HardwareRecognizer.IsIwb / IsRealSeewoIwb 的 getter ——
        /// 它们在启动与渲染期间被高频调用，Harmony detour 会导致执行引擎崩溃（80131506）。
        /// 这里改用「配置覆盖」：在低频的 set_InkThickness 钩子里，把
        /// DeviceCacheConfiguration.IsIwb 设为 true（DeviceInfoStartup 会据此 SetIsIwb(true)）。
        /// </summary>
        private static void PatchHardware(Assembly asm)
        {
            // 一体机识别不在这里做。
            // 「直接进入黑板」由 GUI 写入 DeviceInfo.Type = 228756AD-...
            // （希沃 DeviceInfoStartup 命中就直接 SetIsIwb(true)），无需 Hook、不会崩。
            var hr = asm.GetType("Cvte.EasiNote.Utils.HardwareRecognizer", false);
            Hooks.Log(hr == null
                ? "HardwareRecognizer 未找到（不影响，黑板开关走配置）"
                : "HardwareRecognizer 已加载（一体机开关走配置，不挂钩）");
        }

        private static void PatchDeviceCache(Assembly asm)
        {
            var t = asm.GetType("Cvte.EasiNote.Cloud.Tasks.DeviceCacheTask", false);
            if (t == null) { Hooks.Log("未找到 DeviceCacheTask"); return; }
            var m = t.GetMethod("SetDeviceCache",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (m == null) { Hooks.Log("未找到 DeviceCacheTask.SetDeviceCache"); return; }

            _harmony.Patch(m,
                postfix: new HarmonyMethod(typeof(Postfixes).GetMethod(nameof(Postfixes.DeviceCacheSet))));
            Hooks.Log("已挂钩 DeviceCacheTask.SetDeviceCache（覆盖 IsIwb → 直接进黑板）");
        }

        /// <summary>
        /// 去掉「激活专业版，界面更纯净」那个红色运营横幅。
        /// 它来自 OperationActivityService（云端下发的活动图 + 按钮），
        /// 总开关是 OperationsFeatureEntryController.IsOperationActivityAvailable。
        /// 这个 getter 只在初始化时读一次，属于低频属性，可以安全改动返回值。
        /// </summary>
        private static void PatchFeatureEntry(Assembly asm)
        {
            var t = asm.GetType("Cvte.EasiNote.Customs.FeatureControllers.OperationsFeatureEntryController", false);
            if (t == null) { Hooks.Log("未找到 OperationsFeatureEntryController（跳过横幅移除）"); return; }

            var getter = t.GetProperty("IsOperationActivityAvailable",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetGetMethod(true);
            if (getter == null) { Hooks.Log("未找到 IsOperationActivityAvailable"); return; }

            _harmony.Patch(getter,
                postfix: new HarmonyMethod(typeof(Postfixes).GetMethod(nameof(Postfixes.HideOperationActivity))));
            Hooks.Log("已挂钩 IsOperationActivityAvailable → 关闭运营横幅");
        }

        private static void PatchExtension(Assembly asm)
        {
            var types = new[]
            {
                "Cvte.EasiNote.Extensions.Rulers.StraightRuler",
                "Cvte.EasiNote.Extensions.Rulers.RightAngleTriangle",
                "Cvte.EasiNote.Extensions.Rulers.IsoscelesRightAngleTriangle",
                "Cvte.EasiNote.Extensions.Rulers.Protractor",
                "Cvte.EasiNote.Extensions.Compass"
            };
            foreach (var tn in types)
            {
                var t = asm.GetType(tn, false);
                var m = t?.GetMethod("InitializeComponent",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (m == null) { Hooks.Log("未找到 " + tn + ".InitializeComponent"); continue; }
                _harmony.Patch(m,
                    postfix: new HarmonyMethod(typeof(Postfixes).GetMethod(nameof(Postfixes.RulerInited))));
                Hooks.Log("已挂钩 " + t.Name + ".InitializeComponent");
            }
        }
    }

    /// <summary>补丁体：全部转发到已验证过的 Hooks 实现。</summary>
    internal static class Postfixes
    {
        /// <summary>set_InkThickness 的 prefix：只登记实例，不改数据（返回 true 让原 setter 正常执行）。</summary>
        public static bool InkThicknessSet(object __instance)
        {
            try { Hooks.RegisterInkSettings(__instance); }
            catch (Exception ex) { Hooks.Log("RegisterInkSettings 异常: " + ex.Message); }
            return true;
        }

        /// <summary>一体机识别：强制返回 true。</summary>
        public static void ForceTrue(ref bool __result)
        {
            try
            {
                if (Hooks.Cfg.ForceIwb) __result = true;
            }
            catch (Exception ex) { Hooks.Log("ForceTrue 异常: " + ex.Message); }
        }

        /// <summary>EraserMode.StartErasing 的 prefix：登记实例后正常执行。</summary>
        public static bool EraserStarting(object __instance)
        {
            try { Hooks.RegisterEraserMode(__instance); }
            catch (Exception ex) { Hooks.Log("RegisterEraserMode 异常: " + ex.Message); }
            return true;
        }

        /// <summary>DeviceCacheTask.SetDeviceCache 后：把 IsIwb 覆盖成 true。</summary>
        public static void DeviceCacheSet()
        {
            try
            {
                if (Hooks.Cfg.ForceIwb) Hooks.ApplyForceIwb();
            }
            catch (Exception ex) { Hooks.Log("ApplyForceIwb 异常: " + ex.Message); }
        }

        /// <summary>HardwareRecognizer.SetIsIwb 之后：需要时再覆盖回 true。</summary>
        public static void IwbFlagSet()
        {
            try
            {
                if (Hooks.Cfg.ForceIwb) Hooks.ApplyForceIwb();
            }
            catch { }
        }

        /// <summary>运营活动总开关：按配置关掉（去掉"激活专业版"横幅）。</summary>
        public static void HideOperationActivity(ref bool __result)
        {
            try
            {
                if (Hooks.Cfg.HideActivationBanner) __result = false;
            }
            catch { }
        }
        public static void InkThickness(ref double __result)
        {
            try { __result = Hooks.GetInkThickness(); }
            catch (Exception ex) { Hooks.Log("InkThickness 补丁异常: " + ex.Message); }
        }

        public static void ElementAdded(object __instance, object __0)
        {
            try { Hooks.OnElementAdded(__0); }
            catch (Exception ex) { Hooks.Log("OnElementAdded 异常: " + ex.Message); }
        }

        public static void RulerInited(object __instance)
        {
            try { Hooks.OnRulerInit(__instance); }
            catch (Exception ex) { Hooks.Log("OnRulerInit 异常: " + ex.Message); }
        }
    }
}
