using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AXION.UI.Theme;

namespace AXION.UI.Controls
{
    // All clocks have a finite lifetime. No rendering loop runs when the hub is idle.
    internal static class Motion
    {
        public static bool Enabled { get { return SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast; } }

        // 仅当宿主窗口处于可见且前台激活态时才播放高频数据微动效，避免后台被遮挡时在 240Hz 屏上持续空烧 WPF RenderThread CPU
        public static bool CanAnimate(DependencyObject element)
        {
            if (!Enabled || element == null) return false;
            Window win = Window.GetWindow(element);
            return win != null && win.IsVisible && win.WindowState != WindowState.Minimized && win.IsActive;
        }

        public static DoubleAnimation Tween(double a, double b, int ms, int delay = 0)
        {
            DoubleAnimation anim = new DoubleAnimation(a, b, TimeSpan.FromMilliseconds(Enabled ? ms : 0))
            {
                BeginTime = TimeSpan.FromMilliseconds(Enabled ? delay : 0),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(anim, 30);
            return anim;
        }

        public static void Reveal(UIElement item, int delay = 0, double rise = 12)
        {
            if (!Enabled) return;
            TranslateTransform move = new TranslateTransform();
            item.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, Tween(rise, 0, 360, delay));
            // A keyframe at the delay keeps the item invisible before its turn.
            DoubleAnimationUsingKeyFrames fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + 210))));
            item.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        public static void Press(Button b)
        {
            ScaleTransform scale = new ScaleTransform();
            b.RenderTransformOrigin = new Point(.5, .5);
            b.RenderTransform = scale;
            Action<double,int> resize = delegate(double target, int ms)
            {
                double start = scale.ScaleX;
                scale.ScaleX = scale.ScaleY = target;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, Tween(start, target, ms));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(start, target, ms));
            };
            b.PreviewMouseLeftButtonDown += delegate { if (Enabled) resize(.955, 95); };
            b.LostMouseCapture += delegate { resize(1, 240); };
            b.PreviewMouseLeftButtonUp += delegate { resize(1, 240); };
            b.MouseLeave += delegate { resize(1, 180); };
        }

        public static void Sweep(Grid surface)
        {
            if (!Enabled || surface.ActualWidth <= 0) return;
            LinearGradientBrush light = new LinearGradientBrush();
            light.StartPoint = new Point(0, .5);
            light.EndPoint = new Point(1, .5);
            light.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,110,80),0));
            light.GradientStops.Add(new GradientStop(Color.FromArgb(32,255,100,72),.44));
            light.GradientStops.Add(new GradientStop(Color.FromArgb(68,255,222,197),.50));
            light.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,90,50),1));
            TranslateTransform travel = new TranslateTransform();
            TransformGroup group = new TransformGroup();
            group.Children.Add(new SkewTransform(-36,0));
            group.Children.Add(travel);
            Border band = new Border { Width = 260, Background = light, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = group };
            surface.Children.Add(band);
            DoubleAnimation sweep = Tween(-300, surface.ActualWidth + surface.ActualHeight, 1050);
            sweep.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
            sweep.Completed += delegate { surface.Children.Remove(band); };
            travel.BeginAnimation(TranslateTransform.XProperty, sweep);
        }
    }

    internal static class Graphite
    {
        public static readonly SolidColorBrush Red = UiFactory.FreezeBrush(255,83,72);
        public static readonly SolidColorBrush Ice = UiFactory.FreezeBrush(82,176,255);
        public static readonly SolidColorBrush Line = UiFactory.FreezeBrush(53,56,62);
        public static readonly FontFamily Numbers = new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI");
        public static TextBlock Label(string text, double size, Brush fg = null, bool bold = false)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = fg ?? UiFactory.TextPrimary,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis };
        }
        public static StackPanel Row()
        {
            return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        }
        public static Grid Columns(params double[] widths)
        {
            Grid g = new Grid();
            foreach (double n in widths)
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = n < 0 ? GridLength.Auto : n == 0 ?
                    new GridLength(1, GridUnitType.Star) : new GridLength(n) });
            return g;
        }
        public static void Put(Grid grid, UIElement e, int column = 0, int row = 0)
        {
            Grid.SetColumn(e,column); Grid.SetRow(e,row); grid.Children.Add(e);
        }
        public static Button Button(string text, string style, Action click)
        {
            Button b = new Button { Content = text, Style = UiFactory.GetStyle(style), Cursor = Cursors.Hand };
            Motion.Press(b);
            b.Click += delegate { click(); };
            return b;
        }
        // Individual vector icons remain sharp even on mixed-DPI monitors.
        static readonly Dictionary<string,string> Shapes = new Dictionary<string,string> {
            {"leaf","M20,3 C20,15 19,20 11,20 A7,7 0 0 1 5,9 Q7,7 13,6 Q18,5 20,3 Z M3,22 L14,11"},
            {"balance","M12,3 V21 M5,6 H19 M5,6 L1.5,14 Q5,18 8.5,14 Z M19,6 L15.5,14 Q19,18 22.5,14 Z M7,21 H17"},
            {"bolt","M14,2 L4,14 H11 L10,22 L20,9.5 H13 Z"},
            {"crown","M3,7 L8,11 L12,4 L16,11 L21,7 L19,17 H5 Z M6,20 H18"},
            {"dash","M5,3 H9 Q10,3 10,4 V10 Q10,11 9,11 H4 Q3,11 3,10 V5 Q3,3 5,3 Z M15,3 H19 Q21,3 21,5 V7 Q21,8 20,8 H15 Q14,8 14,7 V4 Q14,3 15,3 Z M4,15 H9 Q10,15 10,16 V20 Q10,21 9,21 H5 Q3,21 3,19 V16 Q3,15 4,15 Z M15,12 H20 Q21,12 21,13 V19 Q21,21 19,21 H15 Q14,21 14,20 V13 Q14,12 15,12 Z"},
            {"fan","M10,10 C7,2 15,0 19,5 Q20,7 17,7.5 Q14,8 13,10 M14,11 C22,8 24,16 19,20 Q17,21 16.5,18 Q16,15 14,14 M13,14 C16,22 8,24 4,19 Q3,17 6,16.5 Q9,16 10,14 M10,13 C2,16 0,8 5,4 Q7,3 7.5,6 Q8,9 10,10 M14,12 A2,2 0 1 1 10,12 A2,2 0 1 1 14,12"},
            {"perf","M4,18 A10,10 0 1 1 20,18 H4 Z M11,15 L17,8 M5,12 H6 M12,5 V6 M18,12 H19"},
            {"lock","M5,10 H19 Q21,10 21,12 V19 Q21,21 19,21 H5 Q3,21 3,19 V12 Q3,10 5,10 Z M7,10 V7 A5,5 0 1 1 17,7 V10 M12,14 V17"},
            {"pulse","M2,12 H6 L9,4 L14,20 L17,12 H22"},
            {"tray","M4,9 V5 Q4,3 6,3 H18 Q20,3 20,5 V9 M4,12 L2,18 Q2,21 5,21 H19 Q22,21 22,18 L20,12 M3,16 H9 Q12,20 15,16 H21 M12,6 V13 M9,10 L12,13 15,10"},
            {"battery","M4,6 H17 Q19,6 19,8 V16 Q19,18 17,18 H4 Q2,18 2,16 V8 Q2,6 4,6 Z M22,10 V14 M6,10 V14 M9,10 V14 M12,10 V14"},
            {"gpu","M3,5 H20 Q22,5 22,7 V15 Q22,17 20,17 H3 Z M2,3 V20 M7,17 V20 H13 V17 M14,11 A3,3 0 1 1 8,11 A3,3 0 1 1 14,11 M17,10 H19 M17,13 H19"},
            {"auto","M20,8 A9,9 0 0 0 4,8 M20,3 V8 H15 M4,16 A9,9 0 0 0 20,16 M4,21 V16 H9 M12,9 L10,12 H14 L12,15"},
            {"light","M5,6 H19 Q22,6 22,9 V17 Q22,20 19,20 H5 Q2,20 2,17 V9 Q2,6 5,6 Z M6,10 H6.4 M10,10 H10.4 M14,10 H14.4 M18,10 H18.4 M7,13 H7.4 M12,13 H12.4 M17,13 H17.4 M8,16.5 H16 M12,1 V3 M5,2 L6,3 M19,2 L18,3"},
            {"tools","M3,8 Q3,6 5,6 H19 Q21,6 21,8 V18 Q21,20 19,20 H5 Q3,20 3,18 Z M8,6 V4 Q8,3 9,3 H15 Q16,3 16,4 V6 M3,11 Q12,15 21,11 M11,12 V15 H13 V12"},
            {"diag","M3,6 H6 M10,6 H21 M3,12 H14 M18,12 H21 M3,18 H8 M12,18 H21 M10,6 A2,2 0 1 1 6,6 A2,2 0 1 1 10,6 M18,12 A2,2 0 1 1 14,12 A2,2 0 1 1 18,12 M12,18 A2,2 0 1 1 8,18 A2,2 0 1 1 12,18"},
            {"laptop","M4,16 V6 Q4,4 6,4 H18 Q20,4 20,6 V16 M1.5,17 H22.5 L21,19 Q20,20 19,20 H5 Q4,20 3,19 Z M10,10 L12,8 14,10 12,12 Z"},
            {"cpu","M7,4 H17 Q20,4 20,7 V17 Q20,20 17,20 H7 Q4,20 4,17 V7 Q4,4 7,4 Z M9,8 H15 Q16,8 16,9 V15 Q16,16 15,16 H9 Q8,16 8,15 V9 Q8,8 9,8 Z M9,1 V4 M15,1 V4 M9,20 V23 M15,20 V23 M1,9 H4 M1,15 H4 M20,9 H23 M20,15 H23"},
            {"card","M2,4 V20 M2,6 H20 Q22,6 22,8 V15 Q22,17 20,17 H2 M6,17 V19 H13 V17 M12,11.5 A3,3 0 1 1 6,11.5 A3,3 0 1 1 12,11.5 M15.5,9 H18.5 M15.5,12 H18.5 M15.5,15 H17"},
            {"ram","M4,5 H20 Q22,5 22,7 V16 H2 V7 Q2,5 4,5 Z M6,9 V12 M10,9 V12 M14,9 V12 M18,9 V12 M5,16 V19 M9,16 V19 M15,16 V19 M19,16 V19"},
            {"disk","M3,14 L6,5 Q6,4 8,4 H16 Q18,4 18,5 L21,14 M5,13 H19 Q22,13 22,16 V17 Q22,20 19,20 H5 Q2,20 2,17 V16 Q2,13 5,13 Z M6,16.5 H6.5 M10,16.5 H10.5"},
            {"game","M7,6 Q4,6 3,10 L1.7,17 Q1.6,21 5,19 L8,16 H16 L19,19 Q22.4,21 22.3,17 L21,10 Q20,6 17,6 L14,7 H10 Z M7.5,9.5 V13.5 M5.5,11.5 H9.5 M15,12 h.25 M18,10 h.25"},
            {"quiet","M21,14.5 A9.5,9.5 0 1 1 9.5,3 A9,9 0 0 0 21,14.5 Z"},
            {"cool","M12,1 V23 M9,3 L12,6 15,3 M9,21 L12,18 15,21 M2.5,6.5 L21.5,17.5 M3,10 L7,9 6,5 M18,19 L17,15 21,14 M2.5,17.5 L21.5,6.5 M3,14 L7,15 6,19 M18,5 L17,9 21,10"},
            {"down","M4,8 L12,16 20,8"},
            {"plug","M8,2 V7 M16,2 V7 M5,7 H19 M6,7 V10 A6,6 0 0 0 18,10 V7 M12,16 V22"}
        };
        public static Viewbox Icon(string key, double size, Brush ink = null)
        {
            Canvas c = new Canvas { Width = 24, Height = 24 };
            c.Children.Add(new Path { Data = Geometry.Parse(Shapes[key]), Stroke = ink ?? UiFactory.TextPrimary,
                StrokeThickness = key=="cpu" || key=="card" ? 1.7 : 1.8, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            if (key=="dash" || key=="cpu" || key=="leaf" || key=="crown" || key=="bolt" || key=="light" || key=="fan" || key=="card")
                ((Path)c.Children[0]).Fill=UiFactory.FreezeAlphaBrush(24,180,186,194);
            return new Viewbox { Child = c, Height = size, Width = size, VerticalAlignment = VerticalAlignment.Center };
        }
    }

    internal class TemperatureTrace : FrameworkElement
    {
        readonly SolidColorBrush _ink;
        readonly LinearGradientBrush _wash;
        readonly Pen _pen, _tick;
        readonly Brush _halo;
        double[] _data = new double[0];
        DateTime _stamp;
        static readonly DependencyProperty ShiftProperty = DependencyProperty.Register("Shift",typeof(double),
            typeof(TemperatureTrace), new FrameworkPropertyMetadata(0.0,FrameworkPropertyMetadataOptions.AffectsRender));
        public TemperatureTrace(SolidColorBrush ink)
        {
            ClipToBounds = true; _ink = ink;
            Color c = ink.Color;
            _pen = new Pen(ink,1.8) { LineJoin = PenLineJoin.Round };
            _pen.Freeze();
            _tick = new Pen(UiFactory.FreezeAlphaBrush(43,255,255,255),.85) { DashStyle = new DashStyle(new double[]{4,4},0) };
            _tick.Freeze();
            _wash = new LinearGradientBrush(Color.FromArgb(88,c.R,c.G,c.B),Color.FromArgb(0,c.R,c.G,c.B),90);
            _wash.Freeze();
            _halo = UiFactory.FreezeAlphaBrush(62,c.R,c.G,c.B);
            ToolTip = "最近 60 秒的温度变化";
        }
        public void Sample(double[] data, DateTime time)
        {
            if (_stamp == time) return;
            _stamp = time;
            bool scroll = IsVisible && _data.Length > 0 && Motion.CanAnimate(this);
            _data = data;
            if (scroll) BeginAnimation(ShiftProperty,Motion.Tween(1,0,420));
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth - 10, h = ActualHeight-10;
            if (w < 16 || h < 12) return;
            double step = w / 59.0;
            for (int j=0; j<=6; j++)
                dc.DrawLine(_tick,new Point(2+w*j/6,4),new Point(2+w*j/6,h+6));
            double shift = (double)GetValue(ShiftProperty);
            int start = Math.Max(0,_data.Length-60);
            List<Point> run = new List<Point>(60);
            for (int i=start; i<=_data.Length; i++)
            {
                if (i == _data.Length || _data[i]<=0 || double.IsNaN(_data[i]))
                {
                    if (run.Count>0) DrawRun(dc,run,h+8,i==_data.Length);
                    run.Clear();
                    continue;
                }
                double y = 5+h*Math.Max(0,Math.Min(1,(105-_data[i])/80));
                double x = 2+w-step*(_data.Length-1-i);
                if(i==_data.Length-1 && i>start && run.Count>0)
                    y += (run[run.Count-1].Y-y)*shift;
                else x += step*shift;
                run.Add(new Point(x,y));
            }
        }
        void DrawRun(DrawingContext dc,List<Point> pts,double floor,bool latest)
        {
            Point end=pts[pts.Count-1];
            if(pts.Count>1)
            {
                StreamGeometry geo = new StreamGeometry();
                using (StreamGeometryContext ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(pts[0].X,floor),true,false);
                    ctx.LineTo(pts[0],false,false);
                    for(int i=1;i<pts.Count;i++)
                    {
                        Point a=pts[i-1], b=pts[i];
                        double mid=(a.X+b.X)*.5;
                        ctx.BezierTo(new Point(mid,a.Y),new Point(mid,b.Y),b,true,true);
                    }
                    ctx.LineTo(new Point(end.X,floor),false,false);
                }
                geo.Freeze(); dc.DrawGeometry(_wash,_pen,geo);
            }
            if(latest)
            {
                double pulse = 6.5 + 4 * Math.Sin(Math.PI * (double)GetValue(ShiftProperty));
                dc.DrawEllipse(_halo,null,end,pulse,pulse);
                dc.DrawEllipse(_ink,null,end,4,4);
                dc.DrawEllipse(Brushes.White,null,end,2.6,2.6);
            }
        }
    }
}
