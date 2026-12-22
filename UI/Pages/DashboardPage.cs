using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Omen8F06Hub.Hardware;
using Omen8F06Hub.Models;
using Omen8F06Hub.Services;
using Omen8F06Hub.UI.Controls;
using Omen8F06Hub.UI.Theme;

namespace Omen8F06Hub.UI.Pages
{
    /// <summary>
    /// 1:1 对标 OmenXHub 总览页（增补一键内存清理、磁盘空间柱状图、GPU优先预设与懒人快捷操作）。
    /// </summary>
    public class DashboardPage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;

        private readonly Border _alertBanner;
        private readonly TextBlock _alertText;
        private readonly Button _killOghBtn;

        private readonly SlimMetricBar _cpuTempBar;
        private readonly SlimMetricBar _cpuUtilBar;
        private readonly SlimMetricBar _cpuFanBar;
        private readonly SlimMetricBar _cpuWattBar;
        private readonly SlimMetricBar _cpuFreqBar;

        private readonly SlimMetricBar _gpuTempBar;
        private readonly SlimMetricBar _gpuUtilBar;
        private readonly SlimMetricBar _gpuFanBar;
        private readonly SlimMetricBar _gpuWattBar;
        private readonly SlimMetricBar _gpuFreqBar;

        private readonly MinimalRingGauge _ramRing;
        private readonly TextBlock _ramUsedVal;
        private readonly TextBlock _batPctVal;
        private readonly TextBlock _batCareVal;

        private readonly DiskStorageChart _diskChart;
        private readonly TextBlock _diskSummaryText;
        private int _lastDriveHash = -1;

        private readonly TextBlock _sysModeVal;
        private readonly TextBlock _sysFanVal;
        private readonly TextBlock _sysPowerVal;
        private readonly TextBlock _sysMuxVal;
        private readonly TextBlock _sysAutoVal;
        private readonly MinimalRingGauge _perfTendencyRing;

        private readonly ComboBox _presetCombo;
        private readonly TextBlock _presetDescText;
        private readonly PresetRadarChart _radarChart;
        private bool _suppressPresetEvent;

        private readonly SparklineChart _tempSparkline;
        private readonly TextBlock _limitsSummaryText;

        public DashboardPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast)
        {
            _coord = coord;
            _toast = toast;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            StackPanel root = new StackPanel { Margin = new Thickness(24, 18, 24, 24) };
            root.Children.Add(UiFactory.CreatePageHeader("实时状态"));

            // 动态告警条（检测 OGH 抢写时带一键结束按钮）
            DockPanel alertRow = new DockPanel();
            _killOghBtn = UiFactory.CreateSecondaryButton("一键结束 OGH 冲突后台", delegate
            {
                HardwareOpResult r = _coord.TryStopOghConflictProcess();
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
            });
            _killOghBtn.Padding = new Thickness(10, 4, 10, 4);
            _killOghBtn.FontSize = 11.5;
            _killOghBtn.Margin = new Thickness(10, 0, 0, 0);
            _killOghBtn.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(_killOghBtn, Dock.Right);
            alertRow.Children.Add(_killOghBtn);

            _alertText = new TextBlock { FontSize = 12, Foreground = UiFactory.AccentAmber, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            alertRow.Children.Add(_alertText);

            _alertBanner = new Border
            {
                Background = UiFactory.FreezeAlphaBrush(24, 251, 191, 36),
                BorderBrush = UiFactory.FreezeAlphaBrush(70, 251, 191, 36),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 9, 14, 9),
                Margin = new Thickness(0, 0, 0, 12),
                Visibility = Visibility.Collapsed,
                Child = alertRow
            };
            root.Children.Add(_alertBanner);

            // ─── Row 1: CPU | GPU ────────────────────────────────────────────
            Grid row1 = MakeTwoColGrid();
            StackPanel cpuBody = new StackPanel();
            cpuBody.Children.Add(UiFactory.CreateCardHeader("\uE950", "CPU · Ryzen 9 9955HX"));
            _cpuTempBar = new SlimMetricBar("温度 (°C)");
            _cpuUtilBar = new SlimMetricBar("利用率");
            _cpuFanBar = new SlimMetricBar("风扇");
            _cpuWattBar = new SlimMetricBar("功耗");
            _cpuFreqBar = new SlimMetricBar("频率");
            cpuBody.Children.Add(_cpuTempBar);
            cpuBody.Children.Add(_cpuUtilBar);
            cpuBody.Children.Add(_cpuFanBar);
            cpuBody.Children.Add(_cpuWattBar);
            cpuBody.Children.Add(_cpuFreqBar);
            Border cpuCard = UiFactory.CreateCard(cpuBody, new Thickness(0, 0, 7, 12));
            Grid.SetColumn(cpuCard, 0);
            row1.Children.Add(cpuCard);

            StackPanel gpuBody = new StackPanel();
            gpuBody.Children.Add(UiFactory.CreateCardHeader("\uE7F4", "GPU · RTX 5060 Laptop"));
            _gpuTempBar = new SlimMetricBar("温度 (°C)");
            _gpuUtilBar = new SlimMetricBar("利用率");
            _gpuFanBar = new SlimMetricBar("风扇");
            _gpuWattBar = new SlimMetricBar("功耗");
            _gpuFreqBar = new SlimMetricBar("频率");
            gpuBody.Children.Add(_gpuTempBar);
            gpuBody.Children.Add(_gpuUtilBar);
            gpuBody.Children.Add(_gpuFanBar);
            gpuBody.Children.Add(_gpuWattBar);
            gpuBody.Children.Add(_gpuFreqBar);
            Border gpuCard = UiFactory.CreateCard(gpuBody, new Thickness(7, 0, 0, 12));
            Grid.SetColumn(gpuCard, 1);
            row1.Children.Add(gpuCard);
            root.Children.Add(row1);

            // ─── Row 2: 运存与一键清理 | 储存空间柱状图 (1:1 OmenXHub) ───────
            Grid row2 = MakeTwoColGrid();

            StackPanel ramBody = new StackPanel();
            ramBody.Children.Add(UiFactory.CreateCardHeader("\uE964", "运存与电池"));
            Grid ramRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            ramRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ramRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _ramRing = new MinimalRingGauge(88, "运存占用", Color.FromRgb(0x4A, 0xDE, 0x80));
            _ramRing.Margin = new Thickness(6, 2, 20, 2);
            Grid.SetColumn(_ramRing, 0);
            ramRow.Children.Add(_ramRing);

            StackPanel ramInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _ramUsedVal = AddKvRow(ramInfo, "已用 / 总计", "-- / -- GB");
            _batPctVal = AddKvRow(ramInfo, "电池电量", "--%");
            _batCareVal = AddKvRow(ramInfo, "养护与刷新", "--");
            Button cleanMemBtn = UiFactory.CreateSecondaryButton("一键清理内存", delegate
            {
                HardwareOpResult r = _coord.TrimMemoryNow();
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Warning);
            });
            cleanMemBtn.Margin = new Thickness(0, 7, 0, 0);
            cleanMemBtn.HorizontalAlignment = HorizontalAlignment.Left;
            cleanMemBtn.Padding = new Thickness(12, 5, 12, 5);
            ramInfo.Children.Add(cleanMemBtn);
            Grid.SetColumn(ramInfo, 1);
            ramRow.Children.Add(ramInfo);
            ramBody.Children.Add(ramRow);
            Border ramCard = UiFactory.CreateCard(ramBody, new Thickness(0, 0, 7, 12));
            Grid.SetColumn(ramCard, 0);
            row2.Children.Add(ramCard);

            // 右侧：储存空间柱状图
            StackPanel diskBody = new StackPanel();
            _diskSummaryText = new TextBlock { Text = "", FontSize = 11, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center };
            diskBody.Children.Add(UiFactory.CreateCardHeader("\uEDA2", "储存空间", _diskSummaryText));
            _diskChart = new DiskStorageChart();
            diskBody.Children.Add(_diskChart);
            Border diskCard = UiFactory.CreateCard(diskBody, new Thickness(7, 0, 0, 12));
            Grid.SetColumn(diskCard, 1);
            row2.Children.Add(diskCard);
            root.Children.Add(row2);

            // ─── Row 3: 系统状态 | 性能预设 + 4 轴雷达 + 懒人快捷操作 ───────
            Grid row3 = MakeTwoColGrid();

            StackPanel sysBody = new StackPanel();
            sysBody.Children.Add(UiFactory.CreateCardHeader("\uE946", "系统状态"));
            Grid sysRow = new Grid();
            sysRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sysRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel sysLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _sysModeVal = AddKvRowRightAligned(sysLeft, "性能模式", "--");
            _sysFanVal = AddKvRowRightAligned(sysLeft, "风扇控制", "--");
            _sysPowerVal = AddKvRowRightAligned(sysLeft, "电源状态", "--");
            _sysMuxVal = AddKvRowRightAligned(sysLeft, "显卡输出", "--");
            _sysAutoVal = AddKvRowRightAligned(sysLeft, "自动守护", "待命");
            Grid.SetColumn(sysLeft, 0);
            sysRow.Children.Add(sysLeft);

            _perfTendencyRing = new MinimalRingGauge(84, "综合倾向", Color.FromRgb(0x60, 0xCD, 0xFF));
            _perfTendencyRing.Margin = new Thickness(14, 0, 4, 0);
            Grid.SetColumn(_perfTendencyRing, 1);
            sysRow.Children.Add(_perfTendencyRing);
            sysBody.Children.Add(sysRow);
            Border sysCard = UiFactory.CreateCard(sysBody, new Thickness(0, 0, 7, 12));
            Grid.SetColumn(sysCard, 0);
            row3.Children.Add(sysCard);

            // 性能预设 + 雷达图 + 懒人快捷按钮
            StackPanel presetBody = new StackPanel();
            Button savePresetBtn = UiFactory.CreateSecondaryButton("存为自定义", OnSaveCustomPreset);
            savePresetBtn.Padding = new Thickness(10, 4, 10, 4);
            savePresetBtn.FontSize = 11.5;
            presetBody.Children.Add(UiFactory.CreateCardHeader("\uE73E", "性能预设", savePresetBtn));
            Grid presetRow = new Grid();
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel presetLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _presetCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 6) };
            RebuildPresetCombo();
            _presetCombo.SelectionChanged += delegate
            {
                if (_suppressPresetEvent) return;
                ComboBoxItem it = _presetCombo.SelectedItem as ComboBoxItem;
                if (it == null) return;
                string pid = it.Tag as string;
                if (!string.IsNullOrEmpty(pid))
                {
                    _coord.ApplyPreset(pid);
                    RefreshPresetVisuals();
                }
            };
            _presetDescText = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Foreground = UiFactory.TextMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };

            WrapPanel lazyBar = new WrapPanel();
            Button bGame = MakeTinyChip("一键开黑", delegate { _coord.ExecuteQuickAction("game_ready"); RefreshPresetVisuals(); });
            Button bQuiet = MakeTinyChip("一键静音", delegate { _coord.ExecuteQuickAction("silent_library"); RefreshPresetVisuals(); });
            Button bCool = MakeTinyChip("一键强冷", delegate { _coord.ExecuteQuickAction("cool_purge"); });
            lazyBar.Children.Add(bGame);
            lazyBar.Children.Add(bQuiet);
            lazyBar.Children.Add(bCool);

            presetLeft.Children.Add(_presetCombo);
            presetLeft.Children.Add(_presetDescText);
            presetLeft.Children.Add(lazyBar);
            Grid.SetColumn(presetLeft, 0);
            presetRow.Children.Add(presetLeft);

            _radarChart = new PresetRadarChart();
            Grid.SetColumn(_radarChart, 1);
            presetRow.Children.Add(_radarChart);
            presetBody.Children.Add(presetRow);
            Border presetCard = UiFactory.CreateCard(presetBody, new Thickness(7, 0, 0, 12));
            Grid.SetColumn(presetCard, 1);
            row3.Children.Add(presetCard);
            root.Children.Add(row3);

            // ─── Row 4: 功耗墙摘要与 60s 温度趋势曲线 ────────────────────────
            StackPanel trendBody = new StackPanel();
            _limitsSummaryText = new TextBlock { Text = "PL1 --W · PL2 --W · TPP --W", FontSize = 11.5, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center };
            trendBody.Children.Add(UiFactory.CreateCardHeader("\uE945", "实时温度趋势 (60s)", _limitsSummaryText));
            _tempSparkline = new SparklineChart("CPU 温度", Color.FromRgb(0x60, 0xCD, 0xFF), "GPU 温度", Color.FromRgb(0x36, 0xD3, 0x7A), 25, 100);
            _tempSparkline.Height = 104;
            trendBody.Children.Add(_tempSparkline);
            root.Children.Add(UiFactory.CreateCard(trendBody, new Thickness(0, 0, 0, 0)));

            Content = root;
            _coord.PresetsChanged += delegate { Dispatcher.BeginInvoke(new Action(RebuildPresetCombo)); };
            RefreshPresetVisuals();
        }

        private void RebuildPresetCombo()
        {
            _suppressPresetEvent = true;
            try
            {
                _presetCombo.Items.Clear();
                for (int i = 0; i < _coord.Config.Presets.Count; i++)
                {
                    PresetProfile p = _coord.Config.Presets[i];
                    _presetCombo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
                }
            }
            finally { _suppressPresetEvent = false; }
            RefreshPresetVisuals();
        }

        private void OnSaveCustomPreset(object sender, RoutedEventArgs e)
        {
            string name = "自定义 " + (_coord.Config.Presets.Count - 4);
            HardwareOpResult r = _coord.SaveCurrentAsCustomPreset(name);
            if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
        }

        public void UpdateTelemetry(TelemetrySnapshot s, TelemetryHistory hist)
        {
            if (s == null) return;

            if (s.ThermalOverrideActive)
            {
                _alertText.Text = string.Format("高温安全熔断已接管风扇！CPU {0}°C / GPU {1}°C，已强制提速散热，待降温后自动恢复。", s.CpuTempC, s.GpuTempC);
                _alertText.Foreground = UiFactory.AccentCrimson;
                _alertBanner.Background = UiFactory.FreezeAlphaBrush(32, 239, 68, 68);
                _alertBanner.BorderBrush = UiFactory.AccentCrimson;
                _killOghBtn.Visibility = Visibility.Collapsed;
                _alertBanner.Visibility = Visibility.Visible;
            }
            else if (s.CoCrashGuardTripped)
            {
                _alertText.Text = "检测到上次启用 SMU CO 降压期间发生异常重启，本次已自动跳过开机降压并恢复默认 0 偏移。";
                _alertText.Foreground = UiFactory.AccentAmber;
                _killOghBtn.Visibility = Visibility.Collapsed;
                _alertBanner.Visibility = Visibility.Visible;
            }
            else if (s.OghBackgroundRunning)
            {
                _alertText.Text = "检测到官方 OmenCommandCenterBackground 仍在后台运行，会抢写键盘灯光、功耗墙与风扇。";
                _alertText.Foreground = UiFactory.AccentAmber;
                _alertBanner.Background = UiFactory.FreezeAlphaBrush(24, 251, 191, 36);
                _alertBanner.BorderBrush = UiFactory.FreezeAlphaBrush(70, 251, 191, 36);
                _killOghBtn.Visibility = Visibility.Visible;
                _alertBanner.Visibility = Visibility.Visible;
            }
            else
            {
                _killOghBtn.Visibility = Visibility.Collapsed;
                _alertBanner.Visibility = Visibility.Collapsed;
            }

            _cpuTempBar.Update(s.CpuTempC, 20, 100, s.CpuTempC.ToString(), SlimMetricBar.RatioToThermalColor(s.CpuTempC / 100.0));
            _cpuUtilBar.Update(s.CpuUsagePct, 0, 100, string.Format("{0:F0}%", s.CpuUsagePct), Color.FromRgb(0x3E, 0xD5, 0x7A));
            _cpuFanBar.Update(s.FanCpuRpm, 0, 5400, string.Format("{0} RPM", s.FanCpuRpm), Color.FromRgb(0x3E, 0xD5, 0x7A));
            _cpuWattBar.Update(s.CpuPackageWatts, 0, 105, string.Format("{0:F1} W", s.CpuPackageWatts), SlimMetricBar.RatioToThermalColor(s.CpuPackageWatts / 105.0));
            _cpuFreqBar.Update(s.CpuEstFreqMhz, 1000, 5400, string.Format("{0} MHz", s.CpuEstFreqMhz), Color.FromRgb(0x3E, 0xD5, 0x7A));

            if (s.GpuAvailable)
            {
                _gpuTempBar.Update(s.GpuTempC, 20, 95, s.GpuTempC.ToString(), SlimMetricBar.RatioToThermalColor(s.GpuTempC / 95.0));
                _gpuUtilBar.Update(s.GpuUsagePct, 0, 100, string.Format("{0}%", s.GpuUsagePct), Color.FromRgb(0x3E, 0xD5, 0x7A));
                _gpuFanBar.Update(s.FanGpuRpm, 0, 5400, string.Format("{0} RPM", s.FanGpuRpm), Color.FromRgb(0x3E, 0xD5, 0x7A));
                _gpuWattBar.Update(s.GpuPowerWatts, 0, 115, string.Format("{0:F1} W", s.GpuPowerWatts), SlimMetricBar.RatioToThermalColor(s.GpuPowerWatts / 115.0));
                _gpuFreqBar.Update(s.GpuCoreClockMhz, 300, 2700, string.Format("{0} MHz", s.GpuCoreClockMhz), SlimMetricBar.RatioToThermalColor(s.GpuCoreClockMhz / 2700.0));
            }
            else
            {
                _gpuTempBar.Update(0, 0, 100, "--", Color.FromRgb(0x60, 0x60, 0x60));
                _gpuUtilBar.Update(0, 0, 100, "休眠", Color.FromRgb(0x60, 0x60, 0x60));
                _gpuFanBar.Update(s.FanGpuRpm, 0, 5400, string.Format("{0} RPM", s.FanGpuRpm), Color.FromRgb(0x3E, 0xD5, 0x7A));
                _gpuWattBar.Update(0, 0, 115, "0.0 W", Color.FromRgb(0x60, 0x60, 0x60));
                _gpuFreqBar.Update(0, 0, 2700, "--", Color.FromRgb(0x60, 0x60, 0x60));
            }

            _ramRing.Update(s.RamUsagePct / 100.0, s.RamUsagePct + "%", SlimMetricBar.RatioToThermalColor(s.RamUsagePct / 100.0));
            _ramUsedVal.Text = string.Format("{0:F1} / {1:F1} GB", s.RamUsedGb, s.RamTotalGb);
            _batPctVal.Text = string.Format("{0}% ({1})", s.BatteryPercent, s.PowerOnline ? (s.BatteryCharging ? "充电中" : "交流在线") : "离电");
            _batCareVal.Text = string.Format("{0} · {1} Hz", s.EbhmBatteryHealthBit ? "80% 养护" : "标准满充", s.CurrentRefreshRateHz);

            if (s.DiskDrives != null)
            {
                int hash = s.DiskDrives.Count;
                for (int i = 0; i < s.DiskDrives.Count; i++) hash = hash * 31 + s.DiskDrives[i].UsagePct;
                if (hash != _lastDriveHash)
                {
                    _lastDriveHash = hash;
                    _diskChart.UpdateDrives(s.DiskDrives);
                    _diskSummaryText.Text = string.Format("共 {0} 个本地分区", s.DiskDrives.Count);
                }
            }

            _limitsSummaryText.Text = string.Format("PL1 {0}W · PL2 {1}W · TPP {2}W · TGP {3}W · IR {4}°C · CO {5}",
                s.ActivePl1W, s.ActivePl2W, s.ActiveAtppW, s.GpuEnforcedLimitW, s.IrTempC,
                s.CoEnabled ? (s.ActiveAllCoreCo + " 档") : "关");

            if (hist != null)
            {
                _tempSparkline.UpdateSeries(hist.GetCpuTempSeries(), hist.GetGpuTempSeries(),
                    string.Format("CPU {0}°C   GPU {1}°C   (60s 实时波动)", s.CpuTempC, s.GpuAvailable ? s.GpuTempC : 0));
            }

            PresetProfile cur = _coord.Config.GetActivePreset();
            _sysModeVal.Text = HardwareConstants.GetThermalModeDisplayName((ThermalMode)s.RawHpcmByte);
            _sysFanVal.Text = s.CleanCreekActive
                ? string.Format("逆转除尘 {0}s", s.CleanCreekRemainingSec)
                : GetFanModeLabel((FanControlMode)cur.FanModeInt);
            _sysPowerVal.Text = s.PowerOnline ? "交流电源" : string.Format("电池供电 ({0}%)", s.BatteryPercent);
            _sysPowerVal.Foreground = s.PowerOnline ? UiFactory.AccentEmerald : UiFactory.AccentAmber;
            _sysMuxVal.Text = HardwareConstants.GetGraphicsModeDisplayName(s.CurrentGraphicsMode);
            _sysAutoVal.Text = !string.IsNullOrEmpty(s.ActiveGameProcess)
                ? ("游戏加速: " + s.ActiveGameProcess)
                : (_coord.Config.Automation.Enabled ? "自动联动运行中" : "已关闭");
            _sysAutoVal.Foreground = !string.IsNullOrEmpty(s.ActiveGameProcess) ? UiFactory.AccentBlue : UiFactory.TextSecondary;

            RefreshPresetVisuals();
        }

        private void RefreshPresetVisuals()
        {
            if (_presetDescText == null || _radarChart == null || _perfTendencyRing == null) return;
            PresetProfile p = _coord.Config.GetActivePreset();
            _suppressPresetEvent = true;
            try
            {
                for (int i = 0; i < _presetCombo.Items.Count; i++)
                {
                    ComboBoxItem it = _presetCombo.Items[i] as ComboBoxItem;
                    if (it != null && string.Equals(it.Tag as string, p.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        _presetCombo.SelectedIndex = i;
                        break;
                    }
                }
            }
            finally { _suppressPresetEvent = false; }

            _presetDescText.Text = p.Subtitle;

            double cpuScore = Math.Min(1.0, p.CpuPl1W / 105.0);
            double gpuScore = (p.GpuCtgp && p.GpuPpab) ? (0.86 + Math.Max(0, p.GpuCoreOffsetMhz) / 1000.0) : 0.35;
            double batteryScore = Math.Max(0.15, 1.0 - cpuScore * 0.72 - (p.GpuPpab ? 0.18 : 0.0));
            double quietScore = Math.Max(0.15, 1.0 - cpuScore * 0.65 - (p.ThermalModeByte == (byte)ThermalMode.Unleashed_L8 ? 0.25 : 0.0));
            _radarChart.UpdateScores(cpuScore, gpuScore, batteryScore, quietScore);

            double tendency = Math.Min(1.0, Math.Max(0.18, (cpuScore * 0.52 + gpuScore * 0.48)));
            _perfTendencyRing.Update(tendency, string.Format("{0:F0}%", tendency * 100.0), SlimMetricBar.RatioToThermalColor(tendency));
        }

        private static string GetFanModeLabel(FanControlMode m)
        {
            switch (m)
            {
                case FanControlMode.AutoBios: return "BIOS 自动";
                case FanControlMode.OfficialDefaultCurve: return "官方静音曲线";
                case FanControlMode.OfficialPerformanceCurve: return "官方狂暴曲线";
                case FanControlMode.OfficialUnleashedCurve: return "官方大师曲线";
                case FanControlMode.CustomCurve: return "自定义曲线";
                case FanControlMode.ManualFixed: return "手动锁速";
                default: return "自动";
            }
        }

        private static Button MakeTinyChip(string text, Action onClick)
        {
            Button b = UiFactory.CreateSecondaryButton(text, delegate { if (onClick != null) onClick(); });
            b.Padding = new Thickness(9, 4, 9, 4);
            b.FontSize = 11;
            b.Margin = new Thickness(0, 0, 6, 4);
            return b;
        }

        private static Grid MakeTwoColGrid()
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private static TextBlock AddKvRow(StackPanel parent, string key, string initVal)
        {
            Grid g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock k = new TextBlock { Text = key, FontSize = 12, Foreground = UiFactory.TextMuted };
            TextBlock v = new TextBlock { Text = initVal, FontSize = 12.5, Foreground = UiFactory.TextPrimary, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(k, 0); Grid.SetColumn(v, 1);
            g.Children.Add(k); g.Children.Add(v);
            parent.Children.Add(g);
            return v;
        }

        private static TextBlock AddKvRowRightAligned(StackPanel parent, string key, string initVal)
        {
            DockPanel dp = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            TextBlock v = new TextBlock { Text = initVal, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextPrimary };
            DockPanel.SetDock(v, Dock.Right);
            dp.Children.Add(v);
            dp.Children.Add(new TextBlock { Text = key, FontSize = 12, Foreground = UiFactory.TextMuted });
            parent.Children.Add(dp);
            return v;
        }
    }
}
