using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AXION.Hardware;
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
        private readonly Action _requestExit;

        private readonly CheckBox _simToggle;
        private readonly CheckBox _closeToTrayToggle;
        private readonly WrapPanel _healthPanel;
        private readonly TextBox _logBox;
        private readonly TextBlock _guardState;
        private readonly TextBlock _pawnIoState;
        private readonly TextBlock _updateState;
        private readonly Button _checkUpdateBtn;
        private readonly Button _installUpdateBtn;
        private readonly Button _openReleaseBtn;
        private UpdateCheckResult _latestUpdate;
        private bool _updateBusy;

        public DiagnosticsPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast, Action requestElevateRestart, Action changeAccess, Action requestExit = null)
        {
            _coord = coord;
            _toast = toast;
            _requestElevateRestart = requestElevateRestart;
            _requestExit = requestExit;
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
                coord.ConsentNeedsReview ? "使用条款已更新，需重新阅读并同意后才能开启。原有高级配置仍保留。" :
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

            if (!_coord.Advanced)
            {
                CheckBox stdPower = UiFactory.CreateToggle("", _coord.Config.StandardAutoPowerSwitch);
                stdPower.Click += delegate { _coord.Config.StandardAutoPowerSwitch = (stdPower.IsChecked == true); _coord.SaveConfigQuiet(); };
                root.Children.Add(UiFactory.CreateSettingRowCard("\uE945", "插拔电源自动换挡",
                    "拔电自动切到节能，插电恢复拔电前的档位；在电池下手动换过档位则不再干预", stdPower));
            }

            // ─── 软件版本与分机型在线更新（普通/高级模式均可用） ────────────────
            BoardProfile activeBp = BoardProfileRegistry.Active;
            string curVer = UpdateService.GetCurrentVersion();
            StackPanel updateBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _updateState = new TextBlock { Text = string.Format("v{0} ({1} · {2})", curVer, activeBp.BoardId, activeBp.StatusLabel), FontSize = 12.5, Foreground = UiFactory.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _checkUpdateBtn = UiFactory.CreateSecondaryButton("检查更新", OnCheckUpdate);
            _checkUpdateBtn.Margin = new Thickness(0, 0, 8, 0);
            _installUpdateBtn = UiFactory.CreateSecondaryButton("下载并更新", OnDownloadAndInstallUpdate);
            _installUpdateBtn.Margin = new Thickness(0, 0, 8, 0);
            _installUpdateBtn.Visibility = Visibility.Collapsed;
            _openReleaseBtn = UiFactory.CreateSecondaryButton("打开页面", OnOpenReleasePage);
            updateBtns.Children.Add(_updateState);
            updateBtns.Children.Add(_checkUpdateBtn);
            updateBtns.Children.Add(_installUpdateBtn);
            updateBtns.Children.Add(_openReleaseBtn);
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE895", "软件更新 (按机型通道路由)",
                "自动按当前主板 (" + activeBp.BoardId + ") 筛选适用版本，优先拉取单机型包并强制校验 SHA-256；安装版更新前会先安全退出交还控扇", updateBtns));

            CheckBox expUpdateToggle = UiFactory.CreateToggle("", _coord.Config.ReceiveExperimentalUpdates);
            expUpdateToggle.Click += delegate
            {
                _coord.Config.ReceiveExperimentalUpdates = (expUpdateToggle.IsChecked == true);
                _coord.SaveConfigQuiet();
                if (_toast != null) _toast(_coord.Config.ReceiveExperimentalUpdates
                    ? "已开启接收本机型实验性更新通道"
                    : "已切回仅接收本机型已验证正式版", AlertSeverity.Info);
            };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uEBE8", "接收本机型实验性更新",
                "已验证机型默认关闭以防跨机型误推测试版；实验性机型 (" + activeBp.BoardId + ") 建议保持开启以获取适配修复", expUpdateToggle));

            // ─── PawnIO 签名内核驱动与内置模块状态（普通/高级模式均可见） ─────────
            StackPanel pawnBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button pawnDlBtn = UiFactory.CreateSecondaryButton("下载 PawnIO", delegate
            {
                try { Process.Start(new ProcessStartInfo("https://pawnio.eu/") { UseShellExecute = true }); }
                catch { }
            });
            pawnDlBtn.Margin = new Thickness(0, 0, 8, 0);
            Button pawnReconnBtn = UiFactory.CreateSecondaryButton("重新连接", delegate
            {
                HardwareOpResult r = _coord.ReconnectPawnIo();
                RefreshPawnIoState();
                if (_toast != null) _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Warning);
            });
            pawnReconnBtn.IsEnabled = !_coord.IsSimulationMode;
            pawnBtns.Children.Add(pawnDlBtn);
            pawnBtns.Children.Add(pawnReconnBtn);
            _pawnIoState = new TextBlock
            {
                FontSize = 12,
                Foreground = UiFactory.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            StackPanel pawnCardBody = new StackPanel();
            DockPanel pawnTop = new DockPanel();
            DockPanel.SetDock(pawnBtns, Dock.Right);
            pawnTop.Children.Add(pawnBtns);
            pawnTop.Children.Add(new TextBlock
            {
                Text = "PawnIO 内核驱动与内置模块（RyzenSMU / MSR / SMN 测温）",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiFactory.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            pawnCardBody.Children.Add(pawnTop);
            pawnCardBody.Children.Add(_pawnIoState);
            root.Children.Add(UiFactory.CreateCard(pawnCardBody, new Thickness(0, 0, 0, 10), new Thickness(16, 12, 16, 12)));
            RefreshPawnIoState();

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

        private void RefreshPawnIoState()
        {
            if (_pawnIoState == null) return;
            _pawnIoState.Text = _coord.PawnIoDiagnosticSummary;
            bool ok = BoardProfileRegistry.Active.IsIntel ? _coord.PawnIoMsrReady : (_coord.PawnIoMsrReady && _coord.PawnIoSmuReady);
            _pawnIoState.Foreground = _coord.IsSimulationMode ? UiFactory.TextMuted :
                (ok ? UiFactory.AccentEmerald : UiFactory.AccentAmber);
        }

        private void OnCheckUpdate(object sender, RoutedEventArgs e)
        {
            if (_updateBusy || _coord.Isolated) return;
            _updateBusy = true;
            _checkUpdateBtn.IsEnabled = false;
            _installUpdateBtn.Visibility = Visibility.Collapsed;
            _updateState.Text = "正在检查...";
            _updateState.Foreground = UiFactory.TextSecondary;
            string cur = UpdateService.GetCurrentVersion();
            string boardId = BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.BoardId : HardwareConstants.ExpectedBoardId;
            bool includeExp = _coord.Config.ReceiveExperimentalUpdates;
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult res = UpdateService.CheckForUpdate(cur, boardId, includeExp);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _updateBusy = false;
                    _checkUpdateBtn.IsEnabled = true;
                    _latestUpdate = res;
                    if (!res.Success)
                    {
                        _updateState.Text = "检查失败";
                        _updateState.Foreground = UiFactory.AccentAmber;
                        if (_toast != null) _toast(res.ErrorMessage, AlertSeverity.Warning);
                        return;
                    }
                    if (!res.HasUpdate)
                    {
                        _updateState.Text = "已是最新 v" + res.CurrentVersion + " (" + boardId + ")";
                        _updateState.Foreground = UiFactory.AccentEmerald;
                        if (_toast != null) _toast(string.Format("当前 {0} 通道已是最新 (v{1})", boardId, res.CurrentVersion), AlertSeverity.Success);
                        return;
                    }
                    string chTag = string.Equals(res.TargetChannel, "experimental", StringComparison.OrdinalIgnoreCase) ? "实验性" : "正式版";
                    _updateState.Text = string.Format("发现 v{0} ({1}·{2})", res.LatestVersion, boardId, chTag);
                    _updateState.Foreground = UiFactory.AccentBlue;
                    _installUpdateBtn.Visibility = Visibility.Visible;
                    _installUpdateBtn.Content = UpdateService.IsInstalledCopy(GetSelfExePath()) ? "下载并安装" : "下载更新包";
                    if (_toast != null) _toast(string.Format("发现适用于 {0} 的 AXION v{1}（{2}），点击「下载并安装/更新包」开始", boardId, res.LatestVersion, chTag), AlertSeverity.Info);
                }));
            });
        }

        private void OnDownloadAndInstallUpdate(object sender, RoutedEventArgs e)
        {
            if (_updateBusy || _coord.Isolated || _latestUpdate == null || !_latestUpdate.HasUpdate) return;
            bool isInstalled = UpdateService.IsInstalledCopy(GetSelfExePath());
            if (isInstalled && !UiFactory.ConfirmSafetyAction(Window.GetWindow(this),
                "下载并安装 AXION v" + _latestUpdate.LatestVersion,
                "将从 GitHub 官方地址下载安装包并强制校验 SHA-256。\n校验通过后，程序会先安全退出并将风扇控制交还 BIOS，再启动新版安装器。",
                "开始下载"))
                return;

            _updateBusy = true;
            _checkUpdateBtn.IsEnabled = false;
            _installUpdateBtn.IsEnabled = false;
            _updateState.Text = "下载校验中...";
            _updateState.Foreground = UiFactory.AccentBlue;
            UpdateCheckResult info = _latestUpdate;

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateDownloadResult dl = UpdateService.DownloadAndVerify(info, isInstalled);
                // 校验通过后立即转存到仅管理员可写的目录，避免 %TEMP% 中的文件在启动前被替换
                string stageError = null;
                string launchPath = null;
                if (dl.Success && dl.IsInstaller && isInstalled)
                    launchPath = UpdateService.StageVerifiedInstaller(dl.FilePath, dl.VerifiedSha256, out stageError);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _updateBusy = false;
                    _checkUpdateBtn.IsEnabled = true;
                    _installUpdateBtn.IsEnabled = true;
                    if (!dl.Success)
                    {
                        _updateState.Text = "下载失败";
                        _updateState.Foreground = UiFactory.AccentAmber;
                        if (_toast != null) _toast(dl.ErrorMessage, AlertSeverity.Danger);
                        return;
                    }
                    _updateState.Text = "校验通过 v" + info.LatestVersion;
                    _updateState.Foreground = UiFactory.AccentEmerald;
                    if (dl.IsInstaller && isInstalled)
                    {
                        if (string.IsNullOrEmpty(launchPath))
                        {
                            _updateState.Text = "安装已中止";
                            _updateState.Foreground = UiFactory.AccentAmber;
                            if (_toast != null) _toast(stageError ?? "无法将安装包转存到受保护目录，已中止安装", AlertSeverity.Danger);
                            return;
                        }
                        try
                        {
                            // 启动前对“实际将被执行的那个文件”再复校一次 SHA-256，闭合校验到执行之间的窗口
                            string recheck = UpdateService.ComputeSha256(launchPath);
                            if (!string.Equals(recheck, dl.VerifiedSha256, StringComparison.OrdinalIgnoreCase))
                            {
                                _updateState.Text = "安装已中止";
                                _updateState.Foreground = UiFactory.AccentAmber;
                                if (_toast != null) _toast("启动前 SHA-256 复校不匹配，已中止安装", AlertSeverity.Danger);
                                return;
                            }
                            // 通过 cmd 延迟 2 秒再启动安装器，确保旧进程先完成安全退出并交还风扇给 BIOS。
                            string cmdArgs = string.Format("/c ping -n 3 127.0.0.1 >nul & start \"\" \"{0}\"", launchPath);
                            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), cmdArgs)
                            {
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                WindowStyle = ProcessWindowStyle.Hidden
                            });
                            if (_toast != null) _toast("校验通过，正在退出旧版并启动安装器…", AlertSeverity.Success);
                            if (_requestExit != null) _requestExit();
                        }
                        catch (Exception ex)
                        {
                            if (_toast != null) _toast("启动安装器失败：" + ex.Message, AlertSeverity.Danger);
                        }
                    }
                    else
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + dl.FilePath + "\"") { UseShellExecute = true });
                            if (_toast != null) _toast("已下载并通过 SHA-256 校验，请退出当前版本后解压/运行", AlertSeverity.Success);
                        }
                        catch { }
                    }
                }));
            });
        }

        private void OnOpenReleasePage(object sender, RoutedEventArgs e)
        {
            string url = (_latestUpdate != null && UpdateService.IsAllowedHttpsUrl(_latestUpdate.ReleasePageUrl))
                ? _latestUpdate.ReleasePageUrl
                : UpdateService.ReleasesPageUrl;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { }
        }

        private static string GetSelfExePath()
        {
            try { return Process.GetCurrentProcess().MainModule.FileName; }
            catch { return ""; }
        }

        private void OnRunSelfTest(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            if (button != null) button.IsEnabled = false;
            if (_toast != null) _toast("正在独立进程中运行自检…", AlertSeverity.Info);
            string exe = GetSelfExePath();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string summary;
                bool ok = SelfTestRunner.RunIsolated(exe, out summary);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (button != null) button.IsEnabled = true;
                    RefreshLogs();
                    if (_toast != null) _toast(ok ? "全部内置安全与算法自检通过！" : "自检发现异常，请查看下方日志", ok ? AlertSeverity.Success : AlertSeverity.Danger);
                }));
            });
        }

        private void OnToggleAutoStart(object sender, RoutedEventArgs e)
        {
            if (!_coord.IsAdministrator || _coord.IsSimulationMode)
            {
                if (_toast != null) _toast("仅实机管理员模式可管理开机计划任务", AlertSeverity.Warning);
                return;
            }
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            string taskName = AutoStartTask.TaskName;
            try
            {
                string taskXml = AutoStartTask.ReadXml();
                if (taskXml != null && AutoStartTask.NeedsRepair(taskXml))
                {
                    if (UiFactory.ConfirmSafetyAction(Window.GetWindow(this), "修复开机计划任务",
                        "现有自启任务带有系统默认限制：电池供电时不启动、拔电即强制结束 AXION、最长运行 72 小时。是否移除这些限制？", "修复"))
                    {
                        AutoStartTask.RepairExisting();
                        if (_toast != null) _toast("自启任务已修复，重启 AXION 后完全生效", AlertSeverity.Success);
                    }
                }
                else if (taskXml != null)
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
                        AutoStartTask.Create(exe);
                        if (_toast != null) _toast("开机自启计划任务已创建", AlertSeverity.Success);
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
            RefreshPawnIoState();
            if (!_coord.Advanced) return;
            _healthPanel.Children.Clear();
            AddHealth("HP WMI", s.WmiHealth);
            if (BoardProfileRegistry.Active.IsIntel)
            {
                AddHealth("Intel MSR 温控", s.EcHealth);
                AddHealth("PawnIO IntelMSR", s.MsrHealth);
            }
            else
            {
                AddHealth("AMD SMN 温控", s.EcHealth);
                AddHealth("PawnIO MSR", s.MsrHealth);
                AddHealth("RyzenSMU", s.SmuHealth);
            }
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