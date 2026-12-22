using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Omen8F06Hub.Models;
using Omen8F06Hub.UI.Theme;

namespace Omen8F06Hub.UI.Controls
{
    /// <summary>
    /// Windows 11 Fluent 极简浮层状态提示 (Toast)。
    /// </summary>
    public class ToastHost : StackPanel
    {
        public ToastHost()
        {
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Bottom;
            Margin = new Thickness(0, 0, 18, 18);
            IsHitTestVisible = false;
        }

        public void ShowToast(string message, AlertSeverity severity)
        {
            if (string.IsNullOrEmpty(message)) return;
            Brush accent = UiFactory.AccentBlue;
            string glyph = "\uE946";
            if (severity == AlertSeverity.Success) { accent = UiFactory.AccentEmerald; glyph = "\uE73E"; }
            else if (severity == AlertSeverity.Warning) { accent = UiFactory.AccentAmber; glyph = "\uE7BA"; }
            else if (severity == AlertSeverity.Danger) { accent = UiFactory.AccentCrimson; glyph = "\uEA39"; }

            TranslateTransform tx = new TranslateTransform(20, 0);
            Border card = new Border
            {
                Background = UiFactory.FreezeAlphaBrush(244, 44, 44, 44),
                BorderBrush = UiFactory.FreezeAlphaBrush(36, 255, 255, 255),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 9, 14, 9),
                Margin = new Thickness(0, 6, 0, 0),
                MaxWidth = 400,
                Opacity = 0,
                RenderTransform = tx
            };

            DockPanel dp = new DockPanel();
            TextBlock ic = UiFactory.CreateGlyph(glyph, 14, accent);
            ic.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(ic, Dock.Left);
            dp.Children.Add(ic);
            dp.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = UiFactory.TextPrimary,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            card.Child = dp;

            if (Children.Count >= 3) Children.RemoveAt(0);
            Children.Add(card);

            DoubleAnimation slideIn = new DoubleAnimation(20, 0, new Duration(TimeSpan.FromMilliseconds(200)));
            slideIn.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            tx.BeginAnimation(TranslateTransform.XProperty, slideIn);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(180))));

            int holdMs = (severity == AlertSeverity.Danger || severity == AlertSeverity.Warning) ? 5000 : 3200;
            DispatcherTimer dt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(holdMs) };
            dt.Tick += delegate
            {
                dt.Stop();
                DoubleAnimation fadeOut = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(200)));
                fadeOut.Completed += delegate { if (Children.Contains(card)) Children.Remove(card); };
                card.BeginAnimation(OpacityProperty, fadeOut);
            };
            dt.Start();
        }
    }
}
