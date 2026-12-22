using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using Omen8F06Hub.Models;
using Omen8F06Hub.Services;
using Omen8F06Hub.UI.Controls;
using Omen8F06Hub.UI.Pages;
using Omen8F06Hub.UI.Theme;

namespace Omen8F06Hub.UI
{
    /// <summary>
    /// 1:1 对齐 OmenXHub 与 Windows 11 Fluent 原生窗口壳：
    ///   - 原生 WindowChrome + DWM 圆角 + Windows 11 暗色沉浸标题栏
    ///   - 左侧 80px 紧凑图标导轨（顶部 OMEN 渐变双菱形 Logo + 蓝色激活竖条 + 底部紧凑 CPU/GPU 温度）
    ///   - 右侧 Top-Left 8px 圆角内容承托层 (#242424)
    ///   - 极简 42px 顶部栏（当前页标题 + 置顶图钉 + 原生风格最小化/最大化/关闭）
    /// </summary>
    public class MainWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);
        private static void DestroyIconNative(IntPtr h) { try { DestroyIcon(h); } catch { } }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_NOREPEAT = 0x4000;
        private const int HK_TOGGLE_OVERLAY = 9001;
        private const int HK_FAN_UP = 9002;
        private const int HK_FAN_DOWN = 9003;
        private const int HK_FAN_MAXCOOL = 9004;
        private const int HK_CYCLE_PRESET = 9005;
        private bool _hotkeysRegistered;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        private readonly Grid _shell;
        private readonly Border _titleBar;
        private readonly Border _rail;
        private readonly Border _contentSurface;
        private bool _disableMicaBackdrop = false;

        private readonly HardwareCoordinator _coord;
        private readonly Action _exitApplication;
        private readonly Action _onMinimizedToTray;
        private uint _activateMsgId;
        private HwndSource _hwndSource;

        private readonly ContentControl _pageHost;
        private readonly ToastHost _toastHost;
        private readonly TextBlock _titlePageGlyph;
        private readonly TextBlock _titlePageName;
        private readonly Border _statusPill;
        private readonly TextBlock _statusPillText;
        private readonly Button _pinBtn;
        private readonly TextBlock _sidebarTempText;

        private readonly Dictionary<string, Border> _navButtons = new Dictionary<string, Border>();
        private readonly Dictionary<string, string> _pageTitles = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _pageGlyphs = new Dictionary<string, string>();
        private readonly Dictionary<string, UIElement> _pages = new Dictionary<string, UIElement>();

        private DashboardPage _dashPage;
        private FanThermalPage _fanPage;
        private PerformancePage _perfPage;
        private GpuBatteryPage _gpuBatPage;
        private AutomationPage _autoPage;
        private LightingToolsPage _lightPage;
        private ToolboxPage _toolsPage;
        private DiagnosticsPage _diagPage;

        private string _activePageKey = "dash";
        private bool _allowRealClose = false;

        public MainWindow(HardwareCoordinator coord, Action exitApplication, Action onMinimizedToTray = null)
        {
            _coord = coord;
            _exitApplication = exitApplication;
            _onMinimizedToTray = onMinimizedToTray;

            Title = "OMEN 8F06 Hub";
            Width = 1140;
            Height = 760;
            MinWidth = 860;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            Background = UiFactory.BgWindow;
            Foreground = UiFactory.TextPrimary;
            FontFamily = UiFactory.UiFont;
            SnapsToDevicePixels = true;

            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 42,
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(8),
                GlassFrameThickness = new Thickness(-1),
                UseAeroCaptionButtons = false
            });

            StateChanged += delegate
            {
                if (_shell != null)
                    _shell.Margin = (WindowState == WindowState.Maximized) ? new Thickness(7) : new Thickness(0);
            };

            try
            {
                IntPtr owned;
                using (System.Drawing.Icon ic = TrayService.LoadOrCreateIcon(out owned))
                {
                    if (ic != null)
                        Icon = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    if (owned != IntPtr.Zero) DestroyIconNative(owned);
                }
            }
            catch { }

            Resources.MergedDictionaries.Add(UiFactory.LoadThemeDictionary());

            _shell = new Grid { Background = UiFactory.BgWindow };
            _shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
            _shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 1. 极简 Windows 11 标题栏 (42px)
            _titleBar = BuildTitleBar(out _titlePageGlyph, out _titlePageName, out _statusPill, out _statusPillText, out _pinBtn);
            Grid.SetRow(_titleBar, 0);
            _shell.Children.Add(_titleBar);

            // 2. 主体：左 80px 紧凑导轨 + 右 Top-Left 圆角主画布 (#242424)
            Grid body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _rail = BuildCompactRail(out _sidebarTempText);
            Grid.SetColumn(_rail, 0);
            body.Children.Add(_rail);

            _contentSurface = new Border
            {
                Background = UiFactory.BgContent,
                BorderBrush = UiFactory.FreezeAlphaBrush(14, 255, 255, 255),
                BorderThickness = new Thickness(1, 1, 0, 0),
                CornerRadius = new CornerRadius(8, 0, 0, 0),
                ClipToBounds = true
            };
            Grid contentLayer = new Grid();
            _pageHost = new ContentControl();
            _toastHost = new ToastHost();
            contentLayer.Children.Add(_pageHost);
            contentLayer.Children.Add(_toastHost);
            _contentSurface.Child = contentLayer;
            Grid.SetColumn(_contentSurface, 1);
            body.Children.Add(_contentSurface);

            Grid.SetRow(body, 1);
            _shell.Children.Add(body);

            Content = _shell;

            // 初始化 8 大页面
            _dashPage = new DashboardPage(_coord, ShowToastThreadSafe);
            _fanPage = new FanThermalPage(_coord, ShowToastThreadSafe);
            _perfPage = new PerformancePage(_coord, ShowToastThreadSafe);
            _gpuBatPage = new GpuBatteryPage(_coord, ShowToastThreadSafe);
            _autoPage = new AutomationPage(_coord, ShowToastThreadSafe);
            _lightPage = new LightingToolsPage(_coord, ShowToastThreadSafe);
            _toolsPage = new ToolboxPage(_coord, ShowToastThreadSafe);
            _diagPage = new DiagnosticsPage(_coord, ShowToastThreadSafe, RequestElevateRestart);

            _pages["dash"] = _dashPage; _pageTitles["dash"] = "总览"; _pageGlyphs["dash"] = "\uE80F";
            _pages["fan"] = _fanPage; _pageTitles["fan"] = "风扇控制"; _pageGlyphs["fan"] = "\uE9D9";
            _pages["perf"] = _perfPage; _pageTitles["perf"] = "性能控制"; _pageGlyphs["perf"] = "\uEC4A";
            _pages["gpu"] = _gpuBatPage; _pageTitles["gpu"] = "显卡与电池"; _pageGlyphs["gpu"] = "\uE7F4";
            _pages["auto"] = _autoPage; _pageTitles["auto"] = "懒人自动化"; _pageGlyphs["auto"] = "\uE945";
            _pages["light"] = _lightPage; _pageTitles["light"] = "灯光控制"; _pageGlyphs["light"] = "\uEA80";
            _pages["tools"] = _toolsPage; _pageTitles["tools"] = "工具箱"; _pageGlyphs["tools"] = "\uE712";
            _pages["diag"] = _diagPage; _pageTitles["diag"] = "设置与诊断"; _pageGlyphs["diag"] = "\uE713";

            SwitchPage("dash");

            _coord.TelemetryUpdated += OnTelemetryUpdated;
            _coord.NotificationRaised += ShowToastThreadSafe;
            _coord.OmenKeyTriggered += OnOmenKeyToggleWindow;
            _coord.OverlayConfigChanged += OnOverlayConfigSyncHotkeys;

            ApplyTelemetryToUi(_coord.Latest);
        }

        private Border BuildTitleBar(
            out TextBlock pageGlyph, out TextBlock pageName,
            out Border statusPill, out TextBlock statusPillText, out Button pinBtn)
        {
            DockPanel dp = new DockPanel { Background = Brushes.Transparent };

            // 右侧原生风格窗口控制按钮 + 置顶图钉
            StackPanel rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            pinBtn = MakeCaptionButton("\uE718", "窗口置顶切换", false, true);
            pinBtn.Click += delegate
            {
                Topmost = !Topmost;
                _pinBtn.Foreground = Topmost ? UiFactory.AccentBlue : UiFactory.TextSecondary;
                ShowToastThreadSafe(Topmost ? "窗口已置顶" : "已取消窗口置顶", AlertSeverity.Info);
            };
            Button minBtn = MakeCaptionButton("\uE921", "最小化", false, true);
            minBtn.Click += delegate { WindowState = WindowState.Minimized; };
            Button maxBtn = MakeCaptionButton("\uE922", "最大化 / 还原", false, true);
            maxBtn.Click += delegate { WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized; };
            Button closeBtn = MakeCaptionButton("\uE8BB", "关闭", true, true);
            closeBtn.Click += delegate { Close(); };

            rightBtns.Children.Add(pinBtn);
            rightBtns.Children.Add(minBtn);
            rightBtns.Children.Add(maxBtn);
            rightBtns.Children.Add(closeBtn);
            DockPanel.SetDock(rightBtns, Dock.Right);
            dp.Children.Add(rightBtns);

            // 左侧：当前页小图标 + 页名 + 精简状态徽章
            StackPanel left = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18, 0, 0, 0)
            };
            pageGlyph = UiFactory.CreateGlyph("\uE80F", 13, UiFactory.TextSecondary);
            pageGlyph.Margin = new Thickness(0, 0, 8, 0);
            pageName = new TextBlock
            {
                Text = "总览",
                FontSize = 12.5,
                Foreground = UiFactory.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };

            statusPillText = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Foreground = UiFactory.AccentAmber,
                VerticalAlignment = VerticalAlignment.Center
            };
            statusPill = new Border
            {
                Background = UiFactory.FreezeAlphaBrush(26, 251, 191, 36),
                BorderBrush = UiFactory.FreezeAlphaBrush(70, 251, 191, 36),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(14, 0, 0, 0),
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,
                Child = statusPillText
            };
            WindowChrome.SetIsHitTestVisibleInChrome(statusPill, true);
            statusPill.MouseLeftButtonDown += delegate
            {
                if (!_coord.IsAdministrator) RequestElevateRestart();
                else if (_coord.IsSimulationMode) _coord.SetForceSimulationMode(false);
                else SwitchPage("diag");
            };

            left.Children.Add(pageGlyph);
            left.Children.Add(pageName);
            left.Children.Add(statusPill);
            dp.Children.Add(left);

            return new Border { Background = Brushes.Transparent, Child = dp };
        }

        private Button MakeCaptionButton(string glyph, string tip, bool isClose, bool isIconFont)
        {
            Button b = new Button
            {
                Content = glyph,
                ToolTip = tip,
                Width = 44,
                Height = 40,
                Background = Brushes.Transparent,
                Foreground = UiFactory.TextSecondary,
                BorderThickness = new Thickness(0),
                FontFamily = isIconFont ? UiFactory.IconFont : UiFactory.UiFont,
                FontSize = 10.5,
                Cursor = Cursors.Hand
            };
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            b.MouseEnter += delegate
            {
                b.Background = isClose ? UiFactory.FreezeBrush(0xC4, 0x2B, 0x1C) : UiFactory.FreezeAlphaBrush(20, 255, 255, 255);
                b.Foreground = Brushes.White;
            };
            b.MouseLeave += delegate
            {
                b.Background = Brushes.Transparent;
                b.Foreground = (b == _pinBtn && Topmost) ? UiFactory.AccentBlue : UiFactory.TextSecondary;
            };
            return b;
        }

        private Border BuildCompactRail(out TextBlock sidebarTempText)
        {
            DockPanel rail = new DockPanel { Background = Brushes.Transparent };

            // 顶部：原版 OMEN 渐变双菱形 SVG Logo (完全复用 OmenXHub MainWindow.xaml)
            Viewbox logoBox = new Viewbox { Width = 36, Height = 36, Margin = new Thickness(0, 10, 0, 14), HorizontalAlignment = HorizontalAlignment.Center };
            Canvas logoCanvas = new Canvas { Width = 100, Height = 100 };
            LinearGradientBrush grad = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.79),
                EndPoint = new Point(0.98, 0.39)
            };
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x55, 0xE1), 0.0));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x04, 0x02), 0.46));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xB4, 0x02), 1.0));
            grad.Freeze();
            logoCanvas.Children.Add(new Path { Fill = grad, Data = Geometry.Parse("M 3 47 L 50 3 L 97 47 L 70 47 L 50 30 L 30 47 Z") });
            logoCanvas.Children.Add(new Path { Fill = grad, Data = Geometry.Parse("M 3 53 L 50 97 L 97 53 L 70 53 L 50 70 L 30 53 Z") });
            logoBox.Child = logoCanvas;
            DockPanel.SetDock(logoBox, Dock.Top);
            rail.Children.Add(logoBox);

            // 底部：紧凑实时温度脚标 (1:1 OmenXHub 左下角)
            StackPanel foot = new StackPanel { Margin = new Thickness(4, 0, 4, 14), HorizontalAlignment = HorizontalAlignment.Center };
            foot.Children.Add(UiFactory.CreateGlyph("\uE9CA", 13, UiFactory.TextMuted));
            sidebarTempText = new TextBlock
            {
                Text = "CPU --°C\nGPU --°C",
                FontSize = 10.5,
                Foreground = UiFactory.TextMuted,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
                LineHeight = 15
            };
            foot.Children.Add(sidebarTempText);
            DockPanel.SetDock(foot, Dock.Bottom);
            rail.Children.Add(foot);

            // 中部：紧凑图标导航项（8 项全齐，对标 OmenXHub）
            StackPanel navStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
            AddRailItem(navStack, "dash", "\uE80F", "总览");
            AddRailItem(navStack, "fan", "\uE9D9", "风扇");
            AddRailItem(navStack, "perf", "\uEC4A", "性能");
            AddRailItem(navStack, "gpu", "\uE7F4", "显卡电池");
            AddRailItem(navStack, "auto", "\uE945", "自动化");
            AddRailItem(navStack, "light", "\uEA80", "灯光");
            AddRailItem(navStack, "tools", "\uE712", "工具箱");
            AddRailItem(navStack, "diag", "\uE713", "设置");
            rail.Children.Add(navStack);

            return new Border { Background = Brushes.Transparent, Child = rail };
        }

        private void AddRailItem(StackPanel container, string key, string glyph, string label)
        {
            Grid g = new Grid { Height = 50 };
            Border ind = new Border
            {
                Width = 3,
                Height = 18,
                CornerRadius = new CornerRadius(1.5),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            g.Children.Add(ind);

            StackPanel center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            TextBlock ic = UiFactory.CreateGlyph(glyph, 18, UiFactory.TextPrimary);
            TextBlock lbl = new TextBlock
            {
                Text = label,
                FontSize = 10,
                Foreground = UiFactory.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            };
            center.Children.Add(ic);
            center.Children.Add(lbl);
            g.Children.Add(center);

            Border tile = new Border
            {
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(6, 2, 6, 2),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = new object[] { ind, ic, lbl },
                Child = g
            };
            tile.MouseEnter += delegate
            {
                if (_activePageKey != key) tile.Background = UiFactory.FreezeAlphaBrush(14, 255, 255, 255);
            };
            tile.MouseLeave += delegate { UpdateNavStyles(); };
            tile.MouseLeftButtonDown += delegate { SwitchPage(key); };

            container.Children.Add(tile);
            _navButtons[key] = tile;
        }

        public void SwitchPage(string key)
        {
            if (!_pages.ContainsKey(key)) return;
            _activePageKey = key;
            UIElement page = _pages[key];
            _pageHost.Content = page;

            _titlePageName.Text = _pageTitles[key];
            _titlePageGlyph.Text = _pageGlyphs[key];

            // 轻微平滑 Windows 11 页面切换动效 (160ms)
            TranslateTransform tt = new TranslateTransform(0, 6);
            page.RenderTransform = tt;
            page.Opacity = 0;
            DoubleAnimation slide = new DoubleAnimation(6, 0, new Duration(TimeSpan.FromMilliseconds(160)));
            slide.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.YProperty, slide);
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(150))));

            if (key == "perf") _perfPage.SyncFromPreset();
            else if (key == "fan") _fanPage.SyncFromPreset();
            else if (key == "gpu") _gpuBatPage.SyncFromPreset();
            else if (key == "diag") _diagPage.RefreshLogs();

            UpdateNavStyles();
            ApplyTelemetryToUi(_coord.Latest);
        }

        private void UpdateNavStyles()
        {
            foreach (KeyValuePair<string, Border> kv in _navButtons)
            {
                bool active = (kv.Key == _activePageKey);
                kv.Value.Background = active ? UiFactory.FreezeBrush(0x2E, 0x2E, 0x2E) : Brushes.Transparent;
                object[] parts = kv.Value.Tag as object[];
                if (parts != null && parts.Length == 3)
                {
                    Border ind = parts[0] as Border;
                    TextBlock ic = parts[1] as TextBlock;
                    TextBlock lbl = parts[2] as TextBlock;
                    if (ind != null) ind.Background = active ? UiFactory.AccentBlue : Brushes.Transparent;
                    if (ic != null) ic.Foreground = active ? UiFactory.AccentBlue : UiFactory.TextPrimary;
                    if (lbl != null)
                    {
                        lbl.Foreground = active ? UiFactory.AccentBlue : UiFactory.TextSecondary;
                        lbl.Visibility = active ? Visibility.Collapsed : Visibility.Visible; // 1:1 OmenXHub 选中态聚焦大图标
                    }
                }
            }
        }

        private void OnTelemetryUpdated(TelemetrySnapshot snap)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<TelemetrySnapshot>(ApplyTelemetryToUi), snap);
                return;
            }
            ApplyTelemetryToUi(snap);
        }

        private void ApplyTelemetryToUi(TelemetrySnapshot s)
        {
            if (s == null) return;

            _sidebarTempText.Text = string.Format("CPU {0}°C\nGPU {1}°C", s.CpuTempC, s.GpuAvailable ? s.GpuTempC : 0);

            if (s.ThermalOverrideActive)
            {
                _statusPill.Visibility = Visibility.Visible;
                _statusPill.Background = UiFactory.FreezeAlphaBrush(38, 239, 68, 68);
                _statusPill.BorderBrush = UiFactory.AccentCrimson;
                _statusPillText.Foreground = UiFactory.AccentCrimson;
                _statusPillText.Text = "高温保护已接管风扇";
            }
            else if (s.IsSimulationMode)
            {
                _statusPill.Visibility = Visibility.Visible;
                _statusPill.Background = UiFactory.FreezeAlphaBrush(26, 251, 191, 36);
                _statusPill.BorderBrush = UiFactory.FreezeAlphaBrush(80, 251, 191, 36);
                _statusPillText.Foreground = UiFactory.AccentAmber;
                _statusPillText.Text = s.IsAdministrator ? "模拟模式 · 点击切回实机" : "模拟模式 · 点击提权实机";
            }
            else
            {
                _statusPill.Visibility = Visibility.Collapsed; // 实机正常时标题栏极简纯净，不堆砌噪音标签
            }

            if (_activePageKey == "dash") _dashPage.UpdateTelemetry(s, _coord.History);
            else if (_activePageKey == "fan") _fanPage.UpdateTelemetry(s);
            else if (_activePageKey == "perf") _perfPage.UpdateTelemetry(s);
            else if (_activePageKey == "gpu") _gpuBatPage.UpdateTelemetry(s);
            else if (_activePageKey == "auto") _autoPage.UpdateTelemetry(s);
            else if (_activePageKey == "light") _lightPage.UpdateTelemetry(s);
            else if (_activePageKey == "tools") _toolsPage.UpdateTelemetry(s);
            else if (_activePageKey == "diag") _diagPage.UpdateTelemetry(s);
        }

        public void ShowToastThreadSafe(string msg, AlertSeverity sev)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string, AlertSeverity>(ShowToastThreadSafe), msg, sev);
                return;
            }
            _toastHost.ShowToast(msg, sev);
        }

        private void OnOmenKeyToggleWindow()
        {
            Dispatcher.BeginInvoke(new Action(ToggleVisible));
        }

        public void ToggleVisible()
        {
            if (IsVisible && WindowState != WindowState.Minimized) Hide();
            else ShowAndFocus();
        }

        public void ShowAndFocus()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        public void AllowRealCloseAndExit()
        {
            _allowRealClose = true;
            Close();
        }

        public void SetOpaqueFallbackForCapture()
        {
            _disableMicaBackdrop = true;
            Background = UiFactory.BgWindow;
            if (_shell != null) _shell.Background = UiFactory.BgWindow;
            if (_contentSurface != null) _contentSurface.Background = UiFactory.BgContent;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _activateMsgId = RegisterWindowMessage("OMEN8F06HUB_ACTIVATE_WINDOW");
            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null) _hwndSource.AddHook(WndProcHook);
            SyncGlobalHotkeys(hwnd);

            try
            {
                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = 2; // DWMWCP_ROUND (Windows 11 真圆角 + 原生阴影)
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                if (!_disableMicaBackdrop)
                {
                    MARGINS m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    DwmExtendFrameIntoClientArea(hwnd, ref m);
                    int mica = 2; // DWMSBT_MAINWINDOW (真 Windows 11 Mica 云母材质)
                    int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int));
                    if (hr == 0 && _hwndSource != null && _hwndSource.CompositionTarget != null)
                    {
                        _hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
                        Background = Brushes.Transparent;
                        if (_shell != null) _shell.Background = Brushes.Transparent;
                        if (_contentSurface != null) _contentSurface.Background = UiFactory.FreezeAlphaBrush(214, 34, 34, 34);
                    }
                }
            }
            catch { }
        }

        private void OnOverlayConfigSyncHotkeys()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnOverlayConfigSyncHotkeys));
                return;
            }
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) SyncGlobalHotkeys(hwnd);
        }

        private void SyncGlobalHotkeys(IntPtr hwnd)
        {
            if (_disableMicaBackdrop || hwnd == IntPtr.Zero) return;
            UnregisterAllHotkeys(hwnd);
            if (_coord.Config.Overlay == null || !_coord.Config.Overlay.GlobalHotkeysEnabled) return;

            uint mods = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
            RegisterHotKey(hwnd, HK_TOGGLE_OVERLAY, mods, 0x4F); // O
            RegisterHotKey(hwnd, HK_FAN_UP, mods, 0x26);         // Up
            RegisterHotKey(hwnd, HK_FAN_DOWN, mods, 0x28);       // Down
            RegisterHotKey(hwnd, HK_FAN_MAXCOOL, mods, 0x46);    // F
            RegisterHotKey(hwnd, HK_CYCLE_PRESET, mods, 0x50);   // P
            _hotkeysRegistered = true;
        }

        private void UnregisterAllHotkeys(IntPtr hwnd)
        {
            if (!_hotkeysRegistered || hwnd == IntPtr.Zero) return;
            try
            {
                UnregisterHotKey(hwnd, HK_TOGGLE_OVERLAY);
                UnregisterHotKey(hwnd, HK_FAN_UP);
                UnregisterHotKey(hwnd, HK_FAN_DOWN);
                UnregisterHotKey(hwnd, HK_FAN_MAXCOOL);
                UnregisterHotKey(hwnd, HK_CYCLE_PRESET);
            }
            catch { }
            _hotkeysRegistered = false;
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_activateMsgId != 0 && (uint)msg == _activateMsgId)
            {
                ShowAndFocus();
                handled = true;
            }
            else if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == HK_TOGGLE_OVERLAY)
                {
                    _coord.SetOverlayEnabled(!_coord.Config.Overlay.Enabled);
                    handled = true;
                }
                else if (id == HK_FAN_UP)
                {
                    _coord.AdjustFanSpeedStep(5);
                    handled = true;
                }
                else if (id == HK_FAN_DOWN)
                {
                    _coord.AdjustFanSpeedStep(-5);
                    handled = true;
                }
                else if (id == HK_FAN_MAXCOOL)
                {
                    _coord.ToggleMaxCoolFan();
                    handled = true;
                }
                else if (id == HK_CYCLE_PRESET)
                {
                    _coord.CycleNextPreset();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void RequestElevateRestart()
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                ProcessStartInfo psi = new ProcessStartInfo(exe)
                {
                    Arguments = "--wait-single-instance --unlock-live",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                if (_exitApplication != null) _exitApplication();
            }
            catch (Win32Exception)
            {
                ShowToastThreadSafe("已取消管理员 UAC 提权，继续保留在模拟模式", AlertSeverity.Info);
            }
            catch (Exception ex)
            {
                ShowToastThreadSafe("拉起提权进程失败: " + ex.Message, AlertSeverity.Danger);
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_allowRealClose && _coord.Config.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                if (_onMinimizedToTray != null) _onMinimizedToTray();
                return;
            }
            if (_hwndSource != null)
            {
                UnregisterAllHotkeys(_hwndSource.Handle);
                try { _hwndSource.RemoveHook(WndProcHook); } catch { }
                _hwndSource = null;
            }
            _coord.TelemetryUpdated -= OnTelemetryUpdated;
            _coord.NotificationRaised -= ShowToastThreadSafe;
            _coord.OmenKeyTriggered -= OnOmenKeyToggleWindow;
            _coord.OverlayConfigChanged -= OnOverlayConfigSyncHotkeys;
            base.OnClosing(e);
        }
    }
}
