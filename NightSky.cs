using System.Windows;
using System.Windows.Media;

namespace CodexAccounts;

// Draw in device independent units, keeping the moon circular at any window size.
internal sealed class NightSky : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,h=ActualHeight;
        if(w<1 || h<1)return;
        var bounds=new RectangleGeometry(new Rect(0,0,w,h),20,20);
        dc.PushClip(bounds);
        dc.DrawGeometry(VaultArt.Blend(.12,"10191E","102128","163642"),null,bounds);
        double radius=Math.Min(h*.24,Math.Clamp(w*.053,31,64));
        var moon=new Point(w-Math.Min(w*.14,212),h*.36);
        dc.DrawEllipse(new RadialGradientBrush(VaultArt.Ink("523EDFCC"),VaultArt.Ink("003EDFCC")),null,moon,radius*3.2,radius*3.2);
        var random=new Random(71);
        var star=VaultArt.Paint("BED7F3ED");
        for(int i=0;i<80;i++)
        {
            double x=w-random.NextDouble()*Math.Min(w*.5,620),y=random.NextDouble()*h*.86;
            double size=.35+random.NextDouble()*.82;
            dc.DrawEllipse(star,null,new Point(x,y),size,size);
        }
        var orbit=new Pen(VaultArt.Paint("2560ECCF"),1);
        for(int n=1;n<4;n++)dc.DrawEllipse(null,orbit,moon,radius*(1+n*.34),radius*(1+n*.34));
        var disk=new EllipseGeometry(moon,radius,radius);
        var shade=new EllipseGeometry(new Point(moon.X+radius*.42,moon.Y-radius*.3),radius*.92,radius*.92);
        dc.DrawGeometry(VaultArt.Blend(1.05,"F7FFEB","88F4DA","59AFB2"),null,new CombinedGeometry(GeometryCombineMode.Exclude,disk,shade));
        dc.PushTransform(new ScaleTransform(w/1000,h/260));
        dc.DrawGeometry(VaultArt.Blend(0,"102128","24565B"),null,Geometry.Parse("M300,260 Q570,220 720,190 T1000,118 L1000,260 Z"));
        dc.DrawGeometry(VaultArt.Blend(0,"102128","0F3039"),null,Geometry.Parse("M350,260 Q600,166 760,211 T1000,159 L1000,260 Z"));
        dc.DrawGeometry(VaultArt.Blend(0,"10191E","0B1E26"),null,Geometry.Parse("M180,260 Q480,245 640,243 T1000,211 L1000,260 Z"));
        dc.Pop();
        dc.DrawGeometry(VaultArt.Blend(0,"10191E","FB101B20","D9101D24","13101D24","00101D24"),null,bounds);
        dc.Pop();
        dc.DrawGeometry(null,new Pen(VaultArt.Paint("474ED2BD"),1),bounds);
    }
}
