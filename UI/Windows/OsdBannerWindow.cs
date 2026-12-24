using System;
using AXION.UI.Controls;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AXION.UI.Theme;

namespace AXION.UI.Windows
{
    /// <summary>
    /// Windows 11 风格屏幕中央底部 OSD 提示条（切换预设、自动游戏加速、插拔电联动时淡入淡出，永不抢焦点）。
    /// </summary>
    public class OsdBannerWindow : Window
    {
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private readonly TextBlock _titleText;
        private readonly TextBlock _subText;
        private readonly DispatcherTimer _hideTimer;

        public OsdBannerWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = UiFactory.UiFont;

            Border pill = new Border
            {
                Background = UiFactory.FreezeAlphaBrush(247, 22, 24, 28),
                BorderBrush = UiFactory.FreezeAlphaBrush(45, 96, 205, 255),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(20, 12, 20, 12)
            };

            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Border dot = new Border
            {
                Width = 4,
                Height = 28,
                CornerRadius = new CornerRadius(2),
                Background = Graphite.Red,
                Margin = new Thickness(0, 0, 12, 0)
            };
            row.Children.Add(dot);

            StackPanel texts = new StackPanel();
            _titleText = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = UiFactory.TextPrimary };
            _subText = new TextBlock { FontSize = 11.5, Foreground = UiFactory.TextSecondary, Margin = new Thickness(0, 2, 0, 0) };
            texts.Children.Add(_titleText);
            texts.Children.Add(_subText);
            row.Children.Add(texts);

            pill.Child = row;
            Content = pill;

            _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
            _hideTimer.Tick += delegate
            {
                _hideTimer.Stop();
                DoubleAnimation fadeOut = new DoubleAnimation(Opacity, 0, new Duration(TimeSpan.FromMilliseconds(240)));
                fadeOut.Completed += delegate { Hide(); };
                BeginAnimation(OpacityProperty, fadeOut);
            };
        }

        public void ShowOsd(string title, string subtitle)
        {
            _hideTimer.Stop();
            _titleText.Text = title ?? "";
            _subText.Text = subtitle ?? "";
            _subText.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;

            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            if (!IsVisible) Show();
            ApplyExStyle();
            UpdateLayout();

            Rect wa = SystemParameters.WorkArea;
            double w = ActualWidth > 50 ? ActualWidth : 280;
            double h = ActualHeight > 20 ? ActualHeight : 58;
            Left = wa.Left + (wa.Width - w) / 2.0;
            Top = wa.Bottom - h - 56;

            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(160))));
            Motion.Reveal((UIElement)Content);
            _hideTimer.Start();
        }

        private void ApplyExStyle()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int style = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT);
            }
            catch { }
        }
    }
}
