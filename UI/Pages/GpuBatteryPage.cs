using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;
using AXION.UI.Theme;

namespace AXION.UI.Pages
{
    /// <summary>
    /// 1:1 Windows 11 双列设置卡片风格的显卡调校、BIOS MUX 与电池养护页（对照 Preview/Perf-Full.png）。
    /// </summary>
    public class GpuBatteryPage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;

        private readonly CheckBox _ctgpToggle;
        private readonly CheckBox _ppabToggle;
        private readonly Slider _coreSlider;
        private readonly Slider _memSlider;
        private readonly TextBlock _coreText;
        private readonly TextBlock _memText;
        private readonly TextBlock _gpuLiveText;

        private readonly ComboBox _muxCombo;
        private readonly TextBlock _muxLiveText;
        private readonly ComboBox _refreshCombo;
        private readonly ComboBox _resCombo;
        private readonly ComboBox _gpuClockLimitCombo;
        private bool _suppressRefreshEvent;
        private bool _suppressResEvent;
        private bool _suppressClockLimitEvent;

        private readonly TextBlock _batHealthText;
        private readonly TextBlock _batDetailText;

        public GpuBatteryPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast)
        {
            _coord = coord;
            _toast = toast;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            PresetProfile p = _coord.Config.GetActivePreset();
            StackPanel root = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };

            // ─── Section 1: GPU 控制 ────────────────────────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE7F4", "独立显卡 (NVML) 与显示控制"));

            _gpuLiveText = new TextBlock { Text = "读取 NVML 遥测中...", FontSize = 12, Foreground = UiFactory.TextSecondary, TextWrapping = TextWrapping.Wrap };
            root.Children.Add(UiFactory.CreateCard(_gpuLiveText, new Thickness(0, 0, 0, 10), new Thickness(16, 11, 16, 11)));

            // Row 1: CTGP | PPAB
            Grid r1 = MakeTwoCol();
            _ctgpToggle = UiFactory.CreateToggle("", p.GpuCtgp);
            _ppabToggle = UiFactory.CreateToggle("", p.GpuPpab);
            Border bCtgp = UiFactory.CreateSettingRowCard("\uE945", "CTGP 功耗解锁 (+20W)", "需 L7 / L8 模式生效（以实测 NVML 上限为准）", _ctgpToggle, new Thickness(0, 0, 6, 10));
            Border bPpab = UiFactory.CreateSettingRowCard("\uEC4A", "PPAB / Dynamic Boost (+15W)", "按当前机型 NVML 实测上限动态释放", _ppabToggle, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(bCtgp, 0); Grid.SetColumn(bPpab, 1);
            r1.Children.Add(bCtgp); r1.Children.Add(bPpab);
            root.Children.Add(r1);

            // Row 2: 核心偏移 | 显存偏移
            Grid r2 = MakeTwoCol();
            _coreSlider = UiFactory.CreateSlider(HardwareConstants.GpuCoreOcMinMhz, HardwareConstants.GpuCoreOcMaxMhz, p.GpuCoreOffsetMhz, 5);
            _memSlider = UiFactory.CreateSlider(HardwareConstants.GpuMemOcMinMhz, HardwareConstants.GpuMemOcMaxMhz, p.GpuMemOffsetMhz, 10);
            _coreText = new TextBlock { Text = FormatMhz(p.GpuCoreOffsetMhz), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextPrimary };
            _memText = new TextBlock { Text = FormatMhz(p.GpuMemOffsetMhz), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextPrimary };
            _coreSlider.ValueChanged += delegate { _coreText.Text = FormatMhz((int)_coreSlider.Value); };
            _memSlider.ValueChanged += delegate { _memText.Text = FormatMhz((int)_memSlider.Value); };

            Border bCore = MakeSliderCard("GPU 核心频率偏移", "调整范围 −200 至 +200 MHz", _coreSlider, _coreText, new Thickness(0, 0, 6, 10));
            Border bMem = MakeSliderCard("GPU 显存频率偏移", "调整范围 −200 至 +400 MHz", _memSlider, _memText, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(bCore, 0); Grid.SetColumn(bMem, 1);
            r2.Children.Add(bCore); r2.Children.Add(bMem);
            root.Children.Add(r2);

            // 操作条
            StackPanel ocBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button bZero = UiFactory.CreateSecondaryButton("归零", delegate
            {
                _coreSlider.Value = 0; _memSlider.Value = 0;
                Notify(_coord.ApplyGpuSettings(_ctgpToggle.IsChecked == true, _ppabToggle.IsChecked == true, 0, 0));
            });
            bZero.Margin = new Thickness(0, 0, 8, 0);
            Button bOff = UiFactory.CreateSecondaryButton("预设 +150/+200", delegate
            {
                _ctgpToggle.IsChecked = true; _ppabToggle.IsChecked = true;
                _coreSlider.Value = 150; _memSlider.Value = 200;
            });
            bOff.Margin = new Thickness(0, 0, 8, 0);
            Button bApply = UiFactory.CreatePrimaryButton("应用 GPU 策略", delegate
            {
                Notify(_coord.ApplyGpuSettings(_ctgpToggle.IsChecked == true, _ppabToggle.IsChecked == true, (int)_coreSlider.Value, (int)_memSlider.Value));
            });
            ocBtns.Children.Add(bZero); ocBtns.Children.Add(bOff); ocBtns.Children.Add(bApply);
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE73E", "显卡功耗与频率",
                "调整频率可能影响稳定性。归零后点击应用可恢复默认偏移。", ocBtns));

            // Row 3: 图形模式 (MUX) | 屏幕刷新率
            BoardProfile bp = BoardProfileRegistry.Active;
            Grid r3 = MakeTwoCol();
            StackPanel muxRight = new StackPanel { Orientation = Orientation.Horizontal };
            _muxCombo = new ComboBox { Width = 190, Margin = new Thickness(0, 0, 8, 0) };
            if (bp == null || !bp.LacksHybridMux)
                _muxCombo.Items.Add(new ComboBoxItem { Content = "混合模式 (Hybrid · 0)", Tag = GraphicsMode.Hybrid });
            _muxCombo.SelectedIndex = _muxCombo.Items.Add(new ComboBoxItem { Content = "独显直连 (Discrete · 1)", Tag = GraphicsMode.Discrete });
            if (bp != null && bp.SupportsAdvancedOptimus)
                _muxCombo.Items.Add(new ComboBoxItem { Content = "动态直连 (Adv. Optimus · 2)", Tag = GraphicsMode.Optimus_UnsupportedOn8F06 });
            _muxCombo.Items.Add(new ComboBoxItem { Content = "纯核显 (UMAMode · 3)", Tag = GraphicsMode.UmaOnly });
            muxRight.Children.Add(_muxCombo);
            muxRight.Children.Add(UiFactory.CreateDangerButton("写入", OnApplyMux));
            StackPanel muxCardInner = new StackPanel();
            muxCardInner.Children.Add(UiFactory.CreateCardHeader("\uE7F4", "显卡模式", muxRight));
            _muxLiveText = new TextBlock
            {
                Text = (bp != null && bp.SupportsAdvancedOptimus)
                    ? ("当前：" + bp.BoardId + " 支持 Advanced Optimus (2)，写入 BIOS 模式后按提示生效")
                    : "当前：独显直连 · 8F06 无 DDS 热切，切换需重启电脑",
                FontSize = 12, Foreground = UiFactory.TextMuted, TextWrapping = TextWrapping.Wrap
            };
            muxCardInner.Children.Add(_muxLiveText);
            Border bMux = UiFactory.CreateCard(muxCardInner, new Thickness(0, 0, 6, 10), new Thickness(16, 13, 16, 13));

            _refreshCombo = new ComboBox { Width = 110 };
            List<int> rates = SystemTelemetryClient.GetSupportedRefreshRatesHz();
            int curHz = SystemTelemetryClient.GetCurrentRefreshRateHz();
            for (int i = 0; i < rates.Count; i++)
            {
                _refreshCombo.Items.Add(new ComboBoxItem { Content = rates[i] + " Hz", Tag = rates[i] });
                if (rates[i] == curHz) _refreshCombo.SelectedIndex = i;
            }
            _refreshCombo.SelectionChanged += delegate
            {
                if (_suppressRefreshEvent) return;
                ComboBoxItem it = _refreshCombo.SelectedItem as ComboBoxItem;
                if (it != null) Notify(_coord.IsSimulationMode ? HardwareOpResult.Ok("[模拟] 保留当前屏幕刷新率",true) : SystemTelemetryClient.SetRefreshRateHz((int)it.Tag));
            };
            Border bHz = UiFactory.CreateSettingRowCard("\uE7F4", "屏幕刷新率", "当前分辨率支持的刷新率", _refreshCombo, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(bMux, 0); Grid.SetColumn(bHz, 1);
            r3.Children.Add(bMux); r3.Children.Add(bHz);
            root.Children.Add(r3);

            // Row 4: GPU 频率上限限制 (NVML 锁频) | 屏幕分辨率
            Grid r4 = MakeTwoCol();
            _gpuClockLimitCombo = new ComboBox { Width = 148 };
            int[] clkOpts = new int[] { 0, 1500, 1800, 2000, 2200, 2400, 2600 };
            for (int i = 0; i < clkOpts.Length; i++)
            {
                _gpuClockLimitCombo.Items.Add(new ComboBoxItem
                {
                    Content = clkOpts[i] == 0 ? "无限制 (还原)" : (clkOpts[i] + " MHz 上限"),
                    Tag = clkOpts[i]
                });
            }
            SelectGpuClockLimit(p.GpuClockLimitMhz);
            _gpuClockLimitCombo.SelectionChanged += delegate
            {
                if (_suppressClockLimitEvent) return;
                ComboBoxItem it = _gpuClockLimitCombo.SelectedItem as ComboBoxItem;
                if (it != null) Notify(_coord.ApplyGpuClockLimit((int)it.Tag));
            };
            Border bClk = UiFactory.CreateSettingRowCard("\uEC4A", "GPU 频率上限 (NVML 锁频)",
                "限制 GPU 最高频率以显著降温静音（0=还原）", _gpuClockLimitCombo, new Thickness(0, 0, 6, 10));

            _resCombo = new ComboBox { Width = 148 };
            List<string> ress = SystemTelemetryClient.GetSupportedResolutions();
            string curRes = SystemTelemetryClient.GetCurrentResolutionText();
            _suppressResEvent = true;
            try
            {
                for (int i = 0; i < ress.Count; i++)
                {
                    _resCombo.Items.Add(new ComboBoxItem { Content = ress[i], Tag = ress[i] });
                    if (string.Equals(ress[i], curRes, StringComparison.OrdinalIgnoreCase)) _resCombo.SelectedIndex = i;
                }
            }
            finally { _suppressResEvent = false; }
            _resCombo.SelectionChanged += delegate
            {
                if (_suppressResEvent) return;
                ComboBoxItem it = _resCombo.SelectedItem as ComboBoxItem;
                if (it == null) return;
                string txt = it.Tag as string;
                if (string.IsNullOrEmpty(txt)) return;
                string[] parts = txt.Split('x');
                int w, h;
                if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out w) && int.TryParse(parts[1].Trim(), out h))
                    Notify(_coord.IsSimulationMode ? HardwareOpResult.Ok("[模拟] 保留当前分辨率",true) : SystemTelemetryClient.SetResolution(w, h));
            };
            Border bRes = UiFactory.CreateSettingRowCard("\uE7F4", "屏幕分辨率", "一键切换显示器支持的原生分辨率", _resCombo, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(bClk, 0); Grid.SetColumn(bRes, 1);
            r4.Children.Add(bClk); r4.Children.Add(bRes);
            root.Children.Add(r4);
            _refreshCombo.IsEnabled = _resCombo.IsEnabled = !_coord.IsSimulationMode;

            // ─── Section 2: 电池健康与养护 ──────────────────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE83F", "电池健康与养护"));

            StackPanel batBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button bOn = UiFactory.CreatePrimaryButton("开启养护 (~80%)", delegate { ConfirmBhm(true); });
            bOn.Margin = new Thickness(0, 0, 8, 0);
            Button bOffBhm = UiFactory.CreateSecondaryButton("关闭 (100% 满充)", delegate { ConfirmBhm(false); });
            batBtns.Children.Add(bOn);
            batBtns.Children.Add(bOffBhm);

            StackPanel batInner = new StackPanel();
            batInner.Children.Add(UiFactory.CreateCardHeader("\uE83F", "电池充电上限", batBtns));
            _batHealthText = new TextBlock { Text = "当前状态：--", FontSize = 12.5, Foreground = UiFactory.TextPrimary, Margin = new Thickness(0, 0, 0, 4) };
            _batDetailText = new TextBlock { Text = "容量与 Adaptive Battery Extender 状态：--", FontSize = 12, Foreground = UiFactory.TextMuted, TextWrapping = TextWrapping.Wrap };
            batInner.Children.Add(_batHealthText);
            batInner.Children.Add(_batDetailText);
            root.Children.Add(UiFactory.CreateCard(batInner));

            Content = root;
        }

        private void OnApplyMux(object sender, RoutedEventArgs e)
        {
            ComboBoxItem it = _muxCombo.SelectedItem as ComboBoxItem;
            if (it == null) return;
            GraphicsMode target = (GraphicsMode)it.Tag;
            if (!UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "确认写入 BIOS 图形模式",
                string.Format("即将通过 WMI SDSS (0x52) 将显卡输出模式写入为：{0}\n\n该设置修改 BIOS 启动路由，需手动重启电脑后生效。", HardwareConstants.GetGraphicsModeDisplayName(target)), "确认写入"))
                return;
            Notify(_coord.SetGraphicsMode(target));
        }

        private void ConfirmBhm(bool enable)
        {
            if (!UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "确认切换 Battery Health Manager",
                string.Format("即将通过 root\\HP\\InstrumentedBIOS 将电池养护设为「{0}」，实时同步到 EC 0x51.1 (EBHM={1}) 无需重启。确认继续？",
                    enable ? "开启 (~80% 上限)" : "关闭 (100% 满充)", enable ? 1 : 0), "确认切换"))
                return;
            Notify(_coord.SetBatteryHealthCare(enable));
        }

        public void SyncFromPreset()
        {
            PresetProfile p = _coord.Config.GetActivePreset();
            _ctgpToggle.IsChecked = p.GpuCtgp;
            _ppabToggle.IsChecked = p.GpuPpab;
            _coreSlider.Value = p.GpuCoreOffsetMhz;
            _memSlider.Value = p.GpuMemOffsetMhz;
            SelectGpuClockLimit(p.GpuClockLimitMhz);
        }

        private void SelectGpuClockLimit(int mhz)
        {
            _suppressClockLimitEvent = true;
            try
            {
                int bestIdx = 0;
                for (int i = 0; i < _gpuClockLimitCombo.Items.Count; i++)
                {
                    ComboBoxItem it = _gpuClockLimitCombo.Items[i] as ComboBoxItem;
                    if (it != null && (int)it.Tag == mhz) { bestIdx = i; break; }
                }
                _gpuClockLimitCombo.SelectedIndex = bestIdx;
            }
            finally { _suppressClockLimitEvent = false; }
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            string tgpRange = (s.GpuDefaultLimitW > 0 || s.GpuMaxLimitW > 0)
                ? string.Format("（默认 {0}W / 上限 {1}W）", s.GpuDefaultLimitW, s.GpuMaxLimitW) : "";
            _gpuLiveText.Text = s.GpuAvailable
                ? string.Format("{0}  ·  {1}°C  ·  {2:F1}W / 当前上限 {3}W{4}  ·  核心 {5} MHz ({6:+#;-#;0})  ·  显存 {7} MHz ({8:+#;-#;0})",
                    s.GpuName, s.GpuTempC, s.GpuPowerWatts, s.GpuEnforcedLimitW, tgpRange, s.GpuCoreClockMhz, s.GpuCoreOffsetMhz, s.GpuMemClockMhz, s.GpuMemOffsetMhz)
                : "独显休眠或纯核显模式";
            _muxLiveText.Text = "当前：" + HardwareConstants.GetGraphicsModeDisplayName(s.CurrentGraphicsMode) + (s.PendingGraphicsMode.HasValue
                ? " · 已写入 " + HardwareConstants.GetGraphicsModeDisplayName(s.PendingGraphicsMode.Value) + "，重启电脑后生效"
                : " · 切换需重启生效");
            _batHealthText.Text = string.Format("BIOS 设置：{0}   |   EC 0x51.1 (EBHM) = {1}",
                s.BatteryHealthManagerValue, s.EbhmBatteryHealthBit ? "1 (养护激活)" : "0 (标准满充)");
            double pct = s.BatteryDesignCapMwh > 0 ? (100.0 * s.BatteryFullCapMwh / s.BatteryDesignCapMwh) : 0;
            _batDetailText.Text = string.Format("电量 {0}% ({1}) · 满充 {2} / 设计 {3} mWh ({4:F1}%) · Adaptive Battery: {5}",
                s.BatteryPercent, s.PowerOnline ? (s.BatteryCharging ? "充电中" : "交流在线") : "电池供电",
                s.BatteryFullCapMwh, s.BatteryDesignCapMwh, pct, s.AdaptiveBatteryStatus);

            if (s.BatteryDesignCapMwh<=0 || s.BatteryFullCapMwh<=0)
                _batDetailText.Text = "电池容量暂不可用";
            _suppressRefreshEvent = true;
            try
            {
                for (int i = 0; i < _refreshCombo.Items.Count; i++)
                {
                    ComboBoxItem it = _refreshCombo.Items[i] as ComboBoxItem;
                    if (it != null && (int)it.Tag == s.CurrentRefreshRateHz) { _refreshCombo.SelectedIndex = i; break; }
                }
            }
            finally { _suppressRefreshEvent = false; }
        }

        private void Notify(HardwareOpResult r)
        {
            if (_toast != null && r != null)
                _toast(r.Success ? r.UserMessage : (r.UserMessage + (string.IsNullOrEmpty(r.RawErrorContext) ? "" : (" (" + r.RawErrorContext + ")"))),
                    r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
        }

        private static string FormatMhz(int v) { return string.Format("{0:+#;-#;0} MHz", v); }
        private static Grid MakeTwoCol()
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private static Border MakeSliderCard(string title, string sub, Slider sl, TextBlock val, Thickness margin)
        {
            StackPanel sp = new StackPanel();
            DockPanel hd = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(val, Dock.Right);
            hd.Children.Add(val);
            StackPanel left = new StackPanel();
            left.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextPrimary });
            left.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = UiFactory.TextMuted, Margin = new Thickness(0, 2, 0, 0) });
            hd.Children.Add(left);
            sp.Children.Add(hd);
            sp.Children.Add(sl);
            return UiFactory.CreateCard(sp, margin, new Thickness(16, 12, 16, 10));
        }
    }
}