using System.Windows;
using System.Windows.Media;

namespace CodexAccounts;

public sealed class Wave : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize), 14, 14));
        dc.PushTransform(new ScaleTransform(ActualWidth/1000, ActualHeight/225));
        for (int i = 0; i < 32; i++)
        {
            double t = i / 31d;
            var curve = new StreamGeometry();
            using (var ctx = curve.Open())
            {
                var mid = new Point(571+55*t,146-25*t);
                var peak = new Point(810+6*t,216-195*t);
                double dy = 1+68*t;
                ctx.BeginFigure(new Point(310+210*t, 232+30*t),false,false);
                ctx.BezierTo(new(474+80*t, 124+91*t), new(mid.X-81,mid.Y+dy),mid,true,false);
                ctx.BezierTo(new(mid.X+81,mid.Y-dy), new(peak.X-84,peak.Y-4),peak,true,false);
                ctx.BezierTo(new(peak.X+84,peak.Y+4), new(921,201-65*t), new(1010,254-131*t), true,false);
            }
            var gradient = new LinearGradientBrush{ StartPoint=new(0,0), EndPoint=new(1,0) };
            gradient.GradientStops.Add(new(Colors.Transparent,0));
            gradient.GradientStops.Add(new(Color.FromArgb((byte)(73+126*t),94,239,188),0.38));
            gradient.GradientStops.Add(new(Color.FromArgb((byte)(90+150*t),144,255,219),0.62));
            gradient.GradientStops.Add(new(Color.FromArgb((byte)(52+87*t),74,198,161),1));
            dc.DrawGeometry(null, new Pen(gradient, .82), curve);
        }
        dc.Pop();
        dc.Pop();
    }
}

public sealed class Meter : FrameworkElement
{
    internal bool Animate { get; set; }
    private double? target;
    private static readonly DependencyProperty DisplayProperty=DependencyProperty.Register("Display",typeof(double),typeof(Meter),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush Accent { get; set; } = Brushes.Aquamarine;
    internal void Update(double? value)
    {
        if(target==value) return;
        target=value;
        var start=(double)GetValue(DisplayProperty);
        BeginAnimation(DisplayProperty,null);
        SetValue(DisplayProperty,value??0d);
        if(Animate && value!=null)
            BeginAnimation(DisplayProperty,new System.Windows.Media.Animation.DoubleAnimation(start,value.Value,TimeSpan.FromMilliseconds(370)){
                EasingFunction=new System.Windows.Media.Animation.QuadraticEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut},
                FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
    }
    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(ActualWidth/2, ActualHeight/2);
        DrawRing(dc,c,Math.Min(ActualWidth,ActualHeight),Accent,(double)GetValue(DisplayProperty));
    }
    internal static void DrawRing(DrawingContext dc,Point c,double size,Brush ink,double remaining)
    {
        if(size<=0)return;
        var r=size*.45;
        var stroke=size*.053;
        dc.DrawEllipse(new RadialGradientBrush(Color.FromRgb(14,17,18),Color.FromRgb(28,32,33)),
            new Pen(VaultArt.Paint("394041"),stroke),c,r,r);
        if (remaining is not > 0) return;
        var pen = new Pen(ink,stroke) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
        if (remaining >= 100) { dc.DrawEllipse(null, pen,c,r,r); return; }
        var a = remaining*Math.PI/50;
        var arc = new StreamGeometry();
        using (var path = arc.Open())
        {
            path.BeginFigure(new(c.X, c.Y-r),false,false);
            path.ArcTo(new(c.X+r*Math.Sin(a), c.Y-r*Math.Cos(a)), new(r,r), 0, a>Math.PI, SweepDirection.Clockwise,true,false);
        }
        dc.DrawGeometry(null,pen,arc);
    }
}
