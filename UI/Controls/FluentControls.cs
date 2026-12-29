using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AXION.Models;
using AXION.Services;
using AXION.UI.Theme;

namespace AXION.UI.Controls
{
    /// <summary>
    /// 1:1 OmenXHub 总览同款极简细条进度指标行：左标签 | 中间 7px 绿→黄→红平滑进度条 | 右等宽读数。
    /// </summary>
    public class SlimMetricBar : Grid
    {
        private readonly Border _fillBar;
        private readonly TextBlock _valueText;
        private readonly Grid _trackGrid;
        private double _ratio = 0.0;

        public SlimMetricBar(string label)
        {
            Margin = new Thickness(0, 5, 0, 5);
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });

            TextBlock lbl = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = UiFactory.TextMuted,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lbl, 0);
            Children.Add(lbl);

            _trackGrid = new Grid { Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0) };
            _trackGrid.Children.Add(new Border
            {
                Background = UiFactory.FreezeBrush(0x22, 0x22, 0x22),
                CornerRadius = new CornerRadius(3.5)
            });
            _fillBar = new Border
            {
                Background = UiFactory.AccentEmerald,
                CornerRadius = new CornerRadius(3.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 6
            };
            _trackGrid.Children.Add(_fillBar);
            _trackGrid.SizeChanged += delegate { ApplyBarWidth(false); };
            Grid.SetColumn(_trackGrid, 1);
            Children.Add(_trackGrid);

            _valueText = new TextBlock
            {
                Text = "--",
                FontSize = 12,
                Foreground = UiFactory.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_valueText, 2);
            Children.Add(_valueText);
        }

        public void Update(double val, double min, double max, string formattedText, Color barColor)
        {
            _valueText.Text = formattedText;
            _ratio = (max > min) ? Math.Max(0.02, Math.Min(1.0, (val - min) / (max - min))) : 0.02;

            SolidColorBrush sb = _fillBar.Background as SolidColorBrush;
            if (sb == null || sb.IsFrozen)
            {
                sb = new SolidColorBrush(barColor);
                _fillBar.Background = sb;
            }
            else if (sb.Color != barColor)
            {
                if (Motion.CanAnimate(this))
                {
                    ColorAnimation ca = new ColorAnimation(barColor, new Duration(TimeSpan.FromMilliseconds(260))) { FillBehavior = FillBehavior.Stop };
                    Timeline.SetDesiredFrameRate(ca, 30);
                    sb.Color = barColor;
                    sb.BeginAnimation(SolidColorBrush.ColorProperty, ca);
                }
                else sb.Color = barColor;
            }
            ApplyBarWidth(Motion.CanAnimate(this));
        }

        private void ApplyBarWidth(bool animate)
        {
            double w = _trackGrid.ActualWidth;
            if (w <= 6) return;
            double targetW = Math.Max(6, w * _ratio);
            if (animate)
            {
                DoubleAnimation anim = new DoubleAnimation(targetW, new Duration(TimeSpan.FromMilliseconds(260)));
                anim.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                Timeline.SetDesiredFrameRate(anim, 30);
                _fillBar.BeginAnimation(FrameworkElement.WidthProperty, anim);
            }
            else
            {
                _fillBar.BeginAnimation(FrameworkElement.WidthProperty, null);
                _fillBar.Width = targetW;
            }
        }

        public static Color RatioToThermalColor(double ratio)
        {
            if (ratio >= 0.85) return Color.FromRgb(0xEF, 0x44, 0x44); // 炽红
            if (ratio >= 0.68) return Color.FromRgb(0xEC, 0xB3, 0x26); // 暖黄
            if (ratio >= 0.45) return Color.FromRgb(0x84, 0xCC, 0x46); // 青绿
            return Color.FromRgb(0x3E, 0xD5, 0x7A);                    // 翠绿
        }
    }

    /// <summary>
    /// 1:1 OmenXHub 同款极简环形占比控件（用于运存占用 & 综合性能倾向）。
    /// </summary>
    public class MinimalRingGauge : Grid
    {
        public static readonly DependencyProperty RingRatioProperty = DependencyProperty.Register(
            "RingRatio", typeof(double), typeof(MinimalRingGauge),
            new PropertyMetadata(0.0, OnRingRatioChanged));

        private readonly System.Windows.Shapes.Path _arcPath;
        private readonly TextBlock _bigText;
        private readonly TextBlock _subText;
        private readonly double _size;
        private readonly double _radius;

        public MinimalRingGauge(double size, string subLabel, Color color)
        {
            _size = size;
            _radius = (size / 2.0) - 7;
            Width = size;
            Height = size;

            Canvas c = new Canvas { Width = size, Height = size };
            c.Children.Add(new Ellipse
            {
                Width = _radius * 2,
                Height = _radius * 2,
                Stroke = UiFactory.FreezeBrush(0x38, 0x38, 0x38),
                StrokeThickness = 7
            });
            Canvas.SetLeft(c.Children[0], (size - _radius * 2) / 2.0);
            Canvas.SetTop(c.Children[0], (size - _radius * 2) / 2.0);

            _arcPath = new System.Windows.Shapes.Path
            {
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            c.Children.Add(_arcPath);
            Children.Add(c);

            StackPanel center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            _subText = new TextBlock { Text = subLabel, FontSize = 10, Foreground = UiFactory.TextMuted, HorizontalAlignment = HorizontalAlignment.Center };
            _bigText = new TextBlock { Text = "--", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = UiFactory.TextPrimary, HorizontalAlignment = HorizontalAlignment.Center };
            center.Children.Add(_subText);
            center.Children.Add(_bigText);
            Children.Add(center);
        }

        public double RingRatio
        {
            get { return (double)GetValue(RingRatioProperty); }
            set { SetValue(RingRatioProperty, value); }
        }

        private static void OnRingRatioChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            MinimalRingGauge g = d as MinimalRingGauge;
            if (g != null) g.RedrawArc((double)e.NewValue);
        }

        public void Update(double ratio, string bigLabel, Color color)
        {
            _bigText.Text = bigLabel;
            double r = Math.Max(0.02, Math.Min(0.995, ratio));
            if (Motion.CanAnimate(this))
            {
                DoubleAnimation anim = new DoubleAnimation(r, new Duration(TimeSpan.FromMilliseconds(320)));
                anim.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                Timeline.SetDesiredFrameRate(anim, 30);
                BeginAnimation(RingRatioProperty, anim);
            }
            else
            {
                BeginAnimation(RingRatioProperty, null);
                RingRatio = r;
            }

            SolidColorBrush sb = _arcPath.Stroke as SolidColorBrush;
            if (sb != null && !sb.IsFrozen && sb.Color != color)
            {
                if (Motion.CanAnimate(this))
                {
                    ColorAnimation ca = new ColorAnimation(color, new Duration(TimeSpan.FromMilliseconds(260))) { FillBehavior = FillBehavior.Stop };
                    Timeline.SetDesiredFrameRate(ca, 30);
                    sb.Color = color;
                    sb.BeginAnimation(SolidColorBrush.ColorProperty, ca);
                }
                else sb.Color = color;
            }
        }

        private void RedrawArc(double ratio)
        {
            double cx = _size / 2.0;
            double cy = _size / 2.0;
            double sweep = 359.0 * Math.Max(0.01, Math.Min(0.995, ratio));
            double startRad = -Math.PI / 2.0;
            double endRad = startRad + sweep * Math.PI / 180.0;

            Point p0 = new Point(cx + _radius * Math.Cos(startRad), cy + _radius * Math.Sin(startRad));
            Point p1 = new Point(cx + _radius * Math.Cos(endRad), cy + _radius * Math.Sin(endRad));
            PathFigure fig = new PathFigure { StartPoint = p0, IsClosed = false };
            fig.Segments.Add(new ArcSegment
            {
                Point = p1,
                Size = new Size(_radius, _radius),
                IsLargeArc = sweep > 180.0,
                SweepDirection = SweepDirection.Clockwise
            });
            PathGeometry geo = new PathGeometry();
            geo.Figures.Add(fig);
            _arcPath.Data = geo;
        }
    }

    /// <summary>
    /// 1:1 OmenXHub 总览右下角同款四维性能倾向雷达图 (CPU / GPU / 续航 / 安静)。
    /// </summary>
    public class PresetRadarChart : Canvas
    {
        private readonly Polygon _shape;
        private readonly Ellipse[] _dots = new Ellipse[4];
        private const double Cx = 66;
        private const double Cy = 52;
        private const double MaxR = 36;

        public PresetRadarChart()
        {
            Width = 132;
            Height = 104;

            Brush grid = UiFactory.FreezeAlphaBrush(40, 255, 255, 255);
            // 同心菱形网格
            double[] rings = new double[] { 1.0, 0.5 };
            for (int r = 0; r < rings.Length; r++)
            {
                double rad = MaxR * rings[r];
                Polygon diamond = new Polygon
                {
                    Stroke = grid,
                    StrokeThickness = 1,
                    Points = new PointCollection
                    {
                        new Point(Cx, Cy - rad),
                        new Point(Cx + rad, Cy),
                        new Point(Cx, Cy + rad),
                        new Point(Cx - rad, Cy)
                    }
                };
                Children.Add(diamond);
            }
            // 十字轴
            Children.Add(new Line { X1 = Cx, Y1 = Cy - MaxR, X2 = Cx, Y2 = Cy + MaxR, Stroke = grid, StrokeThickness = 1 });
            Children.Add(new Line { X1 = Cx - MaxR, Y1 = Cy, X2 = Cx + MaxR, Y2 = Cy, Stroke = grid, StrokeThickness = 1 });

            _shape = new Polygon
            {
                Fill = UiFactory.FreezeAlphaBrush(105, 190, 190, 190),
                Stroke = UiFactory.FreezeBrush(0xE0, 0xE0, 0xE0),
                StrokeThickness = 1.4
            };
            Children.Add(_shape);

            for (int i = 0; i < 4; i++)
            {
                _dots[i] = new Ellipse { Width = 5, Height = 5, Fill = Brushes.White };
                Children.Add(_dots[i]);
            }

            AddAxisLabel("CPU", Cx - 11, 2);
            AddAxisLabel("GPU", Cx + MaxR + 4, Cy - 7);
            AddAxisLabel("续航", Cx - 12, Cy + MaxR + 2);
            AddAxisLabel("安静", 2, Cy - 7);
        }

        private void AddAxisLabel(string text, double left, double top)
        {
            TextBlock tb = new TextBlock { Text = text, FontSize = 10, Foreground = UiFactory.TextMuted };
            SetLeft(tb, left);
            SetTop(tb, top);
            Children.Add(tb);
        }

        public void UpdateScores(double cpu, double gpu, double battery, double quiet)
        {
            double[] vals = new double[]
            {
                Math.Max(0.12, Math.Min(1.0, cpu)),
                Math.Max(0.12, Math.Min(1.0, gpu)),
                Math.Max(0.12, Math.Min(1.0, battery)),
                Math.Max(0.12, Math.Min(1.0, quiet))
            };
            Point[] pts = new Point[]
            {
                new Point(Cx, Cy - MaxR * vals[0]),
                new Point(Cx + MaxR * vals[1], Cy),
                new Point(Cx, Cy + MaxR * vals[2]),
                new Point(Cx - MaxR * vals[3], Cy)
            };
            _shape.Points = new PointCollection(pts);
            for (int i = 0; i < 4; i++)
            {
                SetLeft(_dots[i], pts[i].X - 2.5);
                SetTop(_dots[i], pts[i].Y - 2.5);
            }
        }
    }

    /// <summary>
    /// 1:1 OmenXHub 灯光页同款真实键帽键盘视觉预览（按 4 区着背光色，点击任意区域选中）。
    /// </summary>
    public class RealisticKeyboardMockup : Border
    {
        private readonly Border[] _zoneFrames = new Border[4];
        private int _selectedZone = 0;

        public event Action<int> ZoneSelected;
        public int SelectedZone { get { return _selectedZone; } }

        public RealisticKeyboardMockup()
        {
            Background = UiFactory.BgInnerWell;
            BorderBrush = UiFactory.BorderSubtle;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(14, 14, 14, 14);

            Grid zonesGrid = new Grid();
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            zonesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });

            string[][][] keyRows = new string[][][]
            {
                new string[][] {
                    new string[] { "Esc", "F1", "F2", "F3" },
                    new string[] { "`", "1", "2", "3", "4" },
                    new string[] { "Tab", "Q", "W", "E", "R" },
                    new string[] { "Caps", "A", "S", "D", "F" },
                    new string[] { "Shift", "Z", "X", "C" },
                    new string[] { "Ctrl", "Win", "Alt" }
                },
                new string[][] {
                    new string[] { "F4", "F5", "F6", "F7", "F8" },
                    new string[] { "5", "6", "7", "8", "9" },
                    new string[] { "T", "Y", "U", "I", "O" },
                    new string[] { "G", "H", "J", "K", "L" },
                    new string[] { "V", "B", "N", "M", "," },
                    new string[] { "Space" }
                },
                new string[][] {
                    new string[] { "F9", "F10", "F11", "F12", "Del" },
                    new string[] { "0", "-", "=", "⌫" },
                    new string[] { "P", "[", "]", "\\" },
                    new string[] { ";", "'", "Enter ↵" },
                    new string[] { ".", "/", "Shift" },
                    new string[] { "Alt", "Fn", "←", "↑↓", "→" }
                },
                new string[][] {
                    new string[] { "OMEN", "Calc", "Home", "End" },
                    new string[] { "Num", "/", "*", "-" },
                    new string[] { "7", "8", "9", "+" },
                    new string[] { "4", "5", "6", "+" },
                    new string[] { "1", "2", "3", "↵" },
                    new string[] { "0", ".", "↵" }
                }
            };

            string[] zoneNames = new string[] { "区 1 · WASD", "区 2 · 主键区", "区 3 · 回车/方向", "区 4 · 小键盘" };

            for (int z = 0; z < 4; z++)
            {
                int captured = z;
                StackPanel col = new StackPanel();
                col.Children.Add(new TextBlock
                {
                    Text = zoneNames[z],
                    FontSize = 10.5,
                    Foreground = UiFactory.FreezeBrush(0xD8, 0xD8, 0xD8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                for (int r = 0; r < keyRows[z].Length; r++)
                {
                    Grid rowGrid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                    string[] keys = keyRows[z][r];
                    for (int k = 0; k < keys.Length; k++)
                    {
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        Border cap = new Border
                        {
                            Background = UiFactory.FreezeAlphaBrush(197, 17, 18, 22),
                            BorderBrush = UiFactory.FreezeAlphaBrush(42, 255, 255, 255),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(4),
                            Height = 25,
                            Margin = new Thickness(1.5, 0, 1.5, 0),
                            Child = new TextBlock
                            {
                                Text = keys[k],
                                FontSize = 9.5,
                                Foreground = UiFactory.FreezeBrush(0xF0, 0xF0, 0xF0),
                                HorizontalAlignment = HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        };
                        Grid.SetColumn(cap, k);
                        rowGrid.Children.Add(cap);
                    }
                    col.Children.Add(rowGrid);
                }

                Border frame = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(5, 6, 5, 6),
                    Margin = new Thickness(z == 0 ? 0 : 4, 0, 0, 0),
                    BorderThickness = new Thickness(1.5),
                    Cursor = Cursors.Hand,
                    Child = col
                };
                frame.MouseLeftButtonDown += delegate { SelectZone(captured); };
                Grid.SetColumn(frame, z);
                zonesGrid.Children.Add(frame);
                _zoneFrames[z] = frame;
            }

            Child = zonesGrid;
            UpdateSelectionBorder();
        }

        public void SelectZone(int z)
        {
            _selectedZone = Math.Max(0, Math.Min(3, z));
            UpdateSelectionBorder();
            Action<int> cb = ZoneSelected;
            if (cb != null) cb(_selectedZone);
        }

        public void UpdatePreview(string[] zoneHexColors, int brightnessPct, bool enabled)
        {
            byte[,] rgb = LightingController.ParseFourZones(zoneHexColors);
            double alpha = enabled ? (0.14 + 0.42 * (Math.Max(0, Math.Min(100, brightnessPct)) / 100.0)) : 0.04;
            byte a = (byte)Math.Round(alpha * 255.0);
            for (int i = 0; i < 4; i++)
            {
                Color next=Color.FromArgb(a,rgb[i,0],rgb[i,1],rgb[i,2]);
                var brush=_zoneFrames[i].Background as SolidColorBrush;
                if (!Motion.Enabled || !IsVisible || brush==null || brush.IsFrozen)
                    _zoneFrames[i].Background=new SolidColorBrush(next);
                else
                {
                    Color from=brush.Color;
                    brush.Color=next;
                    brush.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(from,next,TimeSpan.FromMilliseconds(155)) { FillBehavior=FillBehavior.Stop });
                }
            }
            UpdateSelectionBorder();
        }

        private void UpdateSelectionBorder()
        {
            for (int i = 0; i < 4; i++)
            {
                _zoneFrames[i].BorderBrush = (i == _selectedZone)
                    ? Brushes.White
                    : UiFactory.FreezeAlphaBrush(22, 255, 255, 255);
            }
        }
    }

    /// <summary>
    /// 1:1 复刻 OmenXHub 总览页的磁盘空间彩色柱状图（C: D: E: 按占用率绿/黄/红着色）。
    /// </summary>
    public class DiskStorageChart : StackPanel
    {
        public DiskStorageChart()
        {
            Orientation = Orientation.Horizontal;
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Bottom;
            Height = 112;
        }

        public void UpdateDrives(System.Collections.Generic.List<DiskDriveInfo> drives)
        {
            Children.Clear();
            if (drives == null || drives.Count == 0)
            {
                Children.Add(new TextBlock
                {
                    Text = "读取磁盘中...",
                    FontSize = 12,
                    Foreground = UiFactory.TextMuted,
                    VerticalAlignment = VerticalAlignment.Center
                });
                return;
            }

            int count = Math.Min(5, drives.Count);
            double barW = count <= 3 ? 34 : 26;
            for (int i = 0; i < count; i++)
            {
                DiskDriveInfo d = drives[i];
                double ratio = Math.Max(0.10, Math.Min(1.0, d.UsagePct / 100.0));
                double barH = Math.Round(ratio * 74.0);

                Color c = Color.FromRgb(0x36, 0xD3, 0x7A);
                if (d.UsagePct >= 85) c = Color.FromRgb(0xEF, 0x44, 0x44);
                else if (d.UsagePct >= 70) c = Color.FromRgb(0xF5, 0x9E, 0x0B);
                SolidColorBrush br = new SolidColorBrush(c);
                br.Freeze();

                StackPanel col = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(8, 0, 8, 0)
                };
                col.Children.Add(new TextBlock
                {
                    Text = string.Format("{0:F0}/{1:F0}G", d.UsedGb, d.TotalGb),
                    FontSize = 10,
                    Foreground = UiFactory.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 4)
                });
                col.Children.Add(new Border
                {
                    Width = barW,
                    Height = barH,
                    Background = br,
                    CornerRadius = new CornerRadius(4, 4, 2, 2),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                col.Children.Add(new TextBlock
                {
                    Text = d.Name,
                    FontSize = 11,
                    Foreground = UiFactory.TextMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 5, 0, 0)
                });
                Children.Add(col);
            }
        }
    }
}
