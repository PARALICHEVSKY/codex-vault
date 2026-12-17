using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    // Blur only a redacted alias. Accessibility text, copy and tooltips never need the original string.
    private void BlurIdentity(FrameworkElement element,bool present=true)
    {
        bool on=options.Private && present;
        element.Effect=on?new BlurEffect{Radius=element is TextBlock t?Math.Clamp(t.FontSize*.48,7,22):8,RenderingBias=RenderingBias.Performance}:null;
        ToolTipService.SetIsEnabled(element,!on);
        if(on && Motion && element.Effect is BlurEffect mask)mask.BeginAnimation(BlurEffect.RadiusProperty,Glide(mask.Radius*.6,mask.Radius,180));
    }

    private bool mini;
    private Rect beforeMini;
    private WindowState previousState;
    private bool Motion=>(!preview || exerciseMotion) && options.Motion && options.Movement>0 && SystemParameters.ClientAreaAnimation;
    private void MiniClick(object sender,RoutedEventArgs e)=>SetMini(!mini);
    private void SetMini(bool on)
    {
        if(locked || operation!=null || on==mini)return;
        mini=on;FitScale();RefreshSilk();UpdateFrost();
        Backdrop.Visibility=mini || locked || Backdrop.Source==null?Visibility.Collapsed:Visibility.Visible;
        if(on)
        {
            previousState=WindowState;
            WindowState=WindowState.Normal;
            beforeMini=new Rect(Left,Top,Width,Height);
            Workspace.Visibility=Visibility.Collapsed;
            MiniView.Visibility=Visibility.Visible;
            MinWidth=340;MinHeight=265;
            Width=420;Height=Math.Min(570,Math.Max(300,store.Data.Profiles.Count*57+138));
            RenderMini();MiniTransition(MiniView);
        }
        else
        {
            MiniView.Children.Clear();MiniView.Visibility=Visibility.Collapsed;
            MinWidth=930;MinHeight=610;
            Left=beforeMini.Left;Top=beforeMini.Top;Width=beforeMini.Width;Height=beforeMini.Height;
            WindowState=previousState;
            Workspace.Visibility=Visibility.Visible;
            ShowView();MiniTransition(Workspace);
        }
    }
    private void RenderMini()
    {
        if(!mini || locked)return;
        var scroll=MiniView.Children.OfType<DockPanel>().FirstOrDefault()?.Children.OfType<ScrollViewer>().FirstOrDefault()?.VerticalOffset??0;
        MiniView.Children.Clear();
        var body=new DockPanel{Margin=new Thickness(14,12,14,12)};
        var top=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var expand=ActionButton("Развернуть",()=>SetMini(false));
        DockPanel.SetDock(expand,Dock.Right);top.Children.Add(expand);
        top.Children.Add(new VaultArt{Mark=true,Width=28,Height=28,Margin=new Thickness(0,0,9,0)});
        top.Children.Add(Caption("Codex Vault",18,Accent,true));
        DockPanel.SetDock(top,Dock.Top);body.Children.Add(top);
        var foot=Caption(SyncLabel.Text,12,Subtle);
        foot.Margin=new Thickness(0,9,0,0);
        foot.TextWrapping=TextWrapping.Wrap;
        if(Notice.Visibility==Visibility.Visible && Status.Text.Length>0)foot.Text=Status.Text;
        NameScope.SetNameScope(MiniView,new NameScope());
        MiniView.RegisterName("MiniStatus",foot);
        DockPanel.SetDock(foot,Dock.Bottom);body.Children.Add(foot);
        var headings=new DockPanel{Margin=new Thickness(10,0,12,6)};
        foreach(var label in new[]{"Неделя","5 часов"}){
            var cell=Caption(label,12,Subtle);cell.TextAlignment=TextAlignment.Right;cell.Width=52;
            DockPanel.SetDock(cell,Dock.Right);headings.Children.Add(cell);
        }
        headings.Children.Add(Caption(T("Профиль"),12,Subtle));
        DockPanel.SetDock(headings,Dock.Top);body.Children.Add(headings);
        var list=new StackPanel();
        foreach(var p in Ordered(store.Data.Profiles,activeId))
        {
            var line=new DockPanel();
            void Value(QuotaWindow? q)
            {
                var cell=Caption(q==null?"—":$"{q.Remaining:0}%",14,QuotaTone.For(q?.Remaining,Old(p)),true);
                cell.Width=52;cell.TextAlignment=TextAlignment.Right;
                DockPanel.SetDock(cell,Dock.Right);line.Children.Add(cell);
            }
            Value(p.Quotas?.Windows.Long);Value(p.Quotas?.Windows.Short);
            line.Children.Add(new Border{Width=30,Height=30,CornerRadius=new CornerRadius(15),Margin=new Thickness(0,0,10,0),
                Background=ChromeAvatar(p,store.Data.Profiles.IndexOf(p),options.Private)});
            bool active=p.Identity.Id==activeId;
            var identity=Caption(NameFor(p),14,active?Accent:Foreground,true);BlurIdentity(identity);line.Children.Add(identity);
            var b=ActionButton("",()=>MiniSelect(p));
            b.IsEnabled=operation==null;
            b.Content=line;b.Padding=new Thickness(10,8,12,8);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Margin=new Thickness(0,0,0,6);b.Background=(Brush)FindResource(active?"Hover":"PanelFill");
            b.BorderBrush=active?Accent:(Brush)FindResource("Line");b.ToolTip=active?"Активный профиль":p.Share?.Incoming==true?"Открыть профиль":options.ConfirmMini?"Переключить с подтверждением":"Переключить профиль";
            list.Children.Add(b);
        }
        if(list.Children.Count==0)list.Children.Add(Caption("Разверни окно, чтобы добавить профиль.",13,Subtle));
        var viewer=new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        body.Children.Add(viewer);MiniView.Children.Add(body);viewer.ScrollToVerticalOffset(scroll);
    }

    private string? loadedPath;
    private (string? accent,string? background) profileStyle;
    private (string? accent,string? background) SelectedStyle()
    {
        if(locked || Selected?.Info is not {} info)return default;
        return (options.Private?null:info.AccentHex,info.BackgroundPath);
    }
    private static BitmapImage LoadWallpaper(string path)
    {
        if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
           new FileInfo(path).Length is <=0 or >20971520)throw new InvalidDataException();
        using var stream=File.OpenRead(path);
        var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        if(frame.Decoder is not (JpegBitmapDecoder or PngBitmapDecoder) || (long)frame.PixelWidth*frame.PixelHeight>40000000)
            throw new InvalidDataException();
        stream.Position=0;
        var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;
        b.StreamSource=stream;
        if(frame.PixelWidth>=frame.PixelHeight)b.DecodePixelWidth=Math.Min(2560,frame.PixelWidth);
        else b.DecodePixelHeight=Math.Min(2560,frame.PixelHeight);
        b.EndInit();b.Freeze();return b;
    }
    private void EnsureVisiblePhoto()
    {
        if(options.PhotoOpacity<=0)options.PhotoOpacity=40;
    }
    private void ApplyAppearance()
    {
        profileStyle=SelectedStyle();
        var wallpaper=locked?null:profileStyle.background??(options.MotionFile==null?options.Wallpaper:null);
        if((profileStyle.accent??(options.CustomPalette?options.AccentHex:null)) is {Length:6} hex && hex.All(Uri.IsHexDigit)) Resources["Mint"]=VaultArt.Paint(hex);

        FirstBar.Animate=SecondBar.Animate=Motion;
        Opacity=locked?1:Math.Clamp(options.WindowOpacity,72,100)/100d;
        bool changed=loadedPath!=wallpaper;
        if(changed)Backdrop.BeginAnimation(OpacityProperty,null);
        if(changed)
        {
            loadedPath=wallpaper;
            try {Backdrop.Source=loadedPath==null?null:LoadWallpaper(loadedPath);}
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                Backdrop.Source=null;Journal.Write(EventKind.Picture);
                if(options.Wallpaper!=null && wallpaper!=options.Wallpaper)
                    try{Backdrop.Source=LoadWallpaper(options.Wallpaper);}catch(Exception err) when(err is not OutOfMemoryException){}
            }
        }
        if(Backdrop.Source!=null)EnsureVisiblePhoto();
        Backdrop.Opacity=Math.Clamp(options.PhotoOpacity,1,75)/100d;
        Backdrop.Visibility=locked || mini || Backdrop.Source==null?Visibility.Collapsed:Visibility.Visible;
        Backdrop.Effect=options.Blur>0 && Backdrop.Source!=null?new BlurEffect{Radius=Math.Min(35,options.Blur),RenderingBias=RenderingBias.Performance}:null;
        ApplyMaterial();
        if(changed && Motion && Backdrop.IsVisible)
            Backdrop.BeginAnimation(OpacityProperty,Glide(0,Backdrop.Opacity,265));
        widgetKey=null;
    }
}
