using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;
using AXION.UI.Controls;
using AXION.UI.Theme;

namespace AXION.UI.Pages
{
    /// <summary>
    /// 升级版 Windows 11 灯光与按键控制页：
    ///   - 所有操作即时下发硬件（总开关、色块、同步 4 区、亮度滑块 150ms 防抖、动画/主题/方向/速度/协议）
    ///   - 修复 8F06 Dojo 双路协议 (LM0B Static 0..255 + LM03/LM05)、补齐 5 主题 + 左右方向 + 4 区反转 + 温度联动变色
    /// </summary>
    public class LightingToolsPage : ScrollViewer
    {
        private readonly HardwareCoordinator _coord;
        private readonly Action<string, AlertSeverity> _toast;

        private readonly RealisticKeyboardMockup _keyboard;
        private readonly Border _wdlBanner;
        private readonly CheckBox _lightToggle;
        private readonly CheckBox _dojoToggle;
        private readonly CheckBox _reverseZoneToggle;
        private readonly CheckBox _tempSyncToggle;
        private readonly Slider _brightSlider;
        private readonly TextBlock _brightText;
        private readonly TextBlock _lightingStatus;
        private readonly ComboBox _protoCombo;
        private readonly ComboBox _dojoEffectCombo;
        private readonly ComboBox _dojoThemeCombo;
        private readonly ComboBox _dojoSpeedCombo;
        private readonly ComboBox _dojoDirCombo;
        private readonly TextBlock _zoneHint;
        private readonly DispatcherTimer _debounceTimer;
        private bool _suppressApply;

        private readonly ComboBox _omenKeyCombo;
        private readonly CheckBox _winLockToggle;

        private static readonly string[] Swatches = new string[]
        {
            "#60CDFF", "#38BDF8", "#34D399", "#FBBF24", "#FB923C", "#F43F5E",
            "#EC4899", "#A78BFA", "#818CF8", "#FFFFFF", "#94A3B8", "#000000"
        };

        public LightingToolsPage(HardwareCoordinator coord, Action<string, AlertSeverity> toast)
        {
            _coord = coord;
            _toast = toast;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

            _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _debounceTimer.Tick += delegate
            {
                _debounceTimer.Stop();
                PushLightingNow(false);
            };

            LightingConfig lcfg = _coord.Config.Lighting;
            BoardProfile bp = BoardProfileRegistry.Active;
            bool chassisLightBarOnly = bp != null && bp.WmiControlsChassisLightBarOnly;
            bool singleColorOnly = bp != null && bp.IsSingleColorBacklightOnly;
            StackPanel root = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };

            // 标题 + 即时生效总开关
            StackPanel titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14), VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new TextBlock
            {
                Text = chassisLightBarOnly ? "键盘与机身灯带" : (singleColorOnly ? "键盘白光背光" : "键盘背光"),
                FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiFactory.TextPrimary, Margin = new Thickness(0, 0, 16, 0)
            });
            _lightToggle = UiFactory.CreateToggle("", lcfg.Enabled);
            _lightToggle.Click += delegate
            {
                _keyboard.UpdatePreview(_coord.Config.Lighting.ZoneHexColors, (int)_brightSlider.Value, _lightToggle.IsChecked == true);
                PushLightingNow(true);
            };
            titleRow.Children.Add(_lightToggle);
            _lightingStatus = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0), MaxWidth = 480, TextWrapping = TextWrapping.Wrap };
            titleRow.Children.Add(_lightingStatus);
            RefreshLightingStatus();
            root.Children.Add(titleRow);

            // WDL 冲突提示条
            DockPanel wdlRow = new DockPanel();
            Button openWdl = UiFactory.CreateSecondaryButton("打开系统动态光效设置", delegate
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:personalization-lighting") { UseShellExecute = true }); }
                catch { }
            });
            DockPanel.SetDock(openWdl, Dock.Right);
            wdlRow.Children.Add(openWdl);
            wdlRow.Children.Add(new TextBlock
            {
                Text = "Windows 动态光效可能接管键盘。如果预览与实体键盘不同，请检查系统动态光效设置。",
                FontSize = 12,
                Foreground = UiFactory.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });
            _wdlBanner = new Border
            {
                Background = UiFactory.FreezeAlphaBrush(24, 251, 191, 36),
                BorderBrush = UiFactory.FreezeAlphaBrush(65, 251, 191, 36),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 12),
                Visibility = Visibility.Collapsed,
                Child = wdlRow
            };
            root.Children.Add(_wdlBanner);

            if (bp != null && bp.HasPerKeyRgb)
            {
                Grid dualGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                dualGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                dualGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                CheckBox kbChanToggle = UiFactory.CreateToggle("", lcfg.EnablePerKeyKeyboard);
                kbChanToggle.Click += delegate
                {
                    _coord.Config.Lighting.EnablePerKeyKeyboard = (kbChanToggle.IsChecked == true);
                    PushLightingNow(true);
                };
                Border cKb = UiFactory.CreateSettingRowCard("\uE765", "单键 RGB 键盘 (Darfon 0D62:54BF)",
                    "原生 USB HID (MI_03) 协议直控全键静态色与 60fps 硬件动效（若被 Light Studio 占用请先关闭）", kbChanToggle, new Thickness(0, 0, 6, 0));

                CheckBox barChanToggle = UiFactory.CreateToggle("", lcfg.EnableChassisLightBar);
                barChanToggle.Click += delegate
                {
                    _coord.Config.Lighting.EnableChassisLightBar = (barChanToggle.IsChecked == true);
                    PushLightingNow(true);
                };
                Border cBar = UiFactory.CreateSettingRowCard("\uE790", "机身 D 面灯带 (BIOS WMI)",
                    "通过 WMI LightBar (0x00) 独立控制机身底部灯带，可单独关闭灯带仅留键盘灯", barChanToggle, new Thickness(6, 0, 0, 0));

                Grid.SetColumn(cKb, 0); Grid.SetColumn(cBar, 1);
                dualGrid.Children.Add(cKb); dualGrid.Children.Add(cBar);
                root.Children.Add(dualGrid);
            }

            // 1. 4 区真实键帽 / 机身灯带卡片
            StackPanel kbCard = new StackPanel();
            StackPanel protoRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _protoCombo = new ComboBox { Width = 206, Margin = new Thickness(0, 0, 8, 0) };
            _protoCombo.Items.Add(new ComboBoxItem { Content = "自动 · 动效优先 Dojo", Tag = 0 });
            _protoCombo.Items.Add(new ComboBoxItem { Content = "仅 Dojo (LM0B)", Tag = 1 });
            _protoCombo.Items.Add(new ComboBoxItem { Content = "仅 Basic (LM03+LM05)", Tag = 2 });
            _protoCombo.SelectedIndex = Math.Max(0, Math.Min(2, lcfg.ProtocolMode));
            _protoCombo.SelectionChanged += delegate { if (!_suppressApply) PushLightingNow(true); };
            if (coord.Advanced && !singleColorOnly) protoRight.Children.Add(_protoCombo);
            protoRight.Children.Add(UiFactory.CreatePrimaryButton(singleColorOnly ? "应用背光" : "重发灯效", delegate { PushLightingNow(true); }));
            kbCard.Children.Add(UiFactory.CreateCardHeader("\uE790",
                chassisLightBarOnly ? "键盘与 D 面灯带四区同步调色" : (singleColorOnly ? "单色白光键盘背光（不分区）" : "四区灯光预览"), protoRight));

            if (singleColorOnly)
            {
                kbCard.Children.Add(new TextBlock
                {
                    Text = "当前机型配备全键盘单色白光背光（无 RGB 分区与机身灯带），可通过上方开关、下方亮度滑条或快捷键 Fn + F4 调节。",
                    FontSize = 12,
                    Foreground = UiFactory.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 12)
                });
            }

            _keyboard = new RealisticKeyboardMockup();
            _keyboard.Margin = new Thickness(0, 0, 0, 12);
            _keyboard.UpdatePreview(singleColorOnly ? new string[] { "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF" } : lcfg.ZoneHexColors, lcfg.BrightnessPct, lcfg.Enabled);
            _keyboard.ZoneSelected += delegate(int z)
            {
                _zoneHint.Text = string.Format("当前选中：区 {0}（点击下方色块即时上色，或同步到全部 4 区）", z + 1);
            };
            if (singleColorOnly) _keyboard.Visibility = Visibility.Collapsed;
            kbCard.Children.Add(_keyboard);

            _zoneHint = new TextBlock { Text = "当前选中：区 1（点击下方色块即时上色，或同步到全部 4 区）", FontSize = 12, Foreground = UiFactory.TextMuted, Margin = new Thickness(0, 0, 0, 8) };
            if (singleColorOnly) _zoneHint.Visibility = Visibility.Collapsed;
            kbCard.Children.Add(_zoneHint);

            WrapPanel swRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            for (int i = 0; i < Swatches.Length; i++)
            {
                string hex = Swatches[i];
                Border sw = new Border
                {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(4),
                    Background = UiFactory.BrushFromHex(hex, Brushes.White),
                    BorderBrush = UiFactory.BorderBright, BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = hex
                };
                var zoom=new ScaleTransform();
                sw.RenderTransformOrigin=new Point(.5,.5); sw.RenderTransform=zoom;
                Action<double> resize=delegate(double size) {
                    if(!Motion.Enabled) return;
                    double previous=zoom.ScaleX;
                    zoom.ScaleX=zoom.ScaleY=size;
                    zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Motion.Tween(previous,size,155));
                    zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Motion.Tween(previous,size,155));
                };
                sw.MouseEnter+=delegate {resize(1.16);};
                sw.MouseLeave+=delegate {resize(1);};
                sw.MouseLeftButtonDown += delegate
                {
                    _coord.Config.Lighting.ZoneHexColors[_keyboard.SelectedZone] = hex;
                    _coord.Config.Lighting.TempSyncMode = false;
                    _tempSyncToggle.IsChecked = false;
                    // 若当前并非「自定义 4 区色」动效，点色块自动切回 4 区静态并立即上色
                    if (_dojoToggle.IsChecked == true && _dojoThemeCombo.SelectedIndex != 4)
                    {
                        _dojoToggle.IsChecked = false;
                        _coord.Config.Lighting.UseDojoAnimation = false;
                    }
                    _keyboard.UpdatePreview(_coord.Config.Lighting.ZoneHexColors, (int)_brightSlider.Value, _lightToggle.IsChecked == true);
                    PushLightingNow(false);
                };
                swRow.Children.Add(sw);
            }
            Button syncAll = UiFactory.CreateSecondaryButton("同步全部 4 区", delegate
            {
                string c = _coord.Config.Lighting.ZoneHexColors[_keyboard.SelectedZone];
                for (int k = 0; k < 4; k++) _coord.Config.Lighting.ZoneHexColors[k] = c;
                _coord.Config.Lighting.TempSyncMode = false;
                _tempSyncToggle.IsChecked = false;
                _keyboard.UpdatePreview(_coord.Config.Lighting.ZoneHexColors, (int)_brightSlider.Value, _lightToggle.IsChecked == true);
                PushLightingNow(true);
            });
            syncAll.Margin = new Thickness(6, 0, 10, 6);
            swRow.Children.Add(syncAll);

            _reverseZoneToggle = UiFactory.CreateToggle("反转左右分区", lcfg.ReverseZoneOrder);
            _reverseZoneToggle.Margin = new Thickness(0, 0, 12, 6);
            _reverseZoneToggle.Click += delegate { PushLightingNow(true); };
            swRow.Children.Add(_reverseZoneToggle);

            _tempSyncToggle = UiFactory.CreateToggle("随温度实时变色", lcfg.TempSyncMode);
            _tempSyncToggle.Margin = new Thickness(0, 0, 0, 6);
            _tempSyncToggle.Click += delegate
            {
                bool on = (_tempSyncToggle.IsChecked == true);
                _coord.Config.Lighting.TempSyncMode = on;
                if (on) { _dojoToggle.IsChecked = false; _coord.Config.Lighting.UseDojoAnimation = false; }
                PushLightingNow(false);
                if (_toast != null) _toast(on ? "已开启键盘背光随温度变色（冰蓝→翠绿→暖黄→炽红）" : "已关闭温度联动变色", AlertSeverity.Info);
            };
            swRow.Children.Add(_tempSyncToggle);
            if (singleColorOnly) swRow.Visibility = Visibility.Collapsed;
            kbCard.Children.Add(swRow);

            // 亮度滑条（实时防抖下发，0..255 Dojo 满亮度 + LM05 同步）
            _brightSlider = UiFactory.CreateSlider(0, 100, lcfg.BrightnessPct, 5);
            _brightText = new TextBlock { Text = lcfg.BrightnessPct + "%", FontSize = 12.5, Foreground = UiFactory.TextPrimary };
            _brightSlider.ValueChanged += delegate
            {
                int b = (int)_brightSlider.Value;
                _brightText.Text = b + "%";
                _keyboard.UpdatePreview(_coord.Config.Lighting.ZoneHexColors, b, _lightToggle.IsChecked == true);
                if (!_suppressApply)
                {
                    _debounceTimer.Stop();
                    _debounceTimer.Start();
                }
            };
            DockPanel bHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(_brightText, Dock.Right);
            bHead.Children.Add(_brightText);
            bHead.Children.Add(new TextBlock { Text = "背光亮度", FontSize = 12, Foreground = UiFactory.TextSecondary });
            kbCard.Children.Add(bHead);
            kbCard.Children.Add(_brightSlider);

            // 实时动态灯效行（软件逐帧渲染驱动 8F06 全部 9 种动效，选效果自动启用并同步虚拟键盘流动预览）
            WrapPanel dojoRow = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            _dojoToggle = UiFactory.CreateToggle("实时动态灯效", lcfg.UseDojoAnimation);
            _dojoToggle.Margin = new Thickness(0, 0, 12, 6);
            _dojoToggle.Click += delegate
            {
                if (_dojoToggle.IsChecked == true)
                {
                    _tempSyncToggle.IsChecked = false;
                    _coord.Config.Lighting.TempSyncMode = false;
                }
                else
                {
                    _keyboard.UpdatePreview(_coord.Config.Lighting.ZoneHexColors, (int)_brightSlider.Value, _lightToggle.IsChecked == true);
                }
                PushLightingNow(true);
            };

            _dojoEffectCombo = new ComboBox { Width = 178, Margin = new Thickness(0, 0, 8, 6) };
            for (int i = 1; i < LightingController.DojoEffectNames.Length; i++)
                _dojoEffectCombo.Items.Add(new ComboBoxItem { Content = LightingController.DojoEffectNames[i], Tag = i });
            _dojoEffectCombo.SelectedIndex = Math.Max(0, Math.Min(8, lcfg.DojoEffectId - 1));
            _dojoEffectCombo.SelectionChanged += delegate
            {
                if (_suppressApply) return;
                if (_lightToggle.IsChecked == true && _dojoToggle.IsChecked != true)
                {
                    _dojoToggle.IsChecked = true;
                    _tempSyncToggle.IsChecked = false;
                    _coord.Config.Lighting.TempSyncMode = false;
                }
                if (_dojoToggle.IsChecked == true) PushLightingNow(true);
            };

            _dojoThemeCombo = new ComboBox { Width = 152, Margin = new Thickness(0, 0, 8, 6) };
            for (int i = 0; i < LightingController.DojoThemeNames.Length; i++)
                _dojoThemeCombo.Items.Add(new ComboBoxItem { Content = LightingController.DojoThemeNames[i], Tag = i });
            _dojoThemeCombo.SelectedIndex = Math.Max(0, Math.Min(4, lcfg.DojoTheme));
            _dojoThemeCombo.SelectionChanged += delegate { if (!_suppressApply && _dojoToggle.IsChecked == true) PushLightingNow(false); };

            _dojoSpeedCombo = new ComboBox { Width = 96, Margin = new Thickness(0, 0, 8, 6) };
            _dojoSpeedCombo.Items.Add(new ComboBoxItem { Content = "极慢", Tag = 0 });
            _dojoSpeedCombo.Items.Add(new ComboBoxItem { Content = "柔和", Tag = 1 });
            _dojoSpeedCombo.Items.Add(new ComboBoxItem { Content = "标准", Tag = 2 });
            _dojoSpeedCombo.Items.Add(new ComboBoxItem { Content = "疾速", Tag = 3 });
            _dojoSpeedCombo.SelectedIndex = Math.Max(0, Math.Min(3, lcfg.DojoSpeed));
            _dojoSpeedCombo.SelectionChanged += delegate { if (!_suppressApply && _dojoToggle.IsChecked == true) PushLightingNow(false); };

            _dojoDirCombo = new ComboBox { Width = 96, Margin = new Thickness(0, 0, 0, 6) };
            _dojoDirCombo.Items.Add(new ComboBoxItem { Content = "左 → 右", Tag = 0 });
            _dojoDirCombo.Items.Add(new ComboBoxItem { Content = "右 → 左", Tag = 1 });
            _dojoDirCombo.SelectedIndex = Math.Max(0, Math.Min(1, lcfg.DojoDirection));
            _dojoDirCombo.SelectionChanged += delegate { if (!_suppressApply && _dojoToggle.IsChecked == true) PushLightingNow(false); };

            dojoRow.Children.Add(_dojoToggle);
            dojoRow.Children.Add(_dojoEffectCombo);
            dojoRow.Children.Add(_dojoThemeCombo);
            dojoRow.Children.Add(_dojoSpeedCombo);
            dojoRow.Children.Add(_dojoDirCombo);
            if (singleColorOnly) dojoRow.Visibility = Visibility.Collapsed;
            kbCard.Children.Add(dojoRow);
            root.Children.Add(UiFactory.CreateCard(kbCard));

            if (_coord.Advanced)
            {
            // 2. OMEN 键与 WinLock
            root.Children.Add(UiFactory.CreateSectionHeader("\uE765", "快捷键与防误触"));

            _omenKeyCombo = new ComboBox { Width = 220 };
            _omenKeyCombo.Items.Add(new ComboBoxItem { Content = "呼出 / 隐藏主窗口", Tag = OmenKeyAction.ToggleWindow });
            _omenKeyCombo.Items.Add(new ComboBoxItem { Content = "循环切换性能预设", Tag = OmenKeyAction.CyclePreset });
            _omenKeyCombo.Items.Add(new ComboBoxItem { Content = "开关游戏监控浮窗 (HUD)", Tag = OmenKeyAction.TogglePerformanceOverlay });
            _omenKeyCombo.Items.Add(new ComboBoxItem { Content = "禁用响应", Tag = OmenKeyAction.Disabled });
            SelectOmenAction((OmenKeyAction)_coord.Config.OmenKeyActionInt);
            _omenKeyCombo.SelectionChanged += delegate
            {
                ComboBoxItem it = _omenKeyCombo.SelectedItem as ComboBoxItem;
                if (it != null) { _coord.Config.OmenKeyActionInt = (int)(OmenKeyAction)it.Tag; _coord.SaveConfigQuiet(); }
            };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE765", "OMEN 专属键行为",
                "进程内监听 hpqBEvnt (eventId=29, eventData=8613)，游戏内按 OMEN 键可直接切预设或浮窗", _omenKeyCombo));

            _winLockToggle = UiFactory.CreateToggle("", _coord.Config.WinLockEnabled);
            _winLockToggle.Click += delegate
            {
                bool on = (_winLockToggle.IsChecked == true);
                bool ok = _coord.SetWinKeyLock(on);
                if (_toast != null) _toast(ok ? (on ? "Win 键锁已开启" : "Win 键锁已解除") : "安装键盘钩子失败", ok ? AlertSeverity.Success : AlertSeverity.Danger);
            };
            root.Children.Add(UiFactory.CreateSettingRowCard("\uE72E", "游戏防误触 Win 键锁",
                "仅当前会话生效，每次启动默认关闭", _winLockToggle));

            }
            Content = root;

            _coord.LightingFrameRendered += delegate(string[] hex4)
            {
                if (hex4 == null || hex4.Length != 4) return;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (IsVisible && _lightToggle.IsChecked == true &&
                        (_dojoToggle.IsChecked == true || _tempSyncToggle.IsChecked == true) && !_coord.LightingWriteFault)
                        _keyboard.UpdatePreview(hex4, (int)_brightSlider.Value, true);
                }));
            };
        }

        private void PushLightingNow(bool showToast)
        {
            _debounceTimer.Stop();
            LightingConfig cfg = _coord.Config.Lighting;
            cfg.Enabled = (_lightToggle.IsChecked == true);
            cfg.UseDojoAnimation = (_dojoToggle.IsChecked == true);
            cfg.ReverseZoneOrder = (_reverseZoneToggle.IsChecked == true);
            cfg.TempSyncMode = (_tempSyncToggle.IsChecked == true);
            cfg.BrightnessPct = (int)_brightSlider.Value;

            ComboBoxItem pr = _protoCombo.SelectedItem as ComboBoxItem;
            if (pr != null) cfg.ProtocolMode = (int)pr.Tag;
            ComboBoxItem ef = _dojoEffectCombo.SelectedItem as ComboBoxItem;
            if (ef != null) cfg.DojoEffectId = (int)ef.Tag;
            ComboBoxItem th = _dojoThemeCombo.SelectedItem as ComboBoxItem;
            if (th != null) cfg.DojoTheme = (int)th.Tag;
            ComboBoxItem sp = _dojoSpeedCombo.SelectedItem as ComboBoxItem;
            if (sp != null) cfg.DojoSpeed = (int)sp.Tag;
            ComboBoxItem dr = _dojoDirCombo.SelectedItem as ComboBoxItem;
            if (dr != null) cfg.DojoDirection = (int)dr.Tag;

            HardwareOpResult r = _coord.ApplyLighting();
            RefreshLightingStatus();
            if ((showToast || !r.Success) && _toast != null)
                _toast(r.UserMessage, r.Success ? AlertSeverity.Success : AlertSeverity.Danger);
        }

        private void RefreshLightingStatus()
        {
            string status = _coord.LightingStatus;
            if (string.IsNullOrEmpty(status))
                status = !_coord.Config.Lighting.Enabled ? "背光已关闭" :
                    (_coord.IsSimulationMode ? "模拟预览 · 不控制实体键盘" : "调整颜色或选择动态灯效");
            _lightingStatus.Text = status;
            _lightingStatus.Foreground = _coord.LightingWriteFault ? UiFactory.AccentAmber : UiFactory.TextMuted;
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            if (s == null) return;
            RefreshLightingStatus();
            _wdlBanner.Visibility = s.WdlLightingEnabled ? Visibility.Visible : Visibility.Collapsed;
            _suppressApply = true;
            try
            {
                if (_winLockToggle!=null) _winLockToggle.IsChecked = s.WinKeyLocked;
                if (_lightToggle.IsChecked != _coord.Config.Lighting.Enabled)
                {
                    _lightToggle.IsChecked=_coord.Config.Lighting.Enabled;
                    _keyboard.UpdatePreview(_coord.Config.Lighting.ZoneHexColors,(int)_brightSlider.Value,_coord.Config.Lighting.Enabled);
                }
            }
            finally { _suppressApply = false; }
        }

        private void SelectOmenAction(OmenKeyAction a)
        {
            for (int i = 0; i < _omenKeyCombo.Items.Count; i++)
            {
                ComboBoxItem it = _omenKeyCombo.Items[i] as ComboBoxItem;
                if (it != null && (OmenKeyAction)it.Tag == a) { _omenKeyCombo.SelectedIndex = i; return; }
            }
            _omenKeyCombo.SelectedIndex = 0;
        }
    }
}