using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexAccounts;

internal sealed record TimedImage(string Mime,byte[] Bytes);
internal sealed record PlannedStep(string Text,TimedImage[] Images,int DelayMinutes);
internal sealed record TimedMessage(string Account,string ThreadId,string Title,string Text,TimedImage[] Images,DateTimeOffset Due)
{
    // Missing in legacy timers. Never upgrade permissions during deserialization.
    public bool FullAccess { get; init; }
    public PlannedStep[] Next {get;init;}=[];
    public int CompletedSteps {get;init;}
    public bool ContinueAfterFailure {get;init;}
    public bool Held {get;init;}
    internal const int MaxSteps=16;
    internal TimedMessage Advance(DateTimeOffset finished,bool held)
    {
        var next=Next[0];
        return this with {Text=next.Text,Images=next.Images,Due=finished.AddMinutes(next.DelayMinutes),
            CompletedSteps=CompletedSteps+1,Next=Next[1..],Held=held};
    }
    internal const int MaxBytes=12*1024*1024;
    internal static readonly TimeSpan Grace=TimeSpan.FromMinutes(5);
    internal static bool ValidTime(DateTime local,out DateTimeOffset due)
    {
        local=DateTime.SpecifyKind(local,DateTimeKind.Unspecified);
        due=default;
        if(TimeZoneInfo.Local.IsInvalidTime(local)||TimeZoneInfo.Local.IsAmbiguousTime(local))return false;
        due=new DateTimeOffset(local);
        return true;
    }

    internal void Validate()
    {
        if(Next==null||CompletedSteps<0||CompletedSteps>=MaxSteps||Next.Length+CompletedSteps>=MaxSteps||
            Next.Any(s=>s==null||s.DelayMinutes is <0 or >1440||string.IsNullOrWhiteSpace(s.Text)||s.Text.Length>12000||
                s.Images==null||s.Images.Length>6||s.Images.Any(i=>i==null||i.Bytes is not {Length:>0}||i.Mime is not ("image/jpeg" or "image/png"))))
            throw new InvalidDataException();
        if(!Guid.TryParseExact(ThreadId,"D",out _)||string.IsNullOrWhiteSpace(Account)||
           string.IsNullOrWhiteSpace(Text)||Text.Length>12000||Images==null||Images.Length>6||
           Images.Any(i=>i==null||i.Bytes is not {Length:>0}||i.Mime is not ("image/jpeg" or "image/png"))||
           Images.Sum(i=>(long)i.Bytes.Length)+Next.SelectMany(s=>s.Images).Sum(i=>(long)i.Bytes.Length)>MaxBytes)throw new InvalidDataException();
    }

    internal void Save(string path)
    {
        Validate();
        var plain=JsonSerializer.SerializeToUtf8Bytes(this);
        try{AtomicFile.Write(path,ProtectedData.Protect(plain,"VaultTimer-v1"u8.ToArray(),DataProtectionScope.CurrentUser));}
        finally{CryptographicOperations.ZeroMemory(plain);}
    }

    internal static TimedMessage Read(string path)
    {
        if(new FileInfo(path).Length>20*1024*1024)throw new InvalidDataException();
        var plain=ProtectedData.Unprotect(File.ReadAllBytes(path),"VaultTimer-v1"u8.ToArray(),DataProtectionScope.CurrentUser);
        try{
            var value=JsonSerializer.Deserialize<TimedMessage>(plain)??throw new InvalidDataException();
            value.Validate();return value;
        }finally{CryptographicOperations.ZeroMemory(plain);}
    }
}

internal sealed class TimerTurnFailedException : InvalidOperationException { }
internal sealed class TimerPermissionsException : InvalidOperationException { }

internal sealed partial class CodexClient
{
    // Use a dedicated app-server and require a matching thread and turn. No typing into the foreground window.
    internal static async Task<string> SendTimedAsync(TimedMessage job,Func<bool> stillValid,Action accepted,CancellationToken token)
    {
        using var process=Start(Home,"app-server",true);
        using var kill=token.Register(()=>{try{Stop(process);}catch(Exception){}});
        var drain=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try{
            await Initialize(process,token);
            await Send(process,JsonSerializer.Serialize(new{method="thread/resume",id=71,@params=new{threadId=job.ThreadId,approvalPolicy="never",sandbox=job.FullAccess?"danger-full-access":"read-only"}}));
            var response=await Receive(process,71,token);
            return await SubmitTurn(job,response,stillValid,accepted,
                async line=>{await process.StandardInput.WriteLineAsync(line.AsMemory(),token);await process.StandardInput.FlushAsync(token);},
                ()=>process.StandardOutput.ReadLineAsync(token));
        }finally{Stop(process);await drain;}
    }

    internal static async Task<string> SubmitTurn(TimedMessage job,JsonElement resume,Func<bool> stillValid,Action accepted,
        Func<string,Task> send,Func<ValueTask<string?>> read)
    {
        job.Validate();
        if(resume.GetProperty("sandbox").GetProperty("type").GetString()!=(job.FullAccess?"dangerFullAccess":"readOnly")||
           resume.GetProperty("approvalPolicy").GetString()!="never")
            throw new TimerPermissionsException();
        var thread=resume.GetProperty("thread");
        if(thread.GetProperty("id").GetString()!=job.ThreadId||
           thread.GetProperty("status").GetProperty("type").GetString()!="idle")throw new InvalidOperationException();
        if(thread.TryGetProperty("turns",out var prior)&&prior.GetArrayLength()>0&&
           prior[prior.GetArrayLength()-1].GetProperty("status").GetString()=="inProgress")throw new InvalidOperationException();
        var input=new List<object>{new{type="text",text=job.Text}};
        foreach(var image in job.Images)
            input.Add(new{type="image",url="data:"+image.Mime+";base64,"+Convert.ToBase64String(image.Bytes)});
        var line=JsonSerializer.Serialize(new{method="turn/start",id=72,@params=new{threadId=job.ThreadId,input}});
        if(!stillValid())throw new InvalidOperationException();
        await send(line);
        string? turnId=null;
        while(await read() is string packet)
        {
            using var doc=JsonDocument.Parse(packet);
            var obj=doc.RootElement;
            if(obj.TryGetProperty("method",out var method))
            {
                if(obj.TryGetProperty("id",out var requestId)){
                    // A scheduled message never grants tool approvals or answers user questions.
                    await send(JsonSerializer.Serialize(new{id=requestId,error=new{code=-32601,message="No interactive approval available"}}));
                    continue;
                }
                if(method.GetString()!="turn/completed"||turnId==null)continue;
                var p=obj.GetProperty("params");
                var turn=p.GetProperty("turn");
                if(p.GetProperty("threadId").GetString()!=job.ThreadId||turn.GetProperty("id").GetString()!=turnId)continue;
                if(turn.GetProperty("status").GetString()=="failed")throw new TimerTurnFailedException();
                if(turn.GetProperty("status").GetString()!="completed")throw new InvalidOperationException();
                return turnId;
            }
            if(turnId!=null||!obj.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.Number||id.GetInt32()!=72)continue;
            turnId=obj.GetProperty("result").GetProperty("turn").GetProperty("id").GetString();
            if(string.IsNullOrEmpty(turnId))throw new InvalidDataException();
            accepted();
        }
        throw new EndOfStreamException();
    }
}

public sealed partial class MainWindow
{
    private TimerQueue? timers;
    private readonly Dictionary<Guid,(TimerEntry Entry,CancellationTokenSource Cancel)> sending=new();
    private readonly HashSet<Guid> acceptedTimers=new();
    private readonly Queue<(TimerEntry Entry,string Status)> timerHistory=new();
    private Guid? editingTimer;
    private string? timerWarning;
    private bool timerHistoryOpen;

    private void LoadTimedMessage()
    {
        if(preview)return;
        timers=new TimerQueue(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccounts"));
        try{
            if(timers.Load()>0)timerWarning="Часть таймеров не удалось прочитать. Проверь список.";
        }catch(Exception ex) when(ex is not OutOfMemoryException){timerWarning="Не удалось загрузить очередь. Проверь доступ к папке Vault.";}
    }

    private bool TimedAccountValid(TimedMessage job)=>store.ActiveIdentity()?.Id==job.Account &&
        store.Data.Profiles.Any(p=>p.Identity.Id==job.Account && p.Share?.Incoming!=true);

    private void CancelTimer(TimerEntry item)
    {
        try{
            if(timers?.Contains(item)!=true||sending.ContainsKey(item.Key))return;
            timers.Remove(item);
            PlannerChanged();
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Say("Не удалось удалить таймер. Проверь доступ к папке Vault.",true);}
    }

    private void TickTimedMessage(DateTimeOffset now)
    {
        if(preview||timers==null||timers.Count==0||shuttingDown||locked||options.PlannerPaused)return;
        var running=sending.Values.Select(x=>x.Entry.ThreadId).ToArray();
        timers.NoteWaiting(now,running,editingTimer);
        var due=timers.Due(now,running,operation!=null||night.Running,editingTimer).ToArray();
        foreach(var item in due){
            try{
                var job=timers.Read(item);
                if(now-job.Due>TimedMessage.Grace){
                    if(item.Total>1)timers.Put(job with {Held=true},item);
                    else timers.Remove(item);
                    FinishTimer(item,"Время пропущено. Сообщение не отправлено.");continue;
                }
                if(item.Total>1&&(!TimedAccountValid(job)||CodexState.FindThread(CodexClient.Home,job.ThreadId)==null)){
                    timers.Put(job with {Held=true},item);
                    FinishTimer(item,"Проверь профиль и чат. Сценарий приостановлен.");continue;
                }
                var remainder=timers.Begin(item,job);
                _=DispatchTimer(item,job,remainder);
            }catch(Exception ex) when(ex is not OutOfMemoryException){
                timers.Suspend(item);
                timerWarning="Ошибка чтения очереди. Проверь доступ к папке Vault и перезапусти приложение.";
                FinishTimer(item,"Ошибка файла. Отправка приостановлена до перезапуска.");
            }
        }
        if(due.Length>0)PlannerChanged();
    }

    private void FinishTimer(TimerEntry item,string status)
    {
        timerHistory.Enqueue((item,status));
        if(timerHistory.Count>20)timerHistory.Dequeue();
        if(!shuttingDown&&!locked)Notify($"Таймер Codex · {item.Due.LocalDateTime:HH:mm}",status);
    }

    private async Task DispatchTimer(TimerEntry item,TimedMessage job,TimerEntry? remainder)
    {
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        sending.Add(item.Key,(item,cts));
        bool advance=false;
        string result="Отправка не подтверждена. Проверь чат перед повтором.";
        try{
            if(!TimedAccountValid(job)){result="Изменился профиль. Сообщение не отправлено.";return;}
            if(CodexState.FindThread(CodexClient.Home,job.ThreadId)==null){result="Чат недоступен. Сообщение не отправлено.";return;}
            await CodexClient.SendTimedAsync(job,
                ()=>!locked&&!shuttingDown&&!night.Running&&operation==null&&!cts.IsCancellationRequested&&
                    DateTimeOffset.Now-job.Due<=TimedMessage.Grace&&TimedAccountValid(job),
                ()=>{acceptedTimers.Add(item.Key);cts.CancelAfter(TimeSpan.FromMinutes(30));PlannerChanged();},cts.Token);
            advance=true;result=item.Total>1&&remainder==null?"Сценарий завершён.":"Codex завершил ответ.";
        }catch(TimerTurnFailedException){
            advance=remainder!=null&&job.ContinueAfterFailure;
            result="Codex завершил шаг с ошибкой.";
        }catch(TimerPermissionsException){
            result="Codex не подтвердил выбранные права. Сообщение не отправлено.";
        }catch(Exception ex) when(ex is not OutOfMemoryException){
            if(acceptedTimers.Contains(item.Key))result="Codex принял сообщение. Проверь результат в чате.";
        }finally{
            if(remainder!=null){
                if(advance){
                    try{
                        timers!.Complete(remainder,job,DateTimeOffset.Now);
                        result+=" Следующий шаг в очереди.";
                    }catch(Exception ex) when(ex is not OutOfMemoryException){result+=" Не удалось сохранить время. Проверь сценарий.";}
                }else result+=" Следующий шаг приостановлен.";
            }
            sending.Remove(item.Key);acceptedTimers.Remove(item.Key);
            try{timers?.ReleaseWaiting(item.ThreadId,DateTimeOffset.Now,advance,editingTimer);}
            catch(Exception ex) when(ex is not OutOfMemoryException){timerWarning="Не удалось обновить очередь чата. Проверь время отправки.";}
            if(advance&&remainder==null&&item.Total>1)plannerSuccess=DateTimeOffset.Now;
            FinishTimer(item,result);
            if(!shuttingDown)PlannerChanged();
        }
    }

    private Border TimedMessageCard()
    {
        var panel=new StackPanel();
        var header=new DockPanel();
        var add=PageAction(Local("+  Сообщение","+  Message"),()=>ComposeTimedMessage(),true,true);
        var chain=PageAction(Local("Сценарий","Sequence"),()=>ComposeTimedMessage(null,true),false,true);
        chain.Visibility=options.Private?Visibility.Collapsed:Visibility.Visible;
        add.Visibility=options.Private?Visibility.Collapsed:Visibility.Visible;
        DockPanel.SetDock(add,Dock.Right);header.Children.Add(add);DockPanel.SetDock(chain,Dock.Right);header.Children.Add(chain);
        var head=new StackPanel{Margin=new Thickness(0,0,10,0)};
        head.Children.Add(Caption(Local("Очередь","Queue"),18,null,true));
        int pending=Waiting().Count();
        var hint=Caption(options.Private?Local("Чаты и текст скрыты. Для изменения отключи приватность.","Private mode hides messages. Turn it off to edit."):
            pending+sending.Count==0?Local("Выбери чат, текст, картинки и время. Запускать автопилот не нужно.","Choose a chat, message, pictures and time. No need to start Autopilot."):
            Local($"В очереди — {pending}    ·    В работе — {sending.Count}    ·    Время местное",$"Queued — {pending}    ·    Running — {sending.Count}    ·    Local time"),13,Subtle);
        hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new Thickness(0,4,0,0);
        head.Children.Add(hint);header.Children.Add(head);panel.Children.Add(header);timerAnchor=header;
        if(timerWarning!=null)panel.Children.Add(Caption(timerWarning,13,Brushes.Wheat));

        FrameworkElement Row(TimerEntry item,string? status)
        {
            var row=new DockPanel();
            var stamp=new StackPanel{Width=84,VerticalAlignment=VerticalAlignment.Center};
            var time=item.Due.LocalDateTime;
            stamp.Children.Add(Caption(item.Held?Local("Пауза","Held"):time.ToString("HH:mm"),16,item.Held?Brushes.Wheat:Accent,true));
            stamp.Children.Add(Caption(time.Date==DateTime.Today?Local("Сегодня","Today"):time.ToString("dd.MM.yy"),12,Subtle));
            row.Children.Add(stamp);
            if(status==null&&!options.Private){
                var controls=new StackPanel{Orientation=Orientation.Horizontal};
                controls.Children.Add(PageAction(Local("Изменить","Edit"),()=>ComposeTimedMessage(item),false,true));
                controls.Children.Add(PageAction(Local("Отменить","Cancel"),()=>CancelTimer(item),false,true));
                DockPanel.SetDock(controls,Dock.Right);row.Children.Add(controls);
            }
            var info=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
            var line=new DockPanel();
            if(!options.Private){
                var rights=Caption(item.FullAccess?Local("Полный доступ","Full access"):Local("Только чтение","Read-only"),
                    12,item.FullAccess?Brushes.Wheat:Subtle,true);
                rights.Margin=new Thickness(10,0,0,0);
                DockPanel.SetDock(rights,Dock.Right);line.Children.Add(rights);
            }
            if(item.Images>0&&!options.Private){
                var count=Caption(Local($"Фото · {item.Images}",$"Images · {item.Images}"),12,Subtle);
                DockPanel.SetDock(count,Dock.Right);line.Children.Add(count);
            }
            if(item.Total>1){
                var badge=Caption(Local($"Шаг {item.Step}/{item.Total}",$"Step {item.Step}/{item.Total}"),12,Accent,true);
                badge.Margin=new Thickness(0,0,9,0);line.Children.Add(badge);
            }
            line.Children.Add(Caption(options.Private?Local("Чат скрыт","Hidden chat"):item.Title,14,null,true));
            info.Children.Add(line);
            info.Children.Add(Caption(status??(item.Held&&!options.Private?Local("Проверь чат и назначь новое время","Check chat and reschedule"):options.Private?Local("Запланировано","Scheduled"):item.Preview),13,Subtle));
            row.Children.Add(info);
            return new Border{Child=row,BorderThickness=new Thickness(0,1,0,0),BorderBrush=(Brush)FindResource("Line"),
                Padding=new Thickness(0,9,0,6),Margin=new Thickness(0,4,0,0)};
        }

        if(pending+sending.Count>0){
            var rows=new StackPanel();
            foreach(var pair in sending.Values)rows.Children.Add(Row(pair.Entry,acceptedTimers.Contains(pair.Entry.Key)
                ?Local("Принято · ожидаем ответ","Accepted · waiting for a reply"):Local("Отправка…","Sending…")));
            foreach(var entry in Waiting())rows.Children.Add(Row(entry,null));
            panel.Children.Add(new ScrollViewer{Content=rows,Margin=new Thickness(0,8,0,0),MaxHeight=255,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        }
        if(timerHistory.Count>0){
            var history=PageAction(Local("История отправок","Delivery history")+$"  ·  {timerHistory.Count}  "+(timerHistoryOpen?"⌃":"⌄"),
                ()=>{timerHistoryOpen=!timerHistoryOpen;PlannerChanged();},false,true);
            history.HorizontalAlignment=HorizontalAlignment.Left;history.Margin=new Thickness(0,8,0,0);
            panel.Children.Add(history);
            if(timerHistoryOpen)foreach(var entry in timerHistory.Reverse())panel.Children.Add(Row(entry.Entry,entry.Status));
        }
        var tile=Tile(panel,new Thickness(18,15,16,15));tile.Margin=new Thickness(0,12,0,2);
        return tile;
    }
}
