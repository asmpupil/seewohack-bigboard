using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace SeewoHack.Patch
{
    /// <summary>
    /// WPF UI 线程调度助手。
    ///
    /// 教训：后台线程直接访问 Application.Windows / VisualTreeHelper 会抛
    /// InvalidOperationException「调用线程无法访问此对象」——WPF 对象有线程亲和性。
    /// 所有 UI 遍历必须派发回 UI 线程。
    ///
    /// 拿 Dispatcher 的办法：在 UI 线程第一次回调时（Slide.Add / 尺规 InitializeComponent）
    /// 把 Dispatcher 缓存下来，之后后台线程用它派发。
    /// </summary>
    internal static class UiThread
    {
        private static Dispatcher _cached;
        private static bool _warned;

        /// <summary>在 UI 线程上调用一次，缓存 Dispatcher。由 Hook 的 postfix 触发。</summary>
        public static void Capture(DispatcherObject obj)
        {
            try
            {
                if (_cached != null) return;
                var d = obj?.Dispatcher;
                if (d != null && !d.HasShutdownStarted)
                {
                    _cached = d;
                    Hooks.Log("[UI] 已捕获 UI Dispatcher");
                }
            }
            catch { }
        }

        public static Dispatcher Dispatcher
        {
            get
            {
                if (_cached != null && !_cached.HasShutdownStarted) return _cached;

                // 兜底 ①：Application.Current.Dispatcher
                try
                {
                    var appType = Type.GetType("System.Windows.Application, PresentationFramework");
                    var app = appType?.GetProperty("Current")?.GetValue(null);
                    if (app != null)
                    {
                        var d = app.GetType().GetProperty("Dispatcher")?.GetValue(app) as Dispatcher;
                        if (d != null && !d.HasShutdownStarted)
                        {
                            _cached = d;
                            return d;
                        }
                    }
                }
                catch { }

                // 兜底 ②：遍历进程内所有 UI 窗口的 Dispatcher（通过 PresentationSource 的 HwndSource）
                try
                {
                    var d = FromAnyWindowHandle();
                    if (d != null) { _cached = d; return d; }
                }
                catch { }

                return null;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc cb, IntPtr p);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);

        private delegate bool EnumProc(IntPtr h, IntPtr p);

        /// <summary>通过 HwndSource 把窗口 handle 换成 Dispatcher。</summary>
        private static Dispatcher FromAnyWindowHandle()
        {
            var handles = new List<IntPtr>();
            uint myPid = (uint)Environment.ProcessId;

            EnumWindows((h, p) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid != myPid) return true;

                var cls = new System.Text.StringBuilder(256);
                GetClassName(h, cls, 256);
                if (cls.ToString().StartsWith("HwndWrapper", StringComparison.Ordinal))
                    handles.Add(h);
                return true;
            }, IntPtr.Zero);

            var hwndSourceType = Type.GetType("System.Windows.Interop.HwndSource, PresentationCore");
            var fromHwnd = hwndSourceType?.GetMethod("FromHwnd",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (fromHwnd == null) return null;

            foreach (var h in handles)
            {
                try
                {
                    var src = fromHwnd.Invoke(null, new object[] { h });
                    if (src is DispatcherObject dobj && dobj.Dispatcher != null && !dobj.Dispatcher.HasShutdownStarted)
                        return dobj.Dispatcher;
                }
                catch { }
            }
            return null;
        }

        /// <summary>派发一个 UI 操作。后台线程调用安全。</summary>
        public static void Run(Action action, string tag)
        {
            try
            {
                var d = Dispatcher;
                if (d == null)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        Hooks.Log("[UI] 尚未捕获 Dispatcher，跳过：" + tag);
                    }
                    return;
                }

                if (d.CheckAccess()) action();
                else d.BeginInvoke(action, DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                if (!_warned)
                {
                    _warned = true;
                    Hooks.Log("[UI] 派发失败(" + tag + "): " + ex.Message);
                }
            }
        }
    }
}
