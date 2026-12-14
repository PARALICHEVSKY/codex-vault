using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Runtime.CompilerServices;

namespace CodexAccounts;

// Orbit uses vector geometry at the target DPI and a pixel-fitted Windows icon.
public sealed class VaultArt : FrameworkElement
{
    internal static Color Ink(string hex) => (Color)ColorConverter.ConvertFromString("#"+hex);
    internal static Brush Paint(string hex)=>new SolidColorBrush(Ink(hex));
    internal static LinearGradientBrush Blend(double angle,params string[] stops)
    {
        var b=new LinearGradientBrush{StartPoint=new(.5-Math.Cos(angle)*.5,.5-Math.Sin(angle)*.5),
            EndPoint=new(.5+Math.Cos(angle)*.5,.5+Math.Sin(angle)*.5)};
        for(int i=0;i<stops.Length;i++) b.GradientStops.Add(new(Ink(stops[i]),(double)i/(stops.Length-1)));
        return b;
    }
    private static void Plate(DrawingContext dc,string path,Brush fill,string rim,double pen=1)
    {
        dc.DrawGeometry(fill,new Pen(Paint(rim),pen),Geometry.Parse(path));
    }
    public bool Mark {get;set;}

    internal static readonly DependencyProperty TurnProperty=DependencyProperty.Register("Turn",typeof(double),typeof(VaultArt),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    internal static readonly DependencyProperty ShineProperty=DependencyProperty.Register("Shine",typeof(double),typeof(VaultArt),new FrameworkPropertyMetadata(-1d,FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DrawingGroup Orbit=CreateOrbit();
    private static DrawingGroup CreateOrbit()
    {
        var mark=new DrawingGroup();
        using(var dc=mark.Open())
        {
            var metal=Blend(0,"E8EBEE","92959B","FEFEFF","B0B3B8","F3F5F8","82878E","E4E6EB");
            metal.EndPoint=new Point(1,.74);metal.StartPoint=new Point(0,0);
            dc.DrawGeometry(metal,null,Geometry.Parse("M92.3815,27.467 A48,48 0 1 0 8.4308,74 L21.4212,66.5 A33,33 0 1 1 79.1373,34.507 Z"));
            dc.DrawGeometry(Blend(0,"5BFFC2","00FFBB","04DFDC"),null,Geometry.Parse("M10.65,77.48 A48,48 0 0 0 92.3815,72.533 L79.1373,65.493 A33,33 0 0 1 22.95,68.9 Z"));
            dc.DrawGeometry(Paint("FAFBFC"),null,Geometry.Parse("M33,34 L55,47 V53 L33,66 V57 L45,50 L33,43 Z"));
            dc.DrawRectangle(Paint("32FFC2"),null,new Rect(57,56,19,7));
        }
        mark.Freeze();
        return mark;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if(RenderSize.Width<=0 || RenderSize.Height<=0)return;
        if(Mark)
        {
            dc.PushTransform(new ScaleTransform(ActualWidth/100,ActualHeight/100));
            dc.PushTransform(new RotateTransform((double)GetValue(TurnProperty),50,50));
            dc.DrawDrawing(Orbit.Children[0]);dc.DrawDrawing(Orbit.Children[1]);
            var shine=(double)GetValue(ShineProperty);
            if(shine>=0){
                dc.PushClip(((GeometryDrawing)Orbit.Children[0]).Geometry);
                dc.DrawRectangle(Blend(0,"00FFFFFF","F0FFFFFF","00FFFFFF"),null,new Rect(shine*145-45,0,45,100));dc.Pop();
            }
            dc.Pop();
            dc.DrawDrawing(Orbit.Children[2]);dc.DrawDrawing(Orbit.Children[3]);
            dc.Pop();return;
        }
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize),18,18));
        double w=ActualWidth,h=ActualHeight;
        dc.PushTransform(new ScaleTransform(w/900,h/186));
        var halo=new RadialGradientBrush(Ink("5046DCCA"),Ink("001A79B1"));
        dc.DrawEllipse(halo,null,new Point(738,91),334,204);
        var rnd=new Random(412);
        var faint=Paint("0AB0FCF6");var bright=Paint("19B0FCF6");
        for(int j=0;j<20;j+=2)
        for(int i=0;i<50;i+=2)
        {
            double x=400+11*i,y=6+j*10;
            dc.DrawEllipse(i<8?faint:bright,null,new Point(x,y),.7,.7);
        }
        // Striations bend toward the cut edge of the glass.
        for(int i=0;i<=54;i++)
        {
            double t=i/54d;
            var g=new StreamGeometry();
            using(var ctx=g.Open())
            {
                ctx.BeginFigure(new(330,206+t*55),false,false);
                ctx.BezierTo(new(567+t*100,146-t*128),new(590,90+t*170),new(900,19+t*165),true,false);
            }
            dc.DrawGeometry(null,new Pen(Blend(0,"0057EDD7","5541BAD5","226DFFFB"),.6),g);
        }
        dc.PushTransform(new TranslateTransform(718,88));
        dc.PushTransform(new RotateTransform(-12));
        for(int i=7;i>=0;i--)
        {
            dc.PushTransform(new TranslateTransform(i*6.2,i*2.7));
            var edge=i==0?"C093FCEE":"5F52ECDC";
            Plate(dc,"M-151,-129 L-71,-129 L25,90 L-38,99 Z",
                i==0?Blend(1.35,"37205463","C332F6CF","B991FFF8","D0109EAC","FB08314E"):
                    Blend(.8,"0D287682","1B7EFEE7","332A81A9"),edge,.85);
            Plate(dc,"M112,-142 L195,-142 L25,90 L-38,99 Z",
                i==0?Blend(.74,"9C105A88","DA228DAD","F53FFDE2","9BC8FFF8","8709466F"):
                    Blend(1.9,"073ADDD9","3046BFF9","2248FCD7"),edge,1);
            dc.Pop();
        }
        Plate(dc,"M-38,99 L25,90 L68,109 L5,118 Z",Blend(.4,"8FF8F9","197E94","D0FFFF"),"893DE5FD");
        Plate(dc,"M-47,-78 L27,-78 L-10,3 Z",Blend(1,"15439793","AE81FFF4","1128B2EB"),"8585FFF3");
        dc.Pop();dc.Pop();
        for(int i=0;i<440;i++)
        {
            var pt=new Point(440+rnd.NextDouble()*460,rnd.NextDouble()*186);
            dc.DrawEllipse(i%2==0?Dust:Dim,null,pt,.54,.42);
        }
        dc.Pop();dc.Pop();
    }
    private static readonly Brush Dust=Paint("20D4FFFF"),Dim=Paint("2404101D");
}

internal static class Portrait
{
    private static readonly ConditionalWeakTable<byte[],Brush> photos=new();
    private static readonly Dictionary<int,Brush> designs=[];
    internal static byte[] Load(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length>8*1024*1024)throw new InvalidDataException();
        var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        if(frame.Decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || (long)frame.PixelWidth*frame.PixelHeight>24000000)
            throw new InvalidDataException();
        int side=Math.Min(frame.PixelWidth,frame.PixelHeight);
        if(side<=0)throw new InvalidDataException();
        var crop=new CroppedBitmap(frame,new Int32Rect((frame.PixelWidth-side)/2,(frame.PixelHeight-side)/2,side,side));
        var scale=Math.Min(1,144d/side);
        var enc=new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new TransformedBitmap(crop,new ScaleTransform(scale,scale))));
        using var output=new MemoryStream();
        enc.Save(output);return output.ToArray();
    }
    internal static Brush For(Profile p,int index,bool hidden)
    {
        if(!hidden && p.Info?.Portrait is { Length: >0 and <200000 } image)
        {
            try {return photos.GetValue(image,raw=>{
                using var input=new MemoryStream(raw);
                var b=new ImageBrush(BitmapFrame.Create(input,BitmapCreateOptions.None,BitmapCacheOption.OnLoad)){Stretch=Stretch.UniformToFill};
                b.Freeze();return b;
            });}catch(Exception ex) when(ex is not OutOfMemoryException){}
        }
        return Scene(hidden?index:p.Info?.Scene??index);
    }
    internal static Brush Scene(int index)
    {
        index=Math.Abs(index%8);
        if(designs.TryGetValue(index,out var brush))return brush;
        string[] skies=["0C8886 9BFFE3 216770 103E56","4054A9 BDE7FF 475782 293063",
            "A44342 FFCF89 C56742 762F35","185888 5EEDF7 1C6C9E 102856","BE4B75 FFC1AE B75C79 642746",
            "12695E D1F890 348456 114244","B3601D FFD895 A56638 593423","343078 C9C6FF 6565AA 30336A"];
        var s=skies[index].Split();
        var rnd=new Random(index*747+15);
        var art=new DrawingGroup();
        using(var dc=art.Open())
        {
            dc.PushClip(new RectangleGeometry(new Rect(0,0,100,100)));
            dc.DrawRectangle(VaultArt.Blend(1.5,s[0],s[1],s[1]),null,new(0,0,100,100));
            dc.DrawEllipse(VaultArt.Paint("F5FFFBE7"),null,new(32+rnd.Next(39),35),16,16);
            for(int j=0;j<3;j++)
            {
                var g=new StreamGeometry();
                using(var c=g.Open())
                {
                    c.BeginFigure(new(0,100),true,true);
                    for(int i=0;i<=30;i++)
                    {
                        double y=51+j*17+10*Math.Sin(i*.21+index+j*2)+7*Math.Cos(i*.39+index)+rnd.Next(-3,4);
                        c.LineTo(new(i*100d/30,y),true,false);
                    }
                    c.LineTo(new(100,100),true,false);
                }
                dc.DrawGeometry(VaultArt.Blend(.45,j==0?"95"+s[2]:s[3],j<2?s[2]:"061924"),null,g);
            }
            dc.Pop();
        }
        brush=new DrawingBrush(art){Stretch=Stretch.UniformToFill};brush.Freeze();designs[index]=brush;return brush;
    }
}
