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
using AXION.Models;
using AXION.Services;
using AXION.UI.Controls;
using AXION.UI.Pages;
using AXION.UI.Theme;

namespace AXION.UI
{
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

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private readonly Grid _shell;
        private bool _capture;
        private readonly Dictionary<string,Button> _nav = new Dictionary<string,Button>();
        private readonly TextBlock _power = Graphite.Label("",14,UiFactory.TextSecondary);
        private readonly TextBlock _battery = Graphite.Label("",13);
        private readonly TextBlock _status = Graphite.Label("",13.5);
        private readonly TextBlock _heading = Graphite.Label("",27,null,true);
        private readonly Button _statusButton = new Button();
        private readonly Border _indicator = new Border { Width=3, Height=30, Background=Graphite.Red, CornerRadius=new CornerRadius(2), HorizontalAlignment=HorizontalAlignment.Left, VerticalAlignment=VerticalAlignment.Top, IsHitTestVisible=false };
        private readonly List<FrameworkElement> _collapse = new List<FrameworkElement>();
        private readonly Grid _rail = new Grid();
        private bool _compact;

        private readonly HardwareCoordinator _coord;
        private readonly Action _exitApplication;
        private readonly Action _onMinimizedToTray;
        private uint _activateMsgId;
        private HwndSource _hwndSource;

        private readonly ContentControl _pageHost;
        private readonly ToastHost _toastHost;
        private readonly Button _pinBtn;
        private readonly Dictionary<string, string> _pageTitles = new Dictionary<string, string>();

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
        private string _previousPreset;
        private bool _allowRealClose = false;

        public MainWindow(HardwareCoordinator coord, Action exitApplication, Action onMinimizedToTray = null)
        {
            _coord = coord;
            _exitApplication = exitApplication;
            _onMinimizedToTray = onMinimizedToTray;

            Title = "AXION";
            Width = Math.Min(1240, SystemParameters.WorkArea.Width - 24);
            Height = Math.Min(800, SystemParameters.WorkArea.Height - 24);
            MinWidth = 860;
            MinHeight = 570;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            Background = UiFactory.BgWindow;
            Foreground = UiFactory.TextPrimary;
            FontFamily = UiFactory.UiFont;
            SnapsToDevicePixels = true;

            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 54,
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(8),
                GlassFrameThickness = new Thickness(0),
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

            UseLayoutRounding = true;
            _shell = Graphite.Columns(208,0);
            _shell.Background = UiFactory.BgWindow;
            _shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(74) });
            _shell.RowDefinitions.Add(new RowDefinition());
            Border rail = new Border { Child = _rail, BorderBrush = Graphite.Line, Background = UiFactory.BgSidebar,
                BorderThickness = new Thickness(0,0,1,0), Padding = new Thickness(10,0,10,12) };
            Grid.SetRowSpan(rail,2); Graphite.Put(_shell,rail);
            _pinBtn = MakeCaptionButton("\uE718", "窗口置顶切换", false, true);
            Graphite.Put(_shell,BuildHeader(),1);
            Grid contentLayer = new Grid { ClipToBounds=true };
            _pageHost = new ContentControl { HorizontalContentAlignment=HorizontalAlignment.Stretch, VerticalContentAlignment=VerticalAlignment.Stretch };
            _toastHost = new ToastHost();
            contentLayer.Children.Add(_pageHost);
            contentLayer.Children.Add(_toastHost);
            Graphite.Put(_shell,contentLayer,1,1);
            Content = _shell;

            // 初始化 8 大页面
            _dashPage = new DashboardPage(_coord, ShowToastThreadSafe);
            if (_coord.Advanced) _fanPage = new FanThermalPage(_coord, ShowToastThreadSafe);
            if (_coord.Advanced) _perfPage = new PerformancePage(_coord, ShowToastThreadSafe);
            if (_coord.Advanced) _gpuBatPage = new GpuBatteryPage(_coord, ShowToastThreadSafe);
            if (_coord.Advanced) _autoPage = new AutomationPage(_coord, ShowToastThreadSafe);
            _lightPage = new LightingToolsPage(_coord, ShowToastThreadSafe);
            if (_coord.Advanced) _toolsPage = new ToolboxPage(_coord, ShowToastThreadSafe);
            _diagPage = new DiagnosticsPage(_coord, ShowToastThreadSafe, RequestElevateRestart, RequestAccessRestart, _exitApplication);

            _rail.RowDefinitions.Add(new RowDefinition { Height=new GridLength(96) });
            _rail.RowDefinitions.Add(new RowDefinition());
            _rail.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            StackPanel links = new StackPanel();
            Graphite.Put(_rail,links,0,1);
            AddPage(links,"dash","系统总览",_dashPage);
            if (_coord.Advanced) AddPage(links,"fan","风扇控制",_fanPage);
            if (_coord.Advanced) AddPage(links,"perf","性能调节",_perfPage);
            if (_coord.Advanced) AddPage(links,"gpu","显卡与电池",_gpuBatPage);
            if (_coord.Advanced) AddPage(links,"auto","自动化",_autoPage);
            AddPage(links,"light",BoardProfileRegistry.Active.LightingNavTitle,_lightPage);
            if (_coord.Advanced) AddPage(links,"tools","工具箱",_toolsPage);
            StackPanel footer = new StackPanel();
            Graphite.Put(_rail,footer,0,2);
            BuildBrand(footer);
            AddPage(footer,"diag",_coord.Advanced ? "设置与诊断" : "设置",_diagPage);
            Grid.SetRowSpan(_indicator,3); Graphite.Put(_rail,_indicator);
            SizeChanged += delegate { Adapt(); };
            Loaded += delegate
            {
                Adapt(); MoveMarker(false);
                if (_coord.TakeConsentNotice())
                    ShowToastThreadSafe("使用条款已更新，已暂时切换到普通模式。高级配置仍保留，请在「设置」中重新同意后开启。", AlertSeverity.Warning);
            };
            Adapt();
            SwitchPage("dash");

            _coord.TelemetryUpdated += OnTelemetryUpdated;
            _coord.NotificationRaised += ShowToastThreadSafe;
            _coord.OmenKeyTriggered += OnOmenKeyToggleWindow;
            _coord.OverlayConfigChanged += OnOverlayConfigSyncHotkeys;

            ApplyTelemetryToUi(_coord.Latest);
        }

        private DockPanel BuildHeader()
        {
            DockPanel dp = new DockPanel { Background=Brushes.Transparent, Margin = new Thickness(25,0,6,0) };
            StackPanel rightBtns = Graphite.Row();
            _pinBtn.Click += delegate
            {
                Topmost = !Topmost;
                _pinBtn.Foreground = Topmost ? Graphite.Red : UiFactory.TextSecondary;
                ShowToastThreadSafe(Topmost ? "窗口已置顶" : "已取消窗口置顶", AlertSeverity.Info);
            };
            Button minBtn = MakeCaptionButton("\uE921", "最小化", false, true);
            minBtn.Click += delegate { WindowState = WindowState.Minimized; };
            Button maxBtn = MakeCaptionButton("\uE922", "最大化 / 还原", false, true);
            maxBtn.Click += delegate { WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized; };
            Button closeBtn = MakeCaptionButton("\uE8BB", "关闭", true, true);
            closeBtn.Click += delegate { Close(); };

            StateChanged += delegate { maxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922"; };
            StackPanel power = Graphite.Row();
            power.Children.Add(Graphite.Icon("plug",18));
            _power.Margin=new Thickness(7,0,18,0);
            power.Children.Add(_power);
            power.Children.Add(Graphite.Icon("battery",21));
            _battery.Margin=new Thickness(7,0,18,0);
            power.Children.Add(_battery);
            rightBtns.Children.Add(power);
            rightBtns.Children.Add(new Border { Width=1, Height=18, Margin=new Thickness(0,0,6,0), Background=Graphite.Line });
            rightBtns.Children.Add(_pinBtn);
            rightBtns.Children.Add(minBtn);
            rightBtns.Children.Add(maxBtn);
            rightBtns.Children.Add(closeBtn);
            DockPanel.SetDock(rightBtns,Dock.Right);
            dp.Children.Add(rightBtns);
            _statusButton.Style=UiFactory.GetStyle("PlainButton");
            _statusButton.Content=_status;
            _statusButton.Margin=new Thickness(10,0,0,0);
            _statusButton.Padding=new Thickness(9,5,9,5);
            _statusButton.Click+=delegate { SwitchPage("diag"); };
            WindowChrome.SetIsHitTestVisibleInChrome(_statusButton,true);
            var left=Graphite.Row();
            left.Children.Add(_heading);
            left.Children.Add(_statusButton);
            dp.Children.Add(left);
            return dp;
        }

        private Button MakeCaptionButton(string glyph, string tip, bool isClose, bool isIconFont)
        {
            Button b = new Button
            {
                Content = glyph, Style=UiFactory.GetStyle("PlainButton"),
                ToolTip = tip,
                Width = 41,
                Height = 40,
                Background = Brushes.Transparent,
                Foreground = UiFactory.TextSecondary,
                BorderThickness = new Thickness(0),
                FontFamily = isIconFont ? UiFactory.IconFont : UiFactory.UiFont,
                FontSize = 12,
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
                b.Foreground = (b == _pinBtn && Topmost) ? Graphite.Red : UiFactory.TextSecondary;
            };
            return b;
        }

        private void BuildBrand(StackPanel footer)
        {
            var brand = Graphite.Row();
            brand.HorizontalAlignment = HorizontalAlignment.Center;
            var mark=new System.Windows.Media.Imaging.BitmapImage();
            using (var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("AXION.Mark.png"))
            {
                mark.BeginInit(); mark.StreamSource=stream;
                mark.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; mark.EndInit(); mark.Freeze();
            }
            brand.Children.Add(new System.Windows.Controls.Image { Source=mark, Width=44, Height=44 });
            StackPanel text = new StackPanel { Margin = new Thickness(10,0,0,0) };
            var logo=Graphite.Label("A X I O N",23,null,true);
            logo.FontFamily = new FontFamily("Segoe UI");
            logo.FontWeight=FontWeights.Bold;
            text.Children.Add(logo);
            text.Children.Add(Graphite.Label("SYSTEM CONTROL",10.5,UiFactory.TextMuted));
            brand.Children.Add(text);
            _collapse.Add(text);
            Graphite.Put(_rail,brand);
            var device=Graphite.Row();
            device.Margin=new Thickness(16,17,0,18);
            device.Children.Add(Graphite.Icon("laptop",25));
            var model=new StackPanel { Margin=new Thickness(13,0,0,0) };
            model.Children.Add(Graphite.Label(BoardProfileRegistry.Active.DeviceLabel,15,null,true));
            model.Children.Add(Graphite.Label(BoardProfileRegistry.Active.SidebarBadge,13,UiFactory.TextMuted));
            device.Children.Add(model);
            var panel=new Border { BorderThickness=new Thickness(0,1,0,0), BorderBrush=Graphite.Line, Child=device };
            _collapse.Add(panel); footer.Children.Add(panel);
        }

        private void AddPage(StackPanel list,string key,string title,UIElement page)
        {
            _pages.Add(key,page); _pageTitles.Add(key,title);
            var line = Graphite.Row();
            var icon = Graphite.Icon(key,22);
            line.Children.Add(icon);
            var text = Graphite.Label(title,16);
            text.Margin=new Thickness(16,0,0,0);
            _collapse.Add(text);
            line.Children.Add(text);
            var b=Graphite.Button(title,"PlainButton",delegate { SwitchPage(key); });
            b.Content=line; b.ToolTip=title;
            System.Windows.Automation.AutomationProperties.SetName(b,title);
            b.Height=48; b.Margin=new Thickness(0,1,0,1);
            b.Padding=new Thickness(17,0,0,0);
            b.HorizontalContentAlignment=HorizontalAlignment.Left;
            b.Background=new SolidColorBrush(Colors.Transparent);
            WindowChrome.SetIsHitTestVisibleInChrome(b,true);
            _nav.Add(key,b); list.Children.Add(b);
        }

        private void Adapt()
        {
            double width=ActualWidth>0 ? ActualWidth : Width;
            _compact=width<1040;
            _shell.ColumnDefinitions[0].Width=new GridLength(_compact?74:width<1130?177:208);
            foreach(var element in _collapse) element.Visibility=_compact ? Visibility.Collapsed : Visibility.Visible;
            foreach(var b in _nav.Values)
            {
                b.Padding=new Thickness(_compact ? 0 : 17,0,0,0);
                b.HorizontalContentAlignment=_compact?HorizontalAlignment.Center:HorizontalAlignment.Left;
                b.Height=ActualHeight<628 ? 41 : 48;
            }
            double available=width-_shell.ColumnDefinitions[0].Width.Value;
            double zoom=Math.Min(1,available/925);
            foreach (var p in _pages)
            {
                if (p.Key=="dash") continue;
                var content=(FrameworkElement)((ScrollViewer)p.Value).Content;
                if (content!=null) content.LayoutTransform=new ScaleTransform(zoom,zoom);
            }
            _shell.RowDefinitions[0].Height=new GridLength(ActualHeight<680?62:74);
            Dispatcher.BeginInvoke(new Action(delegate { MoveMarker(false); }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void MoveMarker(bool animate)
        {
            var b=_nav[_activePageKey];
            if (!b.IsLoaded) return;
            double y=b.TranslatePoint(new Point(0,(b.ActualHeight-_indicator.Height)/2),_rail).Y;
            var transform = _indicator.RenderTransform as TranslateTransform;
            if (transform==null) _indicator.RenderTransform=transform=new TranslateTransform(0,y);
            double old=transform.Y;
            transform.Y=y;
            transform.BeginAnimation(TranslateTransform.YProperty,animate ? Motion.Tween(old,y,340) : null);
        }

        public void SwitchPage(string key)
        {
            if (!_pages.ContainsKey(key)) return;
            string previous=_activePageKey;
            _activePageKey=key;
            UIElement page=_pages[key];
            _pageHost.Content=page;
            _heading.Text=_pageTitles[key];
            if (previous!=key) Motion.Reveal(_heading,0,5);
            if (key=="perf") _perfPage.SyncFromPreset();
            else if (key=="fan") _fanPage.SyncFromPreset();
            else if (key=="gpu") _gpuBatPage.SyncFromPreset();
            else if (key=="diag") _diagPage.RefreshLogs();
            if (key!="dash")
            {
                var list=((ScrollViewer)page).Content as StackPanel;
                if(list!=null)
                {
                    int i=0;
                    foreach(UIElement child in list.Children)
                        Motion.Reveal(child,Math.Min(135, i++*21),10);
                }
            }
            foreach (var pair in _nav)
            {
                bool selected=pair.Key==key;
                var row=(StackPanel)pair.Value.Content;
                var glyph=(Path)((Canvas)((Viewbox)row.Children[0]).Child).Children[0];
                TextBlock text=(TextBlock)row.Children[1];
                text.Foreground=selected ? Graphite.Red : UiFactory.TextPrimary;
                glyph.Stroke=text.Foreground;
                text.FontWeight=selected ? FontWeights.Bold : FontWeights.Normal;
                var brush=(SolidColorBrush)pair.Value.Background;
                Color target=selected ? Color.FromRgb(47,27,29) : Color.FromArgb(0,47,27,29);
                Color start=brush.Color;
                brush.Color=target;
                brush.BeginAnimation(SolidColorBrush.ColorProperty, Motion.Enabled && IsLoaded ?
                    new ColorAnimation(start,target,TimeSpan.FromMilliseconds(210)) { FillBehavior=FillBehavior.Stop } : null);
            }
            MoveMarker(true);
            ApplyTelemetryToUi(_coord.Latest);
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
            if (s == null || (IsLoaded && (!IsVisible || WindowState==WindowState.Minimized))) return;

            string active=_coord.Config.ActivePresetId;
            if (_previousPreset!=active)
            {
                if (_activePageKey=="perf") _perfPage.SyncFromPreset();
                if (_activePageKey=="gpu") _gpuBatPage.SyncFromPreset();
                if (_activePageKey=="fan") _fanPage.SyncFromPreset();
                _previousPreset=active;
            }
            _power.Text=s.PowerOnline ? "已接电源" : "电池供电";
            _battery.Text=s.BatteryPercent < 0 ? "—" : s.BatteryPercent+"%";
            _status.Foreground = s.ThermalOverrideActive || !string.IsNullOrEmpty(s.LastErrorSummary) ? Graphite.Red :
                s.IsSimulationMode ? UiFactory.AccentAmber : UiFactory.AccentEmerald;
            _status.Text = "●  " + (s.IsSimulationMode ? "模拟模式" : "实机监测") +
                (s.ThermalOverrideActive ? " · 高温保护" : !string.IsNullOrEmpty(s.LastErrorSummary) ? " · 控制异常" : "");
            _statusButton.ToolTip = !string.IsNullOrEmpty(s.LastErrorSummary) ? s.LastErrorSummary : _coord.ModeDescription + "  ·  打开设置与诊断";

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
            if (!Topmost) { Topmost = true; Topmost = false; }
            Focus();
        }

        public void AllowRealCloseAndExit()
        {
            _allowRealClose = true;
            Close();
        }

        public void SetOpaqueFallbackForCapture()
        {
            _capture = true;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _activateMsgId = RegisterWindowMessage("AXION_ACTIVATE_WINDOW");
            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null) _hwndSource.AddHook(WndProcHook);
            SyncGlobalHotkeys(hwnd);

            try
            {
                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = 2; // DWMWCP_ROUND (Windows 11 真圆角 + 原生阴影)
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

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
            if (_capture || _coord.Isolated || hwnd == IntPtr.Zero) return;
            UnregisterAllHotkeys(hwnd);
            if (_coord.Config.Overlay == null || !_coord.Config.Overlay.GlobalHotkeysEnabled) return;

            uint mods = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
            if (_coord.Advanced)
            {
                RegisterHotKey(hwnd, HK_TOGGLE_OVERLAY, mods, 0x4F);
                RegisterHotKey(hwnd, HK_FAN_UP, mods, 0x26);
                RegisterHotKey(hwnd, HK_FAN_DOWN, mods, 0x28);
            }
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

        private void RequestAccessRestart()
        {
            if (_coord.Isolated) return;
            bool enabling = !_coord.Advanced;
            bool confirmed = enabling ?
                new AXION.UI.Windows.AdvancedConsentDialog(this).ShowDialog() == true :
                UiFactory.ConfirmSafetyAction(this,"关闭高级模式",
                    "重启后使用普通界面，保留高级配置。已写入设备或 Windows 的设置可能继续生效。重新开启需要再次同意免责条款。", "关闭并重启");
            if (!confirmed) return;
            try
            {
                var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName)
                {
                    Arguments = "--wait-single-instance" + (_coord.IsSimulationMode ? " --sim" : ""),
                    UseShellExecute = false
                };
                if (_coord.RestartForAccess(enabling, confirmed, delegate
                {
                    using (var child = Process.Start(start))
                        if (child == null) throw new InvalidOperationException("无法启动新会话");
                })) _exitApplication();
            }
            catch(Exception ex) { ShowToastThreadSafe(ex.Message,AlertSeverity.Danger); }
        }

        private void RequestElevateRestart()
        {
            try
            {
                if (!_coord.BoardVerified || _coord.Isolated) return;
                bool unlock = _coord.IsSimulationMode;
                if (!UiFactory.ConfirmSafetyAction(this,unlock ? "切换到实机控制" : "转入模拟模式",
                    unlock ? ("重启后将使用独立的实机配置并允许操作 " + BoardProfileRegistry.Active.BoardId + " 硬件。模拟期间的修改不会带入实机。") :
                    "将关闭硬件会话并以模拟模式重启。模拟配置单独保存。","确认重启")) return;
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                ProcessStartInfo psi = new ProcessStartInfo(exe)
                {
                    Arguments = "--wait-single-instance " + (unlock ? "--unlock-live" : "--remember-sim"),
                    UseShellExecute = true,
                    Verb = unlock ? "runas" : "open"
                };
                if (!_coord.TryRestart(delegate
                {
                    using (var next = Process.Start(psi))
                        if (next == null) throw new InvalidOperationException("无法启动新会话");
                })) return;
                if (_exitApplication != null) _exitApplication();
            }
            catch (Win32Exception)
            {
                ShowToastThreadSafe("未能重启，已保留当前会话", AlertSeverity.Info);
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
            if (!_allowRealClose && _exitApplication != null)
            {
                e.Cancel=true;
                _exitApplication();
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