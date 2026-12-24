using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AXION.Models;
using AXION.Services;
using AXION.Tests;
using AXION.UI.Theme;

namespace AXION.UI.Pages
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
        private readonly WrapPanel _healthPanel;
        private readonly TextBox _logBox;
        private readonly TextBlock _guardState;

        public DiagnosticsPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast, Action requestElevateRestart, Action changeAccess)
        {
            _coord = coord;
            _toast = toast;
            _requestElevateRestart = requestElevateRestart;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            StackPanel root = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };

            root.Children.Add(UiFactory.CreateSectionHeader("\uE713", "模式与诊断"));
            var access=UiFactory.CreateToggle("",coord.Advanced);
            access.Click+=delegate
            {
                access.IsChecked=coord.Advanced;
                if (changeAccess!=null) changeAccess();
            };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE72E","高级模式",
                coord.Advanced ? "已开启。关闭后保留高级配置，重启进入普通模式。" :
                "解锁手动调速、自定义风扇曲线、功耗和自动化。开启前需同意免责条款与风险警告。",access));
            _guardState = new TextBlock { Foreground=UiFactory.TextSecondary, FontSize=13,
                VerticalAlignment=VerticalAlignment.Center };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE9D9","温度与风扇守护",
                "实机运行时每秒检查温度。最小化到托盘后继续监控，退出时交还 BIOS 自动控扇。", _guardState));
            RefreshGuard();

            if (coord.Advanced)
            {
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
            Border cHk = UiFactory.CreateSettingRowCard("\uE765", "游戏内全局热键",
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
            Border cPopup = UiFactory.CreateSettingRowCard("\uE8A7", "单击托盘显示快捷控制", "左键托盘直接弹出迷你控制卡（含实时温度与一键风扇微调）", popupToggle, new Thickness(6, 0, 0, 10));
            Grid.SetColumn(cOsd, 0); Grid.SetColumn(cPopup, 1);
            ovlGrid3.Children.Add(cOsd); ovlGrid3.Children.Add(cPopup);
            root.Children.Add(ovlGrid3);
            }

            root.Children.Add(UiFactory.CreateSectionHeader("\uE713", "运行与保护"));

            _simToggle = UiFactory.CreateToggle("", _coord.IsSimulationMode);
            _simToggle.IsEnabled = _coord.BoardVerified && !_coord.Isolated;
            _simToggle.Click += delegate
            {
                _simToggle.IsChecked = _coord.IsSimulationMode;
                if (_requestElevateRestart != null) _requestElevateRestart();
            };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE9D9", "模拟模式",
                _coord.ModeDescription + "。切换时将重启程序，模拟与实机配置分开保存。",_simToggle));

            _closeToTrayToggle = UiFactory.CreateToggle("", _coord.Config.CloseToTray);
            _closeToTrayToggle.Click += delegate { _coord.Config.CloseToTray = (_closeToTrayToggle.IsChecked == true); _coord.SaveConfigQuiet(); };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE8A7", "关闭窗口最小化到托盘",
                "关闭窗口后继续在后台运行，可从托盘菜单完全退出", _closeToTrayToggle));

            if (!coord.Advanced) { Content=root; return; }
            StackPanel toolBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button bTask = UiFactory.CreateSecondaryButton("开机免 UAC 计划任务", OnToggleAutoStart);
            bTask.Margin = new Thickness(0, 0, 8, 0);
            bTask.IsEnabled = !_coord.IsSimulationMode;
            Button bSelf = UiFactory.CreateSecondaryButton("运行内置自检", OnRunSelfTest);
            bSelf.Margin = new Thickness(0, 0, 8, 0);
            Button bOpen = UiFactory.CreateSecondaryButton("打开数据目录", delegate
            {
                try
                {
                    if (!Directory.Exists(ConfigStore.DataDir)) Directory.CreateDirectory(ConfigStore.DataDir);
                    Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"), "\""+ConfigStore.DataDir+"\"") { UseShellExecute = true });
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
            hBox.Children.Add(new TextBlock { Text = topo.ToString(), FontSize = 12, Foreground = UiFactory.TextMuted });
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
                FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(10)
            };
            lBox.Children.Add(_logBox);
            root.Children.Add(UiFactory.CreateCard(lBox));

            Content = root;
            RefreshLogs();
        }

        private void RefreshGuard()
        {
            _guardState.Text = _coord.GuardStatus;
            _guardState.Foreground = _coord.IsSimulationMode ? UiFactory.TextMuted :
                (_coord.GuardHealthy ? UiFactory.AccentEmerald : UiFactory.AccentAmber);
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
            if (!_coord.IsAdministrator || _coord.IsSimulationMode)
            {
                if (_toast != null) _toast("仅实机管理员模式可管理开机计划任务", AlertSeverity.Warning);
                return;
            }
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            string taskName = "AXIONAutoStart";
            try
            {
                bool exists = RunSchtasks("/Query /TN " + taskName) == 0;
                if (exists)
                {
                    if (UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "移除开机计划任务", "已检测到现有自启任务 AXIONAutoStart，是否移除？", "移除"))
                    {
                        int rc = RunSchtasks("/Delete /TN " + taskName + " /F");
                        if (_toast != null) _toast(rc == 0 ? "已移除开机自启任务" : "移除失败 (rc=" + rc + ")", rc == 0 ? AlertSeverity.Success : AlertSeverity.Danger);
                    }
                }
                else
                {
                    string installed=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"AXION","AXION.exe");
                    if (!string.Equals(installed,exe,StringComparison.OrdinalIgnoreCase) ||
                        (System.IO.File.GetAttributes(exe) & System.IO.FileAttributes.ReparsePoint)!=0 ||
                        (System.IO.File.GetAttributes(System.IO.Path.GetDirectoryName(exe)) & System.IO.FileAttributes.ReparsePoint)!=0)
                    {
                        if (_toast!=null) _toast("请先用安装版部署到 Program Files 再启用管理员自启。",AlertSeverity.Warning);
                        return;
                    }
                    if (UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "创建开机免 UAC 自启任务",
                        "将创建最高权限计划任务 AXIONAutoStart（开机静默启动至托盘 --tray --unlock-live）。确认创建？", "创建"))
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
            ProcessStartInfo psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,"schtasks.exe"), args) { UseShellExecute = false, CreateNoWindow = true };
            using (Process p = Process.Start(psi)) { p.WaitForExit(5000); return p.ExitCode; }
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            if (_simToggle.IsChecked != _coord.IsSimulationMode)
                _simToggle.IsChecked = _coord.IsSimulationMode;

            RefreshGuard();
            if (!_coord.Advanced) return;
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
            if (_logBox==null) return;
            LogEntry[] arr = AppLogger.Snapshot();
            StringBuilder sb = new StringBuilder();
            int start = Math.Max(0, arr.Length - 100);
            for (int i = start; i < arr.Length; i++) sb.AppendLine(arr[i].FormatLine());
            _logBox.Text = sb.ToString();
            _logBox.ScrollToEnd();
        }
    }
}