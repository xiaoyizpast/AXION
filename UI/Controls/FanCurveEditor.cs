using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Animation;
using AXION.Models;
using AXION.UI.Theme;

namespace AXION.UI.Controls
{
    /// <summary>
    /// 1:1 OmenXHub 风扇页同款极简白线拖拽曲线编辑器：
    ///   - 纯暗灰绘图区 (#232323) + 细虚线网格 + 白色折线 + 洁白圆点节点
    ///   - 实时垂直虚线标示当前温度 (同 Preview/Fan.png)
    ///   - 自动强制单调不降与 8F06 5400 RPM 硬上限
    /// </summary>
    public class FanCurveEditor : Border
    {
        private readonly Canvas _canvas;
        private List<FanCurvePoint> _points;
        private List<FanCurvePoint> _beforeDrag;
        private int _dragIndex = -1;
        private int _liveTempC = 55;
        private int _liveRpm = 2200;
        private readonly TextBlock _statusLabel;

        private const double PadLeft = 50;
        private const double PadRight = 22;
        private const double PadTop = 26;
        private const double PadBottom = 30;
        private const double MinTemp = 30.0;
        private const double MaxTemp = 100.0;
        private static int MaxSpeed100Int { get { return BoardProfileRegistry.Active != null ? BoardProfileRegistry.Active.FanMaxSafe100Rpm : HardwareConstants.FanMaxSafe100Rpm; } }
        private static double MaxSpeed100 { get { return MaxSpeed100Int; } }

        public SolidColorBrush Accent = Graphite.Red;
        public event Action<List<FanCurvePoint>> CurveEdited;

        public FanCurveEditor(string title, Color unusedAccent, List<FanCurvePoint> initialPoints)
        {
            _points = ClonePoints(initialPoints);

            Background = UiFactory.BgInnerWell;
            BorderBrush = UiFactory.BorderSubtle;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Height = 250;
            ClipToBounds = true;

            Grid root = new Grid();
            _canvas = new Canvas { Background = Brushes.Transparent };
            _statusLabel = new TextBlock
            {
                Text = "RPM",
                FontSize = 11,
                Foreground = UiFactory.TextMuted,
                Margin = new Thickness(12, 8, 12, 0),
                IsHitTestVisible = false
            };

            root.Children.Add(_canvas);
            root.Children.Add(_statusLabel);
            Child = root;

            _canvas.LostMouseCapture += delegate
            {
                if (_dragIndex < 0) return;
                _dragIndex=-1;
                if (_beforeDrag!=null) _points=_beforeDrag;
                _statusLabel.Text="RPM";
                Redraw();
            };
            _canvas.MouseLeftButtonDown += OnMouseDown;
            _canvas.MouseMove += OnMouseMove;
            _canvas.MouseLeftButtonUp += OnMouseUp;
            _canvas.SizeChanged += delegate { Redraw(); };
        }

        public void SetPoints(List<FanCurvePoint> pts)
        {
            _points = ClonePoints(pts);
            Redraw();
            if(IsVisible) Motion.Reveal(_canvas,0,6);
        }

        public void UpdateLivePoint(int tempC, int rpm)
        {
            if (_liveTempC==tempC && _liveRpm==rpm) return;
            _liveTempC = tempC;
            _liveRpm = rpm;
            if (_dragIndex < 0) _statusLabel.Text=string.Format("RPM     {0}    ·    {1} RPM",tempC>0?tempC+"°C":"—",rpm);
            Redraw();
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            Point pos = e.GetPosition(_canvas);
            int nearest = -1;
            double bestDist = 18.0;
            for (int i = 0; i < _points.Count; i++)
            {
                Point p = DataToCanvas(_points[i].TempC, _points[i].Speed100Rpm);
                double d = Math.Sqrt(Math.Pow(pos.X - p.X, 2) + Math.Pow(pos.Y - p.Y, 2));
                if (d < bestDist) { bestDist = d; nearest = i; }
            }
            if (nearest >= 0)
            {
                _beforeDrag=ClonePoints(_points);
                _dragIndex = nearest;
                _canvas.CaptureMouse();
            }
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragIndex < 0 || _dragIndex >= _points.Count) return;
            Point pos = e.GetPosition(_canvas);
            double w = Math.Max(10, _canvas.ActualWidth - PadLeft - PadRight);
            double h = Math.Max(10, _canvas.ActualHeight - PadTop - PadBottom);

            double normX = Math.Max(0, Math.Min(1, (pos.X - PadLeft) / w));
            double normY = Math.Max(0, Math.Min(1, 1.0 - (pos.Y - PadTop) / h));

            int newTemp = (int)Math.Round(MinTemp + normX * (MaxTemp - MinTemp));
            int rawSpeed = (int)Math.Round(normY * MaxSpeed100);
            int newSpeed = (rawSpeed < 8) ? 0 : ConfigStore.SanitizeFanSpeed(rawSpeed);

            int minT = (_dragIndex == 0) ? 35 : (_points[_dragIndex - 1].TempC + 2);
            int maxT = (_dragIndex == _points.Count - 1) ? 100 : (_points[_dragIndex + 1].TempC - 2);
            newTemp = Math.Max(minT, Math.Min(maxT, newTemp));

            int minS = (_dragIndex == 0) ? 0 : _points[_dragIndex - 1].Speed100Rpm;
            int maxS = (_dragIndex == _points.Count - 1) ? MaxSpeed100Int : _points[_dragIndex + 1].Speed100Rpm;
            newSpeed = ConfigStore.SanitizeFanSpeed(Math.Max(minS, Math.Min(maxS, newSpeed)));

            _points[_dragIndex].TempC = newTemp;
            _points[_dragIndex].Speed100Rpm = newSpeed;
            _statusLabel.Text = string.Format("RPM · 正在调节节点 #{0}: {1}°C → {2} RPM", _dragIndex + 1, newTemp, newSpeed * 100);
            Redraw();
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragIndex >= 0)
            {
                _dragIndex = -1;
                _canvas.ReleaseMouseCapture();
                _statusLabel.Text = "RPM";
                Redraw();
                Action<List<FanCurvePoint>> cb = CurveEdited;
                if (cb != null) cb(ClonePoints(_points));
            }
        }

        private Point DataToCanvas(double tempC, double speed100)
        {
            double w = Math.Max(10, _canvas.ActualWidth - PadLeft - PadRight);
            double h = Math.Max(10, _canvas.ActualHeight - PadTop - PadBottom);
            double nx = Math.Max(0, Math.Min(1, (tempC - MinTemp) / (MaxTemp - MinTemp)));
            double ny = Math.Max(0, Math.Min(1, speed100 / MaxSpeed100));
            return new Point(PadLeft + nx * w, PadTop + (1.0 - ny) * h);
        }

        private void Redraw()
        {
            _canvas.Children.Clear();
            double cw = _canvas.ActualWidth;
            double ch = _canvas.ActualHeight;
            if (cw < 80 || ch < 80) return;

            Brush gridBrush = UiFactory.FreezeAlphaBrush(26, 255, 255, 255);

            int maxTick = MaxSpeed100Int;
            int[] rpmTicks = (maxTick >= 60) ? new int[] { 0, 20, 40, 60 } : new int[] { 0, 18, 36, 54 };
            for (int i = 0; i < rpmTicks.Length; i++)
            {
                Point p = DataToCanvas(MinTemp, rpmTicks[i]);
                _canvas.Children.Add(new Line
                {
                    X1 = PadLeft, Y1 = p.Y, X2 = cw - PadRight, Y2 = p.Y,
                    Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 4 }
                });
                TextBlock lbl = new TextBlock { Text = (rpmTicks[i] * 100).ToString(), FontSize = 10.5, Foreground = UiFactory.TextMuted };
                Canvas.SetLeft(lbl, 10);
                Canvas.SetTop(lbl, p.Y - 7);
                _canvas.Children.Add(lbl);
            }

            int[] tempTicks = new int[] { 30, 40, 50, 60, 70, 80, 90, 100 };
            for (int i = 0; i < tempTicks.Length; i++)
            {
                Point p = DataToCanvas(tempTicks[i], 0);
                _canvas.Children.Add(new Line
                {
                    X1 = p.X, Y1 = PadTop, X2 = p.X, Y2 = ch - PadBottom,
                    Stroke = gridBrush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 4 }
                });
                TextBlock lbl = new TextBlock { Text = tempTicks[i] + "°", FontSize = 10.5, Foreground = UiFactory.TextMuted };
                Canvas.SetLeft(lbl, p.X - 9);
                Canvas.SetTop(lbl, ch - PadBottom + 7);
                _canvas.Children.Add(lbl);
            }

            // 垂直虚线表示当前实时温度（1:1 Preview/Fan.png 风格）
            if (_liveTempC >= MinTemp && _liveTempC <= MaxTemp)
            {
                Point curP = DataToCanvas(_liveTempC, 0);
                _canvas.Children.Add(new Line
                {
                    X1 = curP.X, Y1 = PadTop, X2 = curP.X, Y2 = ch - PadBottom,
                    Stroke = UiFactory.FreezeAlphaBrush(160, 255, 255, 255),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 3, 3 },
                    IsHitTestVisible = false
                });
            }

            if (_points != null && _points.Count >= 2)
            {
                PointCollection linePts = new PointCollection();
                for (int i = 0; i < _points.Count; i++)
                    linePts.Add(DataToCanvas(_points[i].TempC, _points[i].Speed100Rpm));

                var fill = new PointCollection(linePts);
                fill.Add(new Point(linePts[linePts.Count-1].X,ch-PadBottom));
                fill.Add(new Point(linePts[0].X,ch-PadBottom));
                Color col=Accent.Color;
                _canvas.Children.Add(new Polygon { Points=fill,IsHitTestVisible=false,
                    Fill=new LinearGradientBrush(Color.FromArgb(65,col.R,col.G,col.B),Color.FromArgb(0,col.R,col.G,col.B),90) });
                if(_liveTempC>=_points[0].TempC && _liveTempC<=_points[_points.Count-1].TempC)
                {
                    Point mark=DataToCanvas(_liveTempC,_liveRpm/100.0);
                    var glow=new Ellipse { Width=22,Height=22,IsHitTestVisible=false,Fill=Accent,Opacity=.2 };
                    Canvas.SetLeft(glow,mark.X-11);Canvas.SetTop(glow,mark.Y-11);
                    _canvas.Children.Add(glow);
                    if (IsVisible && Motion.CanAnimate(this) && _dragIndex<0)
                        glow.BeginAnimation(OpacityProperty,Motion.Tween(.62,.2,730));
                    var dot=new Ellipse { Width=8,Height=8,IsHitTestVisible=false,Fill=Brushes.White,Stroke=Accent,StrokeThickness=2 };
                    Canvas.SetLeft(dot,mark.X-4);Canvas.SetTop(dot,mark.Y-4);_canvas.Children.Add(dot);
                }
                _canvas.Children.Add(new Polyline
                {
                    Points = linePts,
                    Stroke = Accent,
                    StrokeThickness = 2.0,
                    StrokeLineJoin = PenLineJoin.Round
                });

                for (int i = 0; i < _points.Count; i++)
                {
                    Point p = DataToCanvas(_points[i].TempC, _points[i].Speed100Rpm);
                    double sz = (_dragIndex == i) ? 16 : 13;
                    Ellipse node = new Ellipse
                    {
                        Width = sz,
                        Height = sz,
                        Fill = (_dragIndex==i)? Accent : UiFactory.BgInnerWell,
                        Stroke = (_dragIndex == i) ? Brushes.White : Accent,
                        StrokeThickness = 2,
                        Cursor = Cursors.Hand
                    };
                    node.ToolTip=string.Format("{0} °C    ·    {1} RPM",_points[i].TempC,_points[i].Speed100Rpm*100);
                    var hover=new ScaleTransform();node.RenderTransform=hover;
                    node.RenderTransformOrigin=new Point(.5,.5);
                    node.MouseEnter+=delegate
                    {
                        if (!Motion.Enabled) return;
                        hover.ScaleX=hover.ScaleY=1.28;
                        hover.BeginAnimation(ScaleTransform.ScaleXProperty,Motion.Tween(1,1.28,150));
                        hover.BeginAnimation(ScaleTransform.ScaleYProperty,Motion.Tween(1,1.28,150));
                    };
                    node.MouseLeave+=delegate { hover.ScaleX=hover.ScaleY=1; };
                    Canvas.SetLeft(node, p.X - sz / 2.0);
                    Canvas.SetTop(node, p.Y - sz / 2.0);
                    _canvas.Children.Add(node);
                }
            }
        }

        private static List<FanCurvePoint> ClonePoints(List<FanCurvePoint> src)
        {
            List<FanCurvePoint> dst = new List<FanCurvePoint>();
            if (src == null) return dst;
            for (int i = 0; i < src.Count; i++)
                dst.Add(new FanCurvePoint(src[i].TempC, src[i].Speed100Rpm));
            return dst;
        }
    }
}
