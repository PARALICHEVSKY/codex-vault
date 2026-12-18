using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace CodexAccounts;

// A separate app-server can report idle while Desktop is still generating.
// Require a completed, identified turn in the shared history before posting.
internal static class PilotHistory
{
    internal static string? LastCompleted(string path)
    {
        try{
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var count=(int)Math.Min(file.Length,2*1024*1024);
            if(count==0)return null;
            var bytes=new byte[count];
            file.Seek(-count,SeekOrigin.End);file.ReadExactly(bytes);
            if(bytes[^1]!='\n')return null;
            var lines=Encoding.UTF8.GetString(bytes).Split('\n');
            for(int i=lines.Length-1;i>=0;i--){
                if(!lines[i].Contains("\"event_msg\"",StringComparison.Ordinal))continue;
                using var doc=JsonDocument.Parse(lines[i]);
                var root=doc.RootElement;
                if(root.GetProperty("type").GetString()!="event_msg")continue;
                var e=root.GetProperty("payload");
                switch(e.GetProperty("type").GetString()){
                    case "task_started":case "user_message":case "turn_aborted":case "error":return null;
                    case "task_complete":
                        if(e.TryGetProperty("error",out var error)&&error.ValueKind!=JsonValueKind.Null)return null;
                        return e.GetProperty("turn_id").GetString();
                }
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException){}
        return null;
    }
}

public sealed partial class MainWindow
{
    private sealed record BackgroundRun(string Account,CodexThread Chat,bool FullAccess,string LastTurn);
    private BackgroundRun? backgroundRun;
    private CancellationTokenSource? backgroundRequest;
    private string[]? previousPilotSelection;
    private string backgroundStatus="";
    private DateTimeOffset backgroundNext;
    private int backgroundCompleted;
    internal Func<TimedMessage,Func<bool>,Action,CancellationToken,Task<string>>? backgroundTestSend;

    private void StartBackgroundPilot()
    {
        if(backgroundRequest!=null||options.Private||locked||shuttingDown||night.Running)return;
        var account=store.ActiveIdentity()?.Id;
        if(account==null||!NightProfiles().Any(p=>p.Identity.Id==account)){
            Say("Сохрани текущий профиль Codex в Vault.",true);return;
        }
        var id=options.NightChatId?.Trim();
        if(!Guid.TryParseExact(id,"D",out _)||PilotFindThread(CodexClient.Home,id) is not {} chat){
            Say("Выбери доступный чат для фоновой работы.",true);return;
        }
        var previous=PilotHistory.LastCompleted(chat.RolloutPath);
        if(string.IsNullOrEmpty(previous)){
            Say("Дождись завершения ответа в выбранном чате. Если ход прерван, сначала отправь сообщение вручную.",true);
            return;
        }
        var now=DateTimeOffset.Now;
        previousPilotSelection=night.Selected.ToArray();
        night.Selected.Clear();night.Selected.Add(account);
        if(!night.Begin(now)){EndBackgroundPilot();return;}
        ResetPilotState();pilotBroken.Clear();
        backgroundRun=new(account,chat,options.BackgroundFullAccess,previous);
        backgroundStatus="Проверяю чат…";backgroundNext=now;backgroundCompleted=0;
        NightIcon.SetResourceReference(TextBlock.ForegroundProperty,"Mint");
        SetPilotTooltip();pilotNextActiveCheck=DateTimeOffset.UtcNow;
        RenderIfPilotPage();BackgroundTick(now);
    }

    private void EndBackgroundPilot()
    {
        if(backgroundRun==null&&previousPilotSelection==null)return;
        backgroundRun=null; backgroundRequest?.Cancel();
        night.Selected.Clear();night.Selected.UnionWith(previousPilotSelection??[]);
        previousPilotSelection=null;night.Retain(NightProfiles().Select(p=>p.Identity.Id));
    }

    private bool StillBackground(BackgroundRun run)
    {
        if(!ReferenceEquals(backgroundRun,run)||locked||shuttingDown||!night.Running||!options.BackgroundPilot||
            operation!=null||DateTimeOffset.Now>=night.Until||store.ActiveIdentity()?.Id!=run.Account)return false;
        var chat=PilotFindThread(CodexClient.Home,run.Chat.Id);
        return chat!=null&&chat.Id==run.Chat.Id&&chat.RolloutPath==run.Chat.RolloutPath&&
            PilotHistory.LastCompleted(chat.RolloutPath)==run.LastTurn;
    }
    private void BackgroundTick(DateTimeOffset now)
    {
        if(backgroundRun is not {} run||locked||shuttingDown||!night.Running)return;
        if(now>=night.Until){StopNight(now,"Время автопилота истекло.");return;}
        if(activeId!=run.Account||operation!=null){
            StopNight(now,"Профиль изменился или началась другая операция. Фоновая работа остановлена.");return;
        }
        if(backgroundRequest!=null||now<backgroundNext)return;
        var profile=NightProfiles().FirstOrDefault(p=>p.Identity.Id==run.Account);
        if(profile==null||!StillBackground(run)){
            StopNight(now,"Чат или вход изменился. Проверь переписку перед повторным запуском.");return;
        }
        if(NightWatch.Exhausted(profile.Quotas,now,TimeSpan.FromMinutes(3),out _)){
            StopNight(now,"Лимит текущего профиля исчерпан. Фоновая работа остановлена.");return;
        }
        _=SendBackgroundTurn(run);
    }

    private async Task SendBackgroundTurn(BackgroundRun run)
    {
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        backgroundRequest=cts;
        bool accepted=false;
        try{
            var job=new TimedMessage(run.Account,run.Chat.Id,run.Chat.Title,PilotText,[],DateTimeOffset.Now){FullAccess=run.FullAccess};
            job.Validate();
            backgroundStatus="Отправляю продолжение…";RenderIfPilotPage();
            bool Ready()=>!cts.IsCancellationRequested&&StillBackground(run);
            void Accepted(){
                if(!ReferenceEquals(backgroundRun,run)||cts.IsCancellationRequested)return;
                accepted=true;cts.CancelAfter(TimeSpan.FromMinutes(30));
                backgroundStatus="Codex отвечает   ·   "+(backgroundCompleted+1);
                night.Log(DateTimeOffset.Now,"Codex принял сообщение. Жду ответ.");RenderIfPilotPage();
            }
            var turn=preview
                ?await (backgroundTestSend??throw new InvalidOperationException())(job,Ready,Accepted,cts.Token)
                :await CodexClient.SendTimedAsync(job,Ready,Accepted,cts.Token);
            if(!ReferenceEquals(backgroundRun,run))return;
            for(int i=0;i<10&&PilotHistory.LastCompleted(run.Chat.RolloutPath)!=turn;i++)
                await Task.Delay(250,cts.Token);
            if(!ReferenceEquals(backgroundRun,run))return;
            if(!accepted||string.IsNullOrWhiteSpace(turn)||PilotHistory.LastCompleted(run.Chat.RolloutPath)!=turn){
                StopNight(DateTimeOffset.Now,"Ответ не подтверждён в истории Codex. Проверь чат перед повтором.");return;
            }
            backgroundCompleted++;
            backgroundStatus=$"Готово ответов — {backgroundCompleted}. Следующая отправка через 3 с.";
            night.Log(DateTimeOffset.Now,$"Ответ {backgroundCompleted} сохранён в истории Codex.");
            backgroundNext=DateTimeOffset.Now.AddSeconds(3);
            backgroundRun=run with {LastTurn=turn};
        }catch(Exception ex) when(ex is not OutOfMemoryException){
            if(ReferenceEquals(backgroundRun,run)&&!shuttingDown)
                StopNight(DateTimeOffset.Now,ex is TimerPermissionsException?"Codex не подтвердил права. Отправка остановлена.":
                    accepted?"Ответ прерван. Проверь чат. Повторной отправки не будет.":
                    "Не удалось подтвердить отправку. Проверь чат и вход в Codex. Управление окном не включалось.");
        }finally{
            backgroundRequest=null;
            if(!shuttingDown)RenderIfPilotPage();
        }
    }
}