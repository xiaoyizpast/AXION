using System;
using AXION.UI.Controls;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AXION.Models;
using AXION.Services;
using AXION.UI.Theme;

namespace AXION.UI.Windows
{
    /// <summary>
    /// 升级版游戏 HUD 实时温度与风扇监控浮窗：
    ///   - 支持两种布局：0=顶部精简横排条、1=经典游戏左上角竖排 HUD（CPU/GPU/双扇/IR/内存）
    ///   - 温度实时变色告警（<70°C 翠绿 / 70-84°C 琥珀 / >=85°C 炽红）
    ///   - 默认鼠标穿透不挡游戏操作；解锁点击穿透时自动展开迷你「局内风扇快调栏」(-500 / 曲线 / +500 / 强冷)
    /// </summary>
    public class FloatingOverlayWindow : Window
    {
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private readonly HardwareCoordinator _coord;
        private readonly Border _frame;
        private readonly StackPanel _horizontalPanel;
        private readonly StackPanel _verticalPanel;
        private readonly StackPanel _fanControlBar;

        // 横向控件
        private readonly TextBlock _hCpu;
        private readonly TextBlock _hGpu;
        private readonly TextBlock _hFan;
        private readonly TextBlock _hIr;

        // 竖向 HUD 控件
        private readonly TextBlock _vHeader;
        private readonly TextBlock _vCpuTemp;
        private readonly TextBlock _vCpuDetail;
        private readonly TextBlock _vGpuTemp;
        private readonly TextBlock _vGpuDetail;
        private readonly TextBlock _vFanVal;
        private readonly TextBlock _vIrRamVal;

        public FloatingOverlayWindow(HardwareCoordinator coord)
        {
            _coord = coord;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = new FontFamily("Consolas, Segoe UI Variable Display, Microsoft YaHei UI");

            _frame = new Border
            {
                Background = UiFactory.FreezeAlphaBrush(208, 16, 18, 22),
                BorderBrush = UiFactory.FreezeAlphaBrush(48, 255, 255, 255),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8)
            };

            StackPanel outer = new StackPanel();

            // 1. 横向精简条
            _horizontalPanel = new StackPanel { Orientation = Orientation.Horizontal };
            _hCpu = MakeSeg(UiFactory.AccentBlue);
            _hGpu = MakeSeg(UiFactory.AccentEmerald);
            _hFan = MakeSeg(UiFactory.TextPrimary);
            _hIr = MakeSeg(UiFactory.TextSecondary);
            _horizontalPanel.Children.Add(_hCpu);
            _horizontalPanel.Children.Add(MakeSep());
            _horizontalPanel.Children.Add(_hGpu);
            _horizontalPanel.Children.Add(MakeSep());
            _horizontalPanel.Children.Add(_hFan);
            _horizontalPanel.Children.Add(MakeSep());
            _horizontalPanel.Children.Add(_hIr);
            outer.Children.Add(_horizontalPanel);

            // 2. 经典游戏竖排 HUD (RTSS 风格)
            _verticalPanel = new StackPanel { MinWidth = 216 };
            _vHeader = new TextBlock
            {
                Text = "AXION HUD",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiFactory.AccentBlue,
                Margin = new Thickness(0, 0, 0, 4)
            };
            _verticalPanel.Children.Add(_vHeader);
            _vCpuTemp = AddHudRow(_verticalPanel, "CPU", out _vCpuDetail);
            _vGpuTemp = AddHudRow(_verticalPanel, "GPU", out _vGpuDetail);
            _vFanVal = AddHudSingleRow(_verticalPanel, "FAN");
            _vIrRamVal = AddHudSingleRow(_verticalPanel, "SYS");
            outer.Children.Add(_verticalPanel);

            // 3. 解锁点击穿透时显示的迷你风扇微调栏
            _fanControlBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 7, 0, 0),
                Visibility = Visibility.Collapsed
            };
            if (_coord.Advanced) _fanControlBar.Children.Add(MakeHudBtn("-500", delegate { _coord.AdjustFanSpeedStep(-5); }));
            if (_coord.Advanced) _fanControlBar.Children.Add(MakeHudBtn("+500", delegate { _coord.AdjustFanSpeedStep(5); }));
            _fanControlBar.Children.Add(MakeHudBtn("强冷/自动", delegate { _coord.ToggleMaxCoolFan(); }));
            _fanControlBar.Children.Add(MakeHudBtn("横/竖", delegate
            {
                _coord.Config.Overlay.LayoutMode = (_coord.Config.Overlay.LayoutMode == 0) ? 1 : 0;
                _coord.SaveConfigQuiet();
                ApplyOverlayConfig();
            }));
            outer.Children.Add(_fanControlBar);

            _frame.Child = outer;
            Content = _frame;

            MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (!_coord.Config.Overlay.ClickThrough && e.LeftButton == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };
        }

        public void ApplyOverlayConfig()
        {
            OverlayConfig oc = _coord.Config.Overlay;
            if (oc == null || !oc.Enabled)
            {
                Hide();
                return;
            }

            bool isVert = (oc.LayoutMode == 1);
            _horizontalPanel.Visibility = isVert ? Visibility.Collapsed : Visibility.Visible;
            _verticalPanel.Visibility = isVert ? Visibility.Visible : Visibility.Collapsed;
            _fanControlBar.Visibility = oc.ClickThrough ? Visibility.Collapsed : Visibility.Visible;

            double fs = oc.FontSize;
            _hCpu.FontSize = fs; _hGpu.FontSize = fs; _hFan.FontSize = fs; _hIr.FontSize = fs;
            _vCpuTemp.FontSize = fs; _vCpuDetail.FontSize = Math.Max(10, fs - 1.5);
            _vGpuTemp.FontSize = fs; _vGpuDetail.FontSize = Math.Max(10, fs - 1.5);
            _vFanVal.FontSize = Math.Max(10, fs - 1);
            _vIrRamVal.FontSize = Math.Max(10, fs - 1.5);

            Opacity = Math.Max(0.4, Math.Min(1.0, oc.OpacityPct / 100.0));

            if (!IsVisible) Show();
            ApplyExStyle(oc.ClickThrough);
            UpdateLayout();
            PositionToCorner(oc.Position);
            UpdateTelemetry(_coord.Latest);
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null || !IsVisible) return;

            Brush cpuBr = TempBrush(s.CpuTempC, 72, 86);
            Brush gpuBr = TempBrush(s.GpuAvailable ? s.GpuTempC : 40, 68, 82);
            PresetProfile cur = _coord.Config.GetActivePreset();
            string fanModeTag = ((FanControlMode)cur.FanModeInt == FanControlMode.ManualFixed) ? "手动" : "曲线";
            if (s.ThermalOverrideActive) fanModeTag = "高温接管!";

            // 横排
            _hCpu.Foreground = cpuBr;
            _hCpu.Text = string.Format("CPU {0}°C {1:F0}W {2:F1}G", s.CpuTempC, s.CpuPackageWatts, s.CpuEstFreqMhz / 1000.0);
            _hGpu.Foreground = gpuBr;
            _hGpu.Text = s.GpuAvailable
                ? string.Format("GPU {0}°C {1:F0}W {2}M", s.GpuTempC, s.GpuPowerWatts, s.GpuCoreClockMhz)
                : "GPU 休眠";
            _hFan.Text = string.Format("FAN {0}/{1} ({2})", s.FanCpuRpm, s.FanGpuRpm, fanModeTag);
            _hIr.Text = string.Format("IR {0}°C · RAM {1}%", s.IrTempC, s.RamUsagePct);

            // 竖排 HUD
            _vHeader.Text = string.Format("{0} · {1}", cur.Name, fanModeTag);
            _vHeader.Foreground = s.ThermalOverrideActive ? UiFactory.AccentCrimson : UiFactory.AccentBlue;
            _vCpuTemp.Foreground = cpuBr;
            _vCpuTemp.Text = string.Format("{0}°C", s.CpuTempC);
            _vCpuDetail.Text = string.Format("{0:F0}W  {1:F1}GHz  {2:F0}%", s.CpuPackageWatts, s.CpuEstFreqMhz / 1000.0, s.CpuUsagePct);

            _vGpuTemp.Foreground = gpuBr;
            _vGpuTemp.Text = s.GpuAvailable ? string.Format("{0}°C", s.GpuTempC) : "--";
            _vGpuDetail.Text = s.GpuAvailable
                ? string.Format("{0:F0}W  {1}MHz  {2}%", s.GpuPowerWatts, s.GpuCoreClockMhz, s.GpuUsagePct)
                : "休眠 / 核显";

            _vFanVal.Text = string.Format("{0} / {1} RPM", s.FanCpuRpm, s.FanGpuRpm);
            _vIrRamVal.Text = string.Format("IR {0}°C · RAM {1}% ({2:F1}G)", s.IrTempC, s.RamUsagePct, s.RamUsedGb);
        }

        private static Brush TempBrush(int tempC, int warnC, int hotC)
        {
            if (tempC >= hotC) return UiFactory.AccentCrimson;
            if (tempC >= warnC) return UiFactory.AccentAmber;
            return UiFactory.AccentEmerald;
        }

        private void PositionToCorner(int pos)
        {
            Rect wa = SystemParameters.WorkArea;
            double w = ActualWidth > 20 ? ActualWidth : 240;
            double h = ActualHeight > 10 ? ActualHeight : 110;
            const double pad = 16;
            if (pos == 1) { Left = wa.Right - w - pad; Top = wa.Top + pad; }
            else if (pos == 2) { Left = wa.Left + pad; Top = wa.Bottom - h - pad; }
            else if (pos == 3) { Left = wa.Right - w - pad; Top = wa.Bottom - h - pad; }
            else { Left = wa.Left + pad; Top = wa.Top + pad; }
        }

        private void ApplyExStyle(bool clickThrough)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int style = GetWindowLong(hwnd, GWL_EXSTYLE);
                style |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                if (clickThrough) style |= WS_EX_TRANSPARENT;
                else style &= ~WS_EX_TRANSPARENT;
                SetWindowLong(hwnd, GWL_EXSTYLE, style);
            }
            catch { }
        }

        private static TextBlock AddHudRow(StackPanel parent, string label, out TextBlock detail)
        {
            Grid g = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock lb = new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center };
            TextBlock temp = new TextBlock { Text = "--°C", FontWeight = FontWeights.Bold, Foreground = UiFactory.AccentEmerald, VerticalAlignment = VerticalAlignment.Center };
            detail = new TextBlock { Text = "--", Foreground = UiFactory.TextSecondary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

            Grid.SetColumn(lb, 0); Grid.SetColumn(temp, 1); Grid.SetColumn(detail, 2);
            g.Children.Add(lb); g.Children.Add(temp); g.Children.Add(detail);
            parent.Children.Add(g);
            return temp;
        }

        private static TextBlock AddHudSingleRow(StackPanel parent, string label)
        {
            Grid g = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock lb = new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center };
            TextBlock val = new TextBlock { Text = "--", Foreground = UiFactory.TextPrimary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lb, 0); Grid.SetColumn(val, 1);
            g.Children.Add(lb); g.Children.Add(val);
            parent.Children.Add(g);
            return val;
        }

        private static Button MakeHudBtn(string text, Action onClick)
        {
            Button b = new Button
            {
                Style=UiFactory.GetStyle("SecondaryButtonStyle"),
                Content = text,
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 10.5,
                Background = UiFactory.FreezeBrush(0x30, 0x34, 0x3E),
                Foreground = UiFactory.TextPrimary,
                BorderBrush = UiFactory.BorderSubtle,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            b.Click += delegate { if (onClick != null) onClick(); };
            return b;
        }

        private static TextBlock MakeSeg(Brush fg)
        {
            return new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = fg, VerticalAlignment = VerticalAlignment.Center };
        }

        private static TextBlock MakeSep()
        {
            return new TextBlock { Text = "  |  ", Foreground = UiFactory.FreezeAlphaBrush(70, 255, 255, 255), VerticalAlignment = VerticalAlignment.Center };
        }
    }
}
