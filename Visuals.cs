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
    internal System.Windows.Controls.TextBlock? DisplayLabel;
    private double? target;
    private static readonly DependencyProperty DisplayProperty=DependencyProperty.Register("Display",typeof(double),typeof(Meter),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender,(d,e)=>{
            if(d is Meter {DisplayLabel:{} label,target:not null})label.Text=$"{(double)e.NewValue:0}%";
        }));
    public Brush Accent { get; set; } = Brushes.Aquamarine;
    internal void Update(double? value)
    {
        if(target==value) return;
        target=value;
        var start=(double)GetValue(DisplayProperty);
        BeginAnimation(DisplayProperty,null);
        SetValue(DisplayProperty,value??0d);
        if(Animate && value!=null)
            BeginAnimation(DisplayProperty,new System.Windows.Media.Animation.DoubleAnimation(start,value.Value,TimeSpan.FromMilliseconds(295)){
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
        double r=size*.445, stroke=size*.044;
        var core=new RadialGradientBrush(VaultArt.Ink("20282C"),VaultArt.Ink("0D1014")){GradientOrigin=new(.35,.15)};
        dc.DrawEllipse(core,new Pen(VaultArt.Paint("333C41"),stroke),c,r,r);
        Point At(double part,double radius)=>new(c.X+radius*Math.Sin(part*2*Math.PI),c.Y-radius*Math.Cos(part*2*Math.PI));
        for(int i=0;i<60;i++)
            dc.DrawLine(new Pen(VaultArt.Paint(i%5==0?"87B7C7C9":"39495559"),Math.Max(.65,size*.005)),
                At(i/60d,r-stroke*.88),At(i/60d,r-stroke*(i%5==0?1.52:1.24)));
        if(remaining is not >0)return;
        var t=Math.Min(.99999,remaining/100);
        var tip=At(t,r);
        var color=(ink as SolidColorBrush)?.Color??Colors.Aquamarine;
        var grad=new LinearGradientBrush(Color.Multiply(color,.65f),color,38);
        grad.GradientStops.Add(new GradientStop(color,.54));
        var pen=new Pen(grad,stroke){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        var arc=new StreamGeometry();
        using(var path=arc.Open()){
            path.BeginFigure(At(0,r),false,false);
            path.ArcTo(tip,new(r,r),0,t>.5,SweepDirection.Clockwise,true,false);
        }
        dc.DrawGeometry(null,pen,arc);
        var light=new RadialGradientBrush(color,Color.FromArgb(0,color.R,color.G,color.B));
        dc.DrawEllipse(light,null,tip,stroke*1.65,stroke*1.65);
        dc.DrawEllipse(Brushes.White,null,tip,stroke*.25,stroke*.25);
    }
}
