using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace CodexAccounts;

// One reduced, softened copy for all visible panels, aligned with the actual wallpaper.
public sealed class FrostPane : Border
{
    private Point? glow;
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(Window.GetWindow(this) is not MainWindow {CardLight:true})return;
        var point=e.GetPosition(this);
        if(glow is {} prior && (point-prior).Length<3)return;
        glow=point;InvalidateVisual();
    }
    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);glow=null;InvalidateVisual();
    }
    private Rect sample;
    private BitmapSource? source;
    public FrostPane()
    {
        Loaded+=(_,_)=>{LayoutUpdated+=Align;Align(null,EventArgs.Empty);};
        Unloaded+=(_,_)=>LayoutUpdated-=Align;
    }
    private void Align(object? sender,EventArgs e)
    {
        if(!IsVisible || Window.GetWindow(this) is not MainWindow host)return;
        var image=host.SoftImage;
        Rect bounds=Rect.Empty;
        if(image!=null)
        {
            var origin=host.WallpaperOrigin(this);
            bounds=new Rect(origin,host.WallpaperSize);
        }
        if(sample==bounds && source==image)return;
        sample=bounds;source=image;InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        if(source!=null && !sample.IsEmpty && ActualWidth>1 && ActualHeight>1)
        {
            var r=CornerRadius.TopLeft;
            dc.PushClip(new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight),r,r));
            dc.DrawImage(source,sample);
            dc.Pop();
        }
        base.OnRender(dc);
        if(glow is {} at && Window.GetWindow(this) is MainWindow {CardLight:true} host && ActualWidth>2 && ActualHeight>2){
            var tint=((SolidColorBrush)host.FindResource("Mint")).Color;
            Color Shade(byte alpha)=>Color.FromArgb(alpha,tint.R,tint.G,tint.B);
            RadialGradientBrush Light(byte alpha)=>new(Shade(alpha),Shade(0)){MappingMode=BrushMappingMode.Absolute,
                Center=at,GradientOrigin=at,RadiusX=175,RadiusY=110};
            var r=CornerRadius.TopLeft;
            dc.DrawRoundedRectangle(Light(20),new Pen(Light(128),1),new Rect(.5,.5,ActualWidth-1,ActualHeight-1),r,r);
        }
    }
}
public sealed partial class MainWindow
{
    internal bool CardLight=>Motion&&!locked&&!mini;
    internal BitmapSource? SoftImage {get;private set;}
    internal Size WallpaperSize=>((FrameworkElement)Content).RenderSize;
    internal Point WallpaperOrigin(UIElement pane)=>((FrameworkElement)Content).TranslatePoint(new Point(),pane);
    private (ImageSource? source,Size size,double brightness,Color color,int blur) lastFrost;
    private void UpdateFrost()
    {
        if(!options.Frost || locked || mini || Backdrop.Source is not BitmapSource photo || WallpaperSize.Width<1 || WallpaperSize.Height<1)
        {
            SoftImage=null;lastFrost=default;return;
        }
        var color=((SolidColorBrush)Background).Color;
        var alpha=(double)Backdrop.GetAnimationBaseValue(OpacityProperty);
        var key=(photo,WallpaperSize,alpha,color,options.Blur);
        if(lastFrost==key)return;
        lastFrost=key;
        var d=Math.Max(10,options.Blur*.85);
        int w=Math.Clamp((int)(WallpaperSize.Width/d),1,320),h=Math.Clamp((int)(WallpaperSize.Height/d),1,240);
        var visual=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
        using(var dc=visual.RenderOpen())
        {
            var rect=new Rect(0,0,w,h);
            dc.DrawRectangle(Background,null,rect);
            dc.DrawRectangle(new ImageBrush(photo){Stretch=Stretch.UniformToFill,Opacity=alpha},null,rect);
        }
        var soft=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        soft.Render(visual);soft.Freeze();SoftImage=soft;
    }
}
