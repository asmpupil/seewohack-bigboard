using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace SeewoHack.Patch
{
    /// <summary>
    /// 横幅探针 v3：
    ///
    /// 经验教训：
    ///  - 后台线程不能访问 Application.Windows（线程亲和性）→ 已在 UiThread 里解决
    ///  - Application.Windows 不一定包含横幅所在的视觉树 → 改为【枚举进程内所有顶层窗口】
    ///  - AutomationId 可能不是通过 SetAutomationId 设置的（UIA 的 Id 也可能来自 x:Name），
    ///    所以同时匹配：AutomationId / Name / 控件文本
    /// </summary>
    public static class BannerProbe
    {
        private static bool _done;
        private static readonly string ProbeLog = Paths.Log.Replace("patch.log", "banner-probe.log");

        private static void P(string s)
        {
            try { File.AppendAllText(ProbeLog, DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine); } catch { }
        }

        public static void Probe()
        {
            if (_done) return;
            UiThread.Run(ProbeOnUi, "BannerProbe");
        }

        /// <summary>从 ui 线程枚举所有 Window（含非 Application.Windows 里登记的）。</summary>
        private static void ProbeOnUi()
        {
            if (_done) return;
            try
            {
                var roots = CollectRoots();
                P("== 开始扫描，顶层窗口数=" + roots.Count);

                foreach (var root in roots)
                {
                    string name = root?.GetType().Name ?? "null";
                    var found = FindBanner(root, 0);
                    P("   窗口 " + name + " → " + (found == null ? "未命中" : "命中 " + found.GetType().Name));
                    if (found == null) continue;

                    _done = true;
                    DumpAndCollapse(found);
                    return;
                }

                P("== 未找到 InfoText（横幅不在当前任何窗口中）");
            }
            catch (Exception ex) { P("== 异常: " + ex.GetType().Name + " " + ex.Message); }
        }

        /// <summary>收集所有窗口根：Application.Windows + 所有 HwndSource.RootVisual。</summary>
        private static List<DependencyObject> CollectRoots()
        {
            var list = new List<DependencyObject>();

            // ① Application.Windows
            try
            {
                var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                var app = appType?.GetProperty("Current")?.GetValue(null);
                var windows = appType?.GetProperty("Windows")?.GetValue(app) as System.Collections.IEnumerable;
                if (windows != null)
                {
                    foreach (var w in windows)
                        if (w is DependencyObject d && !list.Contains(d)) list.Add(d);
                }
            }
            catch { }

            // ② 所有 HwndSource（覆盖非 Application.Windows 登记的窗口）
            try
            {
                var sources = HwndSources();
                foreach (var s in sources)
                {
                    try
                    {
                        var rv = s.GetType().GetProperty("RootVisual")?.GetValue(s) as DependencyObject;
                        if (rv != null && !list.Contains(rv)) list.Add(rv);
                    }
                    catch { }
                }
            }
            catch { }

            return list;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc cb, IntPtr p);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr h);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);

        private delegate bool EnumProc(IntPtr h, IntPtr p);

        private static List<object> HwndSources()
        {
            var result = new List<object>();
            var handles = new List<IntPtr>();
            uint myPid = (uint)Environment.ProcessId;

            try
            {
                EnumWindows((h, p) =>
                {
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (pid != myPid) return true;
                    var cls = new System.Text.StringBuilder(256);
                    GetClassName(h, cls, 256);
                    var c = cls.ToString();
                    if (c.StartsWith("HwndWrapper", StringComparison.Ordinal) || c.Contains("Chrome"))
                        handles.Add(h);
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            var hwndSourceType = Type.GetType("System.Windows.Interop.HwndSource, PresentationCore");
            var fromHwnd = hwndSourceType?.GetMethod("FromHwnd",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (fromHwnd == null) return result;

            foreach (var h in handles)
            {
                try
                {
                    var src = fromHwnd.Invoke(null, new object[] { h });
                    if (src != null) result.Add(src);
                }
                catch { }
            }
            return result;
        }

        private static DependencyObject FindBanner(DependencyObject root, int depth)
        {
            if (root == null || depth > 60) return null;
            try
            {
                if (root is FrameworkElement fe)
                {
                    string aid = null, xname = null;
                    try { aid = System.Windows.Automation.AutomationProperties.GetAutomationId(fe); } catch { }
                    try { xname = fe.Name; } catch { }

                    if (aid == "InfoText" || xname == "InfoText" ||
                        aid == "ActiveButton" || xname == "ActiveButton")
                        return fe;

                    // 文本兜底
                    if (fe is System.Windows.Controls.TextBlock tb &&
                        tb.Text != null && tb.Text.Contains("激活专业版"))
                        return fe;
                }

                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++)
                {
                    var r = FindBanner(VisualTreeHelper.GetChild(root, i), depth + 1);
                    if (r != null) return r;
                }
            }
            catch { }
            return null;
        }

        private static void DumpAndCollapse(DependencyObject node)
        {
            P("== 命中控件: " + node.GetType().FullName);

            var chain = new List<DependencyObject>();
            DependencyObject cur = node;
            for (int i = 0; i < 24 && cur != null; i++)
            {
                var fe = cur as FrameworkElement;
                string info = cur.GetType().Name;
                if (fe != null)
                    info += "  " + Math.Round(fe.ActualWidth) + "x" + Math.Round(fe.ActualHeight) +
                            " vis=" + fe.Visibility;
                P(new string(' ', i * 2) + "↑" + i + " " + info);
                chain.Add(cur);
                cur = VisualTreeHelper.GetParent(cur);
            }

            // ★ 实测：真正的横幅容器是类型名 AuthTip（400x30 的小提示条）
            //   注意 AuthMask 是 1280x800 的全屏遮罩，不能碰
            foreach (var c in chain)
            {
                if (c.GetType().Name == "AuthTip")
                {
                    var fe = c as FrameworkElement;
                    if (fe != null && fe.Visibility != Visibility.Collapsed)
                    {
                        fe.Visibility = Visibility.Collapsed;
                        P("== 已折叠 AuthTip  " + Math.Round(fe.ActualWidth) + "x" + Math.Round(fe.ActualHeight));
                        return;
                    }
                }
            }

            // 兜底：找宽度 <= 800 且高度 <= 60 的最近容器（别误伤全屏遮罩）
            for (int i = 1; i < chain.Count; i++)
            {
                var fe = chain[i] as FrameworkElement;
                if (fe == null) continue;
                if (fe.ActualWidth > 0 && fe.ActualWidth <= 800 &&
                    fe.ActualHeight > 8 && fe.ActualHeight <= 60)
                {
                    var nm = fe.GetType().Name;
                    if (nm == "AuthMask" || nm.EndsWith("DisplayWindow")) continue;
                    fe.Visibility = Visibility.Collapsed;
                    P("== 已折叠(兜底) ↑" + i + " " + nm +
                      "  " + Math.Round(fe.ActualWidth) + "x" + Math.Round(fe.ActualHeight));
                    return;
                }
            }
            P("== 未找到 AuthTip，也未找到合适的容器");
        }
    }
}
