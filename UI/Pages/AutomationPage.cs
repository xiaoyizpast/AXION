using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AXION.Models;
using AXION.Services;
using AXION.UI.Theme;

namespace AXION.UI.Pages
{
    /// <summary>
    /// 懒人全自动场景引擎页（对标并简化 OmenXHub AutomationPage：无需写脚本，开箱即用插拔电/游戏加速/低电量/快捷操作）。
    /// </summary>
    public class AutomationPage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;

        private readonly CheckBox _masterToggle;
        private readonly TextBlock _statusBadgeText;
        private readonly ComboBox _acPresetCombo;
        private readonly ComboBox _batPresetCombo;
        private readonly ComboBox _gamePresetCombo;
        private readonly ComboBox _runningProcCombo;
        private readonly TextBox _manualProcBox;
        private readonly WrapPanel _gameChipsPanel;

        public AutomationPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast)
        {
            _coord = coord;
            _toast = toast;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            AutomationConfig ac = _coord.Config.Automation;
            StackPanel root = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };

            // ─── 总开关 + 实时状态 ─────────────────────────────────────────
            StackPanel masterRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _statusBadgeText = new TextBlock { Text = "运行中", FontSize = 12, Foreground = UiFactory.AccentEmerald, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            _masterToggle = UiFactory.CreateToggle("", ac.Enabled);
            _masterToggle.Click += delegate
            {
                ac.Enabled = (_masterToggle.IsChecked == true);
                _coord.SaveConfigQuiet();
                if (_toast != null) _toast(ac.Enabled ? "懒人自动化守护已开启" : "懒人自动化守护已暂停", AlertSeverity.Info);
            };
            masterRight.Children.Add(_statusBadgeText);
            masterRight.Children.Add(_masterToggle);
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE945", "自动切换场景",
                "后台低开销自动感知电源插拔、游戏启停与低电量，自动切换最佳预设与刷新率（退出游戏自动还原）", masterRight));

            // ─── 一键懒人快捷情景 (Quick Actions) ─────────────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE768", "快捷场景"));
            Grid quickGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border q1 = MakeQuickCard("\uE7FC", "游戏加速", "应用下方游戏加速预设 + 最高刷新率 + 清理内存", "启动加速", new Thickness(0, 0, 6, 0),
                delegate { _coord.QueueQuickAction("game_ready"); });
            Border q2 = MakeQuickCard("\uE708", "静音模式", "超静音续航 + 60Hz + 关键盘背光 + EcoQoS", "立即静音", new Thickness(3, 0, 3, 0),
                delegate { _coord.QueueQuickAction("silent_library"); });
            Border q3 = MakeQuickCard("\uE9D9", "快速降温", "释放系统工作集内存 + 双风扇强冷急速降温", "立即降温", new Thickness(6, 0, 0, 0),
                delegate { _coord.QueueQuickAction("cool_purge"); });
            Grid.SetColumn(q1, 0); Grid.SetColumn(q2, 1); Grid.SetColumn(q3, 2);
            quickGrid.Children.Add(q1); quickGrid.Children.Add(q2); quickGrid.Children.Add(q3);
            root.Children.Add(quickGrid);

            // ─── 电源插拔 & 低电量全自动联动 ───────────────────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE83F", "电源插拔与低电量自动联动"));

            Grid pwrRow1 = MakeTwoCol();
            CheckBox chkAcBat = UiFactory.CreateToggle("", ac.AutoAcBatterySwitch);
            chkAcBat.Click += delegate { ac.AutoAcBatterySwitch = (chkAcBat.IsChecked == true); _coord.SaveConfigQuiet(); };
            Border cAcBat = UiFactory.CreateSettingRowCard("\uE945", "插拔电源自动切换预设", "插电释放性能，离电瞬间静音续航", chkAcBat, new Thickness(0, 0, 6, 10));

            CheckBox chkLowBat = UiFactory.CreateToggle("", ac.LowBatteryGuardEnabled);
            chkLowBat.Click += delegate { ac.LowBatteryGuardEnabled = (chkLowBat.IsChecked == true); _coord.SaveConfigQuiet(); };
            Border cLowBat = UiFactory.CreateSettingRowCard("\uE850", string.Format("低电量护航 (≤ {0}%)", ac.LowBatteryThresholdPct), "离电低电量自动强制切超静音 + 60Hz", chkLowBat, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cAcBat, 0); Grid.SetColumn(cLowBat, 1);
            pwrRow1.Children.Add(cAcBat); pwrRow1.Children.Add(cLowBat);
            root.Children.Add(pwrRow1);

            Grid pwrRow2 = MakeTwoCol();
            _acPresetCombo = CreatePresetCombo(_coord.Config.AcPresetId, delegate(string id) { _coord.Config.AcPresetId = id; _coord.SaveConfigQuiet(); });
            _batPresetCombo = CreatePresetCombo(_coord.Config.BatteryPresetId, delegate(string id) { _coord.Config.BatteryPresetId = id; _coord.SaveConfigQuiet(); });
            Border cAcP = UiFactory.CreateSettingRowCard("\uE83E", "插电时自动切至", "交流电源接入后的默认预设", _acPresetCombo, new Thickness(0, 0, 6, 10));
            Border cBatP = UiFactory.CreateSettingRowCard("\uE854", "拔电时自动切至", "切换为电池供电时的默认预设", _batPresetCombo, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cAcP, 0); Grid.SetColumn(cBatP, 1);
            pwrRow2.Children.Add(cAcP); pwrRow2.Children.Add(cBatP);
            root.Children.Add(pwrRow2);

            Grid pwrRow3 = MakeTwoCol();
            CheckBox chkBat60 = UiFactory.CreateToggle("", ac.BatteryAuto60Hz);
            chkBat60.Click += delegate
            {
                bool on = (chkBat60.IsChecked == true);
                ac.BatteryAuto60Hz = on;
                ac.AcAutoMaxHz = on;
                _coord.SaveConfigQuiet();
            };
            Border cBat60 = UiFactory.CreateSettingRowCard("\uE7F4", "拔电自动切 60Hz / 插电恢复满刷", "默认关闭；启用后按电源插拔切换（内置 4 秒防抖）", chkBat60, new Thickness(0, 0, 6, 10));

            CheckBox chkBatEco = UiFactory.CreateToggle("", ac.BatteryAutoEcoQoS);
            chkBatEco.Click += delegate { ac.BatteryAutoEcoQoS = (chkBatEco.IsChecked == true); _coord.SaveConfigQuiet(); };
            Border cBatEco = UiFactory.CreateSettingRowCard("\uEC4A", "拔电自动启用后台 EcoQoS 节能", "后台软件自动限流省电降热", chkBatEco, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cBat60, 0); Grid.SetColumn(cBatEco, 1);
            pwrRow3.Children.Add(cBat60); pwrRow3.Children.Add(cBatEco);
            root.Children.Add(pwrRow3);

            CheckBox chkExtGuard = UiFactory.CreateToggle("", ac.SkipRefreshSwitchWithExternalMonitor);
            chkExtGuard.Click += delegate { ac.SkipRefreshSwitchWithExternalMonitor = (chkExtGuard.IsChecked == true); _coord.SaveConfigQuiet(); };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE7F8", "外接显示器防黑屏保护（推荐开启）",
                "检测到外接显示器（无论多屏扩展或仅第二屏幕模式）时自动跳过所有刷新率切换，彻底防止 DP/HDMI 重握短暂黑屏（电源插拔同时内置 4 秒防抖）", chkExtGuard));

            // ─── 游戏自动加速感知 ──────────────────────────────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE7FC", "游戏识别与自动加速"));

            StackPanel gameBox = new StackPanel();
            CheckBox chkGame = UiFactory.CreateToggle("开启游戏感知", ac.GameAutoBoostEnabled);
            chkGame.Click += delegate { ac.GameAutoBoostEnabled = (chkGame.IsChecked == true); _coord.SaveConfigQuiet(); };
            gameBox.Children.Add(UiFactory.CreateCardHeader("\uE7FC", "检测到下方任意游戏进程启动时自动触发", chkGame));

            WrapPanel gameOpts = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
            gameOpts.Children.Add(new TextBlock { Text = "加速预设：", FontSize = 12, Foreground = UiFactory.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4) });
            _gamePresetCombo = CreatePresetCombo(ac.GamePresetId, delegate(string id) { ac.GamePresetId = id; _coord.SaveConfigQuiet(); });
            _gamePresetCombo.Width = 140;
            _gamePresetCombo.Margin = new Thickness(0, 0, 16, 4);
            gameOpts.Children.Add(_gamePresetCombo);

            CheckBox gWin = UiFactory.CreateToggle("自动锁 Win 键", ac.GameAutoWinLock);
            gWin.Margin = new Thickness(0, 0, 16, 4);
            gWin.Click += delegate { ac.GameAutoWinLock = (gWin.IsChecked == true); _coord.SaveConfigQuiet(); };
            CheckBox gHz = UiFactory.CreateToggle("自动满刷新率", ac.GameAutoMaxHz);
            gHz.Margin = new Thickness(0, 0, 16, 4);
            gHz.Click += delegate { ac.GameAutoMaxHz = (gHz.IsChecked == true); _coord.SaveConfigQuiet(); };
            CheckBox gOvl = UiFactory.CreateToggle("自动开监控浮窗", ac.GameAutoOverlay);
            gOvl.Margin = new Thickness(0, 0, 0, 4);
            gOvl.Click += delegate { ac.GameAutoOverlay = (gOvl.IsChecked == true); _coord.SaveConfigQuiet(); };
            gameOpts.Children.Add(gWin); gameOpts.Children.Add(gHz); gameOpts.Children.Add(gOvl);
            gameBox.Children.Add(gameOpts);

            // 添加游戏进程：从当前运行进程选 + 手动输入
            WrapPanel addRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            _runningProcCombo = new ComboBox { Width = 200, Margin = new Thickness(0, 0, 8, 4) };
            RefreshRunningProcessList();
            Button bRefresh = UiFactory.CreateSecondaryButton("刷新进程", delegate { RefreshRunningProcessList(); });
            bRefresh.Margin = new Thickness(0, 0, 8, 4);
            Button bAddPick = UiFactory.CreateSecondaryButton("添加选中", delegate
            {
                string picked = _runningProcCombo.SelectedItem as string;
                AddGameProcess(picked);
            });
            bAddPick.Margin = new Thickness(0, 0, 12, 4);

            _manualProcBox = new TextBox
            {
                Width = 170,
                Height = 32,
                Background = UiFactory.BgInnerWell,
                Foreground = UiFactory.TextPrimary,
                BorderBrush = UiFactory.BorderSubtle,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 8, 4),
                ToolTip = "输入进程名（无需 .exe），如 BlackMyth"
            };
            Button bAddManual = UiFactory.CreatePrimaryButton("添加进程名", delegate
            {
                AddGameProcess(_manualProcBox.Text);
                _manualProcBox.Text = "";
            });
            bAddManual.Margin = new Thickness(0, 0, 0, 4);

            addRow.Children.Add(_runningProcCombo);
            addRow.Children.Add(bRefresh);
            addRow.Children.Add(bAddPick);
            addRow.Children.Add(_manualProcBox);
            addRow.Children.Add(bAddManual);
            gameBox.Children.Add(addRow);

            gameBox.Children.Add(new TextBlock { Text = "已纳入监测的游戏进程（点击芯片可移除）：", FontSize = 12, Foreground = UiFactory.TextMuted, Margin = new Thickness(0, 0, 0, 6) });
            _gameChipsPanel = new WrapPanel();
            RebuildGameChips();
            gameBox.Children.Add(_gameChipsPanel);
            root.Children.Add(UiFactory.CreateCard(gameBox));

            Content = root;
        }

        private void AddGameProcess(string raw)
        {
            string clean = ProcessOptimizerService.NormalizeProcName(raw);
            if (string.IsNullOrEmpty(clean)) return;
            List<string> list = _coord.Config.Automation.GameProcessNames;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], clean, StringComparison.OrdinalIgnoreCase))
                {
                    if (_toast != null) _toast("该进程已在加速名单中: " + clean, AlertSeverity.Info);
                    return;
                }
            }
            list.Add(clean);
            _coord.SaveConfigQuiet();
            RebuildGameChips();
            if (_toast != null) _toast("已添加游戏感知进程: " + clean, AlertSeverity.Success);
        }

        private void RebuildGameChips()
        {
            _gameChipsPanel.Children.Clear();
            List<string> list = _coord.Config.Automation.GameProcessNames;
            for (int i = 0; i < list.Count; i++)
            {
                string name = list[i];
                Button chip = UiFactory.CreateSecondaryButton(name + "  ×", delegate
                {
                    list.Remove(name);
                    _coord.SaveConfigQuiet();
                    RebuildGameChips();
                });
                chip.Padding = new Thickness(9, 4, 9, 4);
                chip.FontSize = 12;
                chip.Margin = new Thickness(0, 0, 6, 6);
                _gameChipsPanel.Children.Add(chip);
            }
        }

        private void RefreshRunningProcessList()
        {
            _runningProcCombo.Items.Clear();
            List<string> procs = ProcessOptimizerService.ListRunningUserProcessNames();
            for (int i = 0; i < procs.Count; i++) _runningProcCombo.Items.Add(procs[i]);
            if (_runningProcCombo.Items.Count > 0) _runningProcCombo.SelectedIndex = 0;
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            if (!_coord.Config.Automation.Enabled)
            {
                _statusBadgeText.Text = "已暂停";
                _statusBadgeText.Foreground = UiFactory.TextMuted;
            }
            else if (!string.IsNullOrEmpty(s.ActiveGameProcess))
            {
                _statusBadgeText.Text = "游戏加速中 · " + s.ActiveGameProcess;
                _statusBadgeText.Foreground = UiFactory.AccentBlue;
            }
            else
            {
                _statusBadgeText.Text = "运行中";
                _statusBadgeText.Foreground = UiFactory.AccentEmerald;
            }
        }

        private ComboBox CreatePresetCombo(string selectedId, Action<string> onChanged)
        {
            ComboBox cb = new ComboBox { Width = 148 };
            int sel = 0;
            for (int i = 0; i < _coord.Config.Presets.Count; i++)
            {
                PresetProfile p = _coord.Config.Presets[i];
                cb.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
                if (string.Equals(p.Id, selectedId, StringComparison.OrdinalIgnoreCase)) sel = i;
            }
            cb.SelectedIndex = sel;
            cb.SelectionChanged += delegate
            {
                ComboBoxItem it = cb.SelectedItem as ComboBoxItem;
                if (it != null && onChanged != null) onChanged(it.Tag as string);
            };
            _coord.PresetsChanged += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate {
                    while(cb.Items.Count < _coord.Config.Presets.Count)
                    {
                        var p=_coord.Config.Presets[cb.Items.Count];
                        cb.Items.Add(new ComboBoxItem { Content=p.Name,Tag=p.Id });
                    }
                }));
            };
            return cb;
        }

        private static Border MakeQuickCard(string glyph, string title, string desc, string btnText, Thickness margin, Action onClick)
        {
            StackPanel sp = new StackPanel();
            sp.Children.Add(UiFactory.CreateCardHeader(glyph, title));
            sp.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = UiFactory.TextMuted, TextWrapping = TextWrapping.Wrap, MinHeight = 32, Margin = new Thickness(0, 0, 0, 10) });
            Button b = UiFactory.CreatePrimaryButton(btnText, delegate { if (onClick != null) onClick(); });
            b.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(b);
            return UiFactory.CreateCard(sp, margin, new Thickness(15, 13, 15, 13));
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
