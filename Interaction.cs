using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Automation;
namespace CodexAccounts;

public sealed class OrbitSilk: FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        if(ActualWidth<2||ActualHeight<2)return;
        dc.PushTransform(new ScaleTransform(ActualWidth/1440,ActualHeight/920));
        var halo=new RadialGradientBrush(VaultArt.Ink("57266F63"),VaultArt.Ink("00152524"));
        dc.DrawEllipse(halo,null,new Point(925,252),698,576);
        for(int i=0;i<80;i++)
        {
            double t=i/79d;
            var curve=new StreamGeometry();
            using(var g=curve.Open()){
                g.BeginFigure(new Point(260,450-203*t),false,false);
                g.BezierTo(new(475,468-290*t),new(555,151+397*t),new(765,146+128*t),true,false);
                g.BezierTo(new(975,141-141*t),new(1060,533-736*t),new(1500,45+254*t),true,false);
            }
            var paint=VaultArt.Blend(0,"002B6059","5B49CDA7","FF7DFADB","663BC9AD","000BD6BB");
            paint.Opacity=.085+.46*Math.Pow(1-t,3);
            dc.DrawGeometry(null,new Pen(paint,1),curve);
        }
        dc.Pop();
    }
}

public sealed partial class MainWindow
{
    private bool exerciseMotion;
    private double Strength=>Math.Clamp(options.Movement,0,100)/100d;
    internal static DoubleAnimation Glide(double a,double b,int ms)=>new(a,b,TimeSpan.FromMilliseconds(ms)){
        EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
    private readonly DispatcherTimer bannerClock=new(){Interval=TimeSpan.FromSeconds(4)};
    private Action? undoNotification;
    private readonly RadialGradientBrush tracking=new(VaultArt.Ink("AE97FDE5"),VaultArt.Ink("0079FCD7"))
        {MappingMode=BrushMappingMode.Absolute,RadiusX=82,RadiusY=60};
    private Button? litButton;
    private void SetupInteraction()
    {
        ((FrameworkElement)Content).SizeChanged+=(_,_)=>UpdateFrost();
        AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,_)=>Light(null)),true);
        bannerClock.Tick+=(_,_)=>HideBanner();
        Halo.BorderBrush=tracking;
        BindSwitches(this);
        PreviewMouseMove+=TrackButton;
        foreach(var tab in NavItems.Children.OfType<Button>())ToolTipService.SetInitialShowDelay(tab,350);
        MouseLeave+=(_,_)=>Light(null);
        PreviewMouseLeftButtonDown+=(_,e)=>Press(e.OriginalSource as DependencyObject);
        PreviewMouseLeftButtonUp+=(_,_)=>ReleasePress();
        LostMouseCapture+=(_,_)=>{ReleasePress();if(dragging && !ProfileList.IsMouseCaptured)EndDrag();};
        OrbitLogo.MouseEnter+=(_,_)=>{if(Motion)OrbitLogo.BeginAnimation(VaultArt.ShineProperty,Glide(0,1,680));};
        IsVisibleChanged+=(_,_)=>{RefreshSilk();SetSpin(checkingId!=null);if(!IsVisible){HideBanner();CloseSurface();ClosePopup();}};
        StateChanged+=(_,_)=>{RefreshSilk();SetSpin(checkingId!=null);};
        Deactivated+=(_,_)=>{Light(null);ReleasePress();if(dragging)EndDrag();};
    }
    private void CleanInteraction(){HideBanner();ClosePopup();SetSpin(false);Silk.RenderTransform=Transform.Identity;}
    private void ApplyMaterial()
    {
        if(options.Frost){
            byte alpha=(byte)(Math.Clamp(options.Density,60,98)*2.55);
            foreach(string k in new[]{"PanelFill","Side","Plate"}){
                Color c=((SolidColorBrush)FindResource(k)).Color;
                c.A=k=="Side"?(byte)Math.Min(252,alpha+21):alpha;Resources[k]=new SolidColorBrush(c);
            }
            var glass=VaultArt.Blend(.38,"262D30","171D21","101519");
            glass.Opacity=alpha/255d;
            Resources["Glass"]=glass;
        }
        else Resources["Glass"]=VaultArt.Blend(.38,"232629","171A1D","121416");
        DialShort.Animate=DialLong.Animate=Motion;
        UpdateFrost();
        RefreshSilk();
        SetSpin(checkingId!=null);
        if(!Motion)Light(null);
    }
    private void RefreshSilk()
    {
        bool on=options.Ribbon && Backdrop.Source==null && !locked && !mini;
        Silk.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        bool move=on && IsVisible && WindowState!=WindowState.Minimized && Motion && options.Drift && RenderCapability.Tier>0;
        if(!move){Silk.RenderTransform=Transform.Identity;Silk.CacheMode=null;return;}
        if(Silk.RenderTransform is TranslateTransform {HasAnimatedProperties:true})return;
        Silk.CacheMode=new BitmapCache();
        var shift=new TranslateTransform();Silk.RenderTransform=shift;
        var glide=new DoubleAnimation(-31*Strength,31*Strength,TimeSpan.FromSeconds(17)){
            AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};
        Timeline.SetDesiredFrameRate(glide,24);
        shift.BeginAnimation(TranslateTransform.XProperty,glide);
    }
    private bool spinning;
    private void SetSpin(bool on)
    {
        on=on && !locked && IsVisible && WindowState!=WindowState.Minimized && Motion;
        if(spinning==on)return;
        spinning=on;
        var rot=new RotateTransform();
        RefreshActionIcon.RenderTransformOrigin=new Point(.5,.5);RefreshActionIcon.RenderTransform=rot;
        if(on){
            var loop=new DoubleAnimation(0,360,TimeSpan.FromSeconds(1.25)){RepeatBehavior=RepeatBehavior.Forever};
            OrbitLogo.BeginAnimation(VaultArt.TurnProperty,loop);
            rot.BeginAnimation(RotateTransform.AngleProperty,loop);
        }
        else{
            var angle=(double)OrbitLogo.GetValue(VaultArt.TurnProperty);
            OrbitLogo.BeginAnimation(VaultArt.TurnProperty,Motion&&!locked&&IsVisible?Glide(angle,angle<180?0:360,185):null);
        }
    }
    private void MiniTransition(FrameworkElement element)
    {
        if(!Motion)return;
        var s=new ScaleTransform();
        element.RenderTransformOrigin=new Point(.5,.4);element.RenderTransform=s;
        var a=Glide(1-.055*Strength,1,200);
        a.Completed+=(_,_)=>{if(element.RenderTransform==s)element.ClearValue(RenderTransformProperty);};
        s.BeginAnimation(ScaleTransform.ScaleXProperty,a);s.BeginAnimation(ScaleTransform.ScaleYProperty,Glide(1-.055*Strength,1,200));
        Fade(element);
    }
    private void MoveMarker()
    {
        int i=page switch{1=>3,2=>4,3=>2,4=>5,_=>options.Overview?0:1};
        var shift=(TranslateTransform)NavMarker.RenderTransform;
        double to=i*52,from=shift.Y;
        if((double)shift.GetAnimationBaseValue(TranslateTransform.YProperty)==to)return;
        shift.Y=to;
        if(Motion && IsLoaded)shift.BeginAnimation(TranslateTransform.YProperty,Glide(from,to,220));
    }
    private void CollapseMenu(object sender,RoutedEventArgs e)
    {
        if(locked || !Fold.IsEnabled)return;
        options.SlimMenu=!options.SlimMenu;SaveOptions();
        var old=NavWidth.ActualWidth;ShowView();
        if(Motion){
            var dx=(old-NavWidth.Width.Value)*.28*Strength;
            foreach(var part in new FrameworkElement[]{BodyGrid,TopBar}){
                var slide=new TranslateTransform();part.RenderTransform=slide;
                slide.BeginAnimation(TranslateTransform.XProperty,Glide(dx,0,220));
            }
        }
        Banner(options.SlimMenu?"Меню свёрнуто":"Меню развёрнуто",()=>{options.SlimMenu=!options.SlimMenu;SaveOptions();ShowView();});
    }
    private static Button? AncestorButton(DependencyObject? child)
    {
        while(child is Visual){
            if(child is Button b)return b;
            child=VisualTreeHelper.GetParent(child);
        }
        return null;
    }
    private Button? pressed;
    private void BindSwitches(Window owner)
    {
        void Changed(object sender,RoutedEventArgs args)
        {
            if(!Motion || args.OriginalSource is not CheckBox {IsLoaded:true} toggle ||
               toggle.Template?.FindName("Knob",toggle) is not FrameworkElement knob)return;
            var move=new TranslateTransform();
            knob.RenderTransform=move;
            move.BeginAnimation(TranslateTransform.XProperty,Glide((toggle.IsChecked==true?-20:20)*Strength,0,180));
        }
        owner.AddHandler(ToggleButton.CheckedEvent,new RoutedEventHandler(Changed));
        owner.AddHandler(ToggleButton.UncheckedEvent,new RoutedEventHandler(Changed));
    }
    private void Press(DependencyObject? source)
    {
        var b=AncestorButton(source);
        if(!Motion || b==null || !b.IsEnabled || b.ActualHeight>90 || b.ActualWidth>370 || b.RenderTransform!=Transform.Identity)return;
        pressed=b;
        var shrink=1-.035*Strength;
        var s=new ScaleTransform(shrink,shrink);b.RenderTransformOrigin=new Point(.5,.5);b.RenderTransform=s;
        s.BeginAnimation(ScaleTransform.ScaleXProperty,Glide(1,shrink,85));
        s.BeginAnimation(ScaleTransform.ScaleYProperty,Glide(1,shrink,85));
    }
    private void ReleasePress()
    {
        var b=pressed;pressed=null;
        if(b?.RenderTransform is not ScaleTransform s)return;
        var scale=s.ScaleX;
        s.ScaleX=s.ScaleY=1;
        var a=Glide(scale,1,142);
        a.Completed+=(_,_)=>{if(b.RenderTransform==s)b.ClearValue(RenderTransformProperty);};
        s.BeginAnimation(ScaleTransform.ScaleXProperty,a);s.BeginAnimation(ScaleTransform.ScaleYProperty,Glide(scale,1,142));
    }
    private void Light(Button? b)
    {
        if(litButton==b)return;
        litButton=b;double from=Halo.Opacity;Halo.Opacity=b==null?0:Strength;
        Halo.BeginAnimation(OpacityProperty,Motion?Glide(from,b==null?0:Strength,130):null);
    }
    private void TrackButton(object sender,MouseEventArgs e)
    {
        var b=Motion && !locked && !dragging?AncestorButton(e.OriginalSource as DependencyObject):null;
        if(b==null || !b.IsEnabled || b.ActualHeight>88 || b.ActualWidth<12){Light(null);return;}
        if(PresentationSource.FromVisual(b)!=PresentationSource.FromVisual(this)){Light(null);return;}
        var p=b.TranslatePoint(new Point(),Halo.Parent as UIElement);
        Canvas.SetLeft(Halo,p.X);Canvas.SetTop(Halo,p.Y);
        Halo.Width=b.ActualWidth;Halo.Height=b.ActualHeight;
        tracking.Center=tracking.GradientOrigin=e.GetPosition(b);
        Light(b);
    }
    private bool? Present(Window dialog)
    {
        if(locked)return false;
        HideBanner();Light(null);
        if(options.Frost && RenderCapability.Tier>0)Workspace.Effect=new BlurEffect{Radius=5,RenderingBias=RenderingBias.Performance};
        Workspace.Opacity=.64;
        BindSwitches(dialog);
        dialog.Loaded+=(_,_)=>{if(dialog.Content is FrameworkElement body)Fade(body);};
        try{return dialog.ShowDialog();}
        finally{Workspace.Effect=null;Workspace.Opacity=1;}
    }
    private void Success(string text){if(!options.Banners)Say(text);else{Notice.Visibility=Visibility.Collapsed;Banner(text);}}
    private void Banner(string text,Action? undo=null)
    {
        HideBanner();if(locked||mini||!options.Banners)return;
        FlashText.Text=text;undoNotification=undo;UndoAction.Visibility=undo==null?Visibility.Collapsed:Visibility.Visible;
        Flash.Visibility=Visibility.Visible;Fade(Flash);
        if(!preview)bannerClock.Start();
    }
    private void HideBanner(){bannerClock.Stop();Flash.Visibility=Visibility.Collapsed;undoNotification=null;}
    private void UndoToast(object sender,RoutedEventArgs e)
    {
        if(locked||operation!=null)return;
        var a=undoNotification;HideBanner();a?.Invoke();
    }
    private void AddEffects(SectionDialog dialog)
    {
        var effects=dialog.AddPage("Эффекты","\uE945","Материалы и движение");
        var panel=GroupPanel(effects,"Окно");
        void Toggle(string name,bool value,Action<bool> apply)
        {
            var row=new DockPanel{Margin=new Thickness(0,6,0,6)};
            var toggle=new CheckBox{Style=(Style)FindResource("Switch"),IsChecked=value};
            AutomationProperties.SetName(toggle,name);
            toggle.Click+=(_,_)=>{apply(toggle.IsChecked==true);ApplyTheme();SaveOptions();};
            DockPanel.SetDock(toggle,Dock.Right);row.Children.Add(toggle);row.Children.Add(Caption(name));panel.Children.Add(row);
        }
        Toggle("Полупрозрачные панели",options.Frost,v=>options.Frost=v);
        RangeRow(panel,"Плотность панелей",60,98,options.Density," %",v=>{options.Density=v;ApplyMaterial();});
        Toggle("Фон «Орбита»",options.Ribbon,v=>options.Ribbon=v);
        Toggle("Медленное движение волн",options.Drift,v=>options.Drift=v);
        Note(panel,"Своё изображение заменяет волны. Движение фона требует аппаратного ускорения.");
        panel=GroupPanel(effects,"Отклик");
        Toggle("Плавные переходы",options.Motion,v=>options.Motion=v);
        RangeRow(panel,"Интенсивность",0,100,options.Movement," %",v=>{options.Movement=v;ApplyMaterial();FirstBar.Animate=SecondBar.Animate=Motion;});
        Toggle("Короткие уведомления",options.Banners,v=>options.Banners=v);
        Note(panel,"Отключение анимаций в Windows также отключает движение в Vault.");
    }
}
