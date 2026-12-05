using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using Path = System.IO.Path;
using System.Windows.Threading;

namespace SeewoHack.Patch
{
    /// <summary>
    /// 静态补丁库：由 IL 注入工具写入希沃白板副本的调用点，
    /// 不依赖 Harmony / StartupHook，直接编译进目标程序集调用。
    /// </summary>
    public static class Hooks
    {
        private static readonly string LogPath = Paths.Log;


        private static readonly object Gate = new object();
        private static Settings _cfg;
        private static bool _loggedPen;
        private static bool _loggedEraser;

        public static Settings Cfg
        {
            get
            {
                if (_cfg != null) return _cfg;
                lock (Gate)
                {
                    if (_cfg != null) return _cfg;
                    _cfg = Settings.Load();
                    if (_cfg.SelfTest)
                    {
                        var delay = Math.Max(3000, _cfg.SelfTestDelayMs);
                        System.Threading.Tasks.Task.Delay(delay).ContinueWith(_ =>
                        {
                            try
                            {
                                var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                                var app = appType?.GetProperty("Current")?.GetValue(null) as System.Windows.Application;
                                if (app?.Dispatcher != null)
                                    app.Dispatcher.BeginInvoke(new Action(TrySelfTest));
                                else
                                    Log("[自测] 无 UI 调度器");
                            }
                            catch { }
                        });
                        Log("[自测] 已安排 " + delay + "ms 后创建测试图形");
                    }
                    Log("配置: pen=" + _cfg.PenThickness + " eraser=" + _cfg.EraserWidth + "x" + _cfg.EraserHeight +
                        " shapeSolid=" + _cfg.ShapeSolid + " shapeScale=" + _cfg.ShapeScale +
                        " rulerScale=" + _cfg.RulerScale + " gridScale=" + _cfg.GridScale);
                    return _cfg;
                }
            }
        }

        public static void Log(string message)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + " [" + Environment.ProcessId + "] " + message + Environment.NewLine);
            }
            catch { }
        }

        // ---------------------------------------------------------------- 笔
        public static double GetInkThickness()
        {
            try
            {
                StartEraserLoop();
                double v = Cfg.PenThickness;
                if (!_loggedPen)
                {
                    _loggedPen = true;
                    Log("[笔] InkThickness -> " + v);
                }
                return v;
            }
            catch { return 3.0; }
        }

        // ---------------------------------------------------------------- 笔（属性设置方式）
        private static bool _penLoopStarted;
        private static readonly List<WeakReference> InkSettings = new List<WeakReference>();

        /// <summary>由注入层在 s et_InkThickness 的 prefix 里调用，登记被写入的实例。</summary>
        public static void RegisterInkSettings(object instance)
        {
            if (instance == null) return;
            lock (InkSettings)
            {
                foreach (var wr in InkSettings)
                {
                    if (ReferenceEquals(wr.Target, instance)) return;
                }
                InkSettings.Add(new WeakReference(instance));
            }
            if (Cfg.Diagnose) Log("[笔] 已登记 InkBoardSettings 实例");
        }

        /// <summary>
        /// 笔宽：不挂钩高频的 get_InkThickness（会把执行引擎搞崩）。
        /// 做法是安静地 hook 一次 set_InkThickness 拿到实例引用，
        /// 之后由后台线程反复把该实例的 InkThickness 拉回目标值。
        /// </summary>
        public static void StartPenSetter(Assembly shellAsm)
        {
            if (_penLoopStarted) return;
            _penLoopStarted = true;
            try
            {
                var thread = new System.Threading.Thread(() => PenLoop()) { IsBackground = true, Name = "SeewoHack.Pen" };
                thread.Start();
                Log("[笔] 属性设置线程已启动（等待实例登记）");
            }
            catch (Exception ex) { Log("[笔] 线程启动失败: " + ex.Message); }
        }

        private static void PenLoop()
        {
            bool logged = false;
            while (true)
            {
                try
                {
                    if (ApplyPenThickness() && !logged)
                    {
                        logged = true;
                        Log("[笔] InkThickness 已设置为 " + Cfg.PenThickness);
                    }
                }
                catch { }
                System.Threading.Thread.Sleep(1000);
            }
        }

        private static bool ApplyPenThickness()
        {
            var cfg = Cfg;
            bool touched = false;
            lock (InkSettings)
            {
                for (int i = InkSettings.Count - 1; i >= 0; i--)
                {
                    var obj = InkSettings[i].Target;
                    if (obj == null) { InkSettings.RemoveAt(i); continue; }
                    try
                    {
                        var prop = obj.GetType().GetProperty("InkThickness",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Instance);
                        if (prop == null || !prop.CanWrite) continue;
                        var cur = prop.GetValue(obj);
                        if (cur is double d && Math.Abs(d - cfg.PenThickness) < 0.5) { touched = true; continue; }
                        prop.SetValue(obj, cfg.PenThickness);
                        touched = true;
                        if (cfg.Diagnose) Log("[笔] 已设置实例 InkThickness -> " + cfg.PenThickness);
                    }
                    catch (Exception ex) { Log("[笔] 设置失败: " + ex.Message); }
                }
            }
            if (!touched) touched = ApplyPenFallback();
            return touched;
        }

        /// <summary>兜底：从窗口 DataContext / 视觉树里再找一次实例。</summary>
        private static bool ApplyPenFallback()
        {
            try
            {
                var cfg = Cfg;
                var found = FindInkSettings();
                if (found.Count == 0) return false;
                bool touched = false;
                foreach (var obj in found)
                {
                    RegisterInkSettings(obj);
                    touched = true;
                }
                return touched;
            }
            catch { return false; }
        }

        /// <summary>
        /// 找 InkBoardSettings 实例：
        /// ① 各类 SettingsProvider / 页面的 DataContext（最常见）
        /// ② 视觉树里所有 FrameworkElement 的 DataContext
        /// ③ 视觉树节点本身
        /// </summary>
        private static List<object> FindInkSettings()
        {
            var results = new List<object>();
            try
            {
                var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                var app = appType?.GetProperty("Current")?.GetValue(null);
                if (app == null) return results;
                var windows = appType.GetProperty("Windows")?.GetValue(app) as System.Collections.IEnumerable;
                if (windows == null) return results;

                foreach (var w in windows)
                {
                    if (!(w is DependencyObject root)) continue;
                    CollectOne(root, results);
                    CollectFromVisual(root, results, 0);
                }
            }
            catch { }
            return results;
        }

        private static void CollectOne(object obj, List<object> sink)
        {
            if (obj == null) return;
            try
            {
                var t = obj.GetType();
                if (t.Name == "InkBoardSettings" && !sink.Contains(obj)) sink.Add(obj);
            }
            catch { }
        }

        private static void CollectFromVisual(DependencyObject node, List<object> sink, int depth)
        {
            if (node == null || depth > 40) return;
            try
            {
                if (node is FrameworkElement fe)
                {
                    var dc = fe.DataContext;
                    CollectOne(dc, sink);
                    if (dc != null)
                    {
                        foreach (var p in dc.GetType().GetProperties())
                        {
                            if (p.GetIndexParameters().Length > 0) continue;
                            if (p.Name != "InkBoardSettings" && p.Name != "BoardSettings" &&
                                p.Name != "Settings" && p.Name != "CurrentSettings") continue;
                            try { CollectOne(p.GetValue(dc), sink); } catch { }
                        }
                    }
                    if (fe is System.Windows.Window win)
                    {
                        CollectOne(win.DataContext, sink);
                    }
                }
                CollectOne(node, sink);

                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++) CollectFromVisual(VisualTreeHelper.GetChild(node, i), sink, depth + 1);
            }
            catch { }
        }

        // ---------------------------------------------------------------- 橡皮
        // 已验证可行的做法（参考 EraserHook）：不去改 GetEraserSize() 的 IL，
        // 只把静态属性 EraserSettings.DefaultEraserSize 反复设成一个很大的 Size。
        // 这样橡皮的内部尺寸计算（DPI / ContentScale）保持原逻辑，橡皮仍能正常唤出。
        private static bool _eraserLoopStarted;

        public static void StartEraserLoop()
        {
            if (_eraserLoopStarted) return;
            _eraserLoopStarted = true;
            try
            {
                var thread = new System.Threading.Thread(EraserLoop)
                {
                    IsBackground = true,
                    Name = "SeewoHack.Eraser"
                };
                thread.Start();
                Log("[橡皮] 后台设置线程已启动");
            }
            catch (Exception ex) { Log("[橡皮] 线程启动失败: " + ex.Message); }
        }

        private static void EraserLoop()
        {
            bool loggedStatic = false, loggedMode = false;
            int tick = 0;
            while (true)
            {
                try
                {
                    var cfg = Cfg;
                    if (cfg.EraserEnabled)
                    {
                        var target = EraserTarget();

                        if (!loggedStatic && ApplyEraserDefaultSize(target))
                        {
                            loggedStatic = true;
                            Log("[橡皮] DefaultEraserSize -> " + target.Width + "x" + target.Height);
                        }

                        // 每秒都尝试：没切到橡皮时 CurrentMode 不是 EraserMode，这里是空操作
                        int n = ApplyEraserToModes(target);
                        if (!loggedMode && n > 0)
                        {
                            loggedMode = true;
                            Log("[橡皮] 已写入 EraserMode 内部尺寸 " + target.Width + "x" + target.Height);
                        }

                        // 前 10 秒加密到 200ms，覆盖"启动后立刻按橡皮"的场景
                        System.Threading.Thread.Sleep(tick++ < 50 ? 200 : 1000);
                        continue;
                    }
                }
                catch { }
                System.Threading.Thread.Sleep(1000);
            }
        }

        /// <summary>目标橡皮尺寸（DIP）。铺满模式取屏幕尺寸。</summary>
        private static Size EraserTarget()
        {
            var cfg = Cfg;
            if (cfg.EraserFullScreen)
            {
                double sw = SystemParameters.PrimaryScreenWidth;
                double sh = SystemParameters.PrimaryScreenHeight;
                if (sw < 100) sw = 1920;
                if (sh < 100) sh = 1080;
                return new Size(sw, sh);
            }
            double w = Math.Max(8, cfg.EraserWidth);
            double h = Math.Max(8, cfg.EraserHeight);
            return new Size(w, h);
        }

        /// <summary>
        /// 关键：直接改 EraserMode 内部缓存的尺寸字段。
        /// EraserSettings.GetEraserSize() 算出来的值会被 /ContentScaleX 缩小，
        /// 所以只改静态属性根本撑不大橡皮。这里跳过那层计算。
        /// </summary>
        private static int ApplyEraserToModes(Size size)
        {
            int count = 0;

            // ① 已登记的实例
            foreach (var obj in EraserRecorder.ToArray())
            {
                if (obj == null) continue;
                try { if (SetEraserModeSize(obj, size)) count++; }
                catch { }
            }

            // ② 从板面当前模式拿
            try
            {
                var mode = FindCurrentEraserMode();
                if (mode != null && SetEraserModeSize(mode, size))
                {
                    count++;
                    lock (EraserRecorder) { if (!EraserRecorder.Contains(mode)) EraserRecorder.Add(mode); }
                }
            }
            catch { }

            return count;
        }

        /// <summary>
        /// 找当前橡皮模式：① Board.CurrentMode ② 已登记实例。
        /// 只要用户按下过一次橡皮，EraserMode 就会成为 CurrentMode，这里立刻能抓到。
        /// </summary>
        private static object FindCurrentEraserMode()
        {
            var board = FindBoardViaVisual();
            if (board == null) return null;

            var mgrType = board.GetType().Assembly.GetType("Cvte.Paint.Framework.BoardServiceManager");
            var get = mgrType?.GetMethod("GetBoardService",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (get == null) return null;

            var svc = get.Invoke(null, new[] { board });
            var cur = svc?.GetType().GetProperty("CurrentMode")?.GetValue(svc);
            return cur != null && cur.GetType().Name.Contains("Eraser") ? cur : null;
        }

        private static object FindBoardViaVisual()
        {
            try
            {
                var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                var app = appType?.GetProperty("Current")?.GetValue(null);
                var windows = appType?.GetProperty("Windows")?.GetValue(app) as System.Collections.IEnumerable;
                if (windows == null) return null;
                foreach (var w in windows)
                {
                    if (w is DependencyObject root)
                    {
                        var b = FindByName(root, "Board", 0);
                        if (b != null) return b;
                    }
                }
            }
            catch { }
            return null;
        }

        private static object FindByName(DependencyObject node, string typeName, int depth)
        {
            if (node == null || depth > 30) return null;
            try
            {
                if (node.GetType().Name == typeName) return node;
                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++)
                {
                    var r = FindByName(VisualTreeHelper.GetChild(node, i), typeName, depth + 1);
                    if (r != null) return r;
                }
            }
            catch { }
            return null;
        }

        private static bool SetEraserModeSize(object eraserMode, Size size)
        {
            var t = eraserMode.GetType();
            bool any = false;

            for (var cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                foreach (var f in cur.GetFields(System.Reflection.BindingFlags.Instance |
                                                System.Reflection.BindingFlags.NonPublic |
                                                System.Reflection.BindingFlags.Public))
                {
                    if (f.FieldType != typeof(Size)) continue;
                    try
                    {
                        var v = (Size)f.GetValue(eraserMode);
                        if (Math.Abs(v.Width - size.Width) < 0.5 && Math.Abs(v.Height - size.Height) < 0.5) { any = true; continue; }
                        f.SetValue(eraserMode, size);
                        any = true;
                    }
                    catch { }
                }
            }
            return any;
        }

        /// <summary>登记 EraserMode 实例（由注入层在 StartErasing 的 prefix 里调用）。</summary>
        private static readonly List<object> EraserRecorder = new List<object>();

        public static void RegisterEraserMode(object mode)
        {
            if (mode == null) return;
            lock (EraserRecorder)
            {
                if (EraserRecorder.Contains(mode)) return;
                EraserRecorder.Add(mode);
            }
            if (Cfg.Diagnose) Log("[橡皮] 已登记 EraserMode 实例");
            ApplyEraserToModes(EraserTarget());
        }

        // ---------------------------------------------------------------- 强制一体机


        /// <summary>
        /// 把 DeviceCacheConfiguration.IsIwb 设成 true。
        /// DeviceInfoStartup 读到它就会 HardwareRecognizer.SetIsIwb(true)，
        /// 于是启动流程认为"本机是希沃一体机"，直接进黑板而不弹登录。
        /// 走的是配置对象（低频、无 Harmony 介入），不会碰执行引擎。
        /// </summary>
        public static void ApplyForceIwb()
        {
            try
            {
                var en = Type.GetType("Cvte.EasiNote.EN, EasiNote");
                if (en == null) { Log("[一体机] 找不到 EN 类型"); return; }
                var appConfigs = en.GetProperty("AppConfigs",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static)?.GetValue(null);
                if (appConfigs == null) { Log("[一体机] 找不到 EN.AppConfigs"); return; }

                var cfgType = Type.GetType("Cvte.EasiNote.Cloud.Tasks.DeviceCacheConfiguration, EasiNote");
                if (cfgType == null) { Log("[一体机] 找不到 DeviceCacheConfiguration"); return; }

                var of = appConfigs.GetType().GetMethods()
                    .FirstOrDefault(m => m.Name == "Of" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
                if (of == null) { Log("[一体机] AppConfigs 没有 Of<T>()"); return; }

                var cfg = of.MakeGenericMethod(cfgType).Invoke(appConfigs, null);
                var prop = cfgType.GetProperty("IsIwb",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance);
                if (cfg == null || prop == null || !prop.CanWrite) { Log("[一体机] IsIwb 不可写"); return; }

                prop.SetValue(cfg, (bool?)true);
                Log("[一体机] DeviceCacheConfiguration.IsIwb = true（启动直接进黑板）");
            }
            catch (Exception ex) { Log("[一体机] 设置失败: " + ex.Message); }
        }

        private static bool ApplyEraserDefaultSize(Size size)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!string.Equals(asm.GetName().Name, "Cvte.Paint.Shell", StringComparison.OrdinalIgnoreCase))
                    continue;

                var t = asm.GetType("Cvte.Paint.Settings.EraserSettings", false);
                var p = t?.GetProperty("DefaultEraserSize",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (p == null || !p.CanWrite) continue;

                var current = p.GetValue(null);
                if (current is Size cur && Math.Abs(cur.Width - size.Width) < 0.5 && Math.Abs(cur.Height - size.Height) < 0.5)
                    return false;   // 已经是目标值
                p.SetValue(null, size);
                return true;
            }
            return false;
        }

        // 兼容旧调用点（现在不再用于 IL 替换）
        public static Size GetEraserSize()
        {
            var c = Cfg;
            return new Size(c.EraserWidth, c.EraserHeight);
        }

        // ---------------------------------------------------------------- 隐藏付费引导 UI
        /// <summary>
        /// 扫描所有窗口的视觉树，把文本命中关键字的控件隐藏掉。
        /// 用于去掉「帮助 → 升级专业版」这类付费引导入口（纯展示层，不动授权判断）。
        /// 低频执行：启动后延迟若干次 + 用户展开菜单时补扫。
        /// </summary>
        public static void HideUpgradeEntryPoints()
        {
            var cfg = Cfg;
            if (!cfg.HideUpgradeEntry) return;
            // WPF 线程亲和性：必须回到 UI 线程
            UiThread.Run(HideUpgradeEntryOnUi, "HideUpgradeEntry");
        }

        private static void HideUpgradeEntryOnUi()
        {
            try
            {
                var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                var app = appType?.GetProperty("Current")?.GetValue(null);
                var windows = appType?.GetProperty("Windows")?.GetValue(app) as System.Collections.IEnumerable;
                if (windows == null) return;

                foreach (var w in windows)
                {
                    if (w is DependencyObject root) HideInTree(root, 0);
                }
            }
            catch { }
        }

        private static readonly string[] UpgradeKeywords =
        {
            "升级专业版", "激活专业版", "开通专业版", "购买专业版", "升级会员",
            "立即激活", "立即升级", "开通会员", "升级VIP"
        };

        private static void HideInTree(DependencyObject node, int depth)
        {
            if (node == null || depth > 40) return;
            try
            {
                if (node is FrameworkElement fe && fe.Visibility == Visibility.Visible)
                {
                    string text = GetOwnText(fe);
                    if (text != null && IsUpgradeText(text))
                    {
                        // 菜单项整体隐藏（向上找到可折叠的容器）
                        var target = FindCollapsibleAncestor(fe) ?? fe;
                        target.Visibility = Visibility.Collapsed;
                        if (Cfg.Diagnose) Log("[付费引导] 已隐藏: " + text.Trim());
                    }
                }

                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++) HideInTree(VisualTreeHelper.GetChild(node, i), depth + 1);
            }
            catch { }
        }

        /// <summary>只取控件自身的文本（不递归），避免把整个菜单判成命中。</summary>
        private static string GetOwnText(FrameworkElement fe)
        {
            try
            {
                if (fe is System.Windows.Controls.TextBlock tb) return tb.Text;
                if (fe is System.Windows.Controls.HeaderedContentControl hc) return hc.Header as string;
                if (fe is System.Windows.Controls.ContentControl cc) return cc.Content as string;
                return null;
            }
            catch { return null; }
        }

        private static bool IsUpgradeText(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 24) return false;
            foreach (var k in UpgradeKeywords)
                if (text.Contains(k)) return true;
            return false;
        }

        /// <summary>
        /// 去掉顶部「激活专业版，界面更纯净 [立即激活]」横幅。
        ///
        /// 实测定位（UIA 探测）：它是 EditAuthActivateEntranceView 里的
        /// EditAuthActivateGrid，内部两个具名 TextBlock：
        ///   AutomationId=InfoText     "激活专业版，界面更纯净"
        ///   AutomationId=ActiveButton "立即激活"
        /// 该 View 的逻辑：未激活（AuthState != Activated）就 Visible。
        ///
        /// 这里按 AutomationId 精确定位到那个 Grid 并设为 Collapsed，
        /// 只隐藏展示，不动任何授权判断。
        /// </summary>
        public static void HideActivationBannerUi()
        {
            if (!Cfg.HideActivationBanner) return;
            // WPF 对象有线程亲和性：必须回到 UI 线程遍历
            UiThread.Run(HideActivationBannerOnUi, "HideActivationBanner");
        }

        private static void HideActivationBannerOnUi()
        {
            try
            {
                var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                var app = appType?.GetProperty("Current")?.GetValue(null);
                var windows = appType?.GetProperty("Windows")?.GetValue(app) as System.Collections.IEnumerable;
                if (windows == null) return;

                foreach (var w in windows)
                {
                    if (!(w is DependencyObject root)) continue;
                    HideActivationInTree(root, 0);
                }
            }
            catch { }
        }

        private static bool _activationBannerLogged;
        private static bool _upgradeEntryLogged;

        private static void HideActivationInTree(DependencyObject node, int depth)
        {
            if (node == null || depth > 60) return;
            try
            {
                if (node is FrameworkElement fe)
                {
                    string typeName = fe.GetType().Name;
                    string aid = null, xname = null;
                    try { aid = System.Windows.Automation.AutomationProperties.GetAutomationId(fe); } catch { }
                    try { xname = fe.Name; } catch { }

                    // ★ 实测结论（banner-probe.log 已确认）：
                    //   "激活专业版，界面更纯净" 的祖先链：
                    //   TextBlock(132x16) → Grid(400x30) → Border(400x30)
                    //   → AuthTip(400x30) → Grid(1280x800) → AuthMask(1280x800) → DisplayWindow
                    //   横幅是 AuthTip（400x30 小条），AuthMask 是全屏遮罩绝对不能动。
                    bool isTip = typeName == "AuthTip";
                    bool isInner = aid == "InfoText" || xname == "InfoText"
                                   || aid == "ActiveButton" || xname == "ActiveButton";

                    if (isTip || isInner)
                    {
                        var target = isTip ? fe : (FindAncestorByTypeName(fe, "AuthTip") ?? fe);
                        if (target.Visibility != Visibility.Collapsed)
                        {
                            target.Visibility = Visibility.Collapsed;
                            if (!_activationBannerLogged)
                            {
                                _activationBannerLogged = true;
                                Log("[激活横幅] 已隐藏 " + target.GetType().Name +
                                    "（" + Math.Round(target.ActualWidth) + "x" + Math.Round(target.ActualHeight) + "）");
                            }
                        }
                    }
                }

                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++) HideActivationInTree(VisualTreeHelper.GetChild(node, i), depth + 1);
            }
            catch { }
        }

        private static FrameworkElement FindAncestorByTypeName(FrameworkElement fe, string typeName)
        {
            try
            {
                DependencyObject cur = fe;
                for (int i = 0; i < 24 && cur != null; i++)
                {
                    if (cur.GetType().Name == typeName) return cur as FrameworkElement;
                    cur = VisualTreeHelper.GetParent(cur);
                }
            }
            catch { }
            return null;
        }

        private static FrameworkElement FindAncestorByName(FrameworkElement fe, string fieldName)
        {
            try
            {
                DependencyObject cur = fe;
                for (int i = 0; i < 24 && cur != null; i++)
                {
                    var t = cur.GetType();
                    for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                    {
                        var f = c.GetField(fieldName,
                            System.Reflection.BindingFlags.Instance |
                            System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Public);
                        if (f != null && ReferenceEquals(f.GetValue(cur), cur) is bool same && same)
                            return cur as FrameworkElement;
                    }
                    cur = VisualTreeHelper.GetParent(cur);
                }
            }
            catch { }
            return null;
        }

        private static DependencyObject FindAncestorGrid(FrameworkElement fe)
        {
            try
            {
                DependencyObject cur = fe;
                for (int i = 0; i < 12 && cur != null; i++)
                {
                    if (cur is System.Windows.Controls.Grid) return cur;
                    cur = VisualTreeHelper.GetParent(cur);
                }
            }
            catch { }
            return null;
        }

        /// <summary>向上找 MenuItem / Button 这类可以整体折叠的容器。</summary>
        private static FrameworkElement FindCollapsibleAncestor(FrameworkElement fe)        {
            try
            {
                DependencyObject cur = fe;
                for (int i = 0; i < 4 && cur != null; i++)
                {
                    if (cur is System.Windows.Controls.MenuItem ||
                        cur is System.Windows.Controls.Button ||
                        cur is System.Windows.Controls.ListBoxItem)
                        return cur as FrameworkElement;
                    cur = VisualTreeHelper.GetParent(cur);
                }
            }
            catch { }
            return null;
        }

        private static bool _upgradeScanStarted;

        public static void StartUpgradeScan()
        {
            if (_upgradeScanStarted) return;
            _upgradeScanStarted = true;
            try
            {
                var t = new System.Threading.Thread(() =>
                {
                    // 启动后多次补扫（界面懒加载），之后转为低频巡检
                    int[] delays = { 2000, 4000, 7000, 12000, 20000, 40000 };
                    foreach (var d in delays)
                    {
                        System.Threading.Thread.Sleep(d);
                        try { BannerProbe.Probe(); } catch { }
                        try { HideActivationBannerUi(); } catch { }
                        try { HideUpgradeEntryPoints(); } catch { }
                    }
                    while (true)
                    {
                        System.Threading.Thread.Sleep(8000);
                        try { HideActivationBannerUi(); } catch { }
                        try { HideUpgradeEntryPoints(); } catch { }
                    }
                })
                { IsBackground = true, Name = "SeewoHack.HideUi" };
                t.Start();
                Log("[UI 清理] 线程已启动（激活横幅 + 付费引导）");
                Log("[UI 清理] 探针已挂上 v2");
            }
            catch (Exception ex) { Log("[付费引导] 线程启动失败: " + ex.Message); }
        }

        // ---------------------------------------------------------------- 元素（尺寸 + 实心）
        public static void OnElementAdded(object element)
        {
            try
            {
                if (element == null) return;

                // ★ 这是 UI 线程回调：顺手把 Dispatcher 缓存下来，供后台线程派发 UI 操作
                if (element is DispatcherObject dobj) UiThread.Capture(dobj);
                string typeName = element.GetType().Name;

                if (Cfg.Discover)
                    Log("[发现] " + element.GetType().FullName);

                if (element is FrameworkElement fe && fe.Dispatcher != null)
                {
                    fe.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { ApplyElementPolicy(element, typeName); }
                        catch (Exception ex) { Log("元素策略异常 " + typeName + ": " + ex.Message); }
                    }), DispatcherPriority.Loaded);
                }
                else
                {
                    ApplyElementPolicy(element, typeName);
                }
            }
            catch (Exception ex)
            {
                Log("OnElementAdded 异常: " + ex.Message);
            }
        }

        private static void ApplyElementPolicy(object element, string typeName)
        {
            var cfg = Cfg;
            var fe = element as FrameworkElement;
            if (fe == null) return;

            if (typeName == "ShapeElement")
            {
                if (cfg.Diagnose) DumpVisuals(fe, 0, "[图形树]");
                if (cfg.ShapeSolid)
                {
                    var brush = BuildBrush(fe);
                    if (brush != null)
                    {
                        int changed = FillVisuals(fe, brush);
                        Log("[实心] ShapeElement 填充节点数=" + changed);
                    }
                }
                if (cfg.ShapeScale > 0) SetFullScreen(fe, cfg.ShapeScale);
                return;
            }

            if (IsGeometry3D(element.GetType()))
            {
                try
                {
                    var p = element.GetType().GetProperty("Geometry3DSize");
                    if (p != null && p.CanWrite)
                    {
                        var target = new Size3D(cfg.Geometry3DSize, cfg.Geometry3DSize, cfg.Geometry3DSize);
                        var cur = p.GetValue(element);
                        bool same = cur is Size3D s && Math.Abs(s.X - cfg.Geometry3DSize) < 0.001;
                        if (!same) p.SetValue(element, target);
                    }
                }
                catch { }
                if (cfg.Geometry3DScale > 0) SetFullScreen(fe, cfg.Geometry3DScale);

                if (cfg.Diagnose) Dump3D(fe, 0);
                if (cfg.Solid3D)
                {
                    var brush = BuildBrush(fe) ?? Brushes.White;
                    int n3d = FillModelTree(fe, brush);
                    Log("[实心] 3D " + typeName + " 填充面数=" + n3d);
                    Solids.Add(new WeakReference(element));
                    EnsureMaintenance();
                    TryRemoveShadow(element);
                }
                return;
            }

            // 拼音卡片
            if (typeName.Contains("Pinyin") && cfg.PinyinScale > 0)
            {
                SetFullScreen(fe, cfg.PinyinScale);
                Log("[拼音] " + typeName + " 已放大 scale=" + cfg.PinyinScale);
                return;
            }

            // 四线三格（英语本 / 拼音本）
            if ((typeName == "RuledPaper" || typeName.Contains("RuledPaper")) && cfg.RuledPaperScale > 0)
            {
                SetFullScreen(fe, cfg.RuledPaperScale);
                Log("[四线三格] " + typeName + " 已放大 scale=" + cfg.RuledPaperScale);
                return;
            }

            // 汉字卡片 / 田字格 / 米字格 / 书法格
            if ((typeName == "CalligraphyGridElement" || typeName.Contains("Hanzi") || typeName.Contains("Grid")) && cfg.GridScale > 0)
            {
                SetFullScreen(fe, cfg.GridScale);
                Log("[汉字格] " + typeName + " 已铺满 scale=" + cfg.GridScale);
                return;
            }
        }

        private static bool IsGeometry3D(Type t)
        {
            for (var cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
                if (cur.Name == "Geometry3DElement") return true;
            return false;
        }

        // ---------------------------------------------------------------- 秒级维护
        // 希沃会在构造函数末尾 / 模型重建时把我们设的东西覆盖掉，
        // 所以对「尺规缩放」和「3D 实心」做每秒一次的强制修正。
        private static readonly List<WeakReference> Rulers = new List<WeakReference>();
        private static readonly List<WeakReference> Solids = new List<WeakReference>();
        private static bool _maintenanceStarted;

        private static void EnsureMaintenance()
        {
            if (_maintenanceStarted) return;
            var app = System.Windows.Application.Current;
            if (app == null || app.Dispatcher == null) return;
            _maintenanceStarted = true;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var timer = new System.Windows.Threading.DispatcherTimer(
                        System.Windows.Threading.DispatcherPriority.Background)
                    {
                        Interval = TimeSpan.FromSeconds(3)
                    };
                    timer.Tick += (s, e) =>
                    {
                        // 只维护 3D 材质：模型重建时会被重置为 null，需要补回来。
                        // 尺规不再做秒级拉回——那会顶掉用户的拖动。
                        try { ReinforceSolids(); } catch { }
                    };
                    timer.Start();
                    Log("[维护] 秒级修正定时器已启动");
                }
                catch (Exception ex) { Log("[维护] 启动失败: " + ex.Message); }
            }));
        }

        private static void ReinforceRulers()
        {
            for (int i = Rulers.Count - 1; i >= 0; i--)
            {
                var target = Rulers[i].Target;
                if (target == null) { Rulers.RemoveAt(i); continue; }
                try
                {
                    var fe = target as FrameworkElement;
                    if (fe == null || !fe.IsLoaded) continue;
                    ApplyRulerScale(target);
                }
                catch { }
            }
        }

        private static void ReinforceSolids()
        {
            for (int i = Solids.Count - 1; i >= 0; i--)
            {
                var target = Solids[i].Target;
                if (target == null) { Solids.RemoveAt(i); continue; }
                try
                {
                    var fe = target as FrameworkElement;
                    if (fe == null) continue;
                    var brush = BuildBrush(fe) ?? Brushes.White;
                    FillModelTree(fe, brush);
                }
                catch { }
            }
        }

        // ---------------------------------------------------------------- 尺规
        private static void RaiseStretchLimits(object ruler)
        {
            var t = ruler.GetType();
            foreach (var name in new[] { "StretchMaxWidth", "StretchMaxHeight" })
            {
                var p = t.GetProperty(name);
                if (p == null || !p.CanWrite) continue;
                try
                {
                    var cur = p.GetValue(ruler);
                    double c = cur is double d ? d : 0;
                    double target = Math.Min(Math.Max(c, 2000) * 4, 20000);
                    if (Math.Abs(target - c) > 1) p.SetValue(ruler, target);
                }
                catch { }
            }
        }

        public static void OnRulerInit(object ruler)
        {
            try
            {
                if (ruler == null) return;

                // ★ UI 线程回调：缓存 Dispatcher
                if (ruler is DispatcherObject rdobj) UiThread.Capture(rdobj);
                string name = ruler.GetType().Name;
                if (Cfg.ScaleForRuler(ruler.GetType().Name) <= 1.0) return;

                // 构造阶段 ActualWidth 还是 0，缩放要等布局完成后再做
                if (ruler is FrameworkElement feR)
                {
                    if (feR.IsLoaded)
                    {
                        feR.Dispatcher.BeginInvoke(new Action(() => ApplyRulerScale(ruler)),
                            System.Windows.Threading.DispatcherPriority.Background);
                    }
                    else
                    {
                        feR.Loaded += (s3, e3) =>
                            feR.Dispatcher.BeginInvoke(new Action(() => ApplyRulerScale(ruler)),
                                System.Windows.Threading.DispatcherPriority.Background);
                    }
                }
                EnsureMaintenance();

                Log("[尺规] " + name + " scale=" + Cfg.ScaleForRuler(name));
            }
            catch (Exception ex)
            {
                Log("OnRulerInit 异常: " + ex.Message);
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> RulerApplied
            = new System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object>();

        /// <summary>
        /// 采用希沃自己「放大按钮」的实现方式：MatrixTransform 缩放 + 偏移量除以缩放比。
        /// 每个控件只应用一次（ConditionalWeakTable 去重），避免布局/重绘循环导致 UI 卡死。
        /// </summary>
        private static void ApplyRulerScale(object ruler)
        {
            var fe = ruler as FrameworkElement;
            if (fe == null) return;

            string typeName = fe.GetType().Name;
            double scale = Cfg.ScaleForRuler(typeName);
            if (scale <= 1.0) return;

            if (Cfg.Diagnose) DumpRulerFields(ruler);

            if (RulerApplied.TryGetValue(fe, out _)) return;
            RulerApplied.Add(fe, null);

            // 只改缩放分量，不动平移量：平移由希沃自己的定位逻辑维护。
            var target = FindScaleTarget(ruler, fe);
            if (target == null)
            {
                Log("[尺规] " + fe.GetType().Name + " 没找到可缩放元素");
                return;
            }

            Matrix m = target.RenderTransform is MatrixTransform mt ? mt.Matrix : Matrix.Identity;
            m.M11 = scale;
            m.M22 = scale;

            // 可选：按内容的实际边界自动缩到"屏内 90%"，避免圆规这种瘦长图形放大后跑出屏幕
            if (Cfg.RulerFit)
            {
                try
                {
                    var bounds = VisualTreeHelper.GetDescendantBounds(target);
                    if (bounds.Width > 5 && bounds.Height > 5)
                    {
                        double fit = Math.Min(
                            SystemParameters.PrimaryScreenWidth * 0.9 / bounds.Width,
                            SystemParameters.PrimaryScreenHeight * 0.9 / bounds.Height);
                        if (fit > 1.0) scale = Math.Min(scale, fit);
                        Log("[尺规] " + typeName + " 自适应倍率 " + Math.Round(scale, 2) +
                            "（内容 " + Math.Round(bounds.Width) + "x" + Math.Round(bounds.Height) + "）");
                    }
                }
                catch { }
            }

            m.M11 = scale;
            m.M22 = scale;

            // 圆规的 RootCanvas 自带旋转（脚部角度），不能直接覆盖 RenderTransform
            var old = target.RenderTransform;
            if (old == null || old is MatrixTransform)
            {
                target.RenderTransform = new MatrixTransform(m);
            }
            else
            {
                var group = new TransformGroup();
                group.Children.Add(new MatrixTransform(m));
                group.Children.Add(old);
                target.RenderTransform = group;
            }

            Log("[尺规] " + fe.GetType().Name + " 缩放 " + scale + " 倍 @" + target.GetType().Name +
                " 控件W/H=" + Math.Round(fe.ActualWidth) + "/" + Math.Round(fe.ActualHeight) +
                " 目标W/H=" + Math.Round(target.ActualWidth) + "/" + Math.Round(target.ActualHeight) +
                " offset=" + Math.Round(m.OffsetX) + "," + Math.Round(m.OffsetY));
        }

        /// <summary>诊断：列出尺规控件内部所有 FrameworkElement 字段的尺寸。</summary>
        private static void DumpRulerFields(object ruler)
        {
            try
            {
                var t = ruler.GetType();
                Log("[尺规字段] " + t.Name);
                for (var cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
                {
                    foreach (var f in cur.GetFields(System.Reflection.BindingFlags.Instance |
                                                    System.Reflection.BindingFlags.NonPublic |
                                                    System.Reflection.BindingFlags.Public))
                    {
                        if (!typeof(FrameworkElement).IsAssignableFrom(f.FieldType)) continue;
                        var v = f.GetValue(ruler) as FrameworkElement;
                        if (v == null) continue;
                        Log("[尺规字段]   " + f.Name + " : " + f.FieldType.Name +
                            "  " + Math.Round(v.ActualWidth) + "x" + Math.Round(v.ActualHeight));
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 按名字优先级选缩放目标：直尺是 RootBorder，三角尺/量角器是 RootGrid，
        /// 圆规是 RootCanvas（Canvas 的 ActualWidth 常为 0，所以不能靠尺寸判断）。
        /// </summary>
        private static FrameworkElement FindScaleTarget(object ruler, FrameworkElement r)
        {
            var t = ruler.GetType();
            foreach (var name in new[] { "RootBorder", "RootCanvas", "RootGrid" })
            {
                var f = t.GetField(name,
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Public);
                if (f != null && f.GetValue(ruler) is FrameworkElement fe) return fe;
            }
            return r;
        }

        private static System.Windows.Controls.Border FindBorder(Type t, object ruler)
        {
            foreach (var name in new[] { "RootBorder", "Border" })
            {
                var f = t.GetField(name, System.Reflection.BindingFlags.Instance |
                                          System.Reflection.BindingFlags.NonPublic |
                                          System.Reflection.BindingFlags.Public);
                if (f != null && f.GetValue(ruler) is System.Windows.Controls.Border b) return b;
            }
            for (var cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                foreach (var f in cur.GetFields(System.Reflection.BindingFlags.Instance |
                                                System.Reflection.BindingFlags.NonPublic))
                {
                    if (typeof(System.Windows.Controls.Border).IsAssignableFrom(f.FieldType))
                    {
                        if (f.GetValue(ruler) is System.Windows.Controls.Border b) return b;
                    }
                }
            }
            return null;
        }

        // ---------------------------------------------------------------- 通用
        private static void SetFullScreen(FrameworkElement fe, double scale)
        {
            if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0) return;
            var board = BoardSize(fe);
            double w = Math.Min(board.Width * scale, 20000);
            double h = Math.Min(board.Height * scale, 20000);
            if (w < 1 || h < 1) return;

            double curW = fe.Width > 1 && !double.IsNaN(fe.Width) ? fe.Width : fe.ActualWidth;
            double curH = fe.Height > 1 && !double.IsNaN(fe.Height) ? fe.Height : fe.ActualHeight;
            if (curW > 1 && curH > 1)
            {
                double ratio = curW / curH;
                if (ratio >= 1) h = Math.Min(w / ratio, h);
                else w = Math.Min(h * ratio, w);
            }

            fe.Width = w;
            fe.Height = h;

            try
            {
                var loc = fe.GetType().GetProperty("Location");
                if (loc != null && loc.CanWrite)
                {
                    loc.SetValue(fe, new Point(Math.Max(0, (board.Width - w) / 2), Math.Max(0, (board.Height - h) / 2)));
                }
            }
            catch { }

            Log("[尺寸] " + fe.GetType().Name + " -> " + Math.Round(w) + "x" + Math.Round(h));
        }

        private static Size BoardSize(FrameworkElement fe)
        {
            var cur = fe?.Parent as FrameworkElement;
            while (cur != null)
            {
                if (cur.ActualWidth > 1 && cur.ActualHeight > 1) return new Size(cur.ActualWidth, cur.ActualHeight);
                cur = cur.Parent as FrameworkElement;
            }
            double w = SystemParameters.PrimaryScreenWidth;
            double h = SystemParameters.PrimaryScreenHeight;
            if (w < 1) w = 1920;
            if (h < 1) h = 1080;
            return new Size(w, h);
        }

        private static readonly Dictionary<uint, SolidColorBrush> ColorBrushCache = new Dictionary<uint, SolidColorBrush>();

        private static Brush BuildBrush(FrameworkElement fe)
        {
            try
            {
                Color color = FindColor(fe);
                if (color.A == 0) color = Colors.White;
                color.A = 255;                       // 关键：3D 描边色常带 A=0，直接拿来填充会看不见
                uint key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
                if (ColorBrushCache.TryGetValue(key, out var cached)) return cached;
                var b = new SolidColorBrush(color) { Opacity = 1.0 };
                b.Freeze();
                ColorBrushCache[key] = b;
                return b;
            }
            catch { return null; }
        }

        /// <summary>在视觉树里找第一个可用的描边/填充颜色（跳过全透明的）。</summary>
        private static Color FindColor(DependencyObject root)
        {
            try
            {
                if (root is Shape sh)
                {
                    var c1 = BrushColor(sh.Stroke);
                    if (c1.A != 0) return c1;
                    var c2 = BrushColor(sh.Fill);
                    if (c2.A != 0) return c2;
                }
                else if (root is FrameworkElement e)
                {
                    foreach (var name in new[] { "Stroke", "Fill" })
                    {
                        var p = e.GetType().GetProperty(name);
                        if (p == null || !p.CanRead) continue;
                        var c = BrushColor(p.GetValue(e) as Brush);
                        if (c.A != 0) return c;
                    }
                }
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++)
                {
                    var c = FindColor(VisualTreeHelper.GetChild(root, i));
                    if (c.A != 0) return c;
                }
            }
            catch { }
            return Color.FromArgb(0, 0, 0, 0);
        }

        private static Color BrushColor(Brush brush)
        {
            if (brush is SolidColorBrush s) return s.Color;
            return Color.FromArgb(0, 0, 0, 0);
        }

        private static int FillModelTree(DependencyObject root, Brush brush)
        {
            try
            {
                int total = 0;
                if (root is System.Windows.Controls.Viewport3D)
                {
                    foreach (var child in ((System.Windows.Controls.Viewport3D)root).Children)
                    {
                        if (child is ModelVisual3D mv0) total += FillModelVisual(mv0, brush);
                    }
                }
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++) total += FillModelTree(VisualTreeHelper.GetChild(root, i), brush);
                return total;
            }
            catch { return 0; }
        }

        private static int FillModelVisual(ModelVisual3D mv, Brush brush)
        {
            int c = 0;
            try
            {
                if (mv == null) return 0;
                if (mv.Content != null) c += FillModel3D(mv.Content, brush);
                foreach (var child in mv.Children)
                {
                    if (child is ModelVisual3D mv1) c += FillModelVisual(mv1, brush);
                }
            }
            catch { }
            return c;
        }

        private static int FillModel3D(Model3D model, Brush brush)
        {
            int c = 0;
            try
            {
                if (model is Model3DGroup g)
                {
                    foreach (var child in g.Children) c += FillModel3D(child, brush);
                }
                else if (model is GeometryModel3D gm)
                {
                    if (gm.Material is DiffuseMaterial dm && ReferenceEquals(dm.Brush, brush)) return 0;
                    gm.Material = new DiffuseMaterial(brush);
                    gm.BackMaterial = new DiffuseMaterial(brush);
                    c++;
                }
            }
            catch { }
            return c;
        }

        private static string Pad(int depth)
        {
            return new string(' ', Math.Min(depth, 8) * 2);
        }

        private static void DumpVisuals(DependencyObject root, int depth, string tag)
        {
            if (depth > 6) return;
            try
            {
                string info = root.GetType().FullName;
                if (root is Shape sh)
                {
                    info += "  fill=" + (sh.Fill == null
                        ? "null"
                        : (sh.Fill is SolidColorBrush sb ? sb.Color.ToString() : sh.Fill.GetType().Name))
                        + " stroke=" + (sh.Stroke == null ? "null" : "set")
                        + " geo=" + (sh is System.Windows.Shapes.Path p1 && p1.Data != null ? p1.Data.GetType().Name : "-");
                }
                Log(tag + Pad(depth) + " " + info);
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++) DumpVisuals(VisualTreeHelper.GetChild(root, i), depth + 1, tag);
            }
            catch { }
        }

        private static void Dump3D(DependencyObject root, int depth)
        {
            if (depth > 8) return;
            try
            {
                if (root is System.Windows.Controls.Viewport3D vp)
                {
                    Log("[3D树] Viewport3D children=" + vp.Children.Count);
                    foreach (var c in vp.Children)
                        if (c is ModelVisual3D mv0) DumpVisual3D(mv0, depth + 1);
                }
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++) Dump3D(VisualTreeHelper.GetChild(root, i), depth + 1);
            }
            catch { }
        }

        private static void DumpVisual3D(ModelVisual3D mv, int depth)
        {
            try
            {
                Log("[3D树]" + Pad(depth) + " ModelVisual3D content=" + (mv.Content == null ? "null" : mv.Content.GetType().Name));
                if (mv.Content != null) DumpModel3D(mv.Content, depth + 1);
                foreach (var c in mv.Children)
                    if (c is ModelVisual3D m2) DumpVisual3D(m2, depth + 1);
            }
            catch { }
        }

        private static void DumpModel3D(Model3D m, int depth)
        {
            try
            {
                if (m is Model3DGroup g)
                {
                    Log("[3D树]" + Pad(depth) + " Group children=" + g.Children.Count);
                    foreach (var c in g.Children) DumpModel3D(c, depth + 1);
                }
                else if (m is GeometryModel3D gm)
                {
                    string mat = gm.Material == null
                        ? "null"
                        : (gm.Material is DiffuseMaterial dm && dm.Brush is SolidColorBrush s
                            ? "Diffuse/" + s.Color
                            : gm.Material.GetType().Name);
                    Log("[3D树]" + Pad(depth) + " GeometryModel3D geo=" +
                        (gm.Geometry == null ? "null" : gm.Geometry.GetType().Name) + " mat=" + mat);
                    if (gm.Geometry is MeshGeometry3D mesh)
                        Log("[3D树]" + Pad(depth) + "   positions=" + mesh.Positions.Count +
                            " triangles=" + mesh.TriangleIndices.Count);
                }
                else
                {
                    Log("[3D树]" + Pad(depth) + " " + m.GetType().Name);
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- 自测
        private static bool _selfTestDone;

        public static void TrySelfTest()
        {
            if (_selfTestDone) return;
            _selfTestDone = true;
            try
            {
                var cfg = Cfg;
                if (!cfg.SelfTest) return;

                Log("[自测] 开始：在板上创建三角形");
                var board = FindBoard();
                if (board == null) { Log("[自测] 没找到 Board"); return; }

                var asm = board.GetType().Assembly;
                var shellAsm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "Cvte.Paint.Shell");
                if (shellAsm == null) { Log("[自测] 未加载 Cvte.Paint.Shell"); return; }

                var shapeType = shellAsm.GetType("Cvte.Paint.Features.Elements.Shapes.ShapeElement");
                if (shapeType == null) { Log("[自测] 未找到 ShapeElement 类型"); return; }

                var enumType = shapeType.GetProperty("ShapeType")?.PropertyType;
                if (enumType == null) { Log("[自测] 未找到 ShapeType 枚举"); return; }

                var triangle = Enum.Parse(enumType, "Triangle");
                var ctor = shapeType.GetConstructor(new[] { enumType });
                if (ctor == null) { Log("[自测] 未找到 ShapeElement(ShapeType) 构造"); return; }

                var shape = ctor.Invoke(new[] { triangle });
                Log("[自测] 已创建 ShapeElement: " + shape);

                var slideProp = board.GetType().GetProperty("CurrentSlide");
                var slide = slideProp?.GetValue(board);
                if (slide == null) { Log("[自测] 没有 CurrentSlide"); return; }

                var elementType = board.GetType().Assembly.GetType("Cvte.Paint.Framework.Element");
                var add = slide.GetType().GetMethods()
                    .FirstOrDefault(m => m.Name == "Add" && m.GetParameters().Length == 1 &&
                                         m.GetParameters()[0].ParameterType.IsAssignableFrom(shapeType));
                if (add == null) { Log("[自测] 未找到 Slide.Add(Element)"); return; }

                add.Invoke(slide, new[] { shape });
                Log("[自测] 已加入 Slide");

                // 顺便插一个立方体，验证 3D 实心
                try
                {
                    var cubeType = shellAsm.GetType("Cvte.Paint.Features.Elements.Geometry3D.CubeElement");
                    if (cubeType != null)
                    {
                        var cube = Activator.CreateInstance(cubeType);
                        if (cube != null)
                        {
                            add.Invoke(slide, new[] { cube });
                            Log("[自测] 已加入立方体");
                        }
                    }
                }
                catch (Exception ex) { Log("[自测] 立方体失败: " + ex.Message); }
            }
            catch (Exception ex)
            {
                Log("[自测] 失败: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        private static object FindBoard()
        {
            try
            {
                var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                var current = appType?.GetProperty("Current")?.GetValue(null);
                if (current == null) return null;
                var windows = appType.GetProperty("Windows")?.GetValue(current) as System.Collections.IEnumerable;
                if (windows == null) return null;
                foreach (var w in windows)
                {
                    if (w is System.Windows.Window win)
                    {
                        var found = FindVisualByName(win, "Board");
                        if (found != null) return found;
                    }
                }
            }
            catch (Exception ex) { Log("[自测] FindBoard 异常: " + ex.Message); }
            return null;
        }

        private static object FindVisualByName(DependencyObject root, string typeName)
        {
            try
            {
                if (root == null) return null;
                if (root.GetType().Name == typeName) return root;
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++)
                {
                    var r = FindVisualByName(VisualTreeHelper.GetChild(root, i), typeName);
                    if (r != null) return r;
                }
            }
            catch { }
            return null;
        }

        private static Brush FindStroke(DependencyObject root)
        {
            try
            {
                if (root is Shape sh && sh.Stroke != null) return sh.Stroke;
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++)
                {
                    var b = FindStroke(VisualTreeHelper.GetChild(root, i));
                    if (b != null) return b;
                }
            }
            catch { }
            return null;
        }

        private static int FillVisuals(DependencyObject root, Brush brush)
        {
            int changed = 0;
            try
            {
                if (root is Shape shape)
                {
                    if (shape.Fill == null || IsTransparent(shape.Fill))
                    {
                        shape.Fill = brush;
                        changed++;
                    }
                }
                else if (root is FrameworkElement e)
                {
                    // EasiNote 自己的 ShapeBase 系列（TriangleShape/CircleShape…）暴露 Fill 依赖属性
                    var p = e.GetType().GetProperty("Fill");
                    if (p != null && p.CanWrite && p.PropertyType == typeof(Brush))
                    {
                        var cur = p.GetValue(e) as Brush;
                        p.SetValue(e, brush);          // 无条件覆盖：默认值可能是透明或不可见画刷
                        changed++;
                        Log("[实心] " + e.GetType().Name + " Fill: " +
                            (cur == null ? "null" : cur.ToString()) + " -> " + brush);
                    }
                }
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++) changed += FillVisuals(VisualTreeHelper.GetChild(root, i), brush);
            }
            catch { }
            return changed;
        }

        /// <summary>把 3D 元素的阴影/倒影效果关掉（用户要求"实心且无阴影"）。</summary>
        private static void TryRemoveShadow(object element)
        {
            try
            {
                var effect = element.GetType().GetProperty("ElementEffect")?.GetValue(element);
                if (effect == null) return;
                foreach (var name in new[] { "ShadowType", "ReflectionType" })
                {
                    var p = effect.GetType().GetProperty(name);
                    if (p == null || !p.CanWrite) continue;
                    var none = Enum.Parse(p.PropertyType, "None");
                    p.SetValue(effect, none);
                }
            }
            catch { }
        }

        private static bool IsTransparent(Brush brush){
            if (brush == null) return true;
            if (brush.Opacity < 0.01) return true;
            if (brush is SolidColorBrush s) return s.Color.A == 0;
            return false;
        }
    }

    public sealed class Settings
    {
        public double PenThickness { get; set; } = 600;
        public bool EraserEnabled { get; set; } = true;
        public bool EraserFullScreen { get; set; } = false;
        public double EraserWidth { get; set; } = 1000;
        public double EraserHeight { get; set; } = 1000;
        public bool ShapeSolid { get; set; } = true;
        public double ShapeScale { get; set; } = 0.85;
        public double Geometry3DSize { get; set; } = 8;
        public double Geometry3DScale { get; set; } = 0.85;
        public double RulerScale { get; set; } = 4;

        /// <summary>按尺规类型名覆盖倍率：StraightRuler / RightAngleTriangle /
        /// IsoscelesRightAngleTriangle / Protractor / Compass（大小写不敏感）。</summary>
        public Dictionary<string, double> RulerScales { get; set; } = new Dictionary<string, double>();

        public double ScaleForRuler(string typeName)
        {
            if (RulerScales != null && RulerScales.Count > 0)
            {
                foreach (var kv in RulerScales)
                {
                    if (string.Equals(kv.Key, typeName, StringComparison.OrdinalIgnoreCase)) return kv.Value;
                }
            }
            return RulerScale;
        }
        public double GridScale { get; set; } = 0.95;

        /// <summary>拼音卡片放大比例（0 = 不处理）。</summary>
        public double PinyinScale { get; set; } = 0.9;

        /// <summary>四线三格放大比例（0 = 不处理）。</summary>
        public double RuledPaperScale { get; set; } = 0.9;
        public bool Solid3D { get; set; } = true;
        public bool RulerFit { get; set; } = false;

        /// <summary>强制识别为希沃一体机：启动直接进入黑板，不弹登录页。</summary>
        public bool ForceIwb { get; set; } = false;

        /// <summary>使用新版 BIG 启动动画（写 Banner.png），false 则用原生启动图。</summary>
        public bool BigSplash { get; set; } = false;

        /// <summary>去掉「激活专业版，界面更纯净」运营横幅。</summary>
        public bool HideActivationBanner { get; set; } = false;

        /// <summary>去掉「帮助 → 升级专业版」等付费引导入口。</summary>
        public bool HideUpgradeEntry { get; set; } = false;

        public bool Diagnose { get; set; } = true;
        public bool SelfTest { get; set; } = false;
        public int SelfTestDelayMs { get; set; } = 10000;
        public bool Discover { get; set; } = true;

        public static Settings Load()
        {
            try
            {
                var path = Paths.Config;
                if (File.Exists(path))
                {
                    var json = File.ReadAllText(path);
                    var opt = new JsonSerializerOptions
                    {
                        ReadCommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                        PropertyNameCaseInsensitive = true
                    };
                    var s = JsonSerializer.Deserialize<Settings>(json, opt);
                    if (s != null) return s;
                }
            }
            catch (Exception ex)
            {
                Hooks.Log("读取 patch-config.json 失败: " + ex.Message);
            }
            return new Settings();
        }
    }
}
