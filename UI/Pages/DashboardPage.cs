using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using AXION.Hardware;
using AXION.Models;
using AXION.Services;
using AXION.UI.Controls;
using AXION.UI.Theme;
using G = AXION.UI.Controls.Graphite;

namespace AXION.UI.Pages
{
    public class DashboardPage : ScrollViewer
    {
        readonly HardwareCoordinator _coord;
        readonly Action<string,AlertSeverity> _toast;
        readonly Grid _body = new Grid();
        readonly Grid _hero = new Grid { ClipToBounds=true };
        readonly TextBlock _name = G.Label("",36,null,true);
        readonly TextBlock _limits = G.Label("",15,UiFactory.TextSecondary);
        readonly TextBlock _notice = G.Label("",13,UiFactory.AccentAmber);
        readonly Meter _memory = new Meter("ram","内存");
        readonly Meter _disk = new Meter("disk","存储");
        readonly Chip _cpu = new Chip(false);
        readonly Chip _gpu = new Chip(true);
        readonly List<Border> _tiles = new List<Border>();
        readonly Button _stopOgh;
        readonly Border _alert;
        readonly List<Button> _modes = new List<Button>();
        readonly List<Button> _fans = new List<Button>();
        readonly TextBlock _fanState = G.Label("",13,UiFactory.TextMuted);
        Border _masterPanel;
        Slider _masterPl1Slider;
        Slider _masterPl2Slider;
        Slider _masterTppSlider;
        Slider _masterIrSlider;
        TextBlock _masterPl1Val;
        TextBlock _masterPl2Val;
        TextBlock _masterTppVal;
        TextBlock _masterIrVal;
        CheckBox _masterPpabToggle;
        CheckBox _masterIrToggle;
        bool _suppressMasterSync;
        string _active;
        public DashboardPage(HardwareCoordinator coord,Action<string,AlertSeverity> toast)
        {
            _coord=coord; _toast=toast;
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            _body.Margin=new Thickness(18,0,18,20);
            _body.ColumnDefinitions.Add(new ColumnDefinition());
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(14) });
            _body.ColumnDefinitions.Add(new ColumnDefinition());
            _body.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            _body.RowDefinitions.Add(new RowDefinition { Height=new GridLength(30,GridUnitType.Star), MinHeight=148 });
            _body.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            _body.RowDefinitions.Add(new RowDefinition { Height=new GridLength(14) });
            _body.RowDefinitions.Add(new RowDefinition { Height=new GridLength(40,GridUnitType.Star), MinHeight=199 });
            _body.RowDefinitions.Add(new RowDefinition { Height=new GridLength(14) });
            _body.RowDefinitions.Add(new RowDefinition { Height=new GridLength(29,GridUnitType.Star), MinHeight=149 });
            var alerts=G.Columns(0,-1);
            _notice.TextWrapping=TextWrapping.Wrap;
            _notice.TextTrimming=TextTrimming.None;
            G.Put(alerts,_notice);
            _stopOgh=UiFactory.CreateSecondaryButton("暂时停用 OGH 冲突", delegate
            {
                if (UiFactory.ConfirmSafetyAction(Window.GetWindow(this),"暂时停用 OMEN 冲突服务与后台进程","将临时停止 HPOmenCap 服务并关闭 OmenCommandCenterBackground，消除与 AXION 同时抢写风扇、55W 功耗墙与键盘灯光的问题。此操作不会卸载原版 OGH，重启电脑或重新打开 OGH 即可恢复。","确认停用"))
                    Result(_coord.TryStopOghConflictProcess());
            });
            G.Put(alerts,_stopOgh,1);
            _alert=UiFactory.CreateCard(alerts,new Thickness(0,0,0,12),new Thickness(14,10,14,10));
            _alert.Visibility=Visibility.Collapsed;
            Grid.SetColumnSpan(_alert,3); G.Put(_body,_alert);
            BuildHero();
            BuildStandardMasterPanel();
            Tile(_cpu,0,4); Tile(_gpu,2,4);
            BuildTools();
            Content=_body;
            SizeChanged+=delegate { Fit(); };
            Loaded+=delegate { Fit(); Enter(); };
            _alert.SizeChanged+=delegate {FitHeight();};
            if (_masterPanel != null) _masterPanel.SizeChanged+=delegate { FitHeight(); };
            _coord.PresetsChanged+=delegate { Dispatcher.BeginInvoke(new Action(RefreshPreset)); };
        }
        void Fit()
        {
            FitHeight();
            bool small=ActualWidth<870 || ActualHeight<610;
            _name.FontSize=small?30:37;
            _cpu.Resize(small); _gpu.Resize(small);
            for(int i=1;i<_tiles.Count;i++)
                _tiles[i].Padding=small?new Thickness(14,12,14,12):new Thickness(22,16,22,18);
        }
        void FitHeight()
        {
            double extra=_alert.Visibility==Visibility.Visible ? Math.Max(60,_alert.ActualHeight+12) : 0;
            if (_masterPanel != null && _masterPanel.Visibility == Visibility.Visible)
                extra += Math.Max(185, _masterPanel.ActualHeight + 14);
            bool tight = ActualHeight < 552;
            _body.Margin = new Thickness(18,0,18,tight ? 10 : 20);
            _body.RowDefinitions[1].MinHeight=tight?132:148;
            _body.RowDefinitions[4].MinHeight=tight?189:199;
            _body.RowDefinitions[6].MinHeight=tight?138:149;
            _body.Height=Math.Max((tight?487:524)+extra,Math.Floor(ActualHeight)-(tight?10:20));
        }
        // 删除正在使用的预设要先切换硬件档位（需等待固件），放到后台执行；返回是否已立即完成。
        bool DeletePreset(string id)
        {
            if (string.Equals(id,_coord.Config.ActivePresetId,StringComparison.OrdinalIgnoreCase))
            {
                _coord.QueueDeletePreset(id);
                return false;
            }
            Result(_coord.DeleteCustomPreset(id));
            return true;
        }
        void Result(HardwareOpResult r) { _toast(r.UserMessage,r.Success?AlertSeverity.Success:AlertSeverity.Warning); }
        void Tile(UIElement content,int col,int row)
        {
            var tile=UiFactory.CreateCard(content,new Thickness(0),new Thickness(22,16,22,18));
            tile.Background=new LinearGradientBrush(Color.FromRgb(25,27,30),Color.FromRgb(19,21,24),68);
            G.Put(_body,tile,col,row); _tiles.Add(tile);
        }
        public void Enter()
        {
            for(int i=0;i<_tiles.Count;i++) Motion.Reveal(_tiles[i],i*34,13);
            Motion.Sweep(_hero);
        }
        void BuildHero()
        {
            var art = new BitmapImage();
            using(Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("AXION.Themes.Graphite.png"))
            {
                art.BeginInit(); art.CacheOption=BitmapCacheOption.OnLoad; art.StreamSource=stream; art.EndInit(); art.Freeze();
            }
            _hero.Background=new ImageBrush(art) { Stretch=Stretch.UniformToFill, AlignmentY=AlignmentY.Center };
            _hero.SizeChanged+=delegate { _hero.Clip=new RectangleGeometry(new Rect(_hero.RenderSize),10,10); };
            var veil=new LinearGradientBrush();
            veil.StartPoint=new Point(0,.5); veil.EndPoint=new Point(1,.5);
            veil.GradientStops.Add(new GradientStop(Color.FromArgb(243,25,27,30),0));
            veil.GradientStops.Add(new GradientStop(Color.FromArgb(215,20,21,24),.26));
            veil.GradientStops.Add(new GradientStop(Color.FromArgb(0,16,16,18),.55));
            _hero.Children.Add(new Border { Background=veil });
            var glint=new RadialGradientBrush(Color.FromArgb(70,255,118,80),Color.FromArgb(0,255,80,44)) { RadiusX=.22,RadiusY=.85 };
            var glow=new Border { Background=glint, Opacity=0, IsHitTestVisible=false };
            _hero.Children.Add(glow);
            _hero.MouseMove+=delegate(object sender,MouseEventArgs e)
            {
                if(!Motion.Enabled) return;
                Point pos=e.GetPosition(_hero);
                glint.Center=glint.GradientOrigin=new Point(pos.X/Math.Max(1,_hero.ActualWidth),pos.Y/Math.Max(1,_hero.ActualHeight));
            };
            _hero.MouseEnter+=delegate { if(Motion.Enabled){glow.Opacity=1;glow.BeginAnimation(OpacityProperty,Motion.Tween(0,1,300));} };
            _hero.MouseLeave+=delegate { glow.Opacity=0;glow.BeginAnimation(OpacityProperty,Motion.Tween(1,0,360)); };
            if (!_coord.Advanced)
            {
                var block=new StackPanel { HorizontalAlignment=HorizontalAlignment.Left,
                    VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(26,0,0,0) };
                var headline=G.Row();
                headline.Children.Add(_name);
                _limits.Margin=new Thickness(16,6,0,0);
                _limits.FontSize=13;
                headline.Children.Add(_limits);
                block.Children.Add(headline);
                var presets=G.Row();
                presets.Margin=new Thickness(0,17,0,0);
                string[] icons={"leaf","balance","bolt","crown"};
                foreach(var item in _coord.Config.Presets)
                {
                    var profile=item;
                    var button=G.Button(profile.Name,"SecondaryButtonStyle",delegate { _coord.QueuePreset(profile.Id); });
                    var content=G.Row();
                    var icon=G.Icon(icons[Math.Min(_modes.Count, icons.Length - 1)],19);
                    content.Children.Add(icon);
                    var title=G.Label(profile.Name,15,null,true);
                    title.Margin=new Thickness(8,0,0,0);
                    content.Children.Add(title);
                    button.Content=content;
                    button.Padding=new Thickness(0);
                    button.ToolTip=profile.Subtitle;
                    button.Tag=profile.Id;
                    button.Width=97; button.Height=43;
                    button.Margin=new Thickness(0,0,8,0);
                    button.Background=UiFactory.FreezeAlphaBrush(230,24,26,29);
                    presets.Children.Add(button); _modes.Add(button);
                }
                block.Children.Add(presets);
                _hero.Children.Add(block);
            }
            else
            {
            StackPanel info=new StackPanel { VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(30,0,0,0) };
            info.Children.Add(G.Label("性能预设",17,UiFactory.TextSecondary));
            Button choose=null;
            choose=G.Button("切换预设","PlainButton",delegate { PresetPicker(choose); });
            choose.HorizontalAlignment=HorizontalAlignment.Left;
            choose.Margin=new Thickness(-7,5,0,6); choose.Padding=new Thickness(7,3,9,4);
            var row=G.Row();
            _name.MaxWidth=315;
            row.Children.Add(_name);
            var arrow=G.Icon("down",26);arrow.Margin=new Thickness(16,6,0,0);
            row.Children.Add(arrow);
            choose.Content=row;
            choose.ToolTip="选择性能预设";
            info.Children.Add(choose); info.Children.Add(_limits);
            _hero.Children.Add(info);
            var manage=G.Button("管理预设    →","PlainButton",delegate { Details(true); });
            manage.FontSize=14; manage.FontWeight=FontWeights.SemiBold;
            manage.Padding=new Thickness(12,7,12,7);
            manage.Margin=new Thickness(0,0,14,12);
            manage.HorizontalAlignment=HorizontalAlignment.Right;
            manage.VerticalAlignment=VerticalAlignment.Bottom;
            manage.Background=UiFactory.FreezeAlphaBrush(112,13,13,14);
            _hero.Children.Add(manage);
            }
            Border tile=UiFactory.CreateCard(_hero,new Thickness(0),new Thickness(0));
            Grid.SetColumnSpan(tile,3);G.Put(_body,tile,0,1);_tiles.Add(tile);
        }
        void BuildStandardMasterPanel()
        {
            if (_coord.Advanced) return;
            BoardProfile bp = BoardProfileRegistry.Active;
            PresetProfile master = _coord.Config.FindPreset("unleashed") ?? _coord.Config.GetActivePreset();

            StackPanel root = new StackPanel();
            DockPanel head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Button resetBtn = UiFactory.CreateSecondaryButton("重置为默认值", delegate
            {
                HardwareOpResult r = _coord.ResetMasterModePowerDefaults();
                SyncMasterSlidersFromConfig();
                Result(r);
            });
            resetBtn.Margin = new Thickness(0, 0, 8, 0);
            Button applyBtn = UiFactory.CreatePrimaryButton("应用功耗设置", delegate
            {
                HardwareOpResult r = _coord.ApplyMasterModePowerControls(
                    (int)_masterPl1Slider.Value,
                    (int)_masterPl2Slider.Value,
                    (int)_masterTppSlider.Value,
                    _masterPpabToggle.IsChecked == true,
                    _masterIrToggle.IsChecked == true,
                    (int)_masterIrSlider.Value);
                Result(r);
            });
            actions.Children.Add(resetBtn);
            actions.Children.Add(applyBtn);
            DockPanel.SetDock(actions, Dock.Right);
            head.Children.Add(actions);

            StackPanel titleSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleSp.Children.Add(G.Label("大师模式 · 电源设置", 15, null, true));
            TextBlock subHint = G.Label("（对齐 OGH 核心可写功耗项：PL1 / PL2 / TPP / GPU 动态增强 / 机身温限）", 12, UiFactory.TextMuted);
            subHint.Margin = new Thickness(8, 2, 0, 0);
            titleSp.Children.Add(subHint);
            head.Children.Add(titleSp);
            root.Children.Add(head);

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _masterPl1Slider = UiFactory.CreateSlider(bp.Pl1MinW, bp.Pl1MaxW, Math.Max(bp.Pl1MinW, Math.Min(bp.Pl1MaxW, master.CpuPl1W)), 1);
            _masterPl2Slider = UiFactory.CreateSlider(bp.Pl2MinW, bp.Pl2MaxW, Math.Max(bp.Pl2MinW, Math.Min(bp.Pl2MaxW, master.CpuPl2W)), 1);
            _masterTppSlider = UiFactory.CreateSlider(bp.TppMinW, bp.TppMaxW, Math.Max(bp.TppMinW, Math.Min(bp.TppMaxW, master.TppW)), 1);
            _masterIrSlider = UiFactory.CreateSlider(bp.IrThrottleMinC, bp.IrThrottleMaxC, Math.Max(bp.IrThrottleMinC, Math.Min(bp.IrThrottleMaxC, _coord.Config.IrThrottleThresholdC)), 1);

            _masterPl1Val = G.Label((int)_masterPl1Slider.Value + " W", 13, UiFactory.TextPrimary, true);
            _masterPl2Val = G.Label((int)_masterPl2Slider.Value + " W", 13, UiFactory.TextPrimary, true);
            _masterTppVal = G.Label((int)_masterTppSlider.Value + " W", 13, UiFactory.TextPrimary, true);
            _masterIrVal = G.Label((int)_masterIrSlider.Value + " °C", 13, UiFactory.TextPrimary, true);

            _masterPpabToggle = UiFactory.CreateToggle("动态增强", master.GpuPpab);
            _masterIrToggle = UiFactory.CreateToggle("启用温限", _coord.Config.IrPl1ProtectionEnabled);

            _masterPl1Slider.ValueChanged += delegate
            {
                if (_suppressMasterSync) return;
                int v = (int)_masterPl1Slider.Value;
                _masterPl1Val.Text = v + " W";
                if (_masterPl2Slider.Value < v) _masterPl2Slider.Value = v;
            };
            _masterPl2Slider.ValueChanged += delegate
            {
                if (_suppressMasterSync) return;
                _masterPl2Val.Text = ((int)_masterPl2Slider.Value) + " W";
            };
            _masterTppSlider.ValueChanged += delegate
            {
                if (_suppressMasterSync) return;
                _masterTppVal.Text = ((int)_masterTppSlider.Value) + " W";
            };
            _masterIrSlider.ValueChanged += delegate
            {
                if (_suppressMasterSync) return;
                _masterIrVal.Text = ((int)_masterIrSlider.Value) + " °C";
            };

            G.Put(grid, MakeMasterSliderCell(string.Format("PL1 持续功耗 ({0}–{1} W)", bp.Pl1MinW, bp.Pl1MaxW), _masterPl1Slider, _masterPl1Val, null), 0, 0);
            G.Put(grid, MakeMasterSliderCell(string.Format("整机功耗预算 TPP ({0}–{1} W)", bp.TppMinW, bp.TppMaxW), _masterTppSlider, _masterTppVal, _masterPpabToggle), 2, 0);
            G.Put(grid, MakeMasterSliderCell(string.Format("PL2 峰值功耗 ({0}–{1} W)", bp.Pl2MinW, bp.Pl2MaxW), _masterPl2Slider, _masterPl2Val, null), 0, 1);
            G.Put(grid, MakeMasterSliderCell(string.Format("机架/机身温度限制 ({0}–{1} °C)", bp.IrThrottleMinC, bp.IrThrottleMaxC), _masterIrSlider, _masterIrVal, _masterIrToggle), 2, 1);
            root.Children.Add(grid);

            _masterPanel = UiFactory.CreateCard(root, new Thickness(0, 12, 0, 0), new Thickness(18, 12, 18, 12));
            _masterPanel.Background = new LinearGradientBrush(Color.FromRgb(28, 26, 29), Color.FromRgb(20, 21, 24), 68);
            _masterPanel.BorderBrush = UiFactory.FreezeAlphaBrush(95, 244, 63, 94);
            _masterPanel.Visibility = Visibility.Collapsed;
            Grid.SetColumnSpan(_masterPanel, 3);
            G.Put(_body, _masterPanel, 0, 2);
        }
        static StackPanel MakeMasterSliderCell(string title, Slider slider, TextBlock valLabel, CheckBox optToggle)
        {
            StackPanel sp = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
            DockPanel row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            DockPanel.SetDock(valLabel, Dock.Right);
            row.Children.Add(valLabel);
            if (optToggle != null)
            {
                optToggle.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(optToggle, Dock.Right);
                row.Children.Add(optToggle);
            }
            row.Children.Add(G.Label(title, 12.5, UiFactory.TextSecondary));
            sp.Children.Add(row);
            sp.Children.Add(slider);
            return sp;
        }
        void SyncMasterSlidersFromConfig()
        {
            if (_masterPanel == null) return;
            PresetProfile master = _coord.Config.FindPreset("unleashed") ?? _coord.Config.GetActivePreset();
            BoardProfile bp = BoardProfileRegistry.Active;
            _suppressMasterSync = true;
            try
            {
                _masterPl1Slider.Value = Math.Max(bp.Pl1MinW, Math.Min(bp.Pl1MaxW, master.CpuPl1W));
                _masterPl2Slider.Value = Math.Max(bp.Pl2MinW, Math.Min(bp.Pl2MaxW, master.CpuPl2W));
                _masterTppSlider.Value = Math.Max(bp.TppMinW, Math.Min(bp.TppMaxW, master.TppW));
                _masterIrSlider.Value = Math.Max(bp.IrThrottleMinC, Math.Min(bp.IrThrottleMaxC, _coord.Config.IrThrottleThresholdC));
                _masterPl1Val.Text = ((int)_masterPl1Slider.Value) + " W";
                _masterPl2Val.Text = ((int)_masterPl2Slider.Value) + " W";
                _masterTppVal.Text = ((int)_masterTppSlider.Value) + " W";
                _masterIrVal.Text = ((int)_masterIrSlider.Value) + " °C";
                _masterPpabToggle.IsChecked = master.GpuPpab;
                _masterIrToggle.IsChecked = _coord.Config.IrPl1ProtectionEnabled;
            }
            finally { _suppressMasterSync = false; }
        }
        void PresetPicker(Button anchor)
        {
            var list=new StackPanel();
            var popup=new Popup { PlacementTarget=anchor, Placement=PlacementMode.Bottom,
                StaysOpen=false, AllowsTransparency=true, PopupAnimation=Motion.Enabled?PopupAnimation.Fade:PopupAnimation.None };
            foreach(var profile in _coord.Config.Presets.ToArray())
            {
                var p=profile;
                bool selected=p.Id==_coord.Config.ActivePresetId;
                bool isCustom=!HardwareCoordinator.IsBuiltInPresetId(p.Id);
                DockPanel rowHost=new DockPanel { Margin=new Thickness(0,1,0,1) };
                if (isCustom)
                {
                    Button delBtn=G.Button("删除预设","PlainButton",delegate
                    {
                        popup.IsOpen=false;
                        if (UiFactory.ConfirmSafetyAction(Window.GetWindow(this),"删除自定义预设","确认删除自定义预设「"+p.Name+"」吗？此操作不可撤销。","删除"))
                            DeletePreset(p.Id);
                    });
                    delBtn.Content=G.Label("×",15,G.Red,true);
                    delBtn.ToolTip="删除「"+p.Name+"」";
                    delBtn.Padding=new Thickness(8,6,8,6);
                    delBtn.VerticalAlignment=VerticalAlignment.Center;
                    DockPanel.SetDock(delBtn,Dock.Right);
                    rowHost.Children.Add(delBtn);
                }
                Button item=G.Button(p.Name,"PlainButton",delegate { popup.IsOpen=false; _coord.QueuePreset(p.Id); });
                var line=G.Columns(0,-1);
                G.Put(line,G.Label(p.Name,15,selected?G.Red:UiFactory.TextPrimary,true));
                G.Put(line,G.Label("PL1  "+p.CpuPl1W+" W",13,UiFactory.TextMuted),1);
                item.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                item.Padding=new Thickness(14,10,12,10);
                if(selected) item.Background=UiFactory.FreezeBrush(55,32,33);
                item.Content=line; item.ToolTip=p.Name;
                rowHost.Children.Add(item);
                list.Children.Add(rowHost);
            }
            var scroll=new ScrollViewer { Content=list,MaxHeight=340,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            popup.Child=new Border { Child=scroll,Width=295,Background=UiFactory.BgCardElevated, BorderBrush=UiFactory.BorderBright, BorderThickness=new Thickness(1),Padding=new Thickness(6),CornerRadius=new CornerRadius(10) };
            popup.Opened+=delegate { Motion.Reveal(list); if(list.Children.Count>0) list.Children[0].Focus(); };
            list.PreviewKeyDown+=delegate(object s,KeyEventArgs e) { if(e.Key==Key.Escape) { popup.IsOpen=false;anchor.Focus(); } };
            popup.IsOpen=true;
        }
        void BuildTools()
        {
            var resources = new Grid();
            resources.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            resources.RowDefinitions.Add(new RowDefinition()); resources.RowDefinitions.Add(new RowDefinition());
            var header=G.Columns(0,-1);
            G.Put(header,G.Label("系统资源",19,null,true));
            var more=G.Button("详情  ›","PlainButton",delegate { Details(false); });
            more.Foreground=UiFactory.TextMuted;more.Padding=new Thickness(8,3,4,3);
            G.Put(header,more,1);
            G.Put(resources,header);G.Put(resources,_memory,0,1);G.Put(resources,_disk,0,2); Tile(resources,0,6);
            int boostRpm = BoardProfileRegistry.Active.FanBoostTarget100Rpm * 100;
            if (!_coord.Advanced)
            {
                var fans=G.Columns(0,12,0);
                fans.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                fans.RowDefinitions.Add(new RowDefinition());
                var fanTitle=G.Columns(0,-1);
                G.Put(fanTitle,G.Label("风扇控制",19,null,true));
                G.Put(fanTitle,_fanState,1);
                fanTitle.Margin=new Thickness(0,0,0,12); Grid.SetColumnSpan(fanTitle,3);
                G.Put(fans,fanTitle);
                for(int i=0;i<2;i++)
                {
                    bool boost=i==1;
                    string name=boost?"强冷":"自动";
                    Button btn=G.Button(name,"SecondaryButtonStyle",delegate {
                        if (boost && _coord.IsBoostActive) _coord.QueueQuickAction("fan_auto");
                        else _coord.QueueQuickAction(boost?"cool_purge":"fan_auto");
                    });
                    var row=G.Row();
                    var icon=G.Icon(boost?"cool":"fan",29);row.Children.Add(icon);
                    var label=G.Label(name,17,null,true);
                    label.Margin=new Thickness(11,0,0,0);
                    row.Children.Add(label);btn.Content=row;
                    btn.ToolTip=boost?("双扇目标 " + boostRpm + " RPM，再点一次恢复自动"):"由 BIOS 根据温度自动调节";
                    btn.MouseEnter+=delegate
                    {
                        if(!Motion.Enabled)return;
                        var rotate=new RotateTransform();icon.RenderTransformOrigin=new Point(.5,.5);
                        icon.RenderTransform=rotate;
                        rotate.BeginAnimation(RotateTransform.AngleProperty,Motion.Tween(-90,0,460));
                    };
                    G.Put(fans,btn,i*2,1); _fans.Add(btn);
                }
                Tile(fans,2,6);
                return;
            }
            var commands=G.Columns(0,10,0,10,0);
            commands.RowDefinitions.Add(new RowDefinition{ Height=GridLength.Auto });commands.RowDefinitions.Add(new RowDefinition());
            var caption=G.Label("快捷操作",19,null,true);
            caption.Margin=new Thickness(0,0,0,14);Grid.SetColumnSpan(caption,5);G.Put(commands,caption);
            Action<string,string,string,int> make=delegate(string glyph,string name,string key,int col)
            {
                Button action=G.Button(name,"SecondaryButtonStyle",delegate { _coord.QueueQuickAction(key); });
                action.Padding=new Thickness(0); action.Background=Brushes.Transparent;
                action.BorderBrush=UiFactory.FreezeBrush(84,88,95);
                var group=new StackPanel();
                var icon=G.Icon(glyph,33);
                group.Children.Add(icon);
                var label=G.Label(name,16,null,true);label.Margin=new Thickness(0,7,0,0);label.HorizontalAlignment=HorizontalAlignment.Center;
                group.Children.Add(label);action.Content=group;
                action.ToolTip=key=="game_ready"?"按自动化设置的游戏预设加速、最高刷新率并清理内存":key=="silent_library"?"切换至续航预设、关闭背光并启用效率模式":("临时强冷，双扇目标 " + boostRpm + " RPM。再次点击恢复原策略");
                action.MouseEnter+=delegate
                {
                    action.BorderBrush=G.Red;label.Foreground=G.Red;
                    if(!Motion.Enabled) return;
                    var rotate=new RotateTransform();
                    icon.RenderTransformOrigin=new Point(.5,.5);icon.RenderTransform=rotate;
                    rotate.BeginAnimation(RotateTransform.AngleProperty,Motion.Tween(glyph=="cool"?-60:-12,0,410));
                };
                action.MouseLeave+=delegate {action.BorderBrush=UiFactory.FreezeBrush(84,88,95);label.Foreground=UiFactory.TextPrimary;};
                G.Put(commands,action,col,1);
            };
            make("game","游戏加速","game_ready",0);make("quiet","静音","silent_library",2);make("cool","强冷","cool_purge",4);
            Tile(commands,2,6);
        }
        static void Mark(Button button, bool selected)
        {
            if (button.Resources.Contains("active") && (bool)button.Resources["active"]==selected) return;
            button.Resources["active"]=selected;
            var row=(StackPanel)button.Content;
            var path=(System.Windows.Shapes.Path)((Canvas)((Viewbox)row.Children[0]).Child).Children[0];
            var title=(TextBlock)row.Children[1];
            title.Foreground=path.Stroke=selected?G.Red:UiFactory.TextPrimary;
            button.BorderBrush=selected?G.Red:UiFactory.FreezeBrush(70,73,78);
            button.Background=selected?UiFactory.FreezeBrush(55,30,31):UiFactory.FreezeBrush(24,26,29);
            if (selected && button.IsVisible) Motion.Reveal(row,0,4);
        }

        void RefreshPreset()
        {
            var p=_coord.Config.GetActivePreset();
            bool changed=_active!=p.Id;
            _name.Text=p.Name;
            if (!_coord.Advanced)
            {
                _name.Text=p.Name+"模式";
                int boostRpm = BoardProfileRegistry.Active.FanBoostTarget100Rpm * 100;
                _limits.Text=p.Subtitle;
                foreach(var b in _modes) Mark(b,(string)b.Tag==p.Id);
                Mark(_fans[0],!_coord.IsBoostActive); Mark(_fans[1],_coord.IsBoostActive);
                _fanState.Text=_coord.Latest.ThermalOverrideActive ? "高温保护" :
                    _coord.IsBoostActive ? ("目标 " + boostRpm + " RPM") : "随温度调节";
                if (_masterPanel != null)
                {
                    bool showMaster = string.Equals(p.Id, "unleashed", StringComparison.OrdinalIgnoreCase);
                    Visibility nextVis = showMaster ? Visibility.Visible : Visibility.Collapsed;
                    if (_masterPanel.Visibility != nextVis)
                    {
                        _masterPanel.Visibility = nextVis;
                        if (showMaster) SyncMasterSlidersFromConfig();
                        FitHeight();
                    }
                    else if (showMaster && changed)
                    {
                        SyncMasterSlidersFromConfig();
                    }
                }
            }
            else
            {
            _limits.Text=string.Format("PL1  {0} W      PL2  {1} W      TPP  {2} W",p.CpuPl1W,p.CpuPl2W,p.TppW);
            _limits.ToolTip="预设目标值，实际功耗限制请查看管理预设";
            }
            if(changed && _active!=null && IsVisible)
            {
                Motion.Reveal(_name,0,9);Motion.Reveal(_limits,40,6);Motion.Sweep(_hero);
            }
            _active=p.Id;
        }
        public void UpdateTelemetry(TelemetrySnapshot s,TelemetryHistory history)
        {
            if(s==null)return;
            RefreshPreset();
            bool hasOghConflict = !s.IsSimulationMode && (s.OghBackgroundRunning || s.HpoCapRunning);
            string oghDesc = (s.OghBackgroundRunning && s.HpoCapRunning)
                ? "检测到 OMEN 后台进程与 HPOmenCap 服务正在运行，可能抢写风扇控制与 55W 功耗墙。"
                : s.HpoCapRunning
                    ? "检测到 HPOmenCap 系统服务正在运行，可能抢写风扇控制与功耗墙。"
                    : "检测到 OMEN 后台进程正在运行，可能同时修改风扇、功耗限制和键盘灯光。";
            string unverifiedBoard = (!_coord.BoardVerified && !_coord.Isolated)
                ? string.Format("检测到当前主板「{0}」尚未在适配列表中（当前支持 {1}），已锁定安全模拟模式，无法控制真实风扇与功耗。",
                    string.IsNullOrEmpty(_coord.DetectedBoardProduct) ? "未知" : _coord.DetectedBoardProduct,
                    BoardProfileRegistry.GetSupportedBoardsSummary())
                : "";
            string alert=s.ThermalOverrideActive ? "高温保护已接管风扇，待温度恢复后自动解除。" :
                !string.IsNullOrEmpty(unverifiedBoard) ? unverifiedBoard :
                s.CoCrashGuardTripped ? "上次降压会话异常中断，已跳过本次自动降压。" :
                hasOghConflict ? oghDesc : "";
            if(!string.IsNullOrEmpty(s.LastErrorSummary)) alert+= "  "+s.LastErrorSummary;
            if(s.CpuTempC<=0) alert+="  CPU 温度暂不可用。";
            if(s.IrReductionW>0)alert+=string.Format("  机身温控正在限制功耗，PL1 目标为 {0} W。",Math.Max(15,_coord.Config.GetActivePreset().CpuPl1W-s.IrReductionW));
            Visibility nextAlertVis = alert.Length==0?Visibility.Collapsed:Visibility.Visible;
            bool alertVisChanged = _alert.Visibility != nextAlertVis;
            _alert.Visibility=nextAlertVis;
            _stopOgh.Visibility=hasOghConflict ? Visibility.Visible:Visibility.Collapsed;
            _notice.Text=alert.Trim();
            _notice.Foreground=s.ThermalOverrideActive?G.Red:UiFactory.AccentAmber;
            if (alertVisChanged) FitHeight();
            _cpu.Update(s,history.GetCpuTempSeries());_gpu.Update(s,history.GetGpuTempSeries());
            _memory.Update(s.RamUsedGb,s.RamTotalGb,true);
            double used=0,total=0;
            if(s.DiskDrives!=null) foreach(var drive in s.DiskDrives){used+=drive.UsedGb;total+=drive.TotalGb;}
            _disk.Update(used,total,false);
        }
        void Details(bool presets)
        {
            var s=_coord.Latest;
            var p=_coord.Config.GetActivePreset();
            Window dlg=new Window { Owner=Window.GetWindow(this), Title=presets?"管理预设":"系统资源", WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=UiFactory.BgWindow,Foreground=UiFactory.TextPrimary,FontFamily=UiFactory.UiFont,Width=540,
                SizeToContent=SizeToContent.Height,MaxHeight=Math.Min(700,SystemParameters.WorkArea.Height-30),ResizeMode=ResizeMode.NoResize };
            dlg.Resources.MergedDictionaries.Add(UiFactory.LoadThemeDictionary());
            var body=new StackPanel { Margin=new Thickness(22) };
            body.Children.Add(G.Label(presets?p.Name:"系统资源",22,null,true));
            var data=new StackPanel { Margin=new Thickness(0,16,0,12) };
            string[] modes={"BIOS 自动","均衡曲线","狂暴曲线","大师曲线","自定义曲线","手动定速"};
            string fan=p.FanModeInt>=0 && p.FanModeInt<modes.Length?modes[p.FanModeInt]:"未知";
            Action<string> line=delegate(string t){var l=G.Label(t,13,UiFactory.TextSecondary);l.Margin=new Thickness(0,4,0,4);data.Children.Add(l);};
            line(string.Format("当前限制    PL1 {0} W     PL2 {1} W     TPP {2} W     TGP {3} W",s.ActivePl1W,s.ActivePl2W,s.ActiveAtppW,s.GpuEnforcedLimitW));
            if(!string.IsNullOrEmpty(s.CpuLimitStatus)) line("CPU 功耗墙    "+s.CpuLimitStatus);
            line(HardwareConstants.GetThermalModeDisplayName((ThermalMode)s.RawHpcmByte)+"    ·    "+(s.CleanCreekActive?"逆转除尘":fan)+"    ·    机身 "+(s.IrTempC>0?s.IrTempC+"°C":"—"));
            line(HardwareConstants.GetGraphicsModeDisplayName(s.CurrentGraphicsMode)+"    ·    "+s.CurrentRefreshRateHz+" Hz    ·    "+(s.EbhmBatteryHealthBit?"80% 养护":"标准充电"));
            line("自动化    "+(_coord.Config.Automation.Enabled?"已开启":"已关闭")+"     "+s.ActiveGameProcess+"    ·    CO "+(s.CoEnabled?s.ActiveAllCoreCo.ToString():"关"));
            body.Children.Add(data);
            var buttons=G.Row();buttons.HorizontalAlignment=HorizontalAlignment.Right;
            if(presets)
            {
                BoardProfile bp = BoardProfileRegistry.Active;
                var radar=new PresetRadarChart(); double cpu=p.CpuPl1W/(double)Math.Max(105, bp.Pl1MaxW);
                double gpu=p.GpuCtgp&&p.GpuPpab?Math.Min(1,.86+Math.Max(0,p.GpuCoreOffsetMhz)/1000.0):.35;
                radar.UpdateScores(cpu,gpu,Math.Max(.15,1-cpu*.72-(p.GpuPpab?.18:0)),Math.Max(.15,1-cpu*.65));
                var summary=G.Columns(-1,0);
                G.Put(summary,radar);
                var details=new StackPanel { Margin=new Thickness(22,0,0,0),VerticalAlignment=VerticalAlignment.Center };
                details.Children.Add(G.Label("预设倾向     "+(cpu*.52+gpu*.48).ToString("P0"),16,null,true));
                details.Children.Add(G.Label("GPU 偏移     "+p.GpuCoreOffsetMhz+" / "+p.GpuMemOffsetMhz+" MHz",13,UiFactory.TextSecondary));
                G.Put(summary,details,1);
                body.Children.Add(UiFactory.CreateCard(summary));

                // 已保存的自定义预设列表（支持一键切换与删除）
                StackPanel customListBox = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
                Action rebuildCustomList = null;
                rebuildCustomList = delegate
                {
                    customListBox.Children.Clear();
                    List<PresetProfile> customs = new List<PresetProfile>();
                    foreach (var pr in _coord.Config.Presets)
                        if (!HardwareCoordinator.IsBuiltInPresetId(pr.Id)) customs.Add(pr);
                    if (customs.Count == 0)
                    {
                        customListBox.Children.Add(G.Label("暂无已保存的自定义预设。可在下方输入名称将当前配置另存。", 12, UiFactory.TextMuted));
                        return;
                    }
                    customListBox.Children.Add(G.Label("已保存的自定义预设（" + customs.Count + " 项）", 13, UiFactory.TextSecondary, true));
                    for (int ci = 0; ci < customs.Count; ci++)
                    {
                        PresetProfile cp = customs[ci];
                        DockPanel cRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                        StackPanel cBtns = new StackPanel { Orientation = Orientation.Horizontal };
                        Button useBtn = UiFactory.CreateSecondaryButton("切换", delegate
                        {
                            _coord.QueuePreset(cp.Id);
                            dlg.Close();
                        });
                        useBtn.Padding = new Thickness(10, 4, 10, 4);
                        useBtn.Margin = new Thickness(0, 0, 6, 0);
                        Button delBtn = UiFactory.CreateDangerButton("删除", delegate
                        {
                            if (UiFactory.ConfirmSafetyAction(dlg, "删除自定义预设", "确认删除自定义预设「" + cp.Name + "」吗？", "确认删除"))
                            {
                                if (DeletePreset(cp.Id)) rebuildCustomList();
                                else dlg.Close();
                            }
                        });
                        delBtn.Padding = new Thickness(10, 4, 10, 4);
                        cBtns.Children.Add(useBtn);
                        cBtns.Children.Add(delBtn);
                        DockPanel.SetDock(cBtns, Dock.Right);
                        cRow.Children.Add(cBtns);
                        bool isCur = string.Equals(_coord.Config.ActivePresetId, cp.Id, StringComparison.OrdinalIgnoreCase);
                        StackPanel cInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                        cInfo.Children.Add(G.Label(cp.Name + (isCur ? "  · 当前" : ""), 13.5, isCur ? G.Red : UiFactory.TextPrimary, true));
                        cInfo.Children.Add(G.Label(string.Format("PL1 {0}W / PL2 {1}W / TPP {2}W", cp.CpuPl1W, cp.CpuPl2W, cp.TppW), 11.5, UiFactory.TextMuted));
                        cRow.Children.Add(cInfo);
                        customListBox.Children.Add(UiFactory.CreateCard(cRow, new Thickness(0, 4, 0, 0), new Thickness(12, 8, 12, 8)));
                    }
                };
                rebuildCustomList();
                body.Children.Add(customListBox);

                var input=new TextBox { Text="自定义 "+Math.Max(1,_coord.Config.Presets.Count-4),MaxLength=24,Margin=new Thickness(0,0,0,14),Padding=new Thickness(12,8,12,8),Background=UiFactory.BgCard,Foreground=Brushes.White,BorderBrush=G.Line,CaretBrush=Brushes.White };
                body.Children.Add(input);
                buttons.Children.Add(UiFactory.CreatePrimaryButton("另存为自定义预设",delegate
                {
                    Result(_coord.SaveCurrentAsCustomPreset(input.Text));
                    input.Text="自定义 "+Math.Max(1,_coord.Config.Presets.Count-4);
                    rebuildCustomList();
                }));
            }
            else
            {
                var disk=new DiskStorageChart();disk.UpdateDrives(s.DiskDrives);
                body.Children.Add(UiFactory.CreateCard(disk));
                buttons.Children.Add(UiFactory.CreatePrimaryButton("清理内存",delegate {dlg.Close();Result(_coord.TrimMemoryNow());}));
            }
            Button close=UiFactory.CreateSecondaryButton("关闭",delegate {dlg.Close();});close.Margin=new Thickness(9,0,0,0);close.IsCancel=true;buttons.Children.Add(close);
            body.Children.Add(buttons);dlg.Content=new ScrollViewer { Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            dlg.Loaded+=delegate {Motion.Reveal(body);};dlg.ShowDialog();
        }

        class Meter : Grid
        {
            readonly TextBlock _value=G.Label("—",15);
            readonly ScaleTransform _scale=new ScaleTransform(0,1);
            public Meter(string key,string name)
            {
                ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(76)});
                ColumnDefinitions.Add(new ColumnDefinition());
                ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(123)});
                var head=G.Row();head.Children.Add(G.Icon(key,21));
                var label=G.Label(name,15);label.Margin=new Thickness(10,0,0,0);head.Children.Add(label);G.Put(this,head);
                var track=new Border { Height=6, CornerRadius=new CornerRadius(3),Background=UiFactory.FreezeBrush(65,69,77) };
                track.Child=new Border { CornerRadius=new CornerRadius(3),RenderTransform=_scale,
                    Background=new LinearGradientBrush(Color.FromRgb(244,56,49),Color.FromRgb(255,104,80),0) };
                G.Put(this,track,1); _value.HorizontalAlignment=HorizontalAlignment.Right;G.Put(this,_value,2);
            }
            public void Update(double used,double total,bool fractional)
            {
                _value.Text=total<=0?"—":string.Format(fractional?"{0:F1} / {1:0.#} GB":"{0:0} / {1:0} GB",used,total);
                double target=total<=0?0:Math.Max(0,Math.Min(1,used/total));
                double prev=_scale.ScaleX;
                _scale.ScaleX=target;
                if(IsVisible && Math.Abs(target-prev)>.001 && Motion.CanAnimate(this))
                    _scale.BeginAnimation(ScaleTransform.ScaleXProperty,Motion.Tween(prev,target,520));
            }
        }
        class Chip : Grid
        {
            readonly bool _gpu;
            readonly TemperatureTrace _trace;
            readonly TextBlock _model;
            readonly TextBlock _temperature=G.Label("—",56,null,true);
            readonly TextBlock _unit=G.Label("°C",23,null,true);
            readonly TextBlock[] _values=new TextBlock[4];
            public Chip(bool gpu)
            {
                _gpu=gpu;
                var tone=gpu?G.Ice:G.Red;
                RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                RowDefinitions.Add(new RowDefinition());
                RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                var title=G.Row();title.Children.Add(G.Icon(gpu?"card":"cpu",29,tone));
                var chip=G.Label(gpu?"GPU":"CPU",20,null,true);
                chip.Margin=new Thickness(11,0,15,0);title.Children.Add(chip);
                title.Children.Add(new Border { Height=16,Width=1,Margin=new Thickness(0,0,14,0),Background=UiFactory.BorderBright });
                _model=G.Label(gpu?HardwareConstants.GpuDisplayName:BoardProfileRegistry.Active.CpuModelHint,14.5,UiFactory.TextSecondary);
                title.Children.Add(_model);G.Put(this,title);
                var mid=G.Columns(-1,0);
                var reading=G.Row();
                _temperature.FontFamily=G.Numbers;_unit.Margin=new Thickness(5,0,22,0);
                reading.Children.Add(_temperature);reading.Children.Add(_unit);
                G.Put(mid,reading);
                _trace=new TemperatureTrace(tone) { Margin=new Thickness(7,12,1,12),MaxHeight=125 };
                G.Put(mid,_trace,1);G.Put(this,mid,0,1);
                var stats=G.Columns(0,0,0,0);
                stats.ColumnDefinitions[0].Width=new GridLength(.82,GridUnitType.Star);
                stats.ColumnDefinitions[2].Width=new GridLength(1.12,GridUnitType.Star);
                stats.ColumnDefinitions[3].Width=new GridLength(1.15,GridUnitType.Star);
                string[] labels={"利用率","功耗","频率","风扇"};
                for(int i=0;i<4;i++)
                {
                    var group=new StackPanel();
                    group.Children.Add(G.Label(labels[i],14,UiFactory.TextSecondary));
                    _values[i]=G.Label("—",18,null,true);_values[i].FontFamily=G.Numbers;
                    _values[i].Margin=new Thickness(0,4,0,0);
                    group.Children.Add(_values[i]);
                    G.Put(stats,new Border { BorderBrush=G.Line, BorderThickness=new Thickness(i==0?0:1,0,0,0), Padding=new Thickness(i==0?0:12,0,0,0), Child=group },i);
                }
                G.Put(this,new Border { Child=stats,BorderBrush=G.Line,BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,13,0,0) },0,2);
            }
            public void Resize(bool small)
            {
                _temperature.FontSize=small?45:56;
                foreach(var v in _values) v.FontSize=small?14.5:18.5;
            }
            public void Update(TelemetrySnapshot s,double[] points)
            {
                bool shown=!_gpu||s.GpuAvailable;
                if (_gpu) _model.Text=s.GpuAvailable?HardwareConstants.FormatShortGpuName(s.GpuName):"核显 / 独显休眠";
                int temp=_gpu?s.GpuTempC:s.CpuTempC;
                string text=shown && temp>0 ? temp.ToString() : "—";
                if (_temperature.Text!=text && IsVisible && Motion.CanAnimate(this))
                {
                    var move=new TranslateTransform();
                    _temperature.RenderTransform=move;
                    move.BeginAnimation(TranslateTransform.YProperty,Motion.Tween(3,0,270));
                }
                _temperature.Text=text;_temperature.Foreground=s.ThermalOverrideActive?G.Red:UiFactory.TextPrimary;
                _unit.Visibility=shown && temp>0 ? Visibility.Visible:Visibility.Collapsed;
                _trace.ToolTip=shown?"温度趋势 · 最近 60 秒":"独显休眠或暂不可用";
                _trace.Sample(points,s.Timestamp);
                double watts=_gpu?s.GpuPowerWatts:s.CpuPackageWatts;
                int hz=_gpu?s.GpuCoreClockMhz:s.CpuEstFreqMhz;
                int rpm=_gpu?s.FanGpuRpm:s.FanCpuRpm;
                _values[0].Text=shown?(_gpu?s.GpuUsagePct:s.CpuUsagePct).ToString("0")+"%":"—";
                _values[1].Text=shown&&watts>0?watts.ToString("0.#")+" W":"—";
                _values[2].Text=shown&&hz>0?(hz/1000.0).ToString("0.00")+" GHz":"—";
                _values[3].Text=rpm<0?"—":rpm+" RPM";
            }
        }
    }
}
