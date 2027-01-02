using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;
using AXION.UI.Theme;

namespace AXION.UI.Pages
{
    /// <summary>
    /// 实用工具箱（融合 OmenXHub 的 CoreKeep 双 CCD 绑核引擎 + OtherPage 系统快捷开关与本地 HTTP API）。
    /// </summary>
    public class ToolboxPage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;

        private readonly CheckBox _coreKeepToggle;
        private readonly ComboBox _procCombo;
        private readonly ComboBox _ccdModeCombo;
        private readonly StackPanel _rulesList;
        private readonly TextBlock _coreKeepStatusText;

        private readonly CheckBox _smartChargeToggle;
        private readonly CheckBox _numLockToggle;
        private readonly CheckBox _capsLockToggle;
        private readonly CheckBox _touchpadToggle;
        private readonly CheckBox _httpApiToggle;
        private readonly TextBlock _httpApiStatusText;
        private bool _suppressQuickToggle;

        public ToolboxPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast)
        {
            _coord = coord;
            _toast = toast;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            StackPanel root = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };

            // ─── Section 1: 9955HX 双 CCD Core Keep 引擎 ───────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE950", "处理器核心分配 · Core Keep"));

            StackPanel ckCard = new StackPanel();
            _coreKeepToggle = UiFactory.CreateToggle("自动分配核心", _coord.Config.CoreKeep.Enabled);
            _coreKeepToggle.Click += delegate
            {
                _coord.Config.CoreKeep.Enabled = (_coreKeepToggle.IsChecked == true);
                _coord.SaveConfigQuiet();
                if (!_coord.Config.CoreKeep.Enabled) _coord.ProcessOptimizer.ReleaseAllCoreKeep();
                if (_toast != null) _toast(_coord.Config.CoreKeep.Enabled ? "双 CCD Core Keep 守护已开启" : "已关闭 Core Keep 并释放核心亲和性", AlertSeverity.Info);
            };
            ckCard.Children.Add(UiFactory.CreateCardHeader("\uE950", "游戏与后台任务分配", _coreKeepToggle));

            // 双 CCD 16 核可视化块
            WrapPanel ccdVisual = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
            for (int c = 0; c < 16; c++)
            {
                bool isCcd0 = (c < 8);
                Border coreChip = new Border
                {
                    Width = 54,
                    Height = 32,
                    Margin = new Thickness(0, 0, 5, 5),
                    CornerRadius = new CornerRadius(5),
                    Background = isCcd0 ? UiFactory.FreezeAlphaBrush(36, 96, 205, 255) : UiFactory.FreezeAlphaBrush(34, 167, 139, 250),
                    BorderBrush = isCcd0 ? UiFactory.FreezeAlphaBrush(90, 96, 205, 255) : UiFactory.FreezeAlphaBrush(90, 167, 139, 250),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = string.Format("C{0}\nCCD{1}", c, isCcd0 ? 0 : 1),
                        FontSize = 9.5,
                        TextAlignment = TextAlignment.Center,
                        Foreground = UiFactory.TextPrimary,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                ccdVisual.Children.Add(coreChip);
            }
            ckCard.Children.Add(ccdVisual);

            _coreKeepStatusText = new TextBlock { Text = "CCD0 (Core 0-7, 32MB L3) 适合竞技网游低延迟 · CCD1 (Core 8-15, 32MB L3) 适合后台下载/直播分流", FontSize = 12, Foreground = UiFactory.TextMuted, Margin = new Thickness(0, 0, 0, 10) };
            ckCard.Children.Add(_coreKeepStatusText);

            // 添加绑核规则条
            WrapPanel addBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            _procCombo = new ComboBox { Width = 190, Margin = new Thickness(0, 0, 8, 4) };
            RefreshProcList();
            _ccdModeCombo = new ComboBox { Width = 195, Margin = new Thickness(0, 0, 8, 4) };
            _ccdModeCombo.Items.Add(new ComboBoxItem { Content = "仅 CCD0 (0-7 游戏低延迟)", Tag = 0 });
            _ccdModeCombo.Items.Add(new ComboBoxItem { Content = "仅 CCD1 (8-15 后台隔离)", Tag = 1 });
            _ccdModeCombo.Items.Add(new ComboBoxItem { Content = "全 16 核 (CCD0+CCD1)", Tag = 2 });
            _ccdModeCombo.SelectedIndex = 0;

            Button bAddRule = UiFactory.CreatePrimaryButton("添加规则", OnAddCoreKeepRule);
            bAddRule.Margin = new Thickness(0, 0, 8, 4);
            Button bRelAll = UiFactory.CreateSecondaryButton("释放全核", delegate
            {
                _coord.ProcessOptimizer.ReleaseAllCoreKeep();
                if (_toast != null) _toast("已还原所有受管进程至全 16 核", AlertSeverity.Info);
            });
            bRelAll.Margin = new Thickness(0, 0, 0, 4);

            addBar.Children.Add(_procCombo);
            addBar.Children.Add(_ccdModeCombo);
            addBar.Children.Add(bAddRule);
            addBar.Children.Add(bRelAll);
            ckCard.Children.Add(addBar);

            _rulesList = new StackPanel();
            RebuildRulesList();
            ckCard.Children.Add(_rulesList);
            root.Children.Add(UiFactory.CreateCard(ckCard));

            // ─── Section 2: 系统快捷工具 (对标 OmenXHub OtherPage) ────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE712", "系统快捷控制与外部集成"));

            _smartChargeToggle = UiFactory.CreateToggle("", false);
            _smartChargeToggle.Click += delegate
            {
                if (_suppressQuickToggle) return;
                HardwareOpResult r = _coord.SetBatteryHealthCare(_smartChargeToggle.IsChecked == true);
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
            };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE83F", "智能充电 (80% 电池养护)",
                "长时间插电时将充电上限设在约 80%", _smartChargeToggle));

            Grid keyRow = MakeTwoCol();
            _numLockToggle = UiFactory.CreateToggle("", SystemTelemetryClient.IsKeyToggled(SystemTelemetryClient.VK_NUMLOCK));
            _numLockToggle.Click += delegate { if (!_coord.IsSimulationMode) SystemTelemetryClient.ToggleVirtualKey(SystemTelemetryClient.VK_NUMLOCK); };
            Border cNum = UiFactory.CreateSettingRowCard("\uE75F", "数字小键盘锁定 (NumLock)", "切换数字小键盘输入状态", _numLockToggle, new Thickness(0, 0, 6, 10));

            _capsLockToggle = UiFactory.CreateToggle("", SystemTelemetryClient.IsKeyToggled(SystemTelemetryClient.VK_CAPITAL));
            _capsLockToggle.Click += delegate { if (!_coord.IsSimulationMode) SystemTelemetryClient.ToggleVirtualKey(SystemTelemetryClient.VK_CAPITAL); };
            Border cCaps = UiFactory.CreateSettingRowCard("\uE765", "大写键锁定 (CapsLock)", "切换键盘大写锁定状态", _capsLockToggle, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cNum, 0); Grid.SetColumn(cCaps, 1);
            keyRow.Children.Add(cNum); keyRow.Children.Add(cCaps);
            root.Children.Add(keyRow);

            _touchpadToggle = UiFactory.CreateToggle("", SystemTelemetryClient.GetTouchpadEnabled());
            _touchpadToggle.Click += delegate
            {
                HardwareOpResult r = _coord.IsSimulationMode ? HardwareOpResult.Ok("[模拟] 未修改触摸板",true) : SystemTelemetryClient.SetTouchpadEnabled(_touchpadToggle.IsChecked == true);
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Warning);
            };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE7C1", "精确式触摸板开关",
                "禁用或启用系统精确式触摸板（外接鼠标打游戏防掌心误触）", _touchpadToggle));

            // HTTP API
            StackPanel apiRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _httpApiStatusText = new TextBlock { Text = "已停止", FontSize = 12, Foreground = UiFactory.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            Button copyUrlBtn = UiFactory.CreateSecondaryButton("复制接口", delegate
            {
                try
                {
                    string url = string.Format("http://127.0.0.1:{0}/api/status", _coord.Config.HttpApiPort);
                    Clipboard.SetText(url);
                    if (_toast != null) _toast("已复制: " + url, AlertSeverity.Success);
                }
                catch { }
            });
            copyUrlBtn.Margin = new Thickness(0, 0, 10, 0);
            _httpApiToggle = UiFactory.CreateToggle("", _coord.Config.HttpApiEnabled);
            _httpApiToggle.Click += delegate
            {
                HardwareOpResult r = _coord.SetHttpApiEnabled(_httpApiToggle.IsChecked == true, _coord.Config.HttpApiPort);
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
            };
            apiRight.Children.Add(_httpApiStatusText);
            apiRight.Children.Add(copyUrlBtn);
            apiRight.Children.Add(_httpApiToggle);
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE774", string.Format("本地只读 HTTP API (127.0.0.1:{0})", _coord.Config.HttpApiPort),
                "向本机副屏监控、Rainmeter 或脚本提供实时 JSON 遥测 (/api/status 与 /api/presets)，仅限本机访问并拦截网页跨源读取", apiRight));

            if (_coord.IsSimulationMode)
            {
                _numLockToggle.IsEnabled = _capsLockToggle.IsEnabled = _touchpadToggle.IsEnabled = _httpApiToggle.IsEnabled = false;
                _httpApiToggle.IsChecked = false;
            }
            Content = root;
        }

        private void RefreshProcList()
        {
            _procCombo.Items.Clear();
            List<string> procs = ProcessOptimizerService.ListRunningUserProcessNames();
            for (int i = 0; i < procs.Count; i++) _procCombo.Items.Add(procs[i]);
            if (_procCombo.Items.Count > 0) _procCombo.SelectedIndex = 0;
        }

        private void OnAddCoreKeepRule(object sender, RoutedEventArgs e)
        {
            string pName = ProcessOptimizerService.NormalizeProcName(_procCombo.SelectedItem as string);
            if (string.IsNullOrEmpty(pName)) return;
            ComboBoxItem modeIt = _ccdModeCombo.SelectedItem as ComboBoxItem;
            int mode = (modeIt != null && modeIt.Tag is int) ? (int)modeIt.Tag : 0;

            List<CoreKeepRule> rules = _coord.Config.CoreKeep.Rules;
            for (int i = 0; i < rules.Count; i++)
            {
                if (string.Equals(rules[i].ProcessName, pName, StringComparison.OrdinalIgnoreCase))
                {
                    rules[i].TargetMode = mode;
                    rules[i].Enabled = true;
                    _coord.SaveConfigQuiet();
                    RebuildRulesList();
                    if (_toast != null) _toast("已更新绑核规则: " + pName, AlertSeverity.Success);
                    return;
                }
            }
            rules.Add(new CoreKeepRule { ProcessName = pName, TargetMode = mode, Enabled = true });
            _coord.SaveConfigQuiet();
            RebuildRulesList();
            if (_toast != null) _toast("已添加 Core Keep 规则: " + pName, AlertSeverity.Success);
        }

        private void RebuildRulesList()
        {
            _rulesList.Children.Clear();
            List<CoreKeepRule> rules = _coord.Config.CoreKeep.Rules;
            if (rules.Count == 0)
            {
                _rulesList.Children.Add(new TextBlock { Text = "暂无进程绑核规则，可从上方选择进程添加。", FontSize = 12, Foreground = UiFactory.TextMuted });
                return;
            }
            for (int i = 0; i < rules.Count; i++)
            {
                CoreKeepRule r = rules[i];
                DockPanel row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                Button del = UiFactory.CreateSecondaryButton("删除", delegate
                {
                    rules.Remove(r);
                    _coord.SaveConfigQuiet();
                    RebuildRulesList();
                });
                del.Padding = new Thickness(9, 3, 9, 3);
                del.FontSize = 11;
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);

                CheckBox en = UiFactory.CreateToggle("", r.Enabled);
                en.Margin = new Thickness(0, 0, 10, 0);
                en.Click += delegate { r.Enabled = (en.IsChecked == true); _coord.SaveConfigQuiet(); };
                DockPanel.SetDock(en, Dock.Right);
                row.Children.Add(en);

                StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(new TextBlock { Text = r.ProcessName + ".exe", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextPrimary });
                left.Children.Add(new TextBlock { Text = ProcessOptimizerService.GetModeLabel(r.TargetMode), FontSize = 12, Foreground = UiFactory.TextMuted });
                row.Children.Add(left);

                _rulesList.Children.Add(new Border
                {
                    Background = UiFactory.BgInnerWell,
                    BorderBrush = UiFactory.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(12, 7, 12, 7),
                    Margin = new Thickness(0, 0, 0, 5),
                    Child = row
                });
            }
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            _coreKeepStatusText.Text = string.Format("当前已锁定进程数：{0}  ·  CCD0 (0-7 32MB L3) 低延迟  |  CCD1 (8-15 32MB L3) 后台分流", s.CoreKeepAppliedCount);

            _suppressQuickToggle = true;
            try
            {
                _smartChargeToggle.IsChecked = s.EbhmBatteryHealthBit;
                _numLockToggle.IsChecked = SystemTelemetryClient.IsKeyToggled(SystemTelemetryClient.VK_NUMLOCK);
                _capsLockToggle.IsChecked = SystemTelemetryClient.IsKeyToggled(SystemTelemetryClient.VK_CAPITAL);
            }
            finally { _suppressQuickToggle = false; }

            _httpApiStatusText.Text = s.HttpApiRunning ? "监听中" : "已停止";
            _httpApiStatusText.Foreground = s.HttpApiRunning ? UiFactory.AccentEmerald : UiFactory.TextMuted;
        }

        private static Grid MakeTwoCol()
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }
    }
}