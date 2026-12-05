using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace SeewoHack.Hook
{
    /// <summary>
    /// 引导阶段：只做两件事——注册同目录程序集解析、然后进入注入逻辑。
    /// 本类与方法签名都不引用 SeewoHack.Patch，保证 JIT 时不触发依赖解析。
    /// </summary>
    internal static class Boot
    {
        public static void Run()
        {
            var dir = Path.GetDirectoryName(typeof(Boot).Assembly.Location);
            if (string.IsNullOrEmpty(dir)) dir = AppContext.BaseDirectory;

            AssemblyLoadContext.Default.Resolving += (ctx, name) =>
            {
                try
                {
                    var candidate = Path.Combine(dir, name.Name + ".dll");
                    if (File.Exists(candidate)) return ctx.LoadFromAssemblyPath(candidate);
                }
                catch { }
                return null;
            };

            Injector.Start();
        }
    }
}
