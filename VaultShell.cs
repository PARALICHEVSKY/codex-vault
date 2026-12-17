using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Runtime.InteropServices;
using System.IO;
using Microsoft.Win32;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    private readonly WindowChrome frame=new(){GlassFrameThickness=new Thickness(0),UseAeroCaptionButtons=false,CornerRadius=new CornerRadius(0),ResizeBorderThickness=new Thickness(6)};
    private double scaleFactor=1;
    private double EffectiveWidth=>(ActualWidth>0?ActualWidth:Width)/scaleFactor;
    private double EffectiveHeight=>(ActualHeight>0?ActualHeight:Height)/scaleFactor;
    private void FitScale(){
        var scale=mini||locked?1:Math.Max(.75,Math.Min(Math.Clamp(options.UiScale,75,150)/100d,Math.Min(ActualWidth/930,ActualHeight/610)));
        if(ActualWidth<1||ActualHeight<1)scale=1;
        if(scaleFactor!=scale){
            scaleFactor=scale;Stage.LayoutTransform=scale==1?Transform.Identity:new ScaleTransform(scale,scale);
        }
        var chrome=mini||locked?null:frame;
        if(WindowChrome.GetWindowChrome(this)!=chrome)WindowChrome.SetWindowChrome(this,chrome);
        frame.CaptionHeight=Math.Max(0,70*scale-6);
        Stage.Margin=WindowState==WindowState.Maximized&&chrome!=null?new Thickness(7):new Thickness(0);
    }
    private void MinimizeVault(object sender,RoutedEventArgs e)=>SystemCommands.MinimizeWindow(this);
    private void MaximizeVault(object sender,RoutedEventArgs e){
        if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);else SystemCommands.MaximizeWindow(this);
    }
    private void CloseVault(object sender,RoutedEventArgs e)=>Close();
    private const string Defaults="FDAKWPRILM";
    private readonly Dictionary<Button,string> hints=new();
    private void SetupShell(){
        if(options.KeyMap is not {Length:10} map||map.Distinct().Count()!=Defaults.Length||map.Any(c=>c<'A'||c>'Z'))options.KeyMap=Defaults;
        foreach(var ctrl in new FrameworkElement[]{Fold,Commands,OpenAction,Bell,ActionStrip,CaptionKeys,Overlay})WindowChrome.SetIsHitTestVisibleInChrome(ctrl,true);
        LocalizeXaml();
        foreach(var b in ActionStrip.Children.OfType<Button>().Append(Commands))
            if(b.ToolTip is string tip)hints[b]=StaticLabels.Values.FirstOrDefault(x=>T(x)==tip)??tip;
        ApplyHints();FitScale();
        StateChanged+=(_,_)=>{MaxKey.Content=WindowState==WindowState.Maximized?"\uE923":"\uE922";MaxKey.ToolTip=WindowState==WindowState.Maximized?"Восстановить":"Развернуть";FitScale();};
    }
    private void StartShell(){
        if(options.GlobalCommands&&!GlobalKey(true)){
            options.GlobalCommands=false;SaveOptions();Say("Ctrl+Alt+K уже занято. Открой команды из Vault.",true);
        }
        if(Motion&&!locked){
            OrbitLogo.BeginAnimation(VaultArt.ShineProperty,Glide(0,1,580));
            Fade(BrandPanel);
        }
        IsVisibleChanged+=(_,_)=>{if(IsVisible)Dispatcher.InvokeAsync(()=>Welcome());};
        Dispatcher.InvokeAsync(()=>Welcome(),System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
    private void StopShell(){GlobalKey(false);if(keySource is {IsDisposed:false})keySource.RemoveHook(KeyMessage);}
    private void ApplyHints(){
        foreach(var item in hints){
            var tip=item.Key==Privacy?(options.Private?"Показать имена и почту":"Скрыть имена и почту")+" · Ctrl+P":item.Value;
            item.Key.ToolTip=ShortcutLabel(T(tip));
        }
    }
    private string ShortcutLabel(string value)=>System.Text.RegularExpressions.Regex.Replace(value,@"Ctrl\s*\+\s*([A-Z])\b",m=>{
        int index=Defaults.IndexOf(m.Groups[1].Value[0]);return index<0?m.Value:"Ctrl+"+options.KeyMap[index];
    });
    private Key MappedKey(Key physical){
        if(physical<Key.A||physical>Key.Z)return physical;
        int n=options.KeyMap.IndexOf((char)('A'+(physical-Key.A)));
        return n<0?Key.None:(Key)((int)Key.A+Defaults[n]-'A');
    }
    private void ShortcutControls(SectionDialog dialog){
        var pageKeys=dialog.AddPage("Клавиши","\uE765");
        var groupKeys=GroupPanel(pageKeys,"Сочетания внутри Vault");
        Note(groupKeys,"Нажми на сочетание и введи латинскую букву. Занятые сочетания поменяются местами. Esc отменяет ввод. C, V, X, Z и Y оставлены для редактирования.");
        string[] labels=["Поиск","Обзор и профиль","Активность","Палитра команд","Виджет","Скрыть имена и почту","Обновить","Диагностика","Блокировка","Мини-режим"];
        var buttons=new List<Button>();
        void RefreshKeys(){
            for(int i=0;i<buttons.Count;i++)buttons[i].Content="Ctrl+"+options.KeyMap[i];
            ApplyHints();SaveOptions();
        }
        for(int i=0;i<labels.Length;i++){
            int pos=i;
            var row=new DockPanel{Margin=new Thickness(0,3,0,3)};
            var b=PageAction("Ctrl+"+options.KeyMap[i],()=>{},false,true);b.Width=100;
            b.Click+=(_,_)=>{b.Content="…";b.Focus();};
            b.LostKeyboardFocus+=(_,_)=>b.Content="Ctrl+"+options.KeyMap[pos];
            b.PreviewKeyDown+=(_,e)=>{
                if(!Equals(b.Content,"…"))return;
                e.Handled=true;
                if(e.Key==Key.Escape){RefreshKeys();return;}
                if(e.Key<Key.A||e.Key>Key.Z)return;
                char next=(char)('A'+(e.Key-Key.A));
                if("CVXZY".Contains(next)){b.Content="Ctrl+"+options.KeyMap[pos];return;}
                var text=options.KeyMap.ToCharArray();int old=Array.IndexOf(text,next);
                if(old>=0)text[old]=text[pos];
                text[pos]=next;options.KeyMap=new string(text);RefreshKeys();
            };
            buttons.Add(b);DockPanel.SetDock(b,Dock.Right);row.Children.Add(b);row.Children.Add(Caption(labels[i]));groupKeys.Children.Add(row);
        }
        groupKeys.Children.Add(PageAction("Сбросить",()=>{options.KeyMap=Defaults;RefreshKeys();},false,true));
    }
    [DllImport("user32.dll")]private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")]private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    private HwndSource? keySource;
    private bool registeredKey;
    private const int GlobalId=0x5C21;
    private bool GlobalKey(bool on){
        if(preview||registeredKey==on)return true;
        if(!on){if(keySource is {IsDisposed:false})UnregisterHotKey(keySource.Handle,GlobalId);registeredKey=false;return true;}
        if(keySource==null){keySource=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);keySource?.AddHook(KeyMessage);}
        return registeredKey=keySource!=null&&RegisterHotKey(keySource.Handle,GlobalId,0x4003,0x4B);
    }
    private IntPtr KeyMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled){
        if(msg==0x312&&wp.ToInt32()==GlobalId){
            handled=true;
            Dispatcher.InvokeAsync(()=>{
                if(locked||operation!=null||!IsEnabled||shuttingDown)return;
                if(!IsVisible||WindowState==WindowState.Minimized||mini)ShowManager();else Activate();
                OpenCommands(this,new());
            });
        }
        return IntPtr.Zero;
    }
    private void Welcome(bool force=false){
        string version=LocalRelease.Current.ToString();
        if(preview||locked||mini||!IsVisible||!IsEnabled||WindowState==WindowState.Minimized||Overlay.IsVisible||operation!=null||
            (!force&&options.LastWelcome==version))return;
        bool first=options.LastWelcome==null&&store.Data.Profiles.Count==0;
        options.LastWelcome=version;SaveOptions();
        if(first&&!force){Tour(0);return;}
        GuidePanel("Codex Vault   /   "+version,"Что нового",
            "Vault установлен в Windows. Открывай его из меню «Пуск». Профили, история и настройки остались в прежней папке.",
            "Посмотреть",()=>Tour(0));
    }
    private void GuidePanel(string tag,string heading,string body,string next,Action step){
        heading=T(heading);body=T(body);
        var stack=new StackPanel();
        stack.Children.Add(Caption(tag,13,Accent,true));
        var title=Caption(heading,24,null,true);title.Margin=new Thickness(0,8,0,8);stack.Children.Add(title);
        var text=Caption(body,15,Subtle);text.TextWrapping=TextWrapping.Wrap;text.LineHeight=23;stack.Children.Add(text);
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};
        row.Children.Add(PageAction("Закрыть",CloseSurface));
        var go=PageAction(next,()=>{CloseSurface();step();},true);go.Margin=new Thickness(10,0,0,0);row.Children.Add(go);
        stack.Children.Add(row);Surface(stack,false);go.Focus();
    }
    private void Tour(int n){
        if(locked||operation!=null||Overlay.IsVisible||mini)return;
        SetView(n!=1);
        var step=n switch{
            0=>("Твой обзор","Два кольца показывают остаток за пять часов и неделю. Кнопка рядом с сортировкой открывает редактор блоков.","Далее"),
            1=>("Профили","В списке слева выбери профиль, чтобы увидеть его замеры. «Скрыть» заменяет личные данные и размывает подписи.","Далее"),
            _=>("Быстрые действия",ShortcutLabel("Нажми Ctrl+K для поиска команд. В настройках виджета выбери Vault Island и включи показ поверх окон."),"Попробовать")
        };
        GuidePanel($"{n+1}   /   3",step.Item1,step.Item2,step.Item3,()=>{if(n==2)OpenCommands(this,new());else Tour(n+1);});
    }
    private void DemoPicture(){
        if(preview||locked)return;
        var owner=OwnedWindows.OfType<SectionDialog>().FirstOrDefault(w=>w.IsVisible) as Window??this;
        var picker=new SaveFileDialog{Filter="PNG|*.png",FileName="Vault-demo-1920x1080.png",AddToRecent=false};
        if(picker.ShowDialog(owner)!=true||locked)return;
        try{RenderDemo(picker.FileName,Preset(),options.English);MessageBox.Show(owner,"Демо-снимок сохранён.");}
        catch(Exception ex) when(ex is not OutOfMemoryException){MessageBox.Show(owner,"Не удалось сохранить снимок.");}
    }
    private static void RenderDemo(string dest,ThemePreset theme,bool english){
        var tmp=Directory.CreateTempSubdirectory("VaultDemo-");
        MainWindow? demo=null;
        try{
            var fake=new AccountStore(Path.Combine(tmp.FullName,"home"),new Vault(tmp.FullName),()=>false);
            string[] names=english?["Studio","Personal","Research","Design","Archive","Workshop"]:["Студия","Личный","Исследования","Дизайн","Архив проектов","Мастерская"];
            for(int i=0;i<names.Length;i++){
                var mock=App.Example("sample"+i,"demo"+i+"@example.test","plus");
                if(i==1)AtomicFile.Write(fake.AuthPath,mock);
                fake.Save(mock,names[i],new(new(93-16*i,300,DateTimeOffset.Now.AddMinutes(70+i*21)),new(85-9*i,10080,DateTimeOffset.Now.AddDays(2+i*.55)),DateTimeOffset.Now));
            }
            demo=new MainWindow(fake,new CodexClient(Path.Combine(tmp.FullName,"scratch")),true){WindowStartupLocation=WindowStartupLocation.Manual,
                ShowInTaskbar=false,ShowActivated=false,Left=-16000,Top=-16000,Width=1920,Height=1080};
            foreach(var p in fake.Data.Profiles){
                var days=p.History;
                if(days==null)continue;
                for(int i=6;i>=0;i--)days.Add(new UsageDay(DateOnly.FromDateTime(DateTime.Today.AddDays(-i)),new[]{12,21,30,17,26,8,14}[i],i+4,3600+i*77));
            }
            demo.Show();demo.UsePreset(theme);demo.SetView(true);demo.SetLanguage(english);demo.UpdateLayout();
            demo.Stage.Measure(new Size(1920,1080));demo.Stage.Arrange(new Rect(0,0,1920,1080));demo.Stage.UpdateLayout();
            App.SavePreview(demo.Stage,dest);
        }finally{
            demo?.Close();
            try{tmp.Delete(true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}