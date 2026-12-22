using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Omen8F06Hub.Models;
using Omen8F06Hub.Services;
using Omen8F06Hub.Tests;
using Omen8F06Hub.UI.Theme;

namespace Omen8F06Hub.UI.Pages
{
    /// <summary>
    /// Windows 11 设置风格的系统、安全护栏与硬件诊断页。
    /// </summary>
    public class DiagnosticsPage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;
        private readonly Action _requestElevateRestart;

        private readonly CheckBox _simToggle;
        private readonly CheckBox _closeToTrayToggle;
        private readonly CheckBox _restoreFanExitToggle;
        private readonly WrapPanel _healthPanel;
        private readonly TextBox _logBox;

        public DiagnosticsPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast, Action requestElevateRestart)
        {
            _coord = coord;
            _toast = toast;
            _requestElevateRestart = requestElevateRestart;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            StackPanel root = new StackPanel { Margin = new Thickness(24, 18, 24, 24) };
            root.Children.Add(UiFactory.CreatePageHeader("设置与硬件诊断"));

            // ─── Section 0: 浮窗、HUD 与游戏内全局热键 ───────────────────────
            root.Children.Add(UiFactory.CreateSectionHeader("\uE7F4", "游戏 HUD 温度监控浮窗与全局热键"));
            OverlayConfig oc = _coord.Config.Overlay;
            CheckBox ovlToggle = UiFactory.CreateToggle("", oc.Enabled);
            ovlToggle.Click += delegate { _coord.SetOverlayEnabled(ovlToggle.IsChecked == true); };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE7F4", "游戏实时性能监控浮窗 (HUD)",
                "游戏全屏/无边框或桌面置顶显示 CPU/GPU 温度、功耗、双扇 RPM 与 IR 表面温度（绿/黄/红实时告警）", ovlToggle));

            Grid ovlGrid = new Grid();
            ovlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ovlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            ComboBox layoutCombo = new ComboBox { Width = 136 };
            layoutCombo.Items.Add(new ComboBoxItem { Content = "顶部精简横条", Tag = 0 });
            layoutCombo.Items.Add(new ComboBoxItem { Content = "游戏竖排 HUD", Tag = 1 });
            layoutCombo.SelectedIndex = Math.Max(0, Math.Min(1, oc.LayoutMode));
            layoutCombo.SelectionChanged += delegate
            {
                ComboBoxItem it = layoutCombo.SelectedItem as ComboBoxItem;
                if (it != null) { oc.LayoutMode = (int)it.Tag; _coord.SaveConfigQuiet(); _coord.NotifyOverlayChanged(); }
            };
            Border cLayout = UiFactory.CreateSettingRowCard("\uE8A9", "浮窗 HUD 样式", "竖排 HUD 类似 Afterburner 风格，横条更省空间", layoutCombo, new Thickness(0, 0, 6, 10));

            ComboBox posCombo = new ComboBox { Width = 120 };
            posCombo.Items.Add(new ComboBoxItem { Content = "左上角", Tag = 0 });
            posCombo.Items.Add(new ComboBoxItem { Content = "右上角", Tag = 1 });
            posCombo.Items.Add(new ComboBoxItem { Content = "左下角", Tag = 2 });
            posCombo.Items.Add(new ComboBoxItem { Content = "右下角", Tag = 3 });
            posCombo.SelectedIndex = oc.Position;
            posCombo.SelectionChanged += delegate
            {
                ComboBoxItem it = posCombo.SelectedItem as ComboBoxItem;
                if (it != null) { oc.Position = (int)it.Tag; _coord.SaveConfigQuiet(); _coord.NotifyOverlayChanged(); }
            };
            Border cPos = UiFactory.CreateSettingRowCard("\uE740", "浮窗停靠位置", "选择性能浮窗在屏幕四角的显示方位", posCombo, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cLayout, 0); Grid.SetColumn(cPos, 1);
            ovlGrid.Children.Add(cLayout); ovlGrid.Children.Add(cPos);
            root.Children.Add(ovlGrid);

            Grid ovlGrid2 = new Grid();
            ovlGrid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ovlGrid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            CheckBox clickThru = UiFactory.CreateToggle("", oc.ClickThrough);
            clickThru.Click += delegate { oc.ClickThrough = (clickThru.IsChecked == true); _coord.SaveConfigQuiet(); _coord.NotifyOverlayChanged(); };
            Border cPass = UiFactory.CreateSettingRowCard("\uE8B0", "浮窗鼠标穿透（关闭可拖动与点调风扇）", "关闭穿透后浮窗底部自动展开 -500/+500/强冷 风扇按钮", clickThru, new Thickness(0, 0, 6, 10));

            CheckBox hkToggle = UiFactory.CreateToggle("", oc.GlobalHotkeysEnabled);
            hkToggle.Click += delegate { oc.GlobalHotkeysEnabled = (hkToggle.IsChecked == true); _coord.SaveConfigQuiet(); _coord.NotifyOverlayChanged(); };
            Border cHk = UiFactory.CreateSettingRowCard("\uE765", "游戏局内免切屏全局热键（托盘后台生效）",
                "Ctrl+Alt+O 浮窗 · ↑/↓ 风扇 ±500 RPM · F 强冷↔曲线 · P 切预设", hkToggle, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cPass, 0); Grid.SetColumn(cHk, 1);
            ovlGrid2.Children.Add(cPass); ovlGrid2.Children.Add(cHk);
            root.Children.Add(ovlGrid2);

            Grid ovlGrid3 = new Grid();
            ovlGrid3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ovlGrid3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            CheckBox osdToggle = UiFactory.CreateToggle("", oc.OsdEnabled);
            osdToggle.Click += delegate { oc.OsdEnabled = (osdToggle.IsChecked == true); _coord.SaveConfigQuiet(); };
            Border cOsd = UiFactory.CreateSettingRowCard("\uE7E7", "模式/调扇屏幕 OSD 横幅", "局内调扇、切预设或插拔电联动时屏幕下方淡入淡出提示", osdToggle, new Thickness(0, 0, 6, 10));

            CheckBox popupToggle = UiFactory.CreateToggle("", _coord.Config.TrayLeftClickPopup);
            popupToggle.Click += delegate { _coord.Config.TrayLeftClickPopup = (popupToggle.IsChecked == true); _coord.SaveConfigQuiet(); };
            Border cPopup = UiFactory.CreateSettingRowCard("\uE8A7", "托盘单击弹出懒人快捷卡", "左键托盘直接弹出迷你控制卡（含实时温度与一键风扇微调）", popupToggle, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cOsd, 0); Grid.SetColumn(cPopup, 1);
            ovlGrid3.Children.Add(cOsd); ovlGrid3.Children.Add(cPopup);
            root.Children.Add(ovlGrid3);

            root.Children.Add(UiFactory.CreateSectionHeader("\uE713", "运行与安全护栏"));

            if (!_coord.IsAdministrator)
            {
                root.Children.Add(UiFactory.CreateSettingRowCard("\uE72E", "管理员实机控制权限",
                    "当前为标准权限（自动运行于安全模拟模式），提权后解锁全部 8F06 真实硬件读写",
                    UiFactory.CreatePrimaryButton("以管理员身份重启", delegate { if (_requestElevateRestart != null) _requestElevateRestart(); })));
            }

            _simToggle = UiFactory.CreateToggle("", _coord.Config.ForceSimulationMode);
            _simToggle.Click += delegate { _coord.SetForceSimulationMode(_simToggle.IsChecked == true); };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE9D9", "安全模拟演练模式",
                "开启后全部控制仅在内存物理模型中模拟，不向任何物理寄存器写入", _simToggle));

            _closeToTrayToggle = UiFactory.CreateToggle("", _coord.Config.CloseToTray);
            _closeToTrayToggle.Click += delegate { _coord.Config.CloseToTray = (_closeToTrayToggle.IsChecked == true); _coord.SaveConfigQuiet(); };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE8A7", "关闭窗口最小化到托盘",
                "隐藏窗口并保持风扇曲线、OMEN 键与电源自动化在后台静默守护", _closeToTrayToggle));

            _restoreFanExitToggle = UiFactory.CreateToggle("", _coord.Config.RestoreAutoFanOnExit);
            _restoreFanExitToggle.Click += delegate { _coord.Config.RestoreAutoFanOnExit = (_restoreFanExitToggle.IsChecked == true); _coord.SaveConfigQuiet(); };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE72E", "退出或崩溃时恢复 BIOS 自动风扇",
                "强烈建议开启：防止异常退出后风扇停留在低速手动档位", _restoreFanExitToggle));

            StackPanel toolBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button bTask = UiFactory.CreateSecondaryButton("开机免 UAC 计划任务", OnToggleAutoStart);
            bTask.Margin = new Thickness(0, 0, 8, 0);
            Button bSelf = UiFactory.CreateSecondaryButton("运行 12 项内置自检", OnRunSelfTest);
            bSelf.Margin = new Thickness(0, 0, 8, 0);
            Button bOpen = UiFactory.CreateSecondaryButton("打开数据目录", delegate
            {
                try
                {
                    if (!Directory.Exists(ConfigStore.DataDir)) Directory.CreateDirectory(ConfigStore.DataDir);
                    Process.Start(new ProcessStartInfo("explorer.exe", ConfigStore.DataDir) { UseShellExecute = true });
                }
                catch { }
            });
            toolBtns.Children.Add(bTask);
            toolBtns.Children.Add(bSelf);
            toolBtns.Children.Add(bOpen);
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE90F", "系统维护与内置自检",
                "管理开机静默提权自启、执行安全边界自检或查看本地配置与日志目录", toolBtns));

            // 硬件通道与拓扑
            root.Children.Add(UiFactory.CreateSectionHeader("\uE950", "硬件通道熔断状态与 CPU 拓扑"));
            StackPanel hBox = new StackPanel();
            hBox.Children.Add(UiFactory.CreateCardHeader("\uE950", "6 大底层硬件通道（连续失败 3 次自动退避冷却）",
                UiFactory.CreateSecondaryButton("重置熔断器", delegate { _coord.ResetAllCircuitBreakers(); })));
            _healthPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            hBox.Children.Add(_healthPanel);

            StringBuilder topo = new StringBuilder("CPU 拓扑：");
            for (int i = 0; i < _coord.CpuCcdTopology.Count; i++)
            {
                if (i > 0) topo.Append("   |   ");
                topo.AppendFormat("CCD{0}: L3 {1}MB ({2} 核, {3})",
                    _coord.CpuCcdTopology[i].CcdIndex, _coord.CpuCcdTopology[i].L3SizeMb,
                    _coord.CpuCcdTopology[i].PhysicalCores.Count, _coord.CpuCcdTopology[i].MaskHex);
            }
            hBox.Children.Add(new TextBlock { Text = topo.ToString(), FontSize = 11.5, Foreground = UiFactory.TextMuted });
            root.Children.Add(UiFactory.CreateCard(hBox));

            // 实时审计日志
            StackPanel lBox = new StackPanel();
            lBox.Children.Add(UiFactory.CreateCardHeader("\uE756", "实时硬件写入审计与诊断日志",
                UiFactory.CreateSecondaryButton("复制日志", delegate
                {
                    try { Clipboard.SetText(AppLogger.ExportText()); if (_toast != null) _toast("日志已复制到剪贴板", AlertSeverity.Success); }
                    catch { }
                })));
            _logBox = new TextBox
            {
                IsReadOnly = true,
                Height = 220,
                Background = UiFactory.BgInnerWell,
                Foreground = UiFactory.TextSecondary,
                BorderBrush = UiFactory.BorderSubtle,
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas, Courier New"),
                FontSize = 11.5,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(10)
            };
            lBox.Children.Add(_logBox);
            root.Children.Add(UiFactory.CreateCard(lBox));

            Content = root;
            RefreshLogs();
        }

        private void OnRunSelfTest(object sender, RoutedEventArgs e)
        {
            string rep;
            bool ok = SelfTestRunner.RunAllInProcess(out rep);
            RefreshLogs();
            if (_toast != null) _toast(ok ? "全部内置安全与算法自检通过！" : "自检发现异常，请查看下方日志", ok ? AlertSeverity.Success : AlertSeverity.Danger);
        }

        private void OnToggleAutoStart(object sender, RoutedEventArgs e)
        {
            if (!_coord.IsAdministrator)
            {
                if (_toast != null) _toast("管理开机最高权限计划任务需要管理员身份", AlertSeverity.Warning);
                return;
            }
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            string taskName = "Omen8F06HubAutoStart";
            try
            {
                bool exists = RunSchtasks("/Query /TN " + taskName) == 0;
                if (exists)
                {
                    if (UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "移除开机计划任务", "已检测到现有自启任务 Omen8F06HubAutoStart，是否移除？", "移除"))
                    {
                        int rc = RunSchtasks("/Delete /TN " + taskName + " /F");
                        if (_toast != null) _toast(rc == 0 ? "已移除开机自启任务" : "移除失败 (rc=" + rc + ")", rc == 0 ? AlertSeverity.Success : AlertSeverity.Danger);
                    }
                }
                else
                {
                    if (UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "创建开机免 UAC 自启任务",
                        "将创建最高权限计划任务 Omen8F06HubAutoStart（开机静默启动至托盘 --tray --unlock-live）。确认创建？", "创建"))
                    {
                        string args = string.Format("/Create /TN {0} /TR \"\\\"{1}\\\" --tray --unlock-live\" /SC ONLOGON /RL HIGHEST /F", taskName, exe);
                        int rc = RunSchtasks(args);
                        if (_toast != null) _toast(rc == 0 ? "开机自启计划任务已创建" : "创建失败 (rc=" + rc + ")", rc == 0 ? AlertSeverity.Success : AlertSeverity.Danger);
                    }
                }
            }
            catch (Exception ex) { if (_toast != null) _toast("计划任务异常: " + ex.Message, AlertSeverity.Danger); }
        }

        private static int RunSchtasks(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = false, CreateNoWindow = true };
            using (Process p = Process.Start(psi)) { p.WaitForExit(5000); return p.ExitCode; }
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            if (_simToggle.IsChecked != _coord.Config.ForceSimulationMode)
                _simToggle.IsChecked = _coord.Config.ForceSimulationMode;

            _healthPanel.Children.Clear();
            AddHealth("HP WMI", s.WmiHealth);
            AddHealth("AMD SMN 温控", s.EcHealth);
            AddHealth("PawnIO MSR", s.MsrHealth);
            AddHealth("RyzenSMU", s.SmuHealth);
            AddHealth("NVIDIA NVML", s.NvmlHealth);
            AddHealth("BIOS 设置", s.BiosSettingsHealth);
            RefreshLogs();
        }

        private void AddHealth(string name, ChannelHealth h)
        {
            Brush br = UiFactory.TextMuted;
            string lbl = "未连接";
            if (h == ChannelHealth.Healthy) { br = UiFactory.AccentEmerald; lbl = "正常"; }
            else if (h == ChannelHealth.Simulated) { br = UiFactory.AccentAmber; lbl = "模拟"; }
            else if (h == ChannelHealth.Degraded) { br = UiFactory.AccentAmber; lbl = "降级"; }
            else if (h == ChannelHealth.CircuitOpen) { br = UiFactory.AccentCrimson; lbl = "熔断冷却"; }
            Border b = UiFactory.CreateBadge(name + " · " + lbl, br);
            b.Margin = new Thickness(0, 0, 8, 6);
            _healthPanel.Children.Add(b);
        }

        public void RefreshLogs()
        {
            LogEntry[] arr = AppLogger.Snapshot();
            StringBuilder sb = new StringBuilder();
            int start = Math.Max(0, arr.Length - 100);
            for (int i = start; i < arr.Length; i++) sb.AppendLine(arr[i].FormatLine());
            _logBox.Text = sb.ToString();
            _logBox.ScrollToEnd();
        }
    }
}
