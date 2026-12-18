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
            "Обзор показывает активный профиль. В Автопилоте можно запланировать сообщение с картинками. В разделе «Обучение» выбери тему для пошаговой подсказки.",
            "Посмотреть",()=>OpenExtra(6));
    }
    private void GuidePanel(string tag,string heading,string body,string next,Action? step,int? tour=null){
        var stack=new StackPanel();
        var header=new DockPanel();
        var progress=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        if(tour is int index){
            for(int i=0;i<(currentLesson?.Steps.Length??2);i++)progress.Children.Add(new Border{
                CornerRadius=new CornerRadius(2),Width=28,Height=4,Background=Accent,
                Opacity=i<=(currentLesson==null?index:lessonIndex)?1:.18,Margin=new Thickness(4,0,0,0)});
            DockPanel.SetDock(progress,Dock.Right);header.Children.Add(progress);
        }
        header.Children.Add(Caption(tag,13,Accent,true));stack.Children.Add(header);
        var title=Caption(T(heading),23,null,true);title.Margin=new Thickness(0,8,0,8);stack.Children.Add(title);
        var text=Caption(T(body),15,Subtle);text.TextWrapping=TextWrapping.Wrap;text.LineHeight=22;stack.Children.Add(text);
        if(tour!=null){
            tourHint=Caption("",14,null);tourHint.TextWrapping=TextWrapping.Wrap;tourHint.LineHeight=21;
            tourHint.Margin=new Thickness(0,10,0,0);stack.Children.Add(tourHint);
        }
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};
        if(currentLesson is {} lesson && lessonIndex>0){
            int back=lessonIndex-1;
            row.Children.Add(PageAction("Назад",()=>{CloseSurface();StartLesson(lesson,back);}));
        }
        else if(tour==1)row.Children.Add(PageAction("Назад",()=>{CloseSurface();Tour(0);}));
        else row.Children.Add(PageAction("Закрыть",CloseSurface));
        var go=PageAction(next,()=>{CloseSurface();step?.Invoke();},true);
        go.Margin=new Thickness(10,0,0,0);row.Children.Add(go);
        stack.Children.Add(row);Surface(stack,false,tour!=null);
        if(tour!=null)BeginTourFocus(tour.Value);
        go.Focus();
    }

    private void Tour(int n){
        if(locked||operation!=null||Overlay.IsVisible||mini)return;
        SetView(n==0);
        if(n==0){
            SummaryView.ScrollToTop();
            GuidePanel("1  /  2","Остаток лимитов",
                "Левое кольцо показывает остаток на 5 часов, правое — на неделю. Под процентами указано время сброса.",
                "Далее",()=>Tour(1),0);
        }else{
            GuidePanel("2  /  2","Профили",store.Data.Profiles.Count==0
                ?"Нажми «Добавить аккаунт» и войди через браузер. Профиль появится в списке слева."
                :ProfileList.Items.Count==0?"Список пуст. Проверь поиск и выбранную группу, чтобы увидеть профили."
                :"Выбери профиль слева, чтобы увидеть его лимиты и историю расхода.",
                "Готово",null,1);
        }
    }

    private TextBlock? tourHint;
    private Brush? priorShade;
    private int tourStep;
    private (Rect Primary,Rect Secondary,Size Bounds)? tourBounds;

    private void BeginTourFocus(int step){
        tourStep=step;
        priorShade=Overlay.Background;
        Overlay.Background=Brushes.Transparent;
        TourLayer.Visibility=Visibility.Visible;
        Sheet.Width=420;
        Sheet.HorizontalAlignment=HorizontalAlignment.Left;
        Sheet.VerticalAlignment=VerticalAlignment.Top;
        Sheet.RenderTransform=new TranslateTransform();
        Overlay.LayoutUpdated+=UpdateTourFocus;
        UpdateLayout();
        UpdateTourFocus(null,EventArgs.Empty);
    }

    private void EndTourFocus(){
        if(tourHint==null)return;
        Overlay.LayoutUpdated-=UpdateTourFocus;
        Workspace.IsHitTestVisible=true;
        Overlay.Background=priorShade;priorShade=null;
        TourLayer.Visibility=Visibility.Collapsed;
        TourOutline.Data=TourGlow.Data=TourShade.Data=null;
        tourBounds=null;tourHint=null;
        if(currentLesson!=null){currentLesson=null;MoreActions.IsChecked=previousAddMenu;}
    }

    private void UpdateTourFocus(object? sender,EventArgs args){
        if(tourHint==null||!Overlay.IsVisible||!Overlay.IsArrangeValid)return;
        var bounds=Overlay.RenderSize;
        Rect Highlight(FrameworkElement element,double padding){
            if(!element.IsVisible||element.ActualWidth<1||element.ActualHeight<1)return Rect.Empty;
            var rect=new Rect(element.TranslatePoint(new Point(),Overlay),element.RenderSize);
            rect.Inflate(padding,padding);
            if(element==DeckButton && rect.Bottom>SummaryView.TranslatePoint(new Point(0,SummaryView.ActualHeight),Overlay).Y)return Rect.Empty;
            rect.Intersect(new Rect(new Point(),bounds));
            return rect;
        }
        bool overview=tourStep==0;
        FrameworkElement target=overview?TourDials:store.Data.Profiles.Count==0?MoreActions:
            ProfileList.Items.Count==0?TourFilters:ProfileList;
        if(currentLesson!=null)target=currentLesson.Steps[lessonIndex].Target();
        var primary=Highlight(target,6);
        var secondary=currentLesson==null?Highlight(overview?DeckButton:Privacy,4):Rect.Empty;
        if(primary.IsEmpty)return;
        if(currentLesson!=null)overview=primary.Left>bounds.Width-primary.Right;
        var layout=(primary,secondary,bounds);
        if(tourBounds!=layout){
            tourBounds=layout;
            var cutouts=new GeometryGroup();
            cutouts.Children.Add(new RectangleGeometry(primary,16,16));
            if(!secondary.IsEmpty)cutouts.Children.Add(new RectangleGeometry(secondary,12,12));
            cutouts.Freeze();
            var shade=new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(new Rect(new Point(),bounds)),cutouts);
            shade.Freeze();
            TourShade.Data=shade;
            TourOutline.Data=TourGlow.Data=cutouts;
            tourHint.Visibility=secondary.IsEmpty?Visibility.Collapsed:Visibility.Visible;
            tourHint.Text=T(overview?"Кнопка рядом с сортировкой открывает редактор блоков обзора."
                :options.Private?"Кнопка «Показать» вверху вернёт имена и адреса почты."
                :"Кнопка «Скрыть» вверху прячет имена и адреса почты.");
            double room=overview?primary.Left:bounds.Width-primary.Right;
            Sheet.Width=Math.Clamp(room-44,300,420);
        }
        // Keep the card beside the primary target and below any toolbar highlight.
        double x=overview?primary.Left-Sheet.ActualWidth-22:primary.Right+22;
        double y=Math.Max(88,primary.Top+(primary.Height-Sheet.ActualHeight)/2);
        if(overview&&!secondary.IsEmpty)y=Math.Min(y,secondary.Top-Sheet.ActualHeight-20);
        if(currentLesson!=null && Math.Max(primary.Left,bounds.Width-primary.Right)<Sheet.ActualWidth+36){
            x=primary.Left+(primary.Width-Sheet.ActualWidth)/2;
            y=primary.Top>bounds.Height-primary.Bottom?primary.Top-Sheet.ActualHeight-20:primary.Bottom+20;
        }
        var offset=(TranslateTransform)Sheet.RenderTransform;
        offset.X=Math.Clamp(x-14,0,Math.Max(0,bounds.Width-Sheet.ActualWidth-28));
        offset.Y=Math.Clamp(y-14,0,Math.Max(0,bounds.Height-Sheet.ActualHeight-28));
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