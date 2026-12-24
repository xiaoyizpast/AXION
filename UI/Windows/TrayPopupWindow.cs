using System;
using AXION.UI.Controls;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;
using AXION.UI.Theme;

namespace AXION.UI.Windows
{
    /// <summary>
    /// 1:1 升级自 OmenXHub TrayPopupWindow 的 Windows 11 右下角懒人快捷浮窗：
    ///   - 单击托盘即可看 CPU/GPU/风扇/内存实时态；
    ///   - 一键点切全部性能预设，无需打开主窗口；
    ///   - 游戏加速 / 清理内存 / 切换刷新率 / 切换桌面浮窗 / 开关 80% 电池养护。
    /// </summary>
    public class TrayPopupWindow : Window
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly HardwareCoordinator _coord;
        private readonly Action _openMainWindow;
        private readonly TextBlock _presetTitle;
        private readonly TextBlock _cpuVal;
        private readonly TextBlock _gpuVal;
        private readonly TextBlock _fanVal;
        private readonly TextBlock _memVal;
        private readonly WrapPanel _presetChips;
        private readonly Button _hzBtn;
        private readonly Button _overlayBtn;
        private readonly Button _bhmBtn;
        private readonly List<Button> _presetBtns = new List<Button>();

        public TrayPopupWindow(HardwareCoordinator coord, Action openMainWindow)
        {
            _coord = coord;
            _openMainWindow = openMainWindow;

            Width = 336;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = UiFactory.UiFont;

            Border card = new Border
            {
                Background = UiFactory.BgCard,
                BorderBrush = UiFactory.FreezeAlphaBrush(34, 255, 255, 255),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 14, 16, 14),
                Margin = new Thickness(6)
            };

            StackPanel root = new StackPanel();

            // 头部：AXION + 打开主界面
            DockPanel header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            Button openBtn = new Button
            {
                Style=UiFactory.GetStyle("SecondaryButtonStyle"),
                Content = "主界面",
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                Background = UiFactory.BgCardElevated,
                Foreground = UiFactory.TextPrimary,
                BorderBrush = UiFactory.BorderSubtle,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            openBtn.Click += delegate { Hide(); if (_openMainWindow != null) _openMainWindow(); };
            DockPanel.SetDock(openBtn, Dock.Right);
            header.Children.Add(openBtn);

            StackPanel titleSp = new StackPanel();
            titleSp.Children.Add(new TextBlock
            {
                Text = "AXION",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiFactory.TextMuted
            });
            _presetTitle = new TextBlock
            {
                Text = _coord.Config.GetActivePreset().Name,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiFactory.TextPrimary,
                Margin = new Thickness(0, 1, 0, 0)
            };
            titleSp.Children.Add(_presetTitle);
            header.Children.Add(titleSp);
            root.Children.Add(header);

            root.Children.Add(new Border { Height = 1, Background = UiFactory.BorderSubtle, Margin = new Thickness(0, 0, 0, 10) });

            // 4 行紧凑遥测
            _cpuVal = AddStatRow(root, "\uE950", "CPU", "--");
            _gpuVal = AddStatRow(root, "\uE7F4", "GPU", "--");
            _fanVal = AddStatRow(root, "\uE9D9", "风扇", "--");
            _memVal = AddStatRow(root, "\uE964", "运存 / 电量", "--");

            root.Children.Add(new Border { Height = 1, Background = UiFactory.BorderSubtle, Margin = new Thickness(0, 8, 0, 10) });

            // 一键切换预设区
            root.Children.Add(new TextBlock
            {
                Text = "一键切换性能预设",
                FontSize = 12,
                Foreground = UiFactory.TextMuted,
                Margin = new Thickness(0, 0, 0, 6)
            });
            _presetChips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            RebuildPresetButtons();
            root.Children.Add(_presetChips);

            // 风扇实时微调行（无需进主界面直接调转速/切强冷）
            root.Children.Add(new TextBlock
            {
                Text = "风扇实时微调（热键 Ctrl+Alt+↑/↓/F）",
                FontSize = 12,
                Foreground = UiFactory.TextMuted,
                Margin = new Thickness(0, 2, 0, 5)
            });
            Grid fanGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            fanGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fanGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fanGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fanGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Button fDown = MakeQuickBtn("-500", delegate { _coord.AdjustFanSpeedStep(-5); RefreshNow(); });
            Button fUp = MakeQuickBtn("+500", delegate { _coord.AdjustFanSpeedStep(5); RefreshNow(); });
            Button fAuto = MakeQuickBtn("智能曲线", delegate { _coord.ApplyFanSettings(FanControlMode.OfficialPerformanceCurve, 0, 0); RefreshNow(); });
            Button fMax = MakeQuickBtn("强冷切换", delegate { _coord.ToggleMaxCoolFan(); RefreshNow(); });
            Grid.SetColumn(fDown, 0); Grid.SetColumn(fUp, 1); Grid.SetColumn(fAuto, 2); Grid.SetColumn(fMax, 3);
            fanGrid.Children.Add(fDown); fanGrid.Children.Add(fUp); fanGrid.Children.Add(fAuto); fanGrid.Children.Add(fMax);
            if (!_coord.Advanced)
            {
                fanGrid.Children.Clear();
                var auto=MakeQuickBtn("自动风扇",delegate { _coord.QueueQuickAction("fan_auto"); });
                Grid.SetColumnSpan(auto,2);
                Grid.SetColumn(fMax,2); Grid.SetColumnSpan(fMax,2);
                fanGrid.Children.Add(auto); fanGrid.Children.Add(fMax);
            }
            root.Children.Add(fanGrid);
            if (_coord.Advanced)
            {

            // 一键快捷操作区
            root.Children.Add(new TextBlock
            {
                Text = "快捷操作",
                FontSize = 12,
                Foreground = UiFactory.TextMuted,
                Margin = new Thickness(0, 2, 0, 6)
            });
            Grid quickGrid = new Grid();
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            quickGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            quickGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            quickGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Button bGame = MakeQuickBtn("一键开黑", delegate { _coord.QueueQuickAction("game_ready"); RefreshNow(); });
            bGame.ToolTip = "应用自动化设置中的游戏加速预设、最高刷新率并清理内存";
            Button bQuiet = MakeQuickBtn("一键静音", delegate { _coord.QueueQuickAction("silent_library"); RefreshNow(); });
            Button bMem = MakeQuickBtn("清理内存", delegate { _coord.TrimMemoryNow(); RefreshNow(); });
            _hzBtn = MakeQuickBtn("切换刷新率", OnToggleRefreshRate);
            _overlayBtn = MakeQuickBtn("监控浮窗: 关", delegate
            {
                _coord.SetOverlayEnabled(!_coord.Config.Overlay.Enabled);
                RefreshNow();
            });
            _bhmBtn = MakeQuickBtn("80% 养护: 关", delegate
            {
                TelemetrySnapshot cur = _coord.Latest;
                _coord.SetBatteryHealthCare(!(cur != null && cur.EbhmBatteryHealthBit));
                RefreshNow();
            });

            PlaceQuick(quickGrid, bGame, 0, 0);
            PlaceQuick(quickGrid, bQuiet, 0, 1);
            PlaceQuick(quickGrid, bMem, 1, 0);
            PlaceQuick(quickGrid, _hzBtn, 1, 1);
            PlaceQuick(quickGrid, _overlayBtn, 2, 0);
            PlaceQuick(quickGrid, _bhmBtn, 2, 1);
            root.Children.Add(quickGrid);
            }

            card.Child = root;
            Content = card;

            Deactivated += delegate { Hide(); };
            _coord.PresetsChanged += delegate { Dispatcher.BeginInvoke(new Action(RebuildPresetButtons)); };
        }

        private void RebuildPresetButtons()
        {
            _presetChips.Children.Clear();
            _presetBtns.Clear();
            for (int i = 0; i < _coord.Config.Presets.Count; i++)
            {
                PresetProfile p = _coord.Config.Presets[i];
                string pid = p.Id;
                Button b = new Button
            {
                Style=UiFactory.GetStyle("SecondaryButtonStyle"),
                    Content = p.Name,
                    Tag = pid,
                    Padding = new Thickness(9, 4, 9, 4),
                    Margin = new Thickness(0, 0, 5, 5),
                    FontSize = 12,
                    Background = UiFactory.BgCardElevated,
                    Foreground = UiFactory.TextPrimary,
                    BorderBrush = UiFactory.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                b.Click += delegate
                {
                    _coord.QueuePreset(pid);
                    RefreshNow();
                };
                _presetChips.Children.Add(b);
                _presetBtns.Add(b);
            }
            HighlightActivePreset();
        }

        private void HighlightActivePreset()
        {
            string active = _coord.Config.ActivePresetId;
            for (int i = 0; i < _presetBtns.Count; i++)
            {
                bool isAct = string.Equals((string)_presetBtns[i].Tag, active, StringComparison.OrdinalIgnoreCase);
                _presetBtns[i].Background = isAct ? Graphite.Red : UiFactory.BgCardElevated;
                _presetBtns[i].Foreground = isAct ? UiFactory.FreezeBrush(0x0E, 0x0E, 0x0E) : UiFactory.TextPrimary;
                _presetBtns[i].FontWeight = isAct ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void OnToggleRefreshRate()
        {
            if (_coord.IsSimulationMode) return;
            List<int> rates = SystemTelemetryClient.GetSupportedRefreshRatesHz();
            if (rates.Count < 2) return;
            int cur = SystemTelemetryClient.GetCurrentRefreshRateHz();
            int next = (cur == rates[rates.Count - 1]) ? rates[0] : rates[rates.Count - 1];
            SystemTelemetryClient.SetRefreshRateHz(next);
            _coord.PollTelemetryTick();
            RefreshNow();
        }

        public void TogglePopupNearTray()
        {
            if (IsVisible)
            {
                Hide();
                return;
            }
            RefreshNow();
            UpdateLayout();
            Rect wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 10;
            if (Left < wa.Left + 8) Left = wa.Right - Width - 10;
            double estH = ActualHeight > 50 ? ActualHeight : 360;
            Top = wa.Bottom - estH - 10;
            Show();
            UpdateLayout();
            Left = Math.Max(wa.Left+8,wa.Right-ActualWidth-10);
            Top = Math.Max(wa.Top+8,wa.Bottom-ActualHeight-10);
            Motion.Reveal((UIElement)Content);
            Activate();
        }

        public void RefreshNow()
        {
            TelemetrySnapshot s = _coord.Latest;
            if (s == null) return;
            _presetTitle.Text = _coord.Config.GetActivePreset().Name + (s.IsSimulationMode ? " [模拟]" : "");
            _cpuVal.Text = string.Format("{0}°C  {1:F1}W  {2} MHz", s.CpuTempC, s.CpuPackageWatts, s.CpuEstFreqMhz);
            _gpuVal.Text = s.GpuAvailable ? string.Format("{0}°C  {1:F1}W  {2} MHz", s.GpuTempC, s.GpuPowerWatts, s.GpuCoreClockMhz) : "休眠 / 核显";
            _fanVal.Text = string.Format("{0} / {1} RPM", s.FanCpuRpm, s.FanGpuRpm);
            _memVal.Text = string.Format("内存 {0}%  ·  电量 {1}%", s.RamUsagePct, s.BatteryPercent);

            if (!_coord.Advanced) { HighlightActivePreset(); return; }
            _hzBtn.IsEnabled = !s.IsSimulationMode;
            _hzBtn.Content = string.Format("刷新率: {0} Hz", s.CurrentRefreshRateHz);
            _overlayBtn.Content = _coord.Config.Overlay.Enabled ? "监控浮窗: 开" : "监控浮窗: 关";
            _bhmBtn.Content = s.EbhmBatteryHealthBit ? "80% 养护: 开" : "80% 养护: 关";
            HighlightActivePreset();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int round = 2;
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            }
            catch { }
        }

        private static TextBlock AddStatRow(StackPanel parent, string glyph, string label, string val)
        {
            DockPanel row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            TextBlock right = new TextBlock { Text = val, FontSize = 12.5, Foreground = UiFactory.TextPrimary, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            TextBlock ic = UiFactory.CreateGlyph(glyph, 13, UiFactory.TextSecondary);
            ic.Margin = new Thickness(0, 0, 8, 0);
            left.Children.Add(ic);
            left.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = UiFactory.TextSecondary });
            row.Children.Add(left);
            parent.Children.Add(row);
            return right;
        }

        private static Button MakeQuickBtn(string text, Action onClick)
        {
            Button b = new Button
            {
                Style=UiFactory.GetStyle("SecondaryButtonStyle"),
                Content = text,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(2.5),
                FontSize = 12,
                Background = UiFactory.BgCardElevated,
                Foreground = UiFactory.TextPrimary,
                BorderBrush = UiFactory.BorderSubtle,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            b.Click += delegate { if (onClick != null) onClick(); };
            return b;
        }

        private static void PlaceQuick(Grid g, UIElement el, int r, int c)
        {
            Grid.SetRow(el, r);
            Grid.SetColumn(el, c);
            g.Children.Add(el);
        }
    }
}
