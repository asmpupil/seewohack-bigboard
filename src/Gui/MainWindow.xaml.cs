using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SeewoHack.Gui
{
    public partial class MainWindow : Window
    {
        private bool _loading;

        public MainWindow()
        {
            InitializeComponent();
            FitToWorkArea();
            Loaded += (s, e) => FitToWorkArea();
            // 显示器/缩放比例变化时重新适配
            try
            {
                var dpiSource = System.Windows.Interop.HwndSource.FromHwnd(
                    new System.Windows.Interop.WindowInteropHelper(this).Handle);
                dpiSource?.AddHook(DpiChangedHook);
            }
            catch { }
            LoadConfigToUi();
            RefreshLog();
        }

        /// <summary>
        /// 按屏幕工作区自适应窗口大小。
        /// 高 DPI（如 200% 缩放）下固定 980x820 会超出可视区域，导致底部按钮看不到。
        /// </summary>
        private void FitToWorkArea()
        {
            try
            {
                var area = SystemParameters.WorkArea;
                double maxW = area.Width - 40;
                double maxH = area.Height - 40;

                Width = Math.Min(1000, maxW);
                Height = Math.Min(860, maxH);

                // 窗口不能超出工作区
                MaxWidth = maxW;
                MaxHeight = maxH;

                // 顶部对齐比居中更稳（避免标题栏被顶到屏幕外）
                Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
                Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            }
            catch { }
        }

        private IntPtr DpiChangedHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            try
            {
                const int WM_DPICHANGED = 0x02E0;
                if (msg == WM_DPICHANGED)
                {
                    Dispatcher.BeginInvoke(new Action(FitToWorkArea),
                        System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        // ---------------------------------------------------------------- 数值显示
        private void SlPen_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtPen != null) TxtPen.Text = ((int)e.NewValue) + " DIP";
        }
        private void SlEraser_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtEraser != null) TxtEraser.Text = ((int)e.NewValue) + " px"; }
        private void SlShape_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtShape != null) TxtShape.Text = ((int)e.NewValue) + " %"; }
        private void Sl3D_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (Txt3D != null) Txt3D.Text = "尺寸 " + ((int)e.NewValue); }
        private void SlRuler_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtRuler != null) TxtRuler.Text = e.NewValue.ToString("0.#") + " 倍"; }
        private void SlGrid_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtGrid != null) TxtGrid.Text = ((int)e.NewValue) + " %"; }
        private void SlRuled_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtRuled != null) TxtRuled.Text = ((int)e.NewValue) + " %"; }
        private void SlPinyin_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtPinyin != null) TxtPinyin.Text = ((int)e.NewValue) + " %"; }

        private void SlRStraight_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtRStraight != null) TxtRStraight.Text = e.NewValue.ToString("0.#") + " 倍"; }
        private void SlRTri30_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtRTri30 != null) TxtRTri30.Text = e.NewValue.ToString("0.#") + " 倍"; }
        private void SlRTri45_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtRTri45 != null) TxtRTri45.Text = e.NewValue.ToString("0.#") + " 倍"; }
        private void SlRProtractor_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtRProtractor != null) TxtRProtractor.Text = e.NewValue.ToString("0.#") + " 倍"; }
        private void SlRCompass_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (TxtRCompass != null) TxtRCompass.Text = e.NewValue.ToString("0.#") + " 倍"; }

        // ---------------------------------------------------------------- 配置读写
        private void LoadConfigToUi()
        {
            _loading = true;
            try
            {
                var c = Core.Load();
                ChkPen.IsChecked = c.penThickness > 0;
                SlPen.Value = Clamp(SlPen, c.penThickness);
                ChkEraser.IsChecked = c.eraserEnabled;
                SlEraser.Value = Clamp(SlEraser, Math.Max(c.eraserWidth, c.eraserHeight));
                ChkEraserFull.IsChecked = c.eraserFullScreen;

                ChkShapeSolid.IsChecked = c.shapeSolid;
                ChkShapeScale.IsChecked = c.shapeScale > 0;
                SlShape.Value = Clamp(SlShape, c.shapeScale * 100);

                Chk3D.IsChecked = c.geometry3DSize > 2.5;
                Sl3D.Value = Clamp(Sl3D, c.geometry3DSize);
                Chk3DSolid.IsChecked = c.solid3D;

                ChkRuler.IsChecked = c.rulerScale > 1.0;
                SlRuler.Value = Clamp(SlRuler, c.rulerScale);
                ApplyPerRuler("StraightRuler", ChkRStraight, SlRStraight, c);
                ApplyPerRuler("RightAngleTriangle", ChkRTri30, SlRTri30, c);
                ApplyPerRuler("IsoscelesRightAngleTriangle", ChkRTri45, SlRTri45, c);
                ApplyPerRuler("Protractor", ChkRProtractor, SlRProtractor, c);
                ApplyPerRuler("Compass", ChkRCompass, SlRCompass, c);

                ChkGrid.IsChecked = c.gridScale > 0;
                SlGrid.Value = Clamp(SlGrid, c.gridScale > 0 ? c.gridScale * 100 : 95);

                ChkRuled.IsChecked = c.ruledPaperScale > 0;
                SlRuled.Value = Clamp(SlRuled, c.ruledPaperScale > 0 ? c.ruledPaperScale * 100 : 90);

                ChkPinyin.IsChecked = c.pinyinScale > 0;
                SlPinyin.Value = Clamp(SlPinyin, c.pinyinScale > 0 ? c.pinyinScale * 100 : 90);

                ChkForceIwb.IsChecked = DeviceConfig.IsForceIwbActive();
                // 启动图状态以磁盘为准（Banner.png 是否存在）
                ChkBigSplash.IsChecked = Splash.IsBigActive();

            }
            finally
            {
                _loading = false;
                TxtPen.Text = ((int)SlPen.Value) + " DIP";
            }
        }

        private void ApplyPerRuler(string key, CheckBox chk, Slider sl, HackConfig c)
        {
            if (c.rulerScales != null && c.rulerScales.TryGetValue(key, out var v))
            {
                chk.IsChecked = true;
                sl.Value = Clamp(sl, v);
            }
            else
            {
                chk.IsChecked = false;
                sl.Value = Clamp(sl, c.rulerScale);
            }
        }

        private static double Clamp(Slider sl, double v)
        {
            if (double.IsNaN(v)) return sl.Minimum;
            return Math.Max(sl.Minimum, Math.Min(sl.Maximum, v));
        }

        private HackConfig UiToConfig()
        {
            var c = new HackConfig
            {
                penThickness = ChkPen.IsChecked == true ? SlPen.Value : 3.0,
                eraserEnabled = ChkEraser.IsChecked == true,
                eraserWidth = SlEraser.Value,
                eraserHeight = SlEraser.Value,
                eraserFullScreen = ChkEraserFull.IsChecked == true,

                shapeSolid = ChkShapeSolid.IsChecked == true,
                shapeScale = ChkShapeScale.IsChecked == true ? SlShape.Value / 100.0 : 0,

                geometry3DSize = Chk3D.IsChecked == true ? Sl3D.Value : 2.0,
                geometry3DScale = Chk3D.IsChecked == true ? 0.85 : 0,
                solid3D = Chk3DSolid.IsChecked == true,

                rulerScale = ChkRuler.IsChecked == true ? SlRuler.Value : 1.0,
                rulerScales = new Dictionary<string, double>(),
                gridScale = ChkGrid.IsChecked == true ? SlGrid.Value / 100.0 : 0,
                ruledPaperScale = ChkRuled.IsChecked == true ? SlRuled.Value / 100.0 : 0,
                pinyinScale = ChkPinyin.IsChecked == true ? SlPinyin.Value / 100.0 : 0,

                discover = false,
                diagnose = false,
                selfTest = false,
                selfTestDelayMs = 12000,

                forceIwb = ChkForceIwb.IsChecked == true,
                bigSplash = ChkBigSplash.IsChecked == true,
                hideActivationBanner = false,
                hideUpgradeEntry = false
            };

            if (ChkRStraight.IsChecked == true) c.rulerScales["StraightRuler"] = SlRStraight.Value;
            if (ChkRTri30.IsChecked == true) c.rulerScales["RightAngleTriangle"] = SlRTri30.Value;
            if (ChkRTri45.IsChecked == true) c.rulerScales["IsoscelesRightAngleTriangle"] = SlRTri45.Value;
            if (ChkRProtractor.IsChecked == true) c.rulerScales["Protractor"] = SlRProtractor.Value;
            if (ChkRCompass.IsChecked == true) c.rulerScales["Compass"] = SlRCompass.Value;

            return c;
        }

        // ---------------------------------------------------------------- 预设
        private void PresetAll_Click(object s, RoutedEventArgs e)
        {
            SetUi(pen: 600, eraser: 1100, eraserFull: false, shapeSolid: true, shapeScale: 85,
                  size3d: 8, solid3d: true, ruler: 4, grid: 95, compass: 3);
            SetStatus("已载入「全套最大」");
        }

        private void PresetPen_Click(object s, RoutedEventArgs e)
        {
            SetUi(pen: 600, eraser: 1100, eraserFull: false, shapeSolid: false, shapeScale: 0,
                  size3d: 2, solid3d: false, ruler: 1, grid: 0, compass: null);
            SetStatus("已载入「只笔+橡皮」");
        }

        private void PresetShape_Click(object s, RoutedEventArgs e)
        {
            SetUi(pen: 3, eraser: 0, eraserFull: false, shapeSolid: true, shapeScale: 85,
                  size3d: 12, solid3d: true, ruler: 1, grid: 0, compass: null);
            SetStatus("已载入「只图形」");
        }

        private void PresetRuler_Click(object s, RoutedEventArgs e)
        {
            SetUi(pen: 3, eraser: 0, eraserFull: false, shapeSolid: false, shapeScale: 0,
                  size3d: 2, solid3d: false, ruler: 5, grid: 0, compass: 3);
            SetStatus("已载入「只尺规」");
        }

        private void PresetGrid_Click(object s, RoutedEventArgs e)
        {
            SetUi(pen: 3, eraser: 0, eraserFull: false, shapeSolid: false, shapeScale: 0,
                  size3d: 2, solid3d: false, ruler: 1, grid: 97, compass: null);
            SetStatus("已载入「只田字格」");
        }

        private void PresetOff_Click(object s, RoutedEventArgs e)
        {
            SetUi(pen: 3, eraser: 0, eraserFull: false, shapeSolid: false, shapeScale: 0,
                  size3d: 2, solid3d: false, ruler: 1, grid: 0, compass: null);
            SetStatus("已全部关闭（原生行为）");
        }

        private void SetUi(double pen, double eraser, bool eraserFull, bool shapeSolid, double shapeScale,
                           double size3d, bool solid3d, double ruler, double grid, double? compass)
        {
            _loading = true;
            try
            {
                ChkPen.IsChecked = pen > 3.5;
                SlPen.Value = Clamp(SlPen, pen);

                ChkEraser.IsChecked = eraser > 0;
                SlEraser.Value = Clamp(SlEraser, Math.Max(eraser, 60));
                ChkEraserFull.IsChecked = eraserFull;

                ChkShapeSolid.IsChecked = shapeSolid;
                ChkShapeScale.IsChecked = shapeScale > 0;
                SlShape.Value = Clamp(SlShape, shapeScale > 0 ? shapeScale : 85);

                Chk3D.IsChecked = size3d > 2.5;
                Sl3D.Value = Clamp(Sl3D, Math.Max(size3d, 2));
                Chk3DSolid.IsChecked = solid3d;

                ChkRuler.IsChecked = ruler > 1.0;
                SlRuler.Value = Clamp(SlRuler, ruler);
                ChkRStraight.IsChecked = false;
                ChkRTri30.IsChecked = false;
                ChkRTri45.IsChecked = false;
                ChkRProtractor.IsChecked = false;
                ChkRCompass.IsChecked = compass.HasValue;
                if (compass.HasValue) SlRCompass.Value = Clamp(SlRCompass, compass.Value);

                ChkGrid.IsChecked = grid > 0;
                SlGrid.Value = Clamp(SlGrid, grid > 0 ? grid : 95);
                ChkRuled.IsChecked = grid > 0;
                SlRuled.Value = Clamp(SlRuled, grid > 0 ? 90 : 90);
                ChkPinyin.IsChecked = grid > 0;
                SlPinyin.Value = Clamp(SlPinyin, grid > 0 ? 90 : 90);
            }
            finally
            {
                _loading = false;
                TxtPen.Text = ((int)SlPen.Value) + " DIP";
            }
        }

        // ---------------------------------------------------------------- 动作
        private void Save_Click(object s, RoutedEventArgs e)
        {
            try
            {
                Core.Save(UiToConfig());
                var msg = Splash.Apply(ChkBigSplash.IsChecked == true);
                var iwb = DeviceConfig.Apply(ChkForceIwb.IsChecked == true);
                SetStatus("已保存 · " + msg + " · " + iwb);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ChkForceIwb_Toggled(object s, RoutedEventArgs e)
        {
            if (_loading) return;
            var msg = DeviceConfig.Apply(ChkForceIwb.IsChecked == true);
            SetStatus(msg + "（下次启动生效）");
        }

        private void ChkBigSplash_Toggled(object s, RoutedEventArgs e)
        {
            if (_loading) return;
            var msg = Splash.Apply(ChkBigSplash.IsChecked == true);
            SetStatus(msg + "（下次启动生效）");
        }

        private void Launch_Click(object s, RoutedEventArgs e)
        {
            try
            {
                if (!File.Exists(Core.HookDll))
                {
                    MessageBox.Show(this, "缺少注入模块:\n" + Core.HookDll, "无法启动", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                var exe = Core.EasiNoteExe;
                if (exe == null || !File.Exists(exe))
                {
                    MessageBox.Show(this, "找不到希沃白板 EasiNote.exe", "无法启动", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                Core.Save(UiToConfig());
                var splashMsg = Splash.Apply(ChkBigSplash.IsChecked == true);
                var iwbMsg = DeviceConfig.Apply(ChkForceIwb.IsChecked == true);
                SetStatus(splashMsg + " · " + iwbMsg);

                BtnLaunch.IsEnabled = false;
                SetStatus(splashMsg + " · " + iwbMsg + "  ·  正在启动…");

                int killed = 0;
                if (ChkKill.IsChecked == true) killed = Core.KillRunning();

                var proc = Core.Launch(exe);
                var ver = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(exe)));
                SetStatus("已启动（pid=" + proc.Id + "）· " + ver + (killed > 0 ? "  ·  已结束 " + killed + " 个旧实例" : ""));

                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                int ticks = 0;
                timer.Tick += (a, b) =>
                {
                    ticks++;
                    RefreshLog();
                    if (ticks >= 4)
                    {
                        timer.Stop();
                        BtnLaunch.IsEnabled = true;
                        CheckResult(proc);
                    }
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                BtnLaunch.IsEnabled = true;
                MessageBox.Show(this, ex.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CheckResult(Process proc)
        {
            try
            {
                proc.Refresh();
                if (proc.HasExited)
                {
                    SetStatus("⚠ 进程已退出（崩溃）。请看下方日志最后几行。");
                    return;
                }
                var text = Core.TailLog(200);
                if (text.Contains("[笔]") || text.Contains("已挂钩"))
                    SetStatus("✔ 运行中（pid=" + proc.Id + "），补丁已生效");
                else
                    SetStatus("进程在运行（pid=" + proc.Id + "），尚未看到补丁日志");
            }
            catch { }
        }

        private void RefreshLog_Click(object s, RoutedEventArgs e) { RefreshLog(); }

        private void RefreshLog()
        {
            TxtLog.Text = Core.TailLog(120);
            TxtLog.ScrollToEnd();
        }

        private void ClearLog_Click(object s, RoutedEventArgs e)
        {
            try { if (File.Exists(Core.LogPath)) File.WriteAllText(Core.LogPath, string.Empty); } catch { }
            RefreshLog();
            SetStatus("日志已清空");
        }

        private void OpenDir_Click(object s, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Core.Root + "\"") { UseShellExecute = true }); } catch { }
        }

        private void SetStatus(string text) { TxtStatus.Text = text; }
    }
}
