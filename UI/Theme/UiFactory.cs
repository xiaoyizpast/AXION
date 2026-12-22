using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace Omen8F06Hub.UI.Theme
{
    /// <summary>
    /// Windows 11 Fluent 极简暗黑设计系统（1:1 对齐 OmenXHub / Windows 11 设置风格）。
    /// </summary>
    public static class UiFactory
    {
        // Authentic Windows 11 Neutral Mica Dark Layers
        public static readonly SolidColorBrush BgWindow = FreezeBrush(0x1C, 0x1C, 0x1C);       // 外框 & 80px 侧栏
        public static readonly SolidColorBrush BgSidebar = FreezeBrush(0x1C, 0x1C, 0x1C);
        public static readonly SolidColorBrush BgContent = FreezeBrush(0x24, 0x24, 0x24);      // 主内容圆角承托层
        public static readonly SolidColorBrush BgCard = FreezeBrush(0x2C, 0x2C, 0x2C);         // 无边框柔暗卡片
        public static readonly SolidColorBrush BgCardElevated = FreezeBrush(0x32, 0x32, 0x32);
        public static readonly SolidColorBrush BgInnerWell = FreezeBrush(0x22, 0x22, 0x22);
        public static readonly SolidColorBrush BorderSubtle = FreezeAlphaBrush(24, 255, 255, 255);
        public static readonly SolidColorBrush BorderBright = FreezeAlphaBrush(42, 255, 255, 255);

        // Windows 11 Fluent Accent & Clean Telemetry Semantics
        public static readonly SolidColorBrush AccentBlue = FreezeBrush(0x60, 0xCD, 0xFF);
        public static readonly SolidColorBrush AccentCrimson = FreezeBrush(0xEF, 0x44, 0x44);  // 仅用于真实告警/危险
        public static readonly SolidColorBrush AccentCyan = FreezeBrush(0x60, 0xCD, 0xFF);
        public static readonly SolidColorBrush AccentEmerald = FreezeBrush(0x4A, 0xDE, 0x80);
        public static readonly SolidColorBrush AccentAmber = FreezeBrush(0xFB, 0xBF, 0x24);
        public static readonly SolidColorBrush AccentViolet = FreezeBrush(0x60, 0xCD, 0xFF);

        public static readonly SolidColorBrush TextPrimary = FreezeBrush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush TextSecondary = FreezeBrush(0xC5, 0xC5, 0xC5);
        public static readonly SolidColorBrush TextMuted = FreezeBrush(0x96, 0x96, 0x96);

        public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
        public static readonly FontFamily MonoFont = new FontFamily("Segoe UI Variable Text, Consolas, Microsoft YaHei UI");
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        private static ResourceDictionary _themeDict;

        public static ResourceDictionary LoadThemeDictionary()
        {
            if (_themeDict != null) return _themeDict;
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("Omen8F06Hub.Themes.DarkTheme.xaml"))
            {
                if (s != null)
                {
                    _themeDict = (ResourceDictionary)XamlReader.Load(s);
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

        /// <summary>Windows 11 无边框圆角柔暗卡片（同 OmenXHub Preview/Dashboard.png）</summary>
        public static Border CreateCard(UIElement child, Thickness? margin = null, Thickness? padding = null)
        {
            return new Border
            {
                Background = BgCard,
                BorderBrush = FreezeAlphaBrush(14, 255, 255, 255),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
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
                TextBlock ic = CreateGlyph(glyph, 16, TextSecondary);
                ic.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(ic, Dock.Left);
                left.Children.Add(ic);
            }
            StackPanel txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                FontFamily = UiFont
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                txt.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11.5,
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
                TextBlock ic = CreateGlyph(glyph, 15, TextSecondary);
                ic.Margin = new Thickness(0, 0, 8, 0);
                sp.Children.Add(ic);
            }
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14.5,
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
                TextBlock ic = CreateGlyph(glyph, 14, TextSecondary);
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
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        public static Button CreateSecondaryButton(string text, RoutedEventHandler onClick)
        {
            Button btn = new Button { Content = text, Style = GetStyle("SecondaryButtonStyle") };
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        public static Button CreateDangerButton(string text, RoutedEventHandler onClick)
        {
            Button btn = new Button { Content = text, Style = GetStyle("DangerButtonStyle") };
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
                Foreground = accent ?? AccentBlue,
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
                Background = FreezeBrush(0x2C, 0x2C, 0x2C),
                BorderBrush = FreezeAlphaBrush(40, 255, 255, 255),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Child = content
            };

            dlg.ShowDialog();
            return accepted;
        }
    }
}
