using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using Microsoft.Win32;
using System.Text.Json;

namespace CodexAccounts;

public sealed class OrbitSilk: FrameworkElement
{
    private (int Kind,Color Ink,int Saturation,int Light,int Speed) config;
    internal void Set(int kind,Color ink,int saturation,int light,int speed)
    {
        if(config==(kind,ink,saturation,light,speed))return;
        if(config.Speed!=speed)RenderTransform=Transform.Identity;
        config=(kind,ink,saturation,light,speed);Opacity=Math.Clamp(light,5,100)/100d;InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        if(ActualWidth<2||ActualHeight<2)return;
        var (kind,tint,saturation,_,_)=config;
        dc.PushTransform(new ScaleTransform(ActualWidth/1440,ActualHeight/920));
        double grey=tint.R*.3+tint.G*.59+tint.B*.11;
        byte Channel(byte n)=>(byte)Math.Clamp(grey+(n-grey)*saturation/100d,0,255);
        Color C(byte a,bool cool=false)=>Color.FromArgb(a,Channel(cool?tint.B:tint.R),Channel(cool?tint.R:tint.G),Channel(cool?tint.G:tint.B));
        void Glow(double x,double y,double w,double h,byte a,bool cool=false)=>
            dc.DrawEllipse(new RadialGradientBrush(C(a,cool),C(0,cool)),null,new(x,y),w,h);
        Glow(960,166,690,518,kind==4?(byte)65:(byte)32);
        if(kind==3){
            var random=new Random(811);
            Glow(1210,350,460,380,54,true);
            for(int i=0;i<355;i++){
                double r=.35+random.NextDouble()*1.05;
                dc.DrawEllipse(new SolidColorBrush(C((byte)random.Next(30,170))),null,new(random.Next(1440),random.Next(920)),r,r);
            }
            Glow(995,113,48,48,94);Glow(995,113,9,9,225);
        }else if(kind==5){
            var hatch=new DrawingBrush(new GeometryDrawing(null,new Pen(new SolidColorBrush(C(18)),1),
                Geometry.Parse("M0,4 L4,0 8,4 M8,8 L4,4 0,8"))){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,11,11)};
            dc.DrawRectangle(hatch,null,new Rect(0,0,1440,920));
        }else if(kind==4){
            Glow(520,115,550,502,78,true);Glow(1320,640,550,660,65);Glow(740,860,340,380,36,true);
        }else{
            for(int i=0;i<84;i++){
                double t=i/83d;
                var curve=new StreamGeometry();
                using(var g=curve.Open()){
                    if(kind==1){
                        g.BeginFigure(new(80,460-340*t),false,false);
                        g.BezierTo(new(630,550-240*t),new(900,-240+420*t),new(1510,43+220*t),true,false);
                    }else if(kind==2){
                        g.BeginFigure(new(160,70+t*390),false,false);
                        g.BezierTo(new(680,565-190*t),new(805,-128+420*t),new(1090,220+150*t),true,false);
                        g.BezierTo(new(1240,425+30*t),new(1330,15+450*t),new(1500,100+350*t),true,false);
                    }else{
                        g.BeginFigure(new(260,450-203*t),false,false);
                        g.BezierTo(new(475,468-290*t),new(555,151+397*t),new(765,146+128*t),true,false);
                        g.BezierTo(new(975,141-141*t),new(1060,533-736*t),new(1500,45+254*t),true,false);
                    }
                }
                var paint=new LinearGradientBrush(C(0),C(0),0);
                paint.GradientStops.Add(new GradientStop(C(125,kind==1),.35));
                paint.GradientStops.Add(new GradientStop(C(252),.59));
                paint.GradientStops.Add(new GradientStop(C(96,kind==2),.86));
                paint.Opacity=kind==1?.035+.1*t:.064+.52*Math.Pow(1-t,4);
                dc.DrawGeometry(null,new Pen(paint,kind==1?7:kind==2?2:1),curve);
            }
        }
        dc.Pop();
    }
}

public sealed partial class MainWindow
{
    private static readonly string[] ThemeNames=["Хром","Ирис","Океан","Obsidian","Emerald","Midnight","Frost","Tokyo Night","Cherry","Titanium","OLED"];
    private static readonly string[] Skins=[
        "0C0E10 101214 15191D 242C30 171D21 101417 65EBC7 20312E 1B1F22",
        "120F1A 1B1726 231F31 392951 221D37 191429 CEB2FF 382E50 262235",
        "0B1421 101E32 172840 183C5C 112B44 0F2034 92D8FF 1A405A 1A2E48",
        "09090B 101013 19191D 303138 1B1C20 121216 DBDCE6 303038 24242B",
        "061310 0A1816 122622 1A3B33 0E2621 0D1D1A 56F0B1 164535 143128",
        "050C1B 0A1226 101F38 1B345D 101E3B 0C1731 8DB9FF 1E3557 152643",
        "506375 1C2C3C 23394D 3C566A 273E51 1F3345 C0F4FF 355B73 2A4254",
        "151625 191B2F 24283E 393961 272942 1B1E35 BB9AF7 3D3559 292E48",
        "170D13 20131B 2D1A24 492434 301824 21111C FF93AB 522736 3D202C",
        "1A1D22 20252C 2A3039 38424F 2D333E 20252D B2CBDC 374856 323B45",
        "000000 010101 0A0A0A 121212 080808 020202 E8E8E8 212121 121212"];
    private static readonly string[] Scenes=["Orbit","Aurora","Liquid","Cosmos","Mesh","Carbon"];
    private record ThemePreset(int Schema,int Skin,string? Accent,int Scene,int Light,int Color,int Speed,bool Glass,int Density,bool Ribbon,bool Drift);
    private ThemePreset Preset()=>new(1,options.CustomPalette?options.Theme:0,options.CustomPalette?options.AccentHex:null,
        options.Atmosphere,options.SceneLight,options.Saturation,options.FlowSpeed,options.Frost,options.Density,options.Ribbon,options.Drift);
    private void UsePreset(ThemePreset t)
    {
        if(t.Schema!=1 || t.Skin<0 || t.Skin>=Skins.Length || t.Scene<0 || t.Scene>=Scenes.Length ||
            t.Light is <5 or >100 || t.Color is <0 or >160 || t.Speed is <25 or >200 || t.Density is <60 or >98 ||
            t.Accent is {} a && (a.Length!=6||!a.All(Uri.IsHexDigit)))throw new InvalidDataException();
        options.CustomPalette=true;options.Theme=t.Skin;options.AccentHex=t.Accent;options.Atmosphere=t.Scene;
        options.SceneLight=t.Light;options.Saturation=t.Color;options.FlowSpeed=t.Speed;options.Frost=t.Glass;
        options.Density=t.Density;options.Ribbon=t.Ribbon;options.Drift=t.Drift;
        ApplyTheme();SaveOptions();
    }
    private void ThemeFile(Window owner,bool import)
    {
        FileDialog picker=import?new OpenFileDialog():new SaveFileDialog{FileName="Vault.vaulttheme"};
        picker.Filter="Vault Theme|*.vaulttheme";picker.AddToRecent=false;
        if(picker.ShowDialog(owner)!=true || locked)return;
        try{
            if(import){
                if(new FileInfo(picker.FileName).Length>4096)throw new InvalidDataException();
                UsePreset(JsonSerializer.Deserialize<ThemePreset>(File.ReadAllText(picker.FileName))??throw new InvalidDataException());
                owner.Close();
            }else File.WriteAllText(picker.FileName,JsonSerializer.Serialize(Preset()));
        }catch(Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){
            MessageBox.Show(owner,"Не удалось открыть или сохранить тему. Проверь файл и права доступа.");
        }
    }
    private void SceneControls(SectionDialog dialog)
    {
        var scene=dialog.AddPage("Живой фон","\uE7C3");
        var tiles=new System.Windows.Controls.Primitives.UniformGrid{Columns=3};
        scene.Children.Add(tiles);
        var status=Note(scene,"");
        void Label()=>status.Text=options.MotionFile!=null?"Выбран локальный GIF или видео":options.Wallpaper!=null?"Установлено фото":options.Ribbon?Scenes[Math.Clamp(options.Atmosphere,0,5)]:"Фон выключен";
        Label();
        foreach(var name in Scenes){
            int id=Array.IndexOf(Scenes,name);
            var col=new StackPanel();
            var art=new OrbitSilk{Height=74,ClipToBounds=true};
            art.Set(id,((SolidColorBrush)Accent).Color,100,100,100);col.Children.Add(art);col.Children.Add(Caption(name,14,null,true));
            var btn=new Button{Content=col,Margin=new Thickness(4),Padding=new Thickness(6),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            btn.Click+=(_,_)=>{options.Atmosphere=id;options.Ribbon=true;options.Drift=true;ChangeWallpaper(null);Label();dialog.Close();};
            tiles.Children.Add(btn);
        }
        var media=GroupPanel(scene,"Файл с компьютера");
        var actions=new WrapPanel();media.Children.Add(actions);
        actions.Children.Add(PageAction("GIF / MP4 / WMV",()=>{
            if(options.Private){MessageBox.Show(dialog,"Отключи приватность для выбора файла.");return;}
            var picker=new OpenFileDialog{Filter="GIF, MP4, WMV|*.gif;*.mp4;*.wmv",AddToRecent=false};
            if(picker.ShowDialog(dialog)!=true||locked||options.Private)return;
            var path=picker.FileName;
            if(!LocalMotion(path)){MessageBox.Show(dialog,"Выбери локальный файл до 200 МБ. Для GIF максимум 20 МБ.");return;}
            options.MotionFile=path;ApplyTheme();SaveOptions();Label();
        },false,true));
        actions.Children.Add(PageAction("Убрать",()=>{options.MotionFile=null;ApplyTheme();SaveOptions();Label();},false,true));
        Note(media,"Без звука. При сворачивании воспроизведение приостанавливается. Личный фон профиля имеет приоритет.");
        var fx=GroupPanel(scene,"Параметры сцены");
        RangeRow(fx,"Яркость",5,100,options.SceneLight," %",v=>{options.SceneLight=v;RefreshSilk();});
        RangeRow(fx,"Скорость",25,200,options.FlowSpeed," %",v=>{options.FlowSpeed=v;RefreshSilk();});
        RangeRow(fx,"Цвет сцены",0,160,options.Saturation," %",v=>{options.Saturation=v;RefreshSilk();});
        Note(fx,"Насыщенность меняется у встроенных сцен. Движение зависит от настройки эффектов Windows и Vault.");
        dialog.Closed+=(_,_)=>SaveOptions();
    }
    private static bool LocalMotion(string path)
    {
        try{
            var ext=Path.GetExtension(path).ToLowerInvariant();
            return Path.IsPathFullyQualified(path)&& !path.StartsWith(@"\\") && (ext is ".gif" or ".mp4" or ".wmv") &&
                new FileInfo(path).Length is >0 and <=209715200 && (ext!=".gif" || new FileInfo(path).Length<=20971520);
        }catch{return false;}
    }
    private string? motionPath;
    private readonly DispatcherTimer gifClock=new(DispatcherPriority.Background);
    private System.Drawing.Image? movie;
    private MemoryStream? gifData;
    private int frameCount,frameIndex;
    private byte[]? frameTimes;
    private void FrameAdvance()
    {
        if(movie==null)return;
        movie.SelectActiveFrame(System.Drawing.Imaging.FrameDimension.Time,frameIndex);
        using var bitmap=new System.Drawing.Bitmap(movie);
        var pixels=bitmap.LockBits(new System.Drawing.Rectangle(0,0,bitmap.Width,bitmap.Height),System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try{
            var frame=AnimationFrame.Source as WriteableBitmap??new WriteableBitmap(bitmap.Width,bitmap.Height,96,96,PixelFormats.Pbgra32,null);
            frame.WritePixels(new Int32Rect(0,0,bitmap.Width,bitmap.Height),pixels.Scan0,pixels.Stride*bitmap.Height,pixels.Stride);
            AnimationFrame.Source=frame;
        }finally{bitmap.UnlockBits(pixels);}
        var delay=frameTimes?.Length>=4*frameIndex+4?BitConverter.ToInt32(frameTimes,frameIndex*4):10;
        gifClock.Interval=TimeSpan.FromMilliseconds(Math.Clamp(delay*1000d/Math.Clamp(options.FlowSpeed,25,200),42,60000));
        frameIndex=(frameIndex+1)%frameCount;
    }
    private void StopMedia()
    {
        gifClock.Stop();movie?.Dispose();movie=null;gifData?.Dispose();gifData=null;AnimationFrame.Source=null;
        if(Film.Source!=null){Film.Close();Film.Source=null;}
        Film.Visibility=AnimationFrame.Visibility=Visibility.Collapsed;motionPath=null;
    }
    private void MediaError()
    {
        if(motionPath==null)return;
        StopMedia();options.MotionFile=null;ApplyAppearance();SaveOptions();
        if(!locked&&!preview)Say("Не удалось воспроизвести фон. Проверь формат и кодек.",true);
    }
    private bool MediaBackdrop()
    {
        var path=locked||profileStyle.background!=null?null:options.MotionFile;
        if(path!=motionPath){
            StopMedia();
            if(path!=null){
                motionPath=path;
                try{
                    if(!LocalMotion(path))throw new InvalidDataException();
                    if(path.EndsWith(".gif",StringComparison.OrdinalIgnoreCase)){
                        gifData=new MemoryStream(File.ReadAllBytes(path));
                        movie=System.Drawing.Image.FromStream(gifData);
                        if((long)movie.Width*movie.Height>4200000)throw new InvalidDataException();
                        frameCount=movie.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time);
                        frameTimes=movie.PropertyIdList.Contains(0x5100)?movie.GetPropertyItem(0x5100)?.Value:null;
                        frameIndex=0;FrameAdvance();
                    }else Film.Source=new Uri(path);
                }catch(Exception){MediaError();return false;}
            }
        }
        if(path==null)return false;
        bool play=IsVisible&&!mini&&WindowState!=WindowState.Minimized&&Motion;
        Film.Opacity=AnimationFrame.Opacity=.006*Math.Clamp(options.SceneLight,5,100);
        AnimationFrame.Visibility=movie!=null&&!mini?Visibility.Visible:Visibility.Collapsed;
        Film.Visibility=movie==null&&!mini?Visibility.Visible:Visibility.Collapsed;
        if(movie!=null){if(play&&frameCount>1)gifClock.Start();else gifClock.Stop();}
        else{
            Film.SpeedRatio=Math.Clamp(options.FlowSpeed,25,200)/100d;
            if(play)Film.Play();else Film.Pause();
        }
        return true;
    }
}
