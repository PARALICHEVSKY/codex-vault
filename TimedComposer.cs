using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    private void ComposeTimedMessage(TimerEntry? item=null,bool sequence=false)
    {
        if(locked||options.Private||timers==null)return;
        var account=store.ActiveIdentity()?.Id;
        if(account==null||!NightProfiles().Any(p=>p.Identity.Id==account)){
            Say("Сначала войди в свой профиль Codex и сохрани его в Vault.",true);return;
        }
        if(item!=null&&(!timers.Contains(item)||sending.ContainsKey(item.Key)))return;
        if(item!=null&&item.Account!=account){
            Say("Для изменения сообщения вернись в профиль, с которого оно запланировано.",true);return;
        }
        try{
            editingTimer=item?.Key;
            var win=TimerEditor(account,item==null?null:timers.Read(item),item,sequence);
            if(Present(win)==true&&!locked)PlannerChanged();
        }catch(Exception ex) when(ex is not OutOfMemoryException){Say("Не удалось открыть сообщение. Проверь доступ к очереди.",true);}
        finally{editingTimer=null;}
    }

    private static BitmapImage TimerThumb(byte[] bytes)
    {
        using var source=new MemoryStream(bytes);
        var img=new BitmapImage();
        img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
        img.StreamSource=source;img.DecodePixelWidth=128;img.EndInit();img.Freeze();
        return img;
    }

    private static TimedImage LoadTimerImage(string path)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <1 or >TimedMessage.MaxBytes)throw new InvalidDataException();
        var decoder=BitmapDecoder.Create(file,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        string mime=decoder switch{PngBitmapDecoder=>"image/png",JpegBitmapDecoder=>"image/jpeg",_=>throw new InvalidDataException()};
        var frame=decoder.Frames[0];
        if(frame.PixelWidth<1||frame.PixelHeight<1||(long)frame.PixelWidth*frame.PixelHeight>40000000||
            frame.PixelHeight>frame.PixelWidth*40)throw new InvalidDataException();
        file.Position=0;var bytes=new byte[file.Length];file.ReadExactly(bytes);
        _=TimerThumb(bytes);
        return new TimedImage(mime,bytes);
    }

    private Window TimerEditor(string account,TimedMessage? last,TimerEntry? item=null,bool sequence=false)
    {
        var win=new Window{Owner=this,Width=690,Height=Math.Min(910,SystemParameters.WorkArea.Height-20),
            MinWidth=490,MinHeight=450,Title="Планировщик · Codex Vault",ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground,
            FontFamily=FontFamily,FontSize=14,Resources=Resources};
        var dock=new DockPanel{Margin=new Thickness(24,18,24,20)};win.Content=dock;
        var header=new StackPanel{Margin=new Thickness(0,0,0,14)};
        header.Children.Add(Caption(Local("ПЛАНИРОВЩИК    /    CODEX","PLANNER    /    CODEX"),11,Accent,true));
        var heading=Caption("",24,null,true);header.Children.Add(heading);
        DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);
        var footer=new StackPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);
        var accessPanel=new StackPanel();
        var accessRow=new DockPanel();
        var full=new CheckBox{Style=(Style)FindResource("Switch"),IsChecked=last?.FullAccess??true,
            VerticalAlignment=VerticalAlignment.Center,ToolTip=Local("Полный доступ для всех шагов","Full access for all steps")};
        NameScope.SetNameScope(win,new NameScope());win.RegisterName("FullAccessSwitch",full);
        System.Windows.Automation.AutomationProperties.SetName(full,(string)full.ToolTip);
        DockPanel.SetDock(full,Dock.Right);accessRow.Children.Add(full);
        var mode=Caption("",15,null,true);mode.VerticalAlignment=VerticalAlignment.Center;
        accessRow.Children.Add(mode);accessPanel.Children.Add(accessRow);
        var warning=Caption("",13,Subtle);warning.TextWrapping=TextWrapping.Wrap;
        warning.Margin=new Thickness(0,4,0,0);warning.LineHeight=18;accessPanel.Children.Add(warning);
        void ShowAccess(){
            bool enabled=full.IsChecked==true;
            mode.Text=enabled?Local("Полный доступ","Full access"):Local("Только чтение","Read-only");
            mode.Foreground=enabled?Brushes.Wheat:Foreground;
            warning.Text=enabled
                ?Local("Без подтверждения Codex сможет менять и удалять файлы даже вне проекта, запускать команды и обращаться к сети.",
                       "Codex can change or delete files even outside the project, run commands and access the network without confirmation.")
                :Local("Codex сможет изучать файлы и отвечать в чате без изменения файлов проекта.",
                       "Codex can inspect files and reply in chat without editing project files.");
        }
        full.Checked+=(_,_)=>ShowAccess();full.Unchecked+=(_,_)=>ShowAccess();ShowAccess();
        var accessTile=Tile(accessPanel,new Thickness(12,9,12,10));accessTile.Margin=new Thickness(0,0,0,10);
        footer.Children.Add(accessTile);
        var error=Caption("",13,Brushes.LightSalmon);error.TextWrapping=TextWrapping.Wrap;footer.Children.Add(error);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        footer.Children.Add(buttons);
        var cancel=PageAction("Отмена",()=>win.DialogResult=false);cancel.IsCancel=true;buttons.Children.Add(cancel);
        var panel=new StackPanel{Margin=new Thickness(0,0,10,0)};
        dock.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        void Label(string value){
            var t=Caption(value,14,null,true);t.Margin=new Thickness(0,10,0,6);panel.Children.Add(t);
        }
        void Hint(string value){
            var t=Caption(value,13,Subtle);t.Margin=new Thickness(0,6,0,0);t.TextWrapping=TextWrapping.Wrap;t.LineHeight=19;panel.Children.Add(t);
        }
        var id=last?.ThreadId;var title=last?.Title;
        Label("Чат Codex");
        var target=new DockPanel();
        var titleText=Caption(title??"Чат не выбран",14,Accent,true);
        var pick=PageAction("Выбрать чат",()=>{
            var threads=preview?pilotThreadsHook?.Invoke()??[]:CodexState.ReadThreads(CodexClient.Home,200);
            var dialog=NightChatDialog(threads,(thread,_)=>{
                if(thread==null)return;
                id=thread.Id;title=thread.Title;titleText.Text=title;error.Text="";
            },true,id);
            dialog.Owner=win;dialog.ShowDialog();
        },false,true);
        DockPanel.SetDock(pick,Dock.Right);target.Children.Add(pick);target.Children.Add(titleText);
        var card=Tile(target,new Thickness(12,9,10,9));card.Margin=new Thickness(0);panel.Children.Add(card);
        Label("Старт  ·  местное время");
        var when=new WrapPanel();panel.Children.Add(when);
        var date=new TextBox{Width=120,Height=36,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="ДД.ММ.ГГГГ"};
        var time=new TextBox{Width=76,Height=36,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="ЧЧ:ММ",Margin=new Thickness(6,0,10,0)};
        when.Children.Add(date);when.Children.Add(time);
        void Set(DateTime value){date.Text=value.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture);time.Text=value.ToString("HH:mm",CultureInfo.InvariantCulture);}
        Set(last!=null&&!last.Held&&last.Due>DateTimeOffset.Now?last.Due.LocalDateTime:DateTime.Now.AddMinutes(15));
        foreach(var min in new[]{5,15,60})when.Children.Add(PageAction(min==60?"+1 ч":$"+{min} мин",()=>Set(DateTime.Now.AddMinutes(min)),false,true));
        var profile=NightProfiles().FirstOrDefault(p=>p.Identity.Id==account);
        Hint("Профиль отправки  ·  "+(profile==null?"Текущий":NameFor(profile)));
        var steps=new List<(Border Card,TextBox Text,List<TimedImage> Files,TextBox Delay,TextBlock Index,StackPanel Gap,Button Up,Button Down,Button Remove)>();
        var stageList=new StackPanel();panel.Children.Add(stageList);
        var completed=last?.CompletedSteps??0;
        var skip=new CheckBox{Content=Local("Продолжить после подтверждённой ошибки шага","Continue after a confirmed step error"),
            Foreground=Foreground,IsChecked=last?.ContinueAfterFailure==true,Margin=new Thickness(0,12,0,0)};
        Button plus=null!;
        plus=PageAction(Local("+  Добавить шаг","+  Add step"),()=>AddStep(null,true),false,true);
        plus.HorizontalAlignment=HorizontalAlignment.Left;plus.Margin=new Thickness(0,10,0,0);panel.Children.Add(plus);
        panel.Children.Add(skip);
        void ArrangeSteps(){
            stageList.Children.Clear();
            heading.Text=steps.Count+completed>1?Local("Сценарий","Sequence")+$"  ·  {steps.Count+completed}":Local("Сообщение по таймеру","Scheduled message");
            skip.Visibility=steps.Count>1?Visibility.Visible:Visibility.Collapsed;
            plus.IsEnabled=steps.Count+completed<TimedMessage.MaxSteps;
            for(int i=0;i<steps.Count;i++){
                var step=steps[i];
                step.Index.Text=Local("Шаг ","Step ")+(i+1+completed).ToString("00");
                step.Gap.Visibility=i==0?Visibility.Collapsed:Visibility.Visible;
                step.Up.IsEnabled=i>0;step.Down.IsEnabled=i+1<steps.Count;step.Remove.IsEnabled=steps.Count>1;
                stageList.Children.Add(step.Card);
            }
        }
        void AddStep(PlannedStep? seed,bool focus=false){
            var body=new StackPanel();
            var tile=Tile(body,new Thickness(12,9,12,12));tile.Margin=new Thickness(0,10,0,0);
            var row=new DockPanel{Margin=new Thickness(0,0,0,7)};body.Children.Add(row);
            var label=Caption("",14,Accent,true);label.Margin=new Thickness(0,0,12,0);row.Children.Add(label);
            var delay=new TextBox{Width=64,Height=36,Padding=new Thickness(7,4,7,4),VerticalContentAlignment=VerticalAlignment.Center,MaxLength=4,Text=(seed?.DelayMinutes??0).ToString()};
            var gap=new StackPanel{Orientation=Orientation.Horizontal};
            gap.Children.Add(Caption(Local("Пауза  ","Wait  "),12,Subtle));gap.Children.Add(delay);gap.Children.Add(Caption(Local("  мин","  min"),12,Subtle));
            row.Children.Add(gap);
            int Index()=>steps.FindIndex(x=>x.Card==tile);
            void Move(int target){
                int i=Index();if(i<0||target<0||target>=steps.Count||i==target)return;
                var entry=steps[i];steps.RemoveAt(i);steps.Insert(target,entry);ArrangeSteps();tile.BringIntoView();
            }
            Button Tool(string name,string hint,Action run){
                var button=PageAction(name,run,false,true);button.ToolTip=hint;
                button.Padding=new Thickness(9,0,9,0);button.Height=30;DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);return button;
            }
            var removeStep=Tool("×",Local("Удалить шаг","Remove step"),()=>{if(steps.Count>1){steps.RemoveAt(Index());ArrangeSteps();}});
            var down=Tool("↓",T("Вниз"),()=>Move(Index()+1));var up=Tool("↑",T("Вверх"),()=>Move(Index()-1));
            var handle=Caption("⠿",19,Subtle);handle.Cursor=System.Windows.Input.Cursors.SizeNS;
            handle.HorizontalAlignment=HorizontalAlignment.Right;handle.Margin=new Thickness(0,0,8,0);
            handle.ToolTip=Local("Перетащи шаг вверх или вниз","Drag to reorder");row.Children.Add(handle);
            handle.MouseLeftButtonDown+=(_,e)=>{handle.CaptureMouse();tile.Opacity=.65;e.Handled=true;};
            handle.LostMouseCapture+=(_,_)=>tile.Opacity=1;
            handle.MouseLeftButtonUp+=(_,e)=>{
                if(!handle.IsMouseCaptured)return;
                var y=e.GetPosition(stageList).Y;handle.ReleaseMouseCapture();
                if(y<0||y>stageList.ActualHeight)return;
                Move(steps.FindIndex(x=>y<x.Card.TranslatePoint(new Point(0,x.Card.ActualHeight),stageList).Y));
            };
            var text=new TextBox{Text=seed?.Text??"",Height=double.NaN,MinHeight=68,MaxHeight=144,Padding=new Thickness(10),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxLength=12000};
            body.Children.Add(text);
            var images=seed?.Images.ToList()??[];
            var thumbs=new WrapPanel{Margin=new Thickness(0,6,0,0)};
            void Draw(){
                thumbs.Children.Clear();
                foreach(var item in images){
                    var picture=new Image{Source=TimerThumb(item.Bytes),Width=70,Height=54,Stretch=Stretch.UniformToFill,ClipToBounds=true};
                    var remove=PageAction("",()=>{images.Remove(item);Draw();},false);
                    remove.Content=picture;remove.Height=64;remove.Padding=new Thickness(4);remove.Margin=new Thickness(0,0,6,4);
                    remove.ToolTip="Убрать изображение";thumbs.Children.Add(remove);
                }
            }
            var add=PageAction("+  Изображения",()=>{
                var picker=new OpenFileDialog{Multiselect=true,Filter="Изображения|*.png;*.jpg;*.jpeg"};
                if(picker.ShowDialog(win)!=true)return;
                try{
                    if(images.Count+picker.FileNames.Length>6)throw new InvalidDataException();
                    var files=picker.FileNames.Select(LoadTimerImage).ToList();
                    if(files.Concat(steps.SelectMany(x=>x.Files)).Sum(i=>(long)i.Bytes.Length)>TimedMessage.MaxBytes)throw new InvalidDataException();
                    images.AddRange(files);error.Text="";Draw();
                }catch(Exception ex) when(ex is not OutOfMemoryException){error.Text="Проверь изображения. До 6 файлов PNG или JPG, вместе до 12 МБ.";}
            },false,true);
            var imageRow=new DockPanel{Margin=new Thickness(0,8,0,0)};
            add.Margin=new Thickness(0,0,12,0);imageRow.Children.Add(add);imageRow.Children.Add(Caption("До 6 на шаг  ·  12 МБ на сценарий",12,Subtle));
            body.Children.Add(imageRow);body.Children.Add(thumbs);Draw();
            steps.Add((tile,text,images,delay,label,gap,up,down,removeStep));ArrangeSteps();
            if(focus){text.Focus();text.BringIntoView();}
        }
        AddStep(last==null?null:new PlannedStep(last.Text,last.Images,0));
        if(last!=null)foreach(var step in last.Next)AddStep(step);
        if(sequence&&last==null)AddStep(null);
        if(last?.Held==true)Hint(Local("Сценарий был остановлен. Проверь предыдущий ответ перед назначением нового времени.",
                                       "The sequence was halted. Review the chat before scheduling a new start."));
        Hint(Local("Пауза отсчитывается от конца прошлого ответа. При потере связи сценарий остановится. Запросы расходуют лимит.",
                   "Each delay starts after the previous reply. Lost connections halt the sequence. Requests use quota."));
        Hint(Local("Оставь Vault в трее с этим профилем. Права внизу действуют на все шаги.",
                   "Keep Vault running with this profile. Permissions below apply to every step."));
        buttons.Children.Add(PageAction(item==null?"Запланировать":"Сохранить",()=>{
            if(locked||options.Private||timers==null)return;
            if(item!=null&&!timers.Contains(item)){error.Text="Срок уже прошёл. Закрой окно и проверь таймер.";return;}
            if(!Guid.TryParseExact(id,"D",out _)){error.Text="Выбери чат Codex.";return;}
            var plan=new List<PlannedStep>();
            foreach(var step in steps){
                int delay=0;
                if(string.IsNullOrWhiteSpace(step.Text.Text)){
                    error.Text=step.Index.Text+" — напиши сообщение.";step.Text.Focus();step.Text.BringIntoView();return;
                }
                if(plan.Count>0&&(!int.TryParse(step.Delay.Text,out delay)||delay is <0 or >1440)){
                    error.Text=step.Index.Text+" — пауза от 0 до 1440 минут.";step.Delay.Focus();step.Delay.BringIntoView();return;
                }
                plan.Add(new(step.Text.Text.Trim(),step.Files.ToArray(),delay));
            }
            if(!DateTime.TryParseExact(date.Text.Trim()+" "+time.Text.Trim(),"dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var local)||!TimedMessage.ValidTime(local,out var due)||due<=DateTimeOffset.Now){
                error.Text="Укажи будущую дату и время в формате ДД.ММ.ГГГГ ЧЧ:ММ.";return;
            }
            var job=new TimedMessage(account,id!,title??"Чат",plan[0].Text,plan[0].Images,due){
                FullAccess=full.IsChecked==true,Next=plan.Skip(1).ToArray(),CompletedSteps=completed,ContinueAfterFailure=skip.IsChecked==true};
            try{
                if(!TimedAccountValid(job)){error.Text="Профиль изменился. Открой таймер заново.";return;}
                timers.Put(job,item);
                win.DialogResult=true;
            }catch(Exception ex) when(ex is not OutOfMemoryException){error.Text="Не удалось сохранить таймер. Проверь доступ к папке Vault.";}
        },true));
        return win;
    }
}
