using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AXION.Models;
using AXION.Services;
using AXION.Tests;
using AXION.UI;
using AXION.UI.Windows;

namespace AXION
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

        private static int RequestAdministratorSession(bool tray)
        {
            try
            {
                var request = new System.Diagnostics.ProcessStartInfo(
                    System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName)
                {
                    WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute=true, Verb="runas",
                    Arguments="--wait-single-instance --unlock-live"+(tray?" --tray":"")
                };
                using (var started=System.Diagnostics.Process.Start(request)) return started==null ? 2 : 0;
            }
            catch(System.ComponentModel.Win32Exception ex)
            {
                AppLogger.Warn("CORE","未获得实机权限，已取消启动",ex.Message);
                return 2;
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try { return Run(args); }
            catch (UnauthorizedAccessException)
            {
                if (Array.IndexOf(args,"--tray")<0)
                    MessageBox.Show("无法访问当前会话。若 AXION 已以管理员身份运行，请从托盘打开。","AXION",
                        MessageBoxButton.OK,MessageBoxImage.Information);
                return 3;
            }
        }

        private static int Run(string[] args)
        {
            if (args.Length > 0 && (args[0] == "--guard" || args[0] == "--guard-test"))
                return ThermalWatchdog.Run(args);
            if (args.Length>0 && args[0].StartsWith("--guard",StringComparison.OrdinalIgnoreCase)) return 10;
            bool runSelfTest = false;
            bool reportToStdout = false;
            bool rememberSim = false;
            bool forceSim = false;
            bool unlockLive = false;
            bool startInTray = false;
            bool waitSingleInstance = false;
            bool simAdvanced = false;
            string simBoardId = null;
            string captureDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].Trim().ToLowerInvariant();
                if (a == "--selftest") runSelfTest = true;
                else if (a == "--report-stdout") reportToStdout = true;
                else if (a == "--sim" || a == "--simulation") forceSim = true;
                else if (a == "--unlock-live" || a == "--live") unlockLive = true;
                else if (a == "--remember-sim") { rememberSim=true; forceSim=true; }
                else if (a == "--tray") startInTray = true;
                else if (a == "--wait-single-instance") waitSingleInstance = true;
                else if (a == "--sim-advanced") { simAdvanced = true; forceSim = true; }
                else if ((a == "--sim-board" || a == "--board") && i + 1 < args.Length)
                {
                    simBoardId = args[i + 1].Trim().ToUpperInvariant();
                    forceSim = true;
                    i++;
                }
                else if (a == "--capture-preview" && i + 1 < args.Length)
                {
                    captureDir = args[i + 1];
                    forceSim = true;
                    i++;
                }
            }

            if (runSelfTest && BoardProfileRegistry.IsSupportedBoard(simBoardId))
            {
                // 自检要重现真机行为：识别到该主板，而不是锁定该主板
                AXION.Hardware.SystemTelemetryClient.OverrideBoardForSelfTest(simBoardId);
                simBoardId = null;
            }
            bool pinnedSimBoard = !string.IsNullOrEmpty(simBoardId) && BoardProfileRegistry.PinSimulatedBoard(simBoardId);
            if (pinnedSimBoard)
            {
                ConfigStore.SuppressDiskWrites = true;
                forceSim = true;
            }

            // 1. CLI 自动化自检模式 (--selftest)
            if (runSelfTest)
            {
                ConfigStore.SuppressDiskWrites = true;
                if (!reportToStdout) AttachConsole(ATTACH_PARENT_PROCESS);
                string report;
                bool ok = SelfTestRunner.RunAllInProcess(out report);
                string uiNote;
                bool uiOk = RunHeadlessUiSmokeTest(out uiNote);
                string fullReport = report + "  [" + (uiOk ? "PASS" : "FAIL") + "] UI. WPF 主窗口、8 大页面与 3 大浮层实例化/渲染烟雾测试 — " + uiNote + Environment.NewLine;

                if (reportToStdout)
                {
                    // 由实机会话拉起：报告以 UTF-8 走管道交回，不写安装目录
                    byte[] bytes = new UTF8Encoding(false).GetBytes(fullReport);
                    using (Stream pipe = Console.OpenStandardOutput()) pipe.Write(bytes, 0, bytes.Length);
                    return (ok && uiOk) ? 0 : 1;
                }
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

            var legacy = System.Diagnostics.Process.GetProcessesByName("Omen8F06Hub");
            foreach (var process in legacy) process.Dispose();
            if (legacy.Length != 0)
            {
                if (!startInTray)
                    MessageBox.Show("旧版 OMEN 8F06 Hub 仍在运行。请先从托盘退出旧版，再启动 AXION。","AXION",MessageBoxButton.OK,MessageBoxImage.Information);
                return 3;
            }

            // 3. 常规桌面模式：单实例互斥保护（指定 --sim-board 时使用独立预览互斥体，支持与本机实机版并排运行互不干扰）
            bool createdNew;
            string mutexName = pinnedSimBoard ? (@"Local\AXION_SimPreview_" + simBoardId) : @"Local\Omen8F06Hub_SingleInstance";
            using (Mutex singleInst = new Mutex(false, mutexName, out createdNew))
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
                    uint msg = RegisterWindowMessage("AXION_ACTIVATE_WINDOW");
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
                    var envPre = pinnedSimBoard ? new AXION.Hardware.EnvironmentConflictInfo { BoardProduct = simBoardId }
                        : new AXION.Hardware.SystemTelemetryClient().ReadEnvironmentConflicts();
                    if (!pinnedSimBoard && HardwareCoordinator.IsSupportedBoard(envPre.BoardProduct))
                        BoardProfileRegistry.SelectBoard(envPre.BoardProduct);
                    AppLogger.Initialize();
                    AppConfig cfg = pinnedSimBoard ? new AppConfig { ForceSimulationMode = true, ActivePresetId = "unleashed", StandardPresetId = "unleashed" } : ConfigStore.Load();
                    if (pinnedSimBoard && simAdvanced)
                    {
                        cfg.AdvancedModeEnabled = true;
                        cfg.AcceptedWarningVersion = AppConfig.ConsentRevision;
                    }
                    if (!forceSim && (unlockLive || !cfg.ForceSimulationMode) && !HardwareCoordinator.CheckIsAdministrator())
                    {
                        if (HardwareCoordinator.IsSupportedBoard(envPre.BoardProduct))
                            return RequestAdministratorSession(startInTray);
                    }
                    if (!pinnedSimBoard && (rememberSim || (unlockLive && !forceSim && cfg.ForceSimulationMode && HardwareCoordinator.CheckIsAdministrator())))
                    {
                        cfg.ForceSimulationMode = rememberSim;
                        string saveErr;
                        ConfigStore.Save(cfg, out saveErr);
                    }
                    _coordinator = new HardwareCoordinator(cfg, forceSim, false, !pinnedSimBoard);
                    if (unlockLive && !forceSim && _coordinator.IsSimulationMode)
                        throw new InvalidOperationException("未确认受支持主板（" + BoardProfileRegistry.GetSupportedBoardsSummary() + "）或缺少管理员权限，未接管硬件。");
                    _coordinator.SessionAborted += delegate(string reason)
                    {
                        var app=_app;
                        if (app!=null && !app.Dispatcher.HasShutdownStarted)
                            app.Dispatcher.BeginInvoke(new Action(delegate
                            {
                                SafeCleanup();
                                MessageBox.Show(reason + "\n请检查散热状态与系统日志，确认后再重新启动。","AXION · 温控中止",
                                    MessageBoxButton.OK,MessageBoxImage.Warning);
                                app.Shutdown(6);
                            }));
                    };
                    _coordinator.Initialize();

                    _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    _coordinator.UiDispatcher = _app.Dispatcher;
                    _app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                    {
                        AppLogger.Error("UI_CRASH", "WPF 调度器异常", e.Exception != null ? e.Exception.ToString() : "");
                        if (_mainWindow != null)
                            _mainWindow.ShowToastThreadSafe("界面发生异常但已自动拦截：" + e.Exception.Message, AlertSeverity.Danger);
                        e.Handled = true;
                    };
                    _app.SessionEnding += delegate
                    {
                        if (_coordinator != null) _coordinator.NotifySessionEnding();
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
                    if (ConfigStore.LastLoadIssue != null) _mainWindow.ShowToastThreadSafe(ConfigStore.LastLoadIssue, AlertSeverity.Warning);

                    return _app.Run();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("START","启动失败",ex.Message);
                    SafeCleanup();
                    MessageBox.Show(ex.Message,"AXION · 未能启动",MessageBoxButton.OK,MessageBoxImage.Error);
                    return 5;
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
                AppConfig cfg = new AppConfig { ForceSimulationMode = true, AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true, true))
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
                    using (var simple=new HardwareCoordinator(new AppConfig(),true,true))
                    {
                        simple.Initialize();
                        var standard=new MainWindow(simple,delegate{});
                        var quick=new TrayPopupWindow(simple,delegate{});
                        quick.RefreshNow(); quick.Close();
                        standard.Measure(new Size(860,570));
                        standard.Arrange(new Rect(0,0,860,570));
                        foreach(var key in new[]{"dash","light","diag"}) { standard.SwitchPage(key); standard.UpdateLayout(); }
                        var consent=new AdvancedConsentDialog(null);
                        if (consent.Enable.IsEnabled) throw new Exception("默认不应允许直接解锁");
                        consent.Terms.IsChecked=true;
                        if (consent.Enable.IsEnabled) throw new Exception("只同意条款不能解锁");
                        consent.Warning.IsChecked=true;
                        if (!consent.Enable.IsEnabled) throw new Exception("警告和免责协议未能加载");
                        consent.Terms.IsChecked=false;
                        if (consent.Enable.IsEnabled) throw new Exception("取消勾选必须重新锁定");
                        consent.Close();
                        standard.AllowRealCloseAndExit();
                    }
                    note = "普通模式 3 页、双确认弹窗、高级模式 8 个功能页面与 3 大浮层（托盘快卡/监控浮窗/OSD）全部实例化渲染正常";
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
                AppConfig cfg = new AppConfig { ForceSimulationMode = true, AdvancedModeEnabled = true, AcceptedWarningVersion = AppConfig.ConsentRevision };
                using (HardwareCoordinator coord = new HardwareCoordinator(cfg, true, true))
                {
                    coord.Initialize();
                    coord.ApplyPreset("balanced");
                    for (int i = 0; i < 60; i++) coord.PollTelemetryTick();

                    Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    MainWindow win = new MainWindow(coord, delegate { });
                    win.SetOpaqueFallbackForCapture();
                    win.ShowInTaskbar = false;
                    win.WindowStartupLocation = WindowStartupLocation.Manual;
                    win.ShowActivated = false;
                    win.Width = 1240; win.Height = 800;
                    win.Left = -3000;
                    win.Top = -3000;
                    win.Show();

                    string[] keys = new string[] { "dash", "perf", "fan", "gpu", "auto", "light", "tools", "diag" };
                    for (int i = 0; i < keys.Length; i++)
                    {
                        win.SwitchPage(keys[i]);
                        DoEvents();
                        Thread.Sleep(i == 0 ? 1130 : 410); // 等待页面切换与仪表盘动效到位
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
                    using (var simple=new HardwareCoordinator(new AppConfig(),true,true))
                    {
                        simple.Initialize();
                        for (int i=0;i<60;i++) simple.PollTelemetryTick();
                        var standard=new MainWindow(simple,delegate{});
                        standard.SetOpaqueFallbackForCapture();
                        standard.ShowInTaskbar=false;
                        standard.WindowStartupLocation=WindowStartupLocation.Manual;
                        standard.ShowActivated=false;
                        standard.Width=1240; standard.Height=800;
                        standard.Left=-4600; standard.Top=-3600; standard.Show();
                        foreach (string page in new[]{"dash","diag","light","small"})
                        {
                            if (page=="small") { standard.Width=860; standard.Height=570; simple.ToggleMaxCoolFan(); simple.PollTelemetryTick(); }
                            standard.SwitchPage(page=="small"?"dash":page);
                            SavePreview((FrameworkElement)standard.Content,Path.Combine(outDir,"standard_"+page+".png"),
                                page=="dash"||page=="small"?1100:510);
                        }
                        var consent=new AdvancedConsentDialog(standard) { ShowInTaskbar=false, ShowActivated=false,
                            WindowStartupLocation=WindowStartupLocation.Manual, Left=-4600, Top=-3600 };
                        consent.Show();
                        SavePreview((FrameworkElement)consent.Content,Path.Combine(outDir,"standard_warning.png"),250);
                        consent.Close();
                        standard.AllowRealCloseAndExit();
                    }
                    app.Shutdown(0);
                    return 0;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                AppLogger.Error("PREVIEW", "渲染预览图失败", ex.ToString());
                return 1;
            }
        }

        private static void SavePreview(FrameworkElement element,string file,int delay)
        {
            DoEvents(); Thread.Sleep(delay); DoEvents(); element.UpdateLayout();
            var frame=new RenderTargetBitmap((int)element.ActualWidth,(int)element.ActualHeight,96,96,PixelFormats.Pbgra32);
            frame.Render(element);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using(var output=File.Create(file)) encoder.Save(output);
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
