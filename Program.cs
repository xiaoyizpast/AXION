using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Omen8F06Hub.Models;
using Omen8F06Hub.Services;
using Omen8F06Hub.Tests;
using Omen8F06Hub.UI;
using Omen8F06Hub.UI.Windows;

namespace Omen8F06Hub
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const int ATTACH_PARENT_PROCESS = -1;
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        private static HardwareCoordinator _coordinator;
        private static TrayService _tray;
        private static MainWindow _mainWindow;
        private static TrayPopupWindow _trayPopup;
        private static FloatingOverlayWindow _overlayWindow;
        private static OsdBannerWindow _osdWindow;
        private static Application _app;

        [STAThread]
        private static int Main(string[] args)
        {
            bool runSelfTest = false;
            bool forceSim = false;
            bool unlockLive = false;
            bool startInTray = false;
            bool waitSingleInstance = false;
            string captureDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].Trim().ToLowerInvariant();
                if (a == "--selftest") runSelfTest = true;
                else if (a == "--sim" || a == "--simulation") forceSim = true;
                else if (a == "--unlock-live" || a == "--live") unlockLive = true;
                else if (a == "--tray") startInTray = true;
                else if (a == "--wait-single-instance") waitSingleInstance = true;
                else if (a == "--capture-preview" && i + 1 < args.Length)
                {
                    captureDir = args[i + 1];
                    forceSim = true;
                    i++;
                }
            }

            AppLogger.Initialize();

            // 1. CLI 自动化自检模式 (--selftest)
            if (runSelfTest)
            {
                ConfigStore.SuppressDiskWrites = true;
                AttachConsole(ATTACH_PARENT_PROCESS);
                string report;
                bool ok = SelfTestRunner.RunAllInProcess(out report);
                string uiNote;
                bool uiOk = RunHeadlessUiSmokeTest(out uiNote);
                string fullReport = report + "  [" + (uiOk ? "PASS" : "FAIL") + "] 12. WPF 主窗口、8 大页面与 3 大浮层实例化/渲染烟雾测试 — " + uiNote + Environment.NewLine;

                try
                {
                    string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_report.txt");
                    File.WriteAllText(outPath, fullReport, new UTF8Encoding(false));
                }
                catch { }
                Console.WriteLine(fullReport);
                return (ok && uiOk) ? 0 : 1;
            }

            // 2. 预览截图验收模式 (--capture-preview DIR) — 纯模拟模式渲染全部页面为 PNG，便于视觉检查
            if (!string.IsNullOrEmpty(captureDir))
            {
                ConfigStore.SuppressDiskWrites = true;
                return RunCapturePreviewMode(captureDir);
            }

            // 3. 常规桌面模式：单实例互斥保护（提权交接时等待旧实例退出；重复启动则直接唤醒已运行主窗口！）
            bool createdNew;
            using (Mutex singleInst = new Mutex(false, @"Local\Omen8F06Hub_SingleInstance", out createdNew))
            {
                bool acquired = false;
                try
                {
                    acquired = singleInst.WaitOne(waitSingleInstance ? 5000 : 150);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    // 直接广播唤醒已在托盘中运行的旧实例窗口，不弹阻塞报错框
                    uint msg = RegisterWindowMessage("OMEN8F06HUB_ACTIVATE_WINDOW");
                    if (msg != 0) PostMessage(HWND_BROADCAST, msg, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }

                // 全局未捕获异常安全兜底：保证崩溃前强制释放手动风扇锁！
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    AppLogger.Error("CRASH", "捕获未处理域异常，执行硬件安全恢复", e.ExceptionObject != null ? e.ExceptionObject.ToString() : "");
                    SafeCleanup();
                };

                try
                {
                    AppConfig cfg = ConfigStore.Load();
                    if (unlockLive && cfg.ForceSimulationMode)
                    {
                        cfg.ForceSimulationMode = false;
                        string saveErr;
                        ConfigStore.Save(cfg, out saveErr);
                    }
                    _coordinator = new HardwareCoordinator(cfg, forceSim);
                    _coordinator.Initialize();

                    _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    _app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                    {
                        AppLogger.Error("UI_CRASH", "WPF 调度器异常", e.Exception != null ? e.Exception.ToString() : "");
                        if (_mainWindow != null)
                            _mainWindow.ShowToastThreadSafe("界面发生异常但已自动拦截：" + e.Exception.Message, AlertSeverity.Danger);
                        e.Handled = true;
                    };
                    _app.SessionEnding += delegate
                    {
                        AppLogger.Info("CORE", "收到系统关机/注销通知，执行硬件安全清理");
                        SafeCleanup();
                    };

                    _mainWindow = new MainWindow(_coordinator, ExitApplication, delegate
                    {
                        if (_tray != null) _tray.ShowMinimizedToTrayHintOnce();
                    });
                    _trayPopup = new TrayPopupWindow(_coordinator, delegate { _mainWindow.ShowAndFocus(); });
                    _overlayWindow = new FloatingOverlayWindow(_coordinator);
                    _osdWindow = new OsdBannerWindow();

                    _coordinator.TelemetryUpdated += delegate(TelemetrySnapshot snap)
                    {
                        if (_app != null && !_app.Dispatcher.HasShutdownStarted)
                        {
                            _app.Dispatcher.BeginInvoke(new Action(delegate
                            {
                                if (_overlayWindow != null && _overlayWindow.IsVisible) _overlayWindow.UpdateTelemetry(snap);
                                if (_trayPopup != null && _trayPopup.IsVisible) _trayPopup.RefreshNow();
                            }));
                        }
                    };
                    _coordinator.OverlayConfigChanged += delegate
                    {
                        if (_app != null && !_app.Dispatcher.HasShutdownStarted)
                            _app.Dispatcher.BeginInvoke(new Action(delegate { if (_overlayWindow != null) _overlayWindow.ApplyOverlayConfig(); }));
                    };
                    _coordinator.OsdTriggered += delegate(string title, string sub)
                    {
                        if (_app != null && !_app.Dispatcher.HasShutdownStarted)
                            _app.Dispatcher.BeginInvoke(new Action(delegate { if (_osdWindow != null) _osdWindow.ShowOsd(title, sub); }));
                    };

                    _tray = new TrayService(
                        _coordinator,
                        _app.Dispatcher,
                        delegate
                        {
                            if (_coordinator.Config.TrayLeftClickPopup && _trayPopup != null)
                                _trayPopup.TogglePopupNearTray();
                            else
                                _mainWindow.ToggleVisible();
                        },
                        delegate { _mainWindow.ShowAndFocus(); },
                        ExitApplication);
                    _tray.Initialize();

                    if (_coordinator.Config.Overlay.Enabled) _overlayWindow.ApplyOverlayConfig();

                    if (!startInTray)
                    {
                        _mainWindow.Show();
                    }

                    _app.Run();
                    return 0;
                }
                finally
                {
                    SafeCleanup();
                    try { singleInst.ReleaseMutex(); } catch { }
                }
            }
        }

        private static void ExitApplication()
        {
            if (_app != null)
            {
                _app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    try
                    {
                        if (_trayPopup != null) { _trayPopup.Close(); _trayPopup = null; }
                        if (_overlayWindow != null) { _overlayWindow.Close(); _overlayWindow = null; }
                        if (_osdWindow != null) { _osdWindow.Close(); _osdWindow = null; }
                        if (_mainWindow != null) _mainWindow.AllowRealCloseAndExit();
                    }
                    catch { }
                    SafeCleanup();
                    _app.Shutdown(0);
                }));
            }
        }

        private static void SafeCleanup()
        {
            try { if (_tray != null) { _tray.Dispose(); _tray = null; } } catch { }
            try { if (_coordinator != null) { _coordinator.Dispose(); _coordinator = null; } } catch { }
        }

        private static bool RunHeadlessUiSmokeTest(out string note)
        {
            note = "";
            try
            {
                AppConfig cfg = new AppConfig { ForceSimulationMode = true };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true))
                {
                    coord.Initialize();
                    // 积累几帧历史数据
                    for (int i = 0; i < 6; i++) coord.PollTelemetryTick();

                    Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    MainWindow win = new MainWindow(coord, delegate { });
                    TrayPopupWindow popup = new TrayPopupWindow(coord, delegate { });
                    FloatingOverlayWindow ovl = new FloatingOverlayWindow(coord);
                    OsdBannerWindow osd = new OsdBannerWindow();
                    string[] pages = new string[] { "dash", "fan", "perf", "gpu", "auto", "light", "tools", "diag" };
                    win.Measure(new Size(1140, 760));
                    win.Arrange(new Rect(0, 0, 1140, 760));
                    for (int i = 0; i < pages.Length; i++)
                    {
                        win.SwitchPage(pages[i]);
                        win.UpdateLayout();
                    }
                    popup.RefreshNow();
                    popup.Close();
                    ovl.Close();
                    osd.Close();
                    win.AllowRealCloseAndExit();
                    note = "8 个功能页面与 3 大浮层（托盘快卡/监控浮窗/OSD）全部实例化渲染正常";
                    return true;
                }
            }
            catch (Exception ex)
            {
                note = ex.Message;
                return false;
            }
        }

        private static int RunCapturePreviewMode(string outDir)
        {
            try
            {
                if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
                AppConfig cfg = new AppConfig { ForceSimulationMode = true };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true))
                {
                    coord.Initialize();
                    coord.ApplyPreset("unleashed");
                    for (int i = 0; i < 32; i++) coord.PollTelemetryTick();

                    Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    MainWindow win = new MainWindow(coord, delegate { });
                    win.SetOpaqueFallbackForCapture();
                    win.ShowInTaskbar = false;
                    win.Left = -3000;
                    win.Top = -3000;
                    win.Show();

                    string[] keys = new string[] { "dash", "perf", "fan", "gpu", "auto", "light", "tools", "diag" };
                    for (int i = 0; i < keys.Length; i++)
                    {
                        win.SwitchPage(keys[i]);
                        DoEvents();
                        Thread.Sleep(280); // 等待页面切换与仪表盘动效到位
                        DoEvents();

                        FrameworkElement fe = win.Content as FrameworkElement;
                        if (fe != null && fe.ActualWidth > 0 && fe.ActualHeight > 0)
                        {
                            RenderTargetBitmap rtb = new RenderTargetBitmap(
                                (int)fe.ActualWidth, (int)fe.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                            rtb.Render(fe);
                            PngBitmapEncoder enc = new PngBitmapEncoder();
                            enc.Frames.Add(BitmapFrame.Create(rtb));
                            string file = Path.Combine(outDir, string.Format("preview_{0}_{1}.png", i + 1, keys[i]));
                            using (FileStream fs = File.Create(file)) enc.Save(fs);
                        }
                    }

                    win.AllowRealCloseAndExit();
                    app.Shutdown(0);
                    return 0;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("PREVIEW", "渲染预览图失败", ex.ToString());
                return 1;
            }
        }

        private static void DoEvents()
        {
            DispatcherFrame frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new DispatcherOperationCallback(delegate(object f)
                {
                    ((DispatcherFrame)f).Continue = false;
                    return null;
                }), frame);
            Dispatcher.PushFrame(frame);
        }
    }
}
