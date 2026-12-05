using System;

// .NET 运行时要求：类型必须在全局命名空间、类名 StartupHook、方法 public static void Initialize()。
// 注意：本方法与 Boot 都不能直接引用 SeewoHack.Patch 的类型——
// 必须先注册好程序集解析器，否则 JIT 解析依赖时进程会直接崩掉。
public static class StartupHook
{
    public static void Initialize()
    {
        try
        {
            SeewoHack.Hook.Boot.Run();
        }
        catch
        {
            // 兜底：不使用补丁库的日志，避免二次依赖解析
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "seewohack-boot-fail.log"),
                    DateTime.Now + " boot failed" + Environment.NewLine);
            }
            catch { }
        }
    }
}
