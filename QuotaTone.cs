using System.Windows.Media;

namespace CodexAccounts;

// Both windows use the same scale. Older readings retain a muted version of their hue.
internal static class QuotaTone
{
    private static readonly (int Percent,Color Tint)[] Stops =
    [
        (0,Color.FromRgb(255,87,100)),(15,Color.FromRgb(255,119,95)),
        (30,Color.FromRgb(255,165,83)),(50,Color.FromRgb(248,210,100)),
        (70,Color.FromRgb(159,222,115)),(85,Color.FromRgb(91,223,148)),
        (100,Color.FromRgb(68,221,167))
    ];
    private static readonly SolidColorBrush Unknown=Frozen(Color.FromRgb(162,162,162));
    private static readonly SolidColorBrush[] Fresh=Enumerable.Range(0,101).Select(Interpolate).Select(Frozen).ToArray();
    private static readonly SolidColorBrush[] Archive=Fresh.Select(x=>Frozen(Mix(x.Color,Unknown.Color,.53))).ToArray();
    internal static SolidColorBrush For(double? remaining,bool archive=false) =>
        remaining is double v && double.IsFinite(v)
            ? (archive?Archive:Fresh)[(int)Math.Round(Math.Clamp(v,0,100))] : Unknown;
    private static SolidColorBrush Frozen(Color color)
    {
        var b=new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
    private static Color Interpolate(int value)
    {
        int i=1;
        while(Stops[i].Percent<value)i++;
        var (lo,a)=Stops[i-1];
        var (hi,b)=Stops[i];
        return Mix(a,b,(double)(value-lo)/(hi-lo));
    }
    private static Color Mix(Color a,Color b,double t)
    {
        byte Blend(byte x,byte y)=>(byte)Math.Round(x+(y-x)*t);
        return Color.FromRgb(Blend(a.R,b.R),Blend(a.G,b.G),Blend(a.B,b.B));
    }
}
