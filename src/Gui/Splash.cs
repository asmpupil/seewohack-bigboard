using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SeewoHack.Gui
{
    /// <summary>
    /// 启动动画（Splash）切换。
    /// 希沃自己会优先读取 %APPDATA%\Seewo\EasiNote5\Resources\Banner\Banner.png
    /// （见 SplashWindowHelper.ShowSplashWindow），所以不需要改安装文件：
    ///  - 勾选「新版 BIG 动画」→ 把 big 图写进去
    ///  - 不勾选            → 删除它，回到原生 Resources\Startup\SplashScreen.png
    /// 另外用一张"设备专用"的图时，通过 GetFileAttributes 让它立刻生效（不用重开资源管理器）。
    /// </summary>
    internal static class Splash
    {
        private const int SHCNE_ASSOCCHANGED = 0x08000000;
        private const uint SHCNF_IDLIST = 0x0000;

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        public static string BannerDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                         "Seewo", "EasiNote5", "Resources", "Banner");

        public static string BannerPath => Path.Combine(BannerDir, "Banner.png");

        public static string BackupDir => Path.Combine(Core.Root, "backup");
        public static string BigImage => Path.Combine(BackupDir, "SplashScreen.big.png");
        public static string OriginalImage => Path.Combine(BackupDir, "SplashScreen.original.png");

        /// <summary>按设置切换启动图。返回给用户看的一句话。</summary>
        public static string Apply(bool useBig)
        {
            try
            {
                if (useBig)
                {
                    if (!File.Exists(BigImage))
                        return "缺少 big 启动图：" + BigImage;
                    Directory.CreateDirectory(BannerDir);
                    File.Copy(BigImage, BannerPath, true);
                    Notify();
                    return "启动动画：新版 BIG";
                }

                if (File.Exists(BannerPath))
                {
                    File.Delete(BannerPath);
                    Notify();
                }
                return "启动动画：原生";
            }
            catch (Exception ex)
            {
                return "启动动画设置失败：" + ex.Message;
            }
        }

        public static bool IsBigActive()
        {
            try
            {
                if (!File.Exists(BannerPath) || !File.Exists(BigImage)) return false;
                return new FileInfo(BannerPath).Length == new FileInfo(BigImage).Length;
            }
            catch { return false; }
        }

        private static void Notify()
        {
            try { SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }
}
