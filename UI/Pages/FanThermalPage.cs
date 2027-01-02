using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;
using AXION.UI.Controls;
using AXION.UI.Theme;

namespace AXION.UI.Pages
{
    /// <summary>
    /// 1:1 对齐 OmenXHub Preview/Fan.png 的极简 Windows 11 风扇控制页：
    ///   - 顶部标题 + 内联预设选择器
    ///   - 单行风扇配置卡（ComboBox + 应用 + 可折叠手动转速）
    ///   - 全宽极简白线拖拽曲线编辑器（右上角切换 CPU 曲线 / GPU 曲线）
    ///   - IR 温控保护行 + CleanCreek 30s 双扇逆转除尘卡
    /// </summary>
    public class FanThermalPage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;

        private readonly ComboBox _presetCombo;
        private int _revision = -1;
        private readonly TextBlock _feedback = Graphite.Label("",13,UiFactory.TextSecondary);
        private readonly ComboBox _fanModeCombo;
        private readonly Border _manualCard;
        private readonly Slider _manualCpuSlider;
        private readonly Slider _manualGpuSlider;
        private readonly TextBlock _manualCpuText;
        private readonly TextBlock _manualGpuText;

        private readonly ComboBox _curveTargetCombo;
        private readonly FanCurveEditor _curveEditor;
        private bool _editingGpuCurve = false;
        private bool _suppressPresetEvent = false;

        private readonly CheckBox _irCurveToggle;
        private readonly CheckBox _fanSyncToggle;
        private readonly CheckBox _irPl1Toggle;
        private readonly Slider _irThreshSlider;
        private readonly TextBlock _irThreshText;

        private readonly TextBlock _cleanStatusText;
        private readonly ProgressBar _cleanBar;
        private readonly Button _cleanStartBtn;
        private readonly Button _cleanStopBtn;

        public FanThermalPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast)
        {
            _coord = coord;
            _toast = toast;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            PresetProfile p = _coord.Config.GetActivePreset();
            StackPanel root = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };

            // 内联预设选择器（同 Preview/Fan.png）
            StackPanel presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 14), VerticalAlignment = VerticalAlignment.Center };
            presetRow.Children.Add(new TextBlock { Text = "预设：", FontSize = 13, Foreground = UiFactory.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            _presetCombo = new ComboBox { Width = 190 };
            for (int i = 0; i < _coord.Config.Presets.Count; i++)
                _presetCombo.Items.Add(new ComboBoxItem { Content = _coord.Config.Presets[i].Name, Tag = _coord.Config.Presets[i].Id });
            _presetCombo.SelectionChanged += delegate
            {
                if (_suppressPresetEvent) return;
                ComboBoxItem it = _presetCombo.SelectedItem as ComboBoxItem;
                if (it != null)
                {
                    _coord.QueuePreset(it.Tag as string);
                }
            };
            presetRow.Children.Add(_presetCombo);

            Button bStepDown = UiFactory.CreateSecondaryButton("− 500 RPM", delegate { _coord.AdjustFanSpeedStep(-5); SyncFromPreset(); });
            bStepDown.Margin = new Thickness(12, 0, 6, 0);
            Button bStepUp = UiFactory.CreateSecondaryButton("+ 500 RPM", delegate { _coord.AdjustFanSpeedStep(5); SyncFromPreset(); });
            bStepUp.Margin = new Thickness(0, 0, 6, 0);
            Button bMaxCool = UiFactory.CreateSecondaryButton("切换强冷", delegate { _coord.ToggleMaxCoolFan(); SyncFromPreset(); });
            presetRow.Children.Add(bStepDown);
            presetRow.Children.Add(bStepUp);
            presetRow.Children.Add(bMaxCool);
            root.Children.Add(presetRow);

            root.Children.Add(UiFactory.CreateCard(new TextBlock
            {
                Text = "Ctrl + Alt　　O  监控浮窗　　 ↑ / ↓  调节 500 RPM　　 F  强冷开关　　 P  切换预设",
                FontSize = 12,
                Foreground = UiFactory.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            }, new Thickness(0, 0, 0, 10), new Thickness(14, 9, 14, 9)));

            // 1. 风扇配置单行卡片
            StackPanel fanModeRight = new StackPanel { Orientation = Orientation.Horizontal };
            _fanModeCombo = new ComboBox { Width = 230, Margin = new Thickness(0, 0, 8, 0) };
            _fanModeCombo.Items.Add(new ComboBoxItem { Content = "BIOS 自动温控", Tag = FanControlMode.AutoBios });
            _fanModeCombo.Items.Add(new ComboBoxItem { Content = "官方均衡曲线 (Default)", Tag = FanControlMode.OfficialDefaultCurve });
            _fanModeCombo.Items.Add(new ComboBoxItem { Content = "官方狂暴曲线 (Performance)", Tag = FanControlMode.OfficialPerformanceCurve });
            _fanModeCombo.Items.Add(new ComboBoxItem { Content = "官方大师曲线 (Unleashed)", Tag = FanControlMode.OfficialUnleashedCurve });
            _fanModeCombo.Items.Add(new ComboBoxItem { Content = "自定义曲线", Tag = FanControlMode.CustomCurve });
            _fanModeCombo.Items.Add(new ComboBoxItem { Content = "手动固定转速", Tag = FanControlMode.ManualFixed });
            SelectFanMode((FanControlMode)p.FanModeInt);
            fanModeRight.Children.Add(_fanModeCombo);
            fanModeRight.Children.Add(UiFactory.CreatePrimaryButton("应用", OnApplyFanMode));

            root.Children.Add(UiFactory.CreateSettingRowCard("\uE9D9", "风扇配置",
                "CPU 达 95°C 或 GPU 达 87°C 时启动高温保护", fanModeRight));

            _feedback.Margin = new Thickness(14,0,10,12);
            root.Children.Add(_feedback);

            // 可折叠手动定速卡片
            BoardProfile bp = BoardProfileRegistry.Active;
            int fanMinRpm = bp.FanMinNonZero100Rpm * 100;
            int fanMaxRpm = bp.FanMaxSafe100Rpm * 100;
            StackPanel manStack = new StackPanel();
            _manualCpuSlider = UiFactory.CreateSlider(0, bp.FanMaxSafe100Rpm, Math.Min(bp.FanMaxSafe100Rpm, p.ManualFanCpu100Rpm), 1);
            _manualGpuSlider = UiFactory.CreateSlider(0, bp.FanMaxSafe100Rpm, Math.Min(bp.FanMaxSafe100Rpm, p.ManualFanGpu100Rpm), 1);
            _manualCpuText = new TextBlock { Text = FormatRpm(p.ManualFanCpu100Rpm), FontSize = 12.5, Foreground = UiFactory.TextPrimary };
            _manualGpuText = new TextBlock { Text = FormatRpm(p.ManualFanGpu100Rpm), FontSize = 12.5, Foreground = UiFactory.TextPrimary };
            _manualCpuSlider.ValueChanged += delegate { _manualCpuText.Text = FormatRpm((int)_manualCpuSlider.Value); };
            _manualGpuSlider.ValueChanged += delegate { _manualGpuText.Text = FormatRpm((int)_manualGpuSlider.Value); };
            manStack.Children.Add(MakeSliderRow(string.Format("CPU 固定转速 (0=自动，{0}–{1} RPM)", fanMinRpm, fanMaxRpm), _manualCpuSlider, _manualCpuText));
            manStack.Children.Add(MakeSliderRow(string.Format("GPU 固定转速 (0=自动，{0}–{1} RPM)", fanMinRpm, fanMaxRpm), _manualGpuSlider, _manualGpuText));
            var applyManual=UiFactory.CreatePrimaryButton("应用手动转速",OnApplyFanMode);
            applyManual.HorizontalAlignment=HorizontalAlignment.Right;
            applyManual.Margin=new Thickness(0,8,0,0);
            manStack.Children.Add(applyManual);
            _manualCard = UiFactory.CreateCard(manStack);
            _manualCard.Visibility = ((FanControlMode)p.FanModeInt == FanControlMode.ManualFixed) ? Visibility.Visible : Visibility.Collapsed;
            _fanModeCombo.SelectionChanged += delegate
            {
                ComboBoxItem it = _fanModeCombo.SelectedItem as ComboBoxItem;
                _manualCard.Visibility = (it != null && (FanControlMode)it.Tag == FanControlMode.ManualFixed) ? Visibility.Visible : Visibility.Collapsed;
            };
            root.Children.Add(_manualCard);

            // 2. 全宽极简白线拖拽曲线卡（同 Preview/Fan.png）
            StackPanel curveBox = new StackPanel();
            _curveTargetCombo = new ComboBox { Width = 130 };
            _curveTargetCombo.Items.Add(new ComboBoxItem { Content = "CPU 曲线", Tag = false });
            _curveTargetCombo.Items.Add(new ComboBoxItem { Content = "GPU 曲线", Tag = true });
            _curveTargetCombo.SelectedIndex = 0;
            _curveTargetCombo.SelectionChanged += delegate
            {
                ComboBoxItem it = _curveTargetCombo.SelectedItem as ComboBoxItem;
                _editingGpuCurve = (it != null && (bool)it.Tag);
                _curveEditor.Accent=_editingGpuCurve ? Graphite.Ice : Graphite.Red;
                _curveEditor.SetPoints(_editingGpuCurve ? _coord.Config.CustomGpuFanCurve : _coord.Config.CustomCpuFanCurve);
            };
            curveBox.Children.Add(UiFactory.CreateCardHeader("\uE70F", "自定义曲线", _curveTargetCombo));
            curveBox.Children.Add(new TextBlock
            {
                Text = string.Format("拖动节点调节目标转速，虚线表示当前温度。转速随温度升高，最高 {0} RPM。", fanMaxRpm),
                FontSize = 12,
                Foreground = UiFactory.TextMuted,
                Margin = new Thickness(0, -4, 0, 10)
            });

            _curveEditor = new FanCurveEditor("CPU", Colors.White, _coord.Config.CustomCpuFanCurve);
            _curveEditor.CurveEdited += delegate(List<FanCurvePoint> pts)
            {
                if (_editingGpuCurve) _coord.Config.CustomGpuFanCurve = pts;
                else _coord.Config.CustomCpuFanCurve = pts;
                _coord.SaveConfigQuiet();
                if (_toast != null) _toast((_editingGpuCurve ? "GPU" : "CPU") + " 自定义曲线已保存", AlertSeverity.Success);
            };
            curveBox.Children.Add(_curveEditor);

            StackPanel curveActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            Button resetBtn = UiFactory.CreateSecondaryButton("重置为推荐曲线", delegate
            {
                _coord.Config.CustomCpuFanCurve = HardwareConstants.CreateDefaultCustomCurve(false);
                _coord.Config.CustomGpuFanCurve = HardwareConstants.CreateDefaultCustomCurve(true);
                _curveEditor.SetPoints(_editingGpuCurve ? _coord.Config.CustomGpuFanCurve : _coord.Config.CustomCpuFanCurve);
                _coord.SaveConfigQuiet();
                if (_toast != null) _toast("已恢复 " + bp.BoardId + " 默认安全曲线", AlertSeverity.Info);
            });
            resetBtn.Margin = new Thickness(0, 0, 8, 0);
            Button useCustomBtn = UiFactory.CreatePrimaryButton("启用自定义曲线", delegate
            {
                SelectFanMode(FanControlMode.CustomCurve);
                HardwareOpResult r = _coord.ApplyFanSettings(FanControlMode.CustomCurve, 0, 0);
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
            });
            curveActions.Children.Add(resetBtn);
            curveActions.Children.Add(useCustomBtn);
            curveBox.Children.Add(curveActions);
            root.Children.Add(UiFactory.CreateCard(curveBox));

            // 3. 高级温控开关行
            _irCurveToggle = UiFactory.CreateToggle("", _coord.Config.UseIrForFanCurve);
            _fanSyncToggle = UiFactory.CreateToggle("", _coord.Config.FanSyncDual);
            _irPl1Toggle = UiFactory.CreateToggle("", _coord.Config.IrPl1ProtectionEnabled);
            _irCurveToggle.Click += OnOptChanged;
            _fanSyncToggle.Click += OnOptChanged;
            _irPl1Toggle.Click += OnOptChanged;

            Grid optGrid = new Grid();
            optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Border o1 = UiFactory.CreateSettingRowCard("\uE9CA", "融合机身 IR 温度调速", "官方三路 CPU/GPU/IR 协同", _irCurveToggle, new Thickness(0, 0, 6, 10));
            Border o2 = UiFactory.CreateSettingRowCard("\uE895", "双风扇同步转速", "取 CPU 与 GPU 较高档位", _fanSyncToggle, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(o1, 0); Grid.SetColumn(o2, 1);
            optGrid.Children.Add(o1); optGrid.Children.Add(o2);
            root.Children.Add(optGrid);

            StackPanel irRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _irThreshSlider = UiFactory.CreateSlider(bp.IrThrottleMinC, bp.IrThrottleMaxC, Math.Max(bp.IrThrottleMinC, Math.Min(bp.IrThrottleMaxC, _coord.Config.IrThrottleThresholdC)), 1);
            _irThreshSlider.Width = 140;
            _irThreshText = new TextBlock { Text = ((int)_irThreshSlider.Value) + " °C", FontSize = 12.5, Foreground = UiFactory.TextPrimary, Width = 42, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0) };
            _irThreshSlider.ValueChanged += delegate
            {
                int v = (int)_irThreshSlider.Value;
                _irThreshText.Text = v + " °C";
                _coord.Config.IrThrottleThresholdC = v;
                _coord.SaveConfigQuiet();
            };
            irRight.Children.Add(_irThreshSlider);
            irRight.Children.Add(_irThreshText);
            irRight.Children.Add(_irPl1Toggle);
            root.Children.Add(UiFactory.CreateSettingRowCard("\uEA18", "机身过热时降低 PL1",
                string.Format("可选舒适限额：超阈值 ({0}–{1}°C) 每 30s 临时降 5W（最多 -25W），关闭或降温后恢复，触发时会写入日志并提示", bp.IrThrottleMinC, bp.IrThrottleMaxC), irRight));

            // 4. CleanCreek 30 秒双扇逆转除尘
            StackPanel cleanBox = new StackPanel();
            StackPanel cleanBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _cleanStartBtn = UiFactory.CreateSecondaryButton("开始除尘 (30s)", OnStartCleanCreek);
            _cleanStartBtn.Margin = new Thickness(0, 0, 8, 0);
            _cleanStopBtn = UiFactory.CreateDangerButton("急停", delegate
            {
                HardwareOpResult r = _coord.StopCleaning();
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Info : AlertSeverity.Danger);
            });
            _cleanStopBtn.IsEnabled = false;
            cleanBtns.Children.Add(_cleanStartBtn);
            cleanBtns.Children.Add(_cleanStopBtn);
            cleanBox.Children.Add(UiFactory.CreateCardHeader("\uE72C", "双风扇逆转除尘", cleanBtns));
            _cleanStatusText = new TextBlock { Text = "检测前置安全条件中...", FontSize = 12, Foreground = UiFactory.TextMuted, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
            _cleanBar = new ProgressBar { Minimum = 0, Maximum = HardwareConstants.CleanCreekDurationSec, Value = 0, Height = 5, Foreground = UiFactory.AccentBlue, Background = UiFactory.BgInnerWell, BorderThickness = new Thickness(0) };
            cleanBox.Children.Add(_cleanStatusText);
            cleanBox.Children.Add(_cleanBar);
            root.Children.Add(UiFactory.CreateCard(cleanBox));

            _coord.PresetsChanged += delegate { Dispatcher.BeginInvoke(new Action(SyncFromPreset)); };
            Content = root;
            SyncFromPreset();
        }

        private void OnApplyFanMode(object sender, RoutedEventArgs e)
        {
            ComboBoxItem it = _fanModeCombo.SelectedItem as ComboBoxItem;
            if (it == null) return;
            HardwareOpResult r = _coord.ApplyFanSettings((FanControlMode)it.Tag, (int)_manualCpuSlider.Value, (int)_manualGpuSlider.Value);
            if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
        }

        private void OnOptChanged(object sender, RoutedEventArgs e)
        {
            _coord.Config.UseIrForFanCurve = (_irCurveToggle.IsChecked == true);
            _coord.Config.FanSyncDual = (_fanSyncToggle.IsChecked == true);
            _coord.Config.IrPl1ProtectionEnabled = (_irPl1Toggle.IsChecked == true);
            _coord.SaveConfigQuiet();
        }

        private void OnStartCleanCreek(object sender, RoutedEventArgs e)
        {
            TelemetrySnapshot snap = _coord.Latest;
            List<string> fails;
            if (!SafetyGuard.CheckCleanCreekPreconditions(snap, out fails))
            {
                if (_toast != null) _toast("未满足安全条件：" + string.Join("；", fails.ToArray()), AlertSeverity.Warning);
                return;
            }
            if (!UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "确认启动风扇逆转除尘",
                "即将以 3700 / 3900 RPM 反向运行双扇 30 秒。请勿在期间高负载运行或遮挡出风口；随时可点击「急停」中断。", "开始除尘"))
                return;
            HardwareOpResult r = _coord.StartCleaning();
            if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
        }

        public void SyncFromPreset()
        {
            _suppressPresetEvent = true;
            try
            {
                while (_presetCombo.Items.Count < _coord.Config.Presets.Count)
                {
                    var entry = _coord.Config.Presets[_presetCombo.Items.Count];
                    _presetCombo.Items.Add(new ComboBoxItem { Content=entry.Name,Tag=entry.Id });
                }
                PresetProfile p = _coord.Config.GetActivePreset();
                for (int i = 0; i < _presetCombo.Items.Count; i++)
                {
                    ComboBoxItem it = _presetCombo.Items[i] as ComboBoxItem;
                    if (it != null && string.Equals(it.Tag as string, p.Id, StringComparison.OrdinalIgnoreCase))
                    { _presetCombo.SelectedIndex = i; break; }
                }
                SelectFanMode((FanControlMode)p.FanModeInt);
                _manualCpuSlider.Value = p.ManualFanCpu100Rpm;
                _manualGpuSlider.Value = p.ManualFanGpu100Rpm;
            }
            finally { _suppressPresetEvent = false; }
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            var item = _presetCombo.SelectedItem as ComboBoxItem;
            if (item == null || (string)item.Tag != _coord.Config.ActivePresetId || _revision!=_coord.FanRevision)
            {
                SyncFromPreset();
                _revision=_coord.FanRevision;
            }
            string hint=!string.IsNullOrEmpty(s.LastErrorSummary) ? s.LastErrorSummary :
                s.ThermalOverrideActive ? "高温保护" : _coord.IsBoostActive ? "强冷中，再次点击恢复" : "当前策略";
            string irHint=s.IrReductionW>0 ? string.Format("    ·    IR 临时限额 -{0}W", s.IrReductionW) : "";
            string third=!BoardProfileRegistry.Active.HasThirdFan ? "" :
                "    ·    第三扇  " + (s.FanThirdRpm<0 ? "读不到" : s.FanThirdRpm + " RPM");
            _feedback.Text=string.Format("{0}    ·    目标  {1} / {2}    ·    实测  {3} / {4} RPM{5}{6}",hint,
                FormatRpm(s.TargetFanCpu100Rpm),FormatRpm(s.TargetFanGpu100Rpm),s.FanCpuRpm,s.FanGpuRpm,third,irHint);
            _feedback.Foreground=(string.IsNullOrEmpty(s.LastErrorSummary) && s.IrReductionW==0)?UiFactory.TextSecondary:UiFactory.AccentAmber;
            _curveEditor.UpdateLivePoint(_editingGpuCurve ? s.GpuTempC : s.CpuTempC, _editingGpuCurve ? s.FanGpuRpm : s.FanCpuRpm);

            if (s.CleanCreekActive)
            {
                _cleanBar.Value = HardwareConstants.CleanCreekDurationSec - s.CleanCreekRemainingSec;
                _cleanStatusText.Text = string.Format("正在逆转除尘… 剩余 {0} 秒 | CPU {1} RPM / GPU {2} RPM", s.CleanCreekRemainingSec, s.FanCpuRpm, s.FanGpuRpm);
                _cleanStatusText.Foreground = UiFactory.AccentBlue;
                _cleanStartBtn.IsEnabled = false;
                _cleanStopBtn.IsEnabled = true;
            }
            else
            {
                _cleanBar.Value = 0;
                List<string> fails;
                bool ok = SafetyGuard.CheckCleanCreekPreconditions(s, out fails);
                _cleanStatusText.Text = ok
                    ? string.Format("满足全部 5 项安全条件（AC 在线 · CPU {0}°C<65 · GPU {1}°C<80 · IR {2}°C<45）", s.CpuTempC, s.GpuTempC, s.IrTempC)
                    : ("暂不满足前置条件：" + string.Join(" · ", fails.ToArray()));
                _cleanStatusText.Foreground = ok ? UiFactory.AccentEmerald : UiFactory.TextMuted;
                _cleanStartBtn.IsEnabled = ok;
                _cleanStopBtn.IsEnabled = false;
            }
        }

        private void SelectFanMode(FanControlMode m)
        {
            for (int i = 0; i < _fanModeCombo.Items.Count; i++)
            {
                ComboBoxItem it = _fanModeCombo.Items[i] as ComboBoxItem;
                if (it != null && (FanControlMode)it.Tag == m) { _fanModeCombo.SelectedIndex = i; return; }
            }
            _fanModeCombo.SelectedIndex = 0;
        }

        private static string FormatRpm(int s100)
        {
            return s100 <= 0 ? "自动" : (ConfigStore.SanitizeFanSpeed(s100) * 100 + " RPM");
        }

        private static Grid MakeSliderRow(string label, Slider sl, TextBlock val)
        {
            Grid g = new Grid { Margin = new Thickness(0, 2, 0, 8) };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            DockPanel hd = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(val, Dock.Right);
            hd.Children.Add(val);
            hd.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = UiFactory.TextSecondary });
            Grid.SetRow(hd, 0); Grid.SetRow(sl, 1);
            g.Children.Add(hd); g.Children.Add(sl);
            return g;
        }
    }
}
