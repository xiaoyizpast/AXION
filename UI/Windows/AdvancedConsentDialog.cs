using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using AXION.UI.Controls;
using AXION.UI.Theme;

namespace AXION.UI.Windows
{
    internal class AdvancedConsentDialog : Window
    {
        internal readonly CheckBox Terms;
        internal readonly CheckBox Warning;
        internal readonly Button Enable;

        public AdvancedConsentDialog(Window owner)
        {
            Title = "开启高级模式";
            Owner = owner;
            Width = Math.Min(612, SystemParameters.WorkArea.Width - 24);
            Height = Math.Min(658, SystemParameters.WorkArea.Height - 24);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiFactory.BgWindow;
            Foreground = UiFactory.TextPrimary;
            FontFamily = UiFactory.UiFont;
            Resources.MergedDictionaries.Add(UiFactory.LoadThemeDictionary());
            var root = new DockPanel { Margin = new Thickness(24) };
            var top = new StackPanel();
            top.Children.Add(Graphite.Label("高级模式", 25, null, true));
            top.Children.Add(new TextBlock {
                Text = "手动控扇、修改功耗和超频或降压可能造成过热、死机、数据丢失或硬件损坏。重启后会载入原高级配置，包括已设置的自动化与启动项。",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,16),
                LineHeight = 22, FontSize = 14, Foreground = UiFactory.AccentAmber });
            top.Children.Add(Graphite.Label("免责声明与使用条款", 15, null, true));
            DockPanel.SetDock(top,Dock.Top);
            root.Children.Add(top);
            var bottom = new StackPanel();
            Terms = new CheckBox { Content="我已阅读并同意以上免责声明与使用条款", Foreground=UiFactory.TextPrimary,
                Margin=new Thickness(0,6,0,10) };
            Warning = new CheckBox { Content="我理解硬件调节风险，愿意承担操作后果", Foreground=UiFactory.TextPrimary };
            bottom.Children.Add(Terms); bottom.Children.Add(Warning);
            var actions=Graphite.Row();
            actions.Margin=new Thickness(0,22,0,0);
            actions.HorizontalAlignment=HorizontalAlignment.Right;
            var cancel=UiFactory.CreateSecondaryButton("取消",delegate { DialogResult=false; });
            cancel.IsCancel=true;
            actions.Children.Add(cancel);
            Enable=UiFactory.CreatePrimaryButton("同意并重启",delegate
            {
                if (Terms.IsChecked==true && Warning.IsChecked==true) DialogResult=true;
            });
            Enable.Margin = new Thickness(10,0,0,0);
            Enable.IsEnabled=false;
            actions.Children.Add(Enable);
            bottom.Children.Add(actions);
            DockPanel.SetDock(bottom,Dock.Bottom);
            root.Children.Add(bottom);
            string text="";
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("AXION.Disclaimer"))
            {
                if (stream!=null) using (var reader=new StreamReader(stream,Encoding.UTF8)) text=reader.ReadToEnd();
            }
            bool available=!string.IsNullOrWhiteSpace(text);
            if (!available) text="未找到免责声明，无法开启高级模式。";
            text=Regex.Replace(text.Replace("**","").Replace("\x60",""),@"(?m)^#+\s*","");
            text=Regex.Replace(text,@"\[([^\]]+)\]\([^)]+\)","$1");
            root.Children.Add(UiFactory.CreateCard(new ScrollViewer {
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=new TextBlock {
                    Text=text, Foreground=UiFactory.TextSecondary, FontSize=13, LineHeight=21,
                    TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,12,0) } },
                new Thickness(0,12,0,10), new Thickness(16)));
            RoutedEventHandler sync=delegate { Enable.IsEnabled=available && Terms.IsChecked==true && Warning.IsChecked==true; };
            Terms.Checked+=sync; Terms.Unchecked+=sync; Warning.Checked+=sync; Warning.Unchecked+=sync;
            Content=new Border { Background=UiFactory.BgWindow, Child=root };
        }
    }
}
