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
    private void ComposeTimedMessage()
    {
        if(locked||options.Private||messageSending!=null)return;
        var account=store.ActiveIdentity()?.Id;
        if(account==null||!NightProfiles().Any(p=>p.Identity.Id==account)){
            Say("Сначала войди в свой профиль Codex и сохрани его в Vault.",true);return;
        }
        var win=TimerEditor(account,scheduledMessage);
        if(Present(win)==true&&!locked)RenderIfPilotPage();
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

    private Window TimerEditor(string account,TimedMessage? last)
    {
        var win=new Window{Owner=this,Width=620,Height=Math.Min(755,SystemParameters.WorkArea.Height-20),
            MinWidth=490,MinHeight=450,Title="Автопилот · Сообщение по таймеру",ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground,
            FontFamily=FontFamily,FontSize=14,Resources=Resources};
        var dock=new DockPanel{Margin=new Thickness(24,18,24,20)};win.Content=dock;
        var header=new StackPanel{Margin=new Thickness(0,0,0,14)};
        header.Children.Add(Caption("АВТОПИЛОТ    /    ОДИН РАЗ",11,Accent,true));
        header.Children.Add(Caption("Сообщение по таймеру",24,null,true));
        DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);
        var footer=new StackPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);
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
        Label("Текст сообщения");
        var text=new TextBox{Text=last?.Text??"",MinHeight=94,MaxHeight=144,Padding=new Thickness(10),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxLength=12000};
        panel.Children.Add(text);
        var images=last?.Images.ToList()??[];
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
                if(files.Concat(images).Sum(i=>i.Bytes.Length)>TimedMessage.MaxBytes)throw new InvalidDataException();
                images.AddRange(files);error.Text="";Draw();
            }catch(Exception ex) when(ex is not OutOfMemoryException){error.Text="Проверь изображения. До 6 файлов PNG или JPG, вместе до 12 МБ.";}
        },false,true);
        var imageRow=new DockPanel{Margin=new Thickness(0,8,0,0)};
        add.Margin=new Thickness(0,0,12,0);imageRow.Children.Add(add);imageRow.Children.Add(Caption("PNG, JPG   ·   до 6 файлов, всего 12 МБ",12,Subtle));
        panel.Children.Add(imageRow);panel.Children.Add(thumbs);Draw();
        Label("Когда отправить  ·  местное время");
        var when=new WrapPanel();panel.Children.Add(when);
        var date=new TextBox{Width=120,Height=36,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="ДД.ММ.ГГГГ"};
        var time=new TextBox{Width=76,Height=36,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="ЧЧ:ММ",Margin=new Thickness(6,0,10,0)};
        when.Children.Add(date);when.Children.Add(time);
        void Set(DateTime value){date.Text=value.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture);time.Text=value.ToString("HH:mm",CultureInfo.InvariantCulture);}
        Set(last?.Due.LocalDateTime??DateTime.Now.AddMinutes(15));
        foreach(var min in new[]{5,15,60})when.Children.Add(PageAction(min==60?"+1 ч":$"+{min} мин",()=>Set(DateTime.Now.AddMinutes(min)),false,true));
        var profile=NightProfiles().FirstOrDefault(p=>p.Identity.Id==account);
        Hint("Профиль отправки  ·  "+(profile==null?"Текущий":NameFor(profile)));
        Hint("Оставь Vault запущенным, можно в трее. При смене профиля отправка отменится. Если Vault закрыт, заблокирован или занят автопилотом дольше 5 минут после срока, сообщение пропустится.");
        Hint("Codex получит копии изображений и текст. Запрос расходует лимит. Режим чтения без изменения файлов.");
        buttons.Children.Add(PageAction("Запланировать",()=>{
            if(locked||options.Private||messageSending!=null)return;
            if(last!=null&&scheduledMessage!=last){error.Text="Срок уже прошёл. Закрой окно и проверь таймер.";return;}
            if(!Guid.TryParseExact(id,"D",out _)){error.Text="Выбери чат Codex.";return;}
            if(string.IsNullOrWhiteSpace(text.Text)){error.Text="Напиши сообщение.";return;}
            if(!DateTime.TryParseExact(date.Text.Trim()+" "+time.Text.Trim(),"dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var local)||!TimedMessage.ValidTime(local,out var due)||due<=DateTimeOffset.Now){
                error.Text="Укажи будущую дату и время в формате ДД.ММ.ГГГГ ЧЧ:ММ.";return;
            }
            var job=new TimedMessage(account,id!,title??"Чат",text.Text.Trim(),images.ToArray(),due);
            try{
                if(!TimedAccountValid(job)){error.Text="Профиль изменился. Открой таймер заново.";return;}
                if(!preview)job.Save(TimerFile);
                scheduledMessage=job;timerStatus=null;win.DialogResult=true;
            }catch(Exception ex) when(ex is not OutOfMemoryException){error.Text="Не удалось сохранить таймер. Проверь доступ к папке Vault.";}
        },true));
        return win;
    }
}
