using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Omen8F06Hub.UI.Theme;

namespace Omen8F06Hub.UI.Controls
{
    /// <summary>
    /// 实时 60 秒双曲线波形图（含渐变填充区域与最新采样脉冲点）。
    /// </summary>
    public class SparklineChart : Grid
    {
        private readonly Canvas _canvas;
        private readonly Line _gridLine1;
        private readonly Line _gridLine2;
        private readonly Polyline _lineA;
        private readonly Polygon _fillA;
        private readonly Polyline _lineB;
        private readonly Ellipse _dotA;
        private readonly Ellipse _dotB;
        private readonly TextBlock _legendText;

        private double[] _seriesA = new double[0];
        private double[] _seriesB = new double[0];
        private double _minVal;
        private double _maxVal;

        public SparklineChart(string legendA, Color colorA, string legendB, Color colorB, double minVal, double maxVal)
        {
            _minVal = minVal;
            _maxVal = maxVal;
            Height = 132;

            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _legendText = new TextBlock
            {
                Text = string.Format("● {0}    ● {1}", legendA, legendB),
                FontSize = 11.5,
                Foreground = UiFactory.TextSecondary,
                Margin = new Thickness(0, 0, 0, 6)
            };
            SetRow(_legendText, 0);
            Children.Add(_legendText);

            Border frame = new Border
            {
                Background = UiFactory.BgInnerWell,
                BorderBrush = UiFactory.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true
            };
            _canvas = new Canvas();

            LinearGradientBrush areaGrad = new LinearGradientBrush(
                Color.FromArgb(75, colorA.R, colorA.G, colorA.B),
                Color.FromArgb(4, colorA.R, colorA.G, colorA.B),
                90);
            areaGrad.Freeze();

            _fillA = new Polygon { Fill = areaGrad };
            _lineA = new Polyline
            {
                Stroke = new SolidColorBrush(colorA),
                StrokeThickness = 2.0,
                StrokeLineJoin = PenLineJoin.Round
            };
            _lineB = new Polyline
            {
                Stroke = new SolidColorBrush(colorB),
                StrokeThickness = 2.0,
                StrokeDashArray = new DoubleCollection { 4, 2 },
                StrokeLineJoin = PenLineJoin.Round
            };

            _dotA = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(colorA), Visibility = Visibility.Collapsed };
            _dotB = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(colorB), Visibility = Visibility.Collapsed };

            _gridLine1 = new Line { Stroke = UiFactory.FreezeAlphaBrush(14, 255, 255, 255), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 3 } };
            _gridLine2 = new Line { Stroke = UiFactory.FreezeAlphaBrush(14, 255, 255, 255), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 3 } };
            _canvas.Children.Add(_gridLine1);
            _canvas.Children.Add(_gridLine2);
            _canvas.Children.Add(_fillA);
            _canvas.Children.Add(_lineB);
            _canvas.Children.Add(_lineA);
            _canvas.Children.Add(_dotB);
            _canvas.Children.Add(_dotA);

            frame.Child = _canvas;
            SetRow(frame, 1);
            Children.Add(frame);

            SizeChanged += delegate { Redraw(); };
        }

        public void UpdateSeries(double[] seriesA, double[] seriesB, string legendSummary)
        {
            _seriesA = seriesA ?? new double[0];
            _seriesB = seriesB ?? new double[0];
            if (!string.IsNullOrEmpty(legendSummary)) _legendText.Text = legendSummary;
            Redraw();
        }

        private void Redraw()
        {
            double w = _canvas.ActualWidth;
            double h = _canvas.ActualHeight;
            if (w < 20 || h < 20) return;

            _gridLine1.X1 = 0; _gridLine1.X2 = w; _gridLine1.Y1 = h * 0.33; _gridLine1.Y2 = h * 0.33;
            _gridLine2.X1 = 0; _gridLine2.X2 = w; _gridLine2.Y1 = h * 0.67; _gridLine2.Y2 = h * 0.67;

            PointCollection ptsA = BuildPoints(_seriesA, w, h);
            _lineA.Points = ptsA;

            PointCollection fillPts = new PointCollection();
            if (ptsA.Count >= 2)
            {
                fillPts.Add(new Point(ptsA[0].X, h));
                for (int i = 0; i < ptsA.Count; i++) fillPts.Add(ptsA[i]);
                fillPts.Add(new Point(ptsA[ptsA.Count - 1].X, h));
            }
            _fillA.Points = fillPts;

            PointCollection ptsB = BuildPoints(_seriesB, w, h);
            _lineB.Points = ptsB;

            PlaceDot(_dotA, ptsA);
            PlaceDot(_dotB, ptsB);
        }

        private PointCollection BuildPoints(double[] data, double w, double h)
        {
            PointCollection pts = new PointCollection();
            if (data == null || data.Length == 0) return pts;
            int maxSamples = Math.Max(2, data.Length);
            double span = Math.Max(1.0, _maxVal - _minVal);
            double padY = 8.0;
            double usableH = Math.Max(10.0, h - padY * 2);

            for (int i = 0; i < data.Length; i++)
            {
                double x = (data.Length == 1) ? w - 6 : (w - 10) * ((double)i / (double)(maxSamples - 1)) + 5;
                double norm = (data[i] - _minVal) / span;
                norm = Math.Max(0.0, Math.Min(1.0, norm));
                double y = h - padY - norm * usableH;
                pts.Add(new Point(x, y));
            }
            return pts;
        }

        private static void PlaceDot(Ellipse dot, PointCollection pts)
        {
            if (pts.Count == 0)
            {
                dot.Visibility = Visibility.Collapsed;
                return;
            }
            Point last = pts[pts.Count - 1];
            Canvas.SetLeft(dot, last.X - dot.Width / 2.0);
            Canvas.SetTop(dot, last.Y - dot.Height / 2.0);
            dot.Visibility = Visibility.Visible;
        }
    }
}
