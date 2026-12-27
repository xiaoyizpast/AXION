using System;
using System.Windows;
using System.Windows.Controls;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;
using AXION.UI.Theme;

namespace AXION.UI.Pages
{
    /// <summary>
    /// 1:1 Windows 11 Fluent 双列卡片风格性能与 9955HX 降压页（对照 OmenXHub Preview/Perf-Full.png）。
    /// </summary>
    public class PerformancePage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;

        private readonly ComboBox _modeCombo;
        private readonly Slider _pl1Slider;
        private readonly Slider _pl2Slider;
        private readonly Slider _tppSlider;
        private readonly TextBlock _pl1Text;
        private readonly TextBlock _pl2Text;
        private readonly TextBlock _tppText;

        private readonly CheckBox _cppcToggle;
        private readonly Slider _cppcMaxSlider;
        private readonly Slider _cppcEppSlider;
        private readonly TextBlock _cppcMaxText;
        private readonly TextBlock _cppcEppText;

        private readonly ComboBox _powerPlanCombo;
        private readonly CheckBox _ecoToggle;
        private readonly CheckBox _ecoAcToggle;
        private readonly TextBlock _ecoStatusText;
        private bool _suppressPlanEvent;

        private readonly CheckBox _coEnableToggle;
        private readonly CheckBox _coStartupToggle;
        private readonly CheckBox _coPerCoreToggle;
        private readonly Slider _coAllSlider;
        private readonly TextBlock _coAllText;
        private readonly Border _perCoreBox;
        private readonly Slider[] _coreSliders = new Slider[HardwareConstants.MaxPhysicalCores];
        private readonly TextBlock[] _coreTexts = new TextBlock[HardwareConstants.MaxPhysicalCores];
        private readonly TextBlock _coLiveText;

        public PerformancePage(HardwareCoordinator coord, Action<string, AlertSeverity> toast)
        {
            _coord = coord;
            _toast = toast;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            PresetProfile p = _coord.Config.GetActivePreset();
            StackPanel root = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };

            // ─── Section 1: CPU 与功耗控制 ──────────────────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE950", "CPU 与功耗控制"));

            BoardProfile bp = BoardProfileRegistry.Active;
            int pl1Min = bp.Pl1MinW, pl1Max = bp.Pl1MaxW;
            int pl2Min = bp.Pl2MinW, pl2Max = bp.Pl2MaxW;
            int tppMin = bp.TppMinW, tppMax = bp.TppMaxW;

            // 底层模式行
            StackPanel modeRight = new StackPanel { Orientation = Orientation.Horizontal };
            _modeCombo = new ComboBox { Width = 240, Margin = new Thickness(0, 0, 8, 0) };
            _modeCombo.Items.Add(new ComboBoxItem { Content = "L2 平衡 (0x30 · 固件默认 TGP)", Tag = (byte)ThermalMode.Balanced_L2 });
            _modeCombo.Items.Add(new ComboBoxItem { Content = "L7 狂暴 (0x31 · 动态增强 TGP)", Tag = (byte)ThermalMode.Performance_L7 });
            _modeCombo.Items.Add(new ComboBoxItem { Content = string.Format("L8 大师 (0x04 · {0}W + {1}W TPP)", pl1Max, tppMax), Tag = (byte)ThermalMode.Unleashed_L8 });
            SelectMode(p.ThermalModeByte);
            modeRight.Children.Add(_modeCombo);
            modeRight.Children.Add(UiFactory.CreateSecondaryButton("应用模式", OnApplyMode));
            root.Children.Add(UiFactory.CreateSettingRowCard("\uEC4A", "散热模式",
                "同时更新显卡和处理器的功耗策略", modeRight));

            // 2 列功耗墙卡片 (PL1 / PL2 / TPP / 应用按钮)
            Grid pwrGrid = MakeTwoCol();
            _pl1Slider = UiFactory.CreateSlider(pl1Min, pl1Max, Math.Max(pl1Min, Math.Min(pl1Max, p.CpuPl1W)), 1);
            _pl2Slider = UiFactory.CreateSlider(pl2Min, pl2Max, Math.Max(pl2Min, Math.Min(pl2Max, p.CpuPl2W)), 1);
            _tppSlider = UiFactory.CreateSlider(tppMin, tppMax, Math.Max(tppMin, Math.Min(tppMax, p.TppW)), 1);
            _pl1Text = MakeVal((int)_pl1Slider.Value + " W");
            _pl2Text = MakeVal((int)_pl2Slider.Value + " W");
            _tppText = MakeVal((int)_tppSlider.Value + " W");

            _pl1Slider.ValueChanged += delegate
            {
                int v = (int)_pl1Slider.Value;
                _pl1Text.Text = v + " W";
                if (_pl2Slider.Value < v) _pl2Slider.Value = v;
            };
            _pl2Slider.ValueChanged += delegate { _pl2Text.Text = ((int)_pl2Slider.Value) + " W"; };
            _tppSlider.ValueChanged += delegate { _tppText.Text = ((int)_tppSlider.Value) + " W"; };

            Border cPl1 = MakeSliderCard("\uE945", "CPU 持续功耗 · PL1", string.Format("范围 {0}–{1} W", pl1Min, pl1Max), _pl1Slider, _pl1Text, new Thickness(0, 0, 6, 10));
            Border cPl2 = MakeSliderCard("\uE945", "CPU 峰值功耗 · PL2", string.Format("需 ≥ PL1 且 ≤ {0} W", pl2Max), _pl2Slider, _pl2Text, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cPl1, 0); Grid.SetColumn(cPl2, 1);
            pwrGrid.Children.Add(cPl1); pwrGrid.Children.Add(cPl2);
            root.Children.Add(pwrGrid);

            Grid pwrGrid2 = MakeTwoCol();
            Border cTpp = MakeSliderCard("\uE7F4", "整机功耗预算 · TPP", string.Format("仅 L7 / L8 生效 · {0}–{1} W", tppMin, tppMax), _tppSlider, _tppText, new Thickness(0, 0, 6, 10));
            Border cApply = UiFactory.CreateSettingRowCard("\uE73E", "保存功耗限制",
                "修改当前预设的 PL1、PL2 和 TPP", UiFactory.CreatePrimaryButton("应用限制", OnApplyPower), new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cTpp, 0); Grid.SetColumn(cApply, 1);
            pwrGrid2.Children.Add(cTpp); pwrGrid2.Children.Add(cApply);
            root.Children.Add(pwrGrid2);

            // 电源计划 | EcoQoS 效率模式 (对标 OmenXHub Preview/Perf-Full.png)
            Grid sysOptGrid = MakeTwoCol();
            _powerPlanCombo = new ComboBox { Width = 132 };
            _powerPlanCombo.Items.Add(new ComboBoxItem { Content = "节能模式", Tag = "power_saver" });
            _powerPlanCombo.Items.Add(new ComboBoxItem { Content = "平衡模式", Tag = "balanced" });
            _powerPlanCombo.Items.Add(new ComboBoxItem { Content = "高性能", Tag = "high_performance" });
            SelectPowerPlan(p.WindowsPowerPlan);
            _powerPlanCombo.SelectionChanged += delegate
            {
                if (_suppressPlanEvent) return;
                ComboBoxItem it = _powerPlanCombo.SelectedItem as ComboBoxItem;
                if (it != null) Notify(_coord.ApplyWindowsPowerPlan(it.Tag as string));
            };
            Border cPlan = UiFactory.CreateSettingRowCard("\uE7E8", "Windows 电源计划", "快速切换系统电源调度方案", _powerPlanCombo, new Thickness(0, 0, 6, 10));

            StackPanel ecoCardSp = new StackPanel();
            _ecoToggle = UiFactory.CreateToggle("", _coord.Config.EcoQoS.Enabled);
            _ecoToggle.Click += delegate
            {
                _coord.Config.EcoQoS.Enabled = (_ecoToggle.IsChecked == true);
                _coord.SaveConfigQuiet();
                if (!_coord.Config.EcoQoS.Enabled) _coord.ProcessOptimizer.ReleaseAllEcoQoS();
                if (_toast != null) _toast(_coord.Config.EcoQoS.Enabled ? "EcoQoS 后台进程节能限流已开启" : "已关闭 EcoQoS 并恢复所有后台进程", AlertSeverity.Info);
            };
            ecoCardSp.Children.Add(UiFactory.CreateCardHeader("\uE7B8", "EcoQoS 后台效率模式", _ecoToggle));
            DockPanel ecoSubRow = new DockPanel();
            _ecoAcToggle = UiFactory.CreateToggle("插电也限流", _coord.Config.EcoQoS.ThrottleOnAc);
            _ecoAcToggle.Click += delegate { _coord.Config.EcoQoS.ThrottleOnAc = (_ecoAcToggle.IsChecked == true); _coord.SaveConfigQuiet(); };
            DockPanel.SetDock(_ecoAcToggle, Dock.Right);
            ecoSubRow.Children.Add(_ecoAcToggle);
            _ecoStatusText = new TextBlock { Text = "自动限制非前台后台进程功耗", FontSize = 12, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center };
            ecoSubRow.Children.Add(_ecoStatusText);
            ecoCardSp.Children.Add(ecoSubRow);
            Border cEco = UiFactory.CreateCard(ecoCardSp, new Thickness(6, 0, 0, 10), new Thickness(16, 12, 16, 12));

            Grid.SetColumn(cPlan, 0); Grid.SetColumn(cEco, 1);
            sysOptGrid.Children.Add(cPlan); sysOptGrid.Children.Add(cEco);
            root.Children.Add(sysOptGrid);

            // ─── Section 2: AMD CPPC 精准安全限频（Intel 平台自动只读锁定） ─────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE9D9",
                bp.SupportsAmdCppc ? "处理器频率与能效 · AMD CPPC" : "处理器频率与能效 · Intel HWP（由电源模式协同控制）"));

            _cppcToggle = UiFactory.CreateToggle("", p.CppcLimitEnabled);
            StackPanel cppcBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            cppcBtns.Children.Add(_cppcToggle);
            Button rstCppc = UiFactory.CreateSecondaryButton("恢复默认", delegate
            {
                _cppcToggle.IsChecked = false;
                _cppcMaxSlider.Value = HardwareConstants.CppcHighestPerf;
                _cppcEppSlider.Value = 0;
                Notify(_coord.ApplyCppcOnly(false, HardwareConstants.CppcLowestPerf, HardwareConstants.CppcHighestPerf, 0));
            });
            rstCppc.Margin = new Thickness(12, 0, 8, 0);
            cppcBtns.Children.Add(rstCppc);
            Button applyCppcBtn = UiFactory.CreatePrimaryButton("应用", delegate
            {
                Notify(_coord.ApplyCppcOnly(_cppcToggle.IsChecked == true, HardwareConstants.CppcLowestPerf, (int)_cppcMaxSlider.Value, (int)_cppcEppSlider.Value));
            });
            cppcBtns.Children.Add(applyCppcBtn);
            cppcBtns.IsEnabled = bp.SupportsAmdCppc;
            root.Children.Add(UiFactory.CreateSettingRowCard("\uEC4A", "启用 CPPC 频率上限与能效偏好",
                bp.SupportsAmdCppc ? "调整频率上限与性能偏好，频率为估算值" : ("当前为 " + bp.CpuModelHint + "，不使用 AMD CPPC 写入；请通过上方功耗墙与 Windows 电源模式调节"), cppcBtns));

            Grid cppcGrid = MakeTwoCol();
            _cppcMaxSlider = UiFactory.CreateSlider(HardwareConstants.CppcLowestNonlinearPerf, HardwareConstants.CppcHighestPerf, p.CppcMaxPerf, 1);
            _cppcEppSlider = UiFactory.CreateSlider(0, 255, p.CppcEpp, 1);
            _cppcMaxSlider.IsEnabled = bp.SupportsAmdCppc;
            _cppcEppSlider.IsEnabled = bp.SupportsAmdCppc;
            _cppcMaxText = MakeVal(FormatCppc(p.CppcMaxPerf));
            _cppcEppText = MakeVal(p.CppcEpp.ToString());
            _cppcMaxSlider.ValueChanged += delegate { _cppcMaxText.Text = FormatCppc((int)_cppcMaxSlider.Value); };
            _cppcEppSlider.ValueChanged += delegate { _cppcEppText.Text = ((int)_cppcEppSlider.Value).ToString(); };

            Border cMax = MakeSliderCard(null, "MaxPerf 频率上限", "76≈2.18GHz · 115≈3.30GHz · 226=满血", _cppcMaxSlider, _cppcMaxText, new Thickness(0, 0, 6, 10));
            Border cEpp = MakeSliderCard(null, "EPP 能效偏好", "数值越低越偏向性能，越高越偏向节能", _cppcEppSlider, _cppcEppText, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cMax, 0); Grid.SetColumn(cEpp, 1);
            cppcGrid.Children.Add(cMax); cppcGrid.Children.Add(cEpp);
            root.Children.Add(cppcGrid);

            // ─── Section 3: AMD SMU Curve Optimizer 降压（Intel 平台禁用） ─────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE9E9",
                bp.SupportsAmdCurveOptimizer ? "电压调节 · Curve Optimizer" : "电压调节 · AMD 专属（当前 Intel 平台不可用）"));

            CurveOptimizerConfig coCfg = _coord.Config.CurveOptimizer;
            StackPanel coStack = new StackPanel { IsEnabled = bp.SupportsAmdCurveOptimizer };
            WrapPanel coFlags = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            _coEnableToggle = UiFactory.CreateToggle("启用电压偏移", coCfg.Enabled);
            _coEnableToggle.Margin = new Thickness(0, 0, 22, 6);
            _coStartupToggle = UiFactory.CreateToggle("启动时应用", coCfg.ApplyOnStartup);
            _coStartupToggle.Margin = new Thickness(0, 0, 22, 6);
            _coPerCoreToggle = UiFactory.CreateToggle("双 CCD 16 核分核模式", coCfg.PerCoreMode);
            coFlags.Children.Add(_coEnableToggle);
            coFlags.Children.Add(_coStartupToggle);
            coFlags.Children.Add(_coPerCoreToggle);
            coStack.Children.Add(coFlags);

            _coAllSlider = UiFactory.CreateSlider(HardwareConstants.CoMinSafeOffset, 0, coCfg.AllCoreOffset, 1);
            _coAllText = MakeVal(coCfg.AllCoreOffset.ToString());
            _coAllSlider.ValueChanged += delegate { _coAllText.Text = ((int)_coAllSlider.Value).ToString(); };
            DockPanel coHd = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(_coAllText, Dock.Right);
            coHd.Children.Add(_coAllText);
            coHd.Children.Add(new TextBlock { Text = "全核负压偏移（推荐起步 -5 ~ -15 · 硬下限 -40 · 重启自动清零）", FontSize = 12, Foreground = UiFactory.TextSecondary });
            coStack.Children.Add(coHd);
            coStack.Children.Add(_coAllSlider);

            _perCoreBox = BuildPerCoreBox(coCfg);
            _perCoreBox.Visibility = coCfg.PerCoreMode ? Visibility.Visible : Visibility.Collapsed;
            _coPerCoreToggle.Click += delegate { _perCoreBox.Visibility = (_coPerCoreToggle.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed; };
            coStack.Children.Add(_perCoreBox);

            DockPanel coFoot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            StackPanel coBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button clrGuard = UiFactory.CreateSecondaryButton("清除看门狗", delegate
            {
                _coord.CoManager.ClearCrashGuardFlag();
                if (_toast != null) _toast("已清除 CO 崩溃看门狗标记", AlertSeverity.Info);
            });
            clrGuard.Margin = new Thickness(0, 0, 8, 0);
            Button zeroBtn = UiFactory.CreateSecondaryButton("归零 (0)", delegate
            {
                _coEnableToggle.IsChecked = false;
                _coAllSlider.Value = 0;
                for (int i = 0; i < _coreSliders.Length; i++) _coreSliders[i].Value = 0;
                Notify(_coord.ResetCurveOptimizer());
            });
            zeroBtn.Margin = new Thickness(0, 0, 8, 0);
            coBtns.Children.Add(clrGuard);
            coBtns.Children.Add(zeroBtn);
            coBtns.Children.Add(UiFactory.CreatePrimaryButton("应用降压", OnApplyCo));
            DockPanel.SetDock(coBtns, Dock.Right);
            coFoot.Children.Add(coBtns);

            _coLiveText = new TextBlock { FontSize = 12, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
            coFoot.Children.Add(_coLiveText);
            coStack.Children.Add(coFoot);

            root.Children.Add(UiFactory.CreateCard(coStack));
            Content = root;
        }

        private Border BuildPerCoreBox(CurveOptimizerConfig cfg)
        {
            Grid two = MakeTwoCol();
            for (int ccd = 0; ccd < 2; ccd++)
            {
                StackPanel col = new StackPanel { Margin = new Thickness(ccd == 0 ? 0 : 12, 0, 0, 0) };
                col.Children.Add(new TextBlock
                {
                    Text = ccd == 0 ? "CCD 0 · 32 MB L3 (核心 0–7)" : "CCD 1 · 32 MB L3 (核心 8–15)",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiFactory.TextSecondary,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                for (int k = 0; k < 8; k++)
                {
                    int idx = ccd * 8 + k;
                    int val = (cfg.PerCoreOffsets != null && idx < cfg.PerCoreOffsets.Length) ? cfg.PerCoreOffsets[idx] : 0;
                    Grid row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                    TextBlock lb = new TextBlock { Text = "C" + idx, FontSize = 12, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center };
                    Slider sl = UiFactory.CreateSlider(HardwareConstants.CoMinSafeOffset, 0, val, 1);
                    TextBlock vt = new TextBlock { Text = val.ToString(), FontSize = 12, Foreground = UiFactory.TextPrimary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    int cap = idx;
                    sl.ValueChanged += delegate { _coreTexts[cap].Text = ((int)sl.Value).ToString(); };
                    _coreSliders[idx] = sl; _coreTexts[idx] = vt;
                    Grid.SetColumn(lb, 0); Grid.SetColumn(sl, 1); Grid.SetColumn(vt, 2);
                    row.Children.Add(lb); row.Children.Add(sl); row.Children.Add(vt);
                    col.Children.Add(row);
                }
                Grid.SetColumn(col, ccd);
                two.Children.Add(col);
            }
            return new Border
            {
                Background = UiFactory.BgInnerWell,
                BorderBrush = UiFactory.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 10, 0, 0),
                Child = two
            };
        }

        private async void OnApplyMode(object sender, RoutedEventArgs e)
        {
            ComboBoxItem it = _modeCombo.SelectedItem as ComboBoxItem;
            if (it == null) return;
            var mode=(ThermalMode)(byte)it.Tag;
            Button source=(Button)sender;
            source.IsEnabled=false;
            try { Notify(await System.Threading.Tasks.Task.Run(delegate { return _coord.ApplyThermalModeOnly(mode); })); }
            finally { source.IsEnabled=true; }
        }

        private void OnApplyPower(object sender, RoutedEventArgs e)
        {
            Notify(_coord.ApplyPowerLimitsOnly((int)_pl1Slider.Value, (int)_pl2Slider.Value, (int)_tppSlider.Value));
        }

        private void OnApplyCo(object sender, RoutedEventArgs e)
        {
            bool en = (_coEnableToggle.IsChecked == true);
            bool per = (_coPerCoreToggle.IsChecked == true);
            int allV = (int)_coAllSlider.Value;
            int minV = allV;
            if (per)
            {
                minV = 0;
                for (int i = 0; i < _coreSliders.Length; i++)
                    if ((int)_coreSliders[i].Value < minV) minV = (int)_coreSliders[i].Value;
            }
            if (en && minV < HardwareConstants.CoWarnThreshold)
            {
                if (!UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "较大负压二次确认",
                    string.Format("即将对 9955HX 下发最深 {0} 的易失性 CO 负压（偏移过大可能导致系统异常重启或数据丢失）。建议从 -5 起步逐步验证。确认继续？", minV), "确认下发"))
                    return;
            }
            CurveOptimizerConfig cfg = _coord.Config.CurveOptimizer;
            cfg.Enabled = en;
            cfg.ApplyOnStartup = (_coStartupToggle.IsChecked == true);
            cfg.PerCoreMode = per;
            cfg.AllCoreOffset = allV;
            for (int i = 0; i < HardwareConstants.MaxPhysicalCores; i++) cfg.PerCoreOffsets[i] = (int)_coreSliders[i].Value;
            Notify(_coord.ApplyCurveOptimizer());
        }

        public void SyncFromPreset()
        {
            PresetProfile p = _coord.Config.GetActivePreset();
            SelectMode(p.ThermalModeByte);
            _pl1Slider.Value = p.CpuPl1W;
            _pl2Slider.Value = p.CpuPl2W;
            _tppSlider.Value = p.TppW;
            _cppcToggle.IsChecked = p.CppcLimitEnabled;
            _cppcMaxSlider.Value = p.CppcMaxPerf;
            _cppcEppSlider.Value = p.CppcEpp;
            SelectPowerPlan(p.WindowsPowerPlan);
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            _coLiveText.Text = string.Format("SMU {0} · CO={1} · 看门狗={2}",
                s.SmuVersion, s.CoEnabled ? s.ActiveAllCoreCo.ToString() : "关闭(0)", s.CoCrashGuardTripped ? "已拦截" : "正常");
            _ecoStatusText.Text = _coord.Config.EcoQoS.Enabled
                ? string.Format("运行中 · 当前已温和限流 {0} 个后台进程", s.EcoQoSThrottledCount)
                : "限制后台进程功耗";
        }

        private void SelectPowerPlan(string key)
        {
            _suppressPlanEvent = true;
            try
            {
                string target = string.IsNullOrEmpty(key) ? "balanced" : key;
                for (int i = 0; i < _powerPlanCombo.Items.Count; i++)
                {
                    ComboBoxItem it = _powerPlanCombo.Items[i] as ComboBoxItem;
                    if (it != null && string.Equals(it.Tag as string, target, StringComparison.OrdinalIgnoreCase))
                    {
                        _powerPlanCombo.SelectedIndex = i;
                        return;
                    }
                }
                _powerPlanCombo.SelectedIndex = 1;
            }
            finally { _suppressPlanEvent = false; }
        }

        private void SelectMode(byte b)
        {
            for (int i = 0; i < _modeCombo.Items.Count; i++)
            {
                ComboBoxItem it = _modeCombo.Items[i] as ComboBoxItem;
                if (it != null && (byte)it.Tag == b) { _modeCombo.SelectedIndex = i; return; }
            }
            _modeCombo.SelectedIndex = 0;
        }

        private void Notify(HardwareOpResult r)
        {
            if (_toast != null && r != null)
                _toast(r.Success ? r.UserMessage : (r.UserMessage + (string.IsNullOrEmpty(r.RawErrorContext) ? "" : (" (" + r.RawErrorContext + ")"))),
                    r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
        }

        private static string FormatCppc(int v) { return string.Format("{0} (~{1} MHz)", v, HardwareConstants.EstimateCppcFreqMhz(v)); }
        private static TextBlock MakeVal(string s) { return new TextBlock { Text = s, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextPrimary }; }
        private static Grid MakeTwoCol()
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private static Border MakeSliderCard(string glyph, string title, string sub, Slider sl, TextBlock val, Thickness margin)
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
