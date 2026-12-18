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
internal sealed record TimedMessage(string Account,string ThreadId,string Title,string Text,TimedImage[] Images,DateTimeOffset Due)
{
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
        if(!Guid.TryParseExact(ThreadId,"D",out _)||string.IsNullOrWhiteSpace(Account)||
           string.IsNullOrWhiteSpace(Text)||Text.Length>12000||Images==null||Images.Length>6||
           Images.Any(i=>i==null||i.Bytes is not {Length:>0}||i.Mime is not ("image/jpeg" or "image/png"))||
           Images.Sum(i=>(long)i.Bytes.Length)>MaxBytes)throw new InvalidDataException();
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
        if(new FileInfo(path).Length>18*1024*1024)throw new InvalidDataException();
        var plain=ProtectedData.Unprotect(File.ReadAllBytes(path),"VaultTimer-v1"u8.ToArray(),DataProtectionScope.CurrentUser);
        try{
            var value=JsonSerializer.Deserialize<TimedMessage>(plain)??throw new InvalidDataException();
            value.Validate();return value;
        }finally{CryptographicOperations.ZeroMemory(plain);}
    }
}

internal sealed partial class CodexClient
{
    // Use a dedicated app-server and require a matching thread and turn. No typing into the foreground window.
    internal static async Task SendTimedAsync(TimedMessage job,Func<bool> stillValid,Action accepted,CancellationToken token)
    {
        using var process=Start(Home,"app-server",true);
        using var kill=token.Register(()=>{try{Stop(process);}catch(Exception){}});
        var drain=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try{
            await Initialize(process,token);
            await Send(process,JsonSerializer.Serialize(new{method="thread/resume",id=71,@params=new{threadId=job.ThreadId,approvalPolicy="never",sandbox="read-only"}}));
            var response=await Receive(process,71,token);
            await SubmitTurn(job,response,stillValid,accepted,
                async line=>{await process.StandardInput.WriteLineAsync(line.AsMemory(),token);await process.StandardInput.FlushAsync(token);},
                ()=>process.StandardOutput.ReadLineAsync(token));
        }finally{Stop(process);await drain;}
    }

    internal static async Task SubmitTurn(TimedMessage job,JsonElement resume,Func<bool> stillValid,Action accepted,
        Func<string,Task> send,Func<ValueTask<string?>> read)
    {
        job.Validate();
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
                if(turn.GetProperty("status").GetString()!="completed")throw new InvalidOperationException();
                return;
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
    private TimedMessage? scheduledMessage;
    private CancellationTokenSource? messageSending;
    private string? timerStatus;
    private static string TimerFile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccounts","timed-message.bin");
    private void LoadTimedMessage()
    {
        if(preview||!File.Exists(TimerFile))return;
        try{scheduledMessage=TimedMessage.Read(TimerFile);}
        catch(Exception ex) when(ex is not OutOfMemoryException){timerStatus="Не удалось прочитать таймер. Создай его заново.";}
    }

    private bool TimedAccountValid(TimedMessage job)=>store.ActiveIdentity()?.Id==job.Account &&
        store.Data.Profiles.Any(p=>p.Identity.Id==job.Account && p.Share?.Incoming!=true);

    private bool ClearTimedMessage()
    {
        try{if(!preview)File.Delete(TimerFile);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Say("Не удалось удалить таймер. Проверь доступ к папке Vault.",true);return false;}
        scheduledMessage=null;return true;
    }

    private static bool WaitForTimer(TimedMessage job,DateTimeOffset now,bool busy)=>
        now<job.Due || (busy && now-job.Due<=TimedMessage.Grace);

    private async void TickTimedMessage(DateTimeOffset now)
    {
        if(preview||scheduledMessage is not {} job||messageSending!=null||shuttingDown||locked)return;
        if(WaitForTimer(job,now,operation!=null||!IsEnabled||night.Running))return;
        // Consume before dispatch. A crash or lost response must never replay a prompt.
        if(!ClearTimedMessage()){timerStatus="Ошибка хранилища. Проверь таймер.";scheduledMessage=null;return;}
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        messageSending=cts;
        bool accepted=false;
        try{
            if(now-job.Due>TimedMessage.Grace){timerStatus="Время пропущено. Сообщение не отправлено.";return;}
            if(!TimedAccountValid(job)){timerStatus="Изменился профиль. Сообщение не отправлено.";return;}
            if(CodexState.FindThread(CodexClient.Home,job.ThreadId)==null){timerStatus="Чат недоступен. Сообщение не отправлено.";return;}
            timerStatus="Подключение к выбранному чату…";RenderIfPilotPage();
            await CodexClient.SendTimedAsync(job,
                ()=>!locked&&!shuttingDown&&!night.Running&&operation==null&&!cts.IsCancellationRequested&&
                    DateTimeOffset.Now-job.Due<=TimedMessage.Grace&&TimedAccountValid(job),
                ()=>{accepted=true;cts.CancelAfter(TimeSpan.FromMinutes(30));timerStatus="Codex принял сообщение. Ожидаю ответ…";RenderIfPilotPage();},cts.Token);
            timerStatus="Сообщение доставлено. Codex завершил ответ.";
        }catch(Exception ex) when(ex is not OutOfMemoryException){
            timerStatus=accepted?"Codex принял сообщение. Проверь результат в чате.":"Отправка не подтверждена. Проверь чат перед повтором.";
        }finally{
            messageSending=null;
            if(!shuttingDown){RenderIfPilotPage();Notify("Таймер Codex",timerStatus??"Проверь чат.");}
        }
    }

    private Border TimedMessageCard()
    {
        var row=new DockPanel();
        var controls=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(controls,Dock.Right);row.Children.Add(controls);
        var job=scheduledMessage;
        if(messageSending==null){
            if(!options.Private){
                var compose=PageAction(job==null?"Запланировать":"Изменить",ComposeTimedMessage,job==null,true);
                controls.Children.Add(compose);
            }
            if(job!=null)controls.Children.Add(PageAction("Отменить",()=>{if(ClearTimedMessage()){timerStatus="Таймер отменён.";RenderIfPilotPage();}},false,true));
        }
        var body=new StackPanel{Margin=new Thickness(0,0,12,0)};
        body.Children.Add(Caption(job==null?"Сообщение по таймеру":$"Отправка  ·  {job.Due.LocalDateTime:dd.MM.yyyy  HH:mm}",17,null,true));
        string summary=job==null?timerStatus??(options.Private?"Отключи приватность для создания сообщения.":"Выбери чат, текст, картинки и время. Однократная отправка работает отдельно от «Начать».")
            :options.Private?"Чат и сообщение скрыты":$"{job.Title}  ·  Вложений — {job.Images.Length}";
        var hint=Caption(summary,13,Subtle);hint.Margin=new Thickness(0,5,0,0);hint.TextWrapping=TextWrapping.Wrap;body.Children.Add(hint);
        row.Children.Add(body);
        var tile=Tile(row,new Thickness(18,15,16,15));tile.Margin=new Thickness(0,12,0,2);
        return tile;
    }
}
