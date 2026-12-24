using System;
using System.IO;
using System.Reflection;
using System.Windows;
using AXION.UI.Controls;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace AXION.UI.Theme
{
    public static class UiFactory
    {
        public static readonly SolidColorBrush BgWindow = FreezeBrush(13,14,16);
        public static readonly SolidColorBrush BgSidebar = FreezeBrush(14,15,17);
        public static readonly SolidColorBrush BgContent = BgWindow;
        public static readonly SolidColorBrush BgCard = FreezeBrush(22,24,27);
        public static readonly SolidColorBrush BgCardElevated = FreezeBrush(34,36,41);
        public static readonly SolidColorBrush BgInnerWell = FreezeBrush(16,17,20);
        public static readonly SolidColorBrush BorderSubtle = FreezeAlphaBrush(24, 255, 255, 255);
        public static readonly SolidColorBrush BorderBright = FreezeAlphaBrush(42, 255, 255, 255);

        // Windows 11 Fluent Accent & Clean Telemetry Semantics
        public static readonly SolidColorBrush AccentBlue = FreezeBrush(0x65, 0xB8, 0xFF);
        public static readonly SolidColorBrush AccentCrimson = FreezeBrush(0xEF, 0x44, 0x44);  // 仅用于真实告警/危险
        public static readonly SolidColorBrush AccentCyan = FreezeBrush(0x60, 0xCD, 0xFF);
        public static readonly SolidColorBrush AccentEmerald = FreezeBrush(0x4A, 0xDE, 0x80);
        public static readonly SolidColorBrush AccentAmber = FreezeBrush(0xFB, 0xBF, 0x24);
        public static readonly SolidColorBrush AccentViolet = FreezeBrush(0x60, 0xCD, 0xFF);

        public static readonly SolidColorBrush TextPrimary = FreezeBrush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush TextSecondary = FreezeBrush(0xC5, 0xC5, 0xC5);
        public static readonly SolidColorBrush TextMuted = FreezeBrush(0xA7, 0xAB, 0xB5);

        public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
        public static readonly FontFamily MonoFont = new FontFamily("Segoe UI Variable Text, Consolas, Microsoft YaHei UI");
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        private static ResourceDictionary _themeDict;

        public static ResourceDictionary LoadThemeDictionary()
        {
            if (_themeDict != null) return _themeDict;
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("AXION.Themes.DarkTheme.xaml"))
            {
                if (s != null)
                {
                    if (!Motion.Enabled)
                    {
                        using (StreamReader reader=new StreamReader(s))
                        {
                            string xaml=System.Text.RegularExpressions.Regex.Replace(reader.ReadToEnd(),"0:0:0[.][0-9]+","0:0:0");
                            _themeDict=(ResourceDictionary)XamlReader.Parse(xaml.Replace("PopupAnimation=\"Fade\"","PopupAnimation=\"None\""));
                        }
                    }
                    else _themeDict = (ResourceDictionary)XamlReader.Load(s);
                    return _themeDict;
                }
            }
            return new ResourceDictionary();
        }

        public static Style GetStyle(string key)
        {
            ResourceDictionary d = LoadThemeDictionary();
            if (d != null && d.Contains(key)) return d[key] as Style;
            return null;
        }

        public static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
        {
            SolidColorBrush br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public static SolidColorBrush FreezeAlphaBrush(byte a, byte r, byte g, byte b)
        {
            SolidColorBrush br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        public static SolidColorBrush BrushFromHex(string hex, SolidColorBrush fallback)
        {
            try
            {
                Color c = (Color)ColorConverter.ConvertFromString(hex);
                SolidColorBrush b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
            catch { return fallback; }
        }

        private static FrameworkElement CardIcon(string glyph, Brush ink)
        {
            switch(glyph)
            {
                case "\uE713": return Graphite.Icon("diag",19,ink);
                case "\uE72E": return Graphite.Icon("lock",19,ink);
                case "\uE9D9": return Graphite.Icon("pulse",19,ink);
                case "\uE8A7": return Graphite.Icon("tray",19,ink);
                case "\uE790": return Graphite.Icon("light",19,ink);
                case "\uE950": return Graphite.Icon("cpu",19,ink);
                case "\uE7F4": return Graphite.Icon("laptop",19,ink);
                case "\uE90F": return Graphite.Icon("tools",19,ink);
                default: return CreateGlyph(glyph,16,ink);
            }
        }

        public static TextBlock CreateGlyph(string glyph, double size = 15, Brush color = null)
        {
            return new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = size,
                Foreground = color ?? TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        /// <summary>石墨主题内容面板</summary>
        public static Border CreateCard(UIElement child, Thickness? margin = null, Thickness? padding = null)
        {
            return new Border
            {
                Background = BgCard,
                BorderBrush = Graphite.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = padding ?? new Thickness(18, 15, 18, 15),
                Margin = margin ?? new Thickness(0, 0, 0, 12),
                Child = child
            };
        }

        /// <summary>Windows 11 设置风格单行卡片：左 [图标 + 标题 + 副标题]，右 [控件]</summary>
        public static Border CreateSettingRowCard(string glyph, string title, string subtitle, UIElement rightControl, Thickness? margin = null)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            DockPanel left = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            if (!string.IsNullOrEmpty(glyph))
            {
                FrameworkElement ic = CardIcon(glyph, TextSecondary);
                ic.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(ic, Dock.Left);
                left.Children.Add(ic);
            }
            StackPanel txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock
            {
                Text = title, TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                FontFamily = UiFont
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                txt.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 12,
                    Foreground = TextMuted,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                    FontFamily = UiFont
                });
            }
            left.Children.Add(txt);
            Grid.SetColumn(left, 0);
            g.Children.Add(left);

            if (rightControl != null)
            {
                FrameworkElement fe = rightControl as FrameworkElement;
                if (fe != null) fe.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(rightControl, 1);
                g.Children.Add(rightControl);
            }

            return CreateCard(g, margin ?? new Thickness(0, 0, 0, 10), new Thickness(16, 13, 16, 13));
        }

        public static StackPanel CreatePageHeader(string title, string subtitle = null)
        {
            StackPanel sp = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimary,
                FontFamily = UiFont
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 12,
                    Foreground = TextMuted,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = UiFont
                });
            }
            return sp;
        }

        public static StackPanel CreateSectionHeader(string glyph, string title)
        {
            StackPanel sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 10),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrEmpty(glyph))
            {
                FrameworkElement ic = CardIcon(glyph, Graphite.Red);
                ic.Margin = new Thickness(0, 0, 8, 0);
                sp.Children.Add(ic);
            }
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                FontFamily = UiFont
            });
            return sp;
        }

        public static DockPanel CreateCardHeader(string glyph, string title, UIElement rightElement = null)
        {
            DockPanel dp = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            if (rightElement != null)
            {
                DockPanel.SetDock(rightElement, Dock.Right);
                dp.Children.Add(rightElement);
            }
            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrEmpty(glyph))
            {
                FrameworkElement ic = CardIcon(glyph, Graphite.Red);
                ic.Margin = new Thickness(0, 0, 8, 0);
                left.Children.Add(ic);
            }
            left.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = UiFont
            });
            dp.Children.Add(left);
            return dp;
        }

        public static Border CreateBadge(string text, Brush accentBrush)
        {
            SolidColorBrush sb = accentBrush as SolidColorBrush;
            Color c = (sb != null) ? sb.Color : Color.FromRgb(0x60, 0xCD, 0xFF);
            return new Border
            {
                Background = FreezeAlphaBrush(26, c.R, c.G, c.B),
                BorderBrush = FreezeAlphaBrush(65, c.R, c.G, c.B),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = accentBrush,
                    FontFamily = UiFont
                }
            };
        }

        public static Button CreatePrimaryButton(string text, RoutedEventHandler onClick)
        {
            Button btn = new Button { Content = text, Style = GetStyle("PrimaryButtonStyle") };
            Motion.Press(btn);
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        public static Button CreateSecondaryButton(string text, RoutedEventHandler onClick)
        {
            Button btn = new Button { Content = text, Style = GetStyle("SecondaryButtonStyle") };
            Motion.Press(btn);
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        public static Button CreateDangerButton(string text, RoutedEventHandler onClick)
        {
            Button btn = new Button { Content = text, Style = GetStyle("DangerButtonStyle") };
            Motion.Press(btn);
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        public static CheckBox CreateToggle(string label, bool initial)
        {
            return new CheckBox
            {
                Content = label,
                IsChecked = initial,
                Style = GetStyle("ToggleSwitchStyle"),
                FontFamily = UiFont,
                FontSize = 13
            };
        }

        public static Slider CreateSlider(double min, double max, double val, double tick, Brush accent = null)
        {
            return new Slider
            {
                Minimum = min,
                Maximum = max,
                Value = Math.Max(min, Math.Min(max, val)),
                TickFrequency = tick,
                IsSnapToTickEnabled = true,
                Foreground = accent ?? Graphite.Red,
                Style = GetStyle("ModernSliderStyle")
            };
        }

        public static bool ConfirmSafetyAction(Window owner, string title, string message, string confirmLabel)
        {
            Window dlg = new Window
            {
                Title = title,
                Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = (owner != null) ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = owner,
                Background = Brushes.Transparent,
                Foreground = TextPrimary,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true
            };

            bool accepted = false;
            StackPanel content = new StackPanel { Margin = new Thickness(22, 20, 22, 20) };
            content.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 0, 0, 10)
            });
            content.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Margin = new Thickness(0, 0, 0, 20)
            });

            StackPanel btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button cancelBtn = CreateSecondaryButton("取消", delegate { accepted = false; dlg.Close(); });
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            Button okBtn = CreatePrimaryButton(confirmLabel ?? "确认", delegate { accepted = true; dlg.Close(); });
            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(okBtn);
            content.Children.Add(btnRow);

            dlg.Content = new Border
            {
                Background = BgCardElevated,
                BorderBrush = FreezeAlphaBrush(40, 255, 255, 255),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Child = content
            };

            cancelBtn.IsCancel = true;
            dlg.Loaded += delegate { Motion.Reveal(content); };
            dlg.ShowDialog();
            return accepted;
        }
    }
}
