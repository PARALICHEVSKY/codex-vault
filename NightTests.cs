using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    private void VerifyNight(string output,Action<FrameworkElement,string> capture)
    {
        if(!preview)throw new InvalidOperationException();
        void Test(bool ok,string name){if(!ok)throw new InvalidOperationException("Night: "+name);}
        void Shot(string name){UpdateLayout();capture((FrameworkElement)Content,Path.Combine(output,"night-"+name+".png"));}
        IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T t)yield return t;
                foreach(var c in Find<T>(child))yield return c;
            }
        }
        void Click(string text)
        {
            UpdateLayout();
            Find<Button>(Extra).First(b=>Equals(b.Content,text)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        Test(NightWatch.TryMinutes("2","15",out var total) && total==135 &&
            NightWatch.TryMinutes("","1",out var single) && single==1 &&
            !NightWatch.TryMinutes("0","0",out _) && !NightWatch.TryMinutes("2","60",out _) &&
            !NightWatch.TryMinutes("-1","20",out _) && !NightWatch.TryMinutes("x","",out _),"custom duration");
        Test(NightWatch.Continuation("")=="Продолжи" && NightWatch.Continuation("  Продолжи работу \n")=="Продолжи работу","continuation default");

        var now=DateTimeOffset.Now;
        QuotaSnapshot Sample(double shortValue,double weekValue,DateTimeOffset? at=null,DateTimeOffset? shortReset=null,DateTimeOffset? weekReset=null)=>
            new(new(shortValue,300,shortReset??now.AddHours(4)),new(weekValue,10080,weekReset??now.AddDays(1)),at??now);
        Test(NightWatch.Exhausted(Sample(0,45),now,TimeSpan.FromMinutes(3),out var why) && why=="5 часов","five hour exhaustion");
        Test(NightWatch.Exhausted(Sample(90,0),now,TimeSpan.FromMinutes(3),out why) && why=="Неделя","weekly exhaustion");
        Test(NightWatch.Exhausted(Sample(0,0),now,TimeSpan.FromMinutes(3),out why) && why=="5 часов и неделя","both windows exhausted");
        Test(!NightWatch.Exhausted(Sample(0,45,now.AddMinutes(-4)),now,TimeSpan.FromMinutes(3),out _),"stale exhaustion ignored");
        Test(!NightWatch.Exhausted(Sample(0,45,shortReset:now.AddMinutes(-1)),now,TimeSpan.FromMinutes(3),out _),"reset window not exhausted");
        Test(!NightWatch.Exhausted(Sample(80,90),now,TimeSpan.FromMinutes(3),out _) && !NightWatch.Exhausted(null,now,TimeSpan.FromMinutes(3),out _),"available and unknown samples");
        Test(!NightWatch.Available(Sample(0,45),now),"exhausted account unavailable");
        Test(NightWatch.Available(Sample(0,45,shortReset:now.AddMinutes(-1)),now),"reset account available");
        Test(NightWatch.Available(Sample(80,0,weekReset:now.AddMinutes(-1)),now),"reset weekly window available");
        Test(!NightWatch.Available(Sample(80,0),now) && NightWatch.Available(null,now),"weekly blocks availability");

        var order=new List<(string Id,QuotaSnapshot?)>{
            ("a",Sample(0,45)),("b",Sample(0,80)),("c",Sample(80,90)),("d",Sample(80,50))};
        Test(NightWatch.NextAvailable(order,"a",now)=="c","next available after current");
        Test(NightWatch.NextAvailable(order,"d",now)=="c","wrap order around selection");
        Test(NightWatch.NextAvailable(order,null,now)=="c","first available when active is outside selection");
        var later=Sample(0,50,shortReset:now.AddHours(6));
        var sooner=Sample(0,50,shortReset:now.AddHours(2));
        var resets=new List<(string Id,QuotaSnapshot?)>{("a",sooner),("b",later)};
        Test(NightWatch.NextAvailable(resets,"a",now)==null && NightWatch.NextAvailable(resets,"b",now)==null,"all exhausted waits");
        Test(NightWatch.NextAvailable(resets,"a",now.AddHours(3))=="a","own account resumes after reset");
        Test(NightWatch.NextAvailable(resets,"b",now.AddHours(3))=="a","reset account picked before still blocked one");
        Test(NightWatch.NearestReset(resets,now) is {} nearest && nearest.Id=="a" && nearest.At==sooner.First!.Reset,"nearest reset time");

        // Codex chat tracking used to confirm that the continuation reached the chat.
        var fakeHome=Path.Combine(output,"pilot-home");
        var sessions=Path.Combine(fakeHome,"sessions","2026","12","17");
        Directory.CreateDirectory(sessions);
        const string g1="11111111-2222-3333-4444-555555555555",g2="aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",g3="99999999-8888-7777-6666-555555555555";
        var olderChat=Path.Combine(sessions,$"rollout-2026-12-17T01-00-00-{g1}.jsonl");
        File.WriteAllText(olderChat,"{\"type\":\"session_meta\",\"payload\":{\"source\":\"vscode\"}}\n");
        File.SetLastWriteTimeUtc(olderChat,DateTime.UtcNow.AddMinutes(-10));
        var latestChat=Path.Combine(sessions,$"rollout-2026-12-17T02-00-00-{g2}.jsonl");
        File.WriteAllText(latestChat,"{\"type\":\"session_meta\",\"payload\":{\"source\":\"vscode\"}}\n");
        File.SetLastWriteTimeUtc(latestChat,DateTime.UtcNow);
        var found=CodexChat.LatestRollout(fakeHome);
        Test(found!=null && found.ThreadId==g2 && found.RolloutPath==latestChat,"latest chat rollout");
        var subagent=Path.Combine(sessions,$"rollout-2026-12-17T02-05-00-{g3}.jsonl");
        File.WriteAllText(subagent,"{\"type\":\"session_meta\",\"payload\":{\"source\":{\"subagent\":\"review\"},\"parent_thread_id\":\""+g2+"\"}}\n");
        File.SetLastWriteTimeUtc(subagent,DateTime.UtcNow.AddMinutes(1));
        Test(CodexChat.LatestRollout(fakeHome)?.ThreadId==g2,"subagent rollout skipped");
        File.Delete(subagent);
        var offset=new FileInfo(latestChat).Length;
        Test(!CodexChat.HasUserMessageSince(latestChat,offset),"no message before continuation");
        File.AppendAllText(latestChat,"{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"user\"}}\n");
        Test(CodexChat.HasUserMessageSince(latestChat,offset) && !CodexChat.HasUserMessageSince(olderChat,0),"continuation confirmed by new user message");
        long? messageOffset=CodexChat.UserMessageOffsetSince(latestChat,offset);
        Test(messageOffset==new FileInfo(latestChat).Length,"continuation message position");
        File.AppendAllText(latestChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"w1\"}}\n");
        long watchFrom=messageOffset!.Value;
        Test(CodexChat.UserMessageOffsetSince(latestChat,offset)==messageOffset,"last user message position kept");
        Test(CodexChat.ReadTurnEvent(latestChat,ref watchFrom)==PilotTurnEvent.Completed,"completion after continuation message");

        // Turn completion events in the rollout: a normal task_complete asks autopilot
        // to send the continuation again, a usage-limit completion asks to switch.
        const string g4="77777777-6666-5555-4444-333333333333";
        var eventsChat=Path.Combine(sessions,$"rollout-2026-12-17T02-20-00-{g4}.jsonl");
        File.WriteAllText(eventsChat,"{\"type\":\"session_meta\",\"payload\":{\"source\":\"vscode\"}}\n");
        long eventOffset=new FileInfo(eventsChat).Length;
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.None,"no turn event before any completion");
        File.AppendAllText(eventsChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"t1\"}}\n");
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.Completed && eventOffset==new FileInfo(eventsChat).Length,"completed turn event");
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.None,"completed turn event handled once");
        File.AppendAllText(eventsChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"t2\"}}");
        long partial=eventOffset;
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.None && eventOffset==partial,"partial line waits for newline");
        File.AppendAllText(eventsChat,"\n");
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.Completed,"partial line read after newline");
        File.AppendAllText(eventsChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"error\":{\"message\":\"You’ve hit your usage limit.\",\"codex_error_info\":\"usage_limit_exceeded\"}}}\n");
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.LimitReached,"usage limit turn event");
        File.AppendAllText(eventsChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"t3\"}}\n{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"error\":{\"message\":\"Too many requests\",\"codex_error_info\":\"other\"}}}\n");
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.LimitReached,"limit event wins over normal completion in one read");
        File.AppendAllText(eventsChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"error\":{\"message\":\"workspace routing discovery failed\",\"codex_error_info\":\"other\"}}}\n");
        Test(CodexChat.ReadTurnEvent(eventsChat,ref eventOffset)==PilotTurnEvent.Completed,"non-limit error completion still continues");

        // Chat list and the currently open chat from Codex's local SQLite state.
        var stateHome=Path.Combine(output,"pilot-state-home");
        Directory.CreateDirectory(stateHome);
        var stateDb=Path.Combine(stateHome,"state_5.sqlite");
        Test(CodexState.Execute(stateDb,"create table threads(id text, name text, title text, cwd text, updated_at integer, updated_at_ms integer, rollout_path text, archived integer, agent_path text)"),"state schema");
        Test(CodexState.Execute(stateDb,"insert into threads values(?1,?2,?3,?4,?5,?6,?7,?8,?9)",g2,"","Подготовить инструменты для разработки…",@"\\?\D:\Codex game","0","2000",@"\\?\D:\sessions\rollout-"+g2+".jsonl","0",""),"insert chat 1");
        Test(CodexState.Execute(stateDb,"insert into threads values(?1,?2,?3,?4,?5,?6,?7,?8,?9)",g1,"Codex Vault","ignored",@"C:\work\vault","0","1000",@"D:\sessions\rollout-"+g1+".jsonl","0",""),"insert chat 2");
        Test(CodexState.Execute(stateDb,"insert into threads values(?1,?2,?3,?4,?5,?6,?7,?8,?9)",g3,"Архив","Архив",@"C:\old","0","3000","","1",""),"insert archived chat");
        var stateThreads=CodexState.ReadThreads(stateHome);
        Test(stateThreads.Count==2 && stateThreads[0].Id==g2 && stateThreads[0].Title=="Подготовить инструменты для разработки…" &&
             stateThreads[0].Cwd==@"D:\Codex game" && stateThreads[0].RolloutPath==@"D:\sessions\rollout-"+g2+".jsonl" &&
             stateThreads[1].Title=="Codex Vault" && CodexState.FolderName(stateThreads[1].Cwd)=="vault","codex chat list");
        Test(stateThreads[1].UpdatedAt>DateTimeOffset.MinValue,"codex chat timestamp");
        Test(CodexState.FindThread(stateHome,g2)?.Title=="Подготовить инструменты для разработки…" &&
             CodexState.FindThread(stateHome,g3)==null,"find codex chat");
        Test(CodexState.ThreadIdFromRoute("{\"route\":\"/local/"+g2+"\",\"row\":{}}")==g2 &&
             CodexState.ThreadIdFromRoute("\"/local/"+g1+"\"")==g1 &&
             CodexState.ThreadIdFromRoute("codex://threads/"+g3)==g3 &&
             CodexState.ThreadIdFromRoute("")==null && CodexState.ThreadIdFromRoute("{}")==null,"route parsing");
        var globalDb=Path.Combine(stateHome,".codex-global-state.sqlite");
        Test(CodexState.Execute(globalDb,"create table settings(scope text, key text, value text, primary key(scope,key))"),"global state schema");
        Test(CodexState.Execute(globalDb,"insert into settings values(?1,'sidebar-mcp-destination-discovery-by-account-id-v1',?2)","electron-owner-atoms:test","{\"acct-1\":{\"openedIds\":[]}}"),"global state scope");
        Test(CodexState.Execute(globalDb,"insert into settings values('electron-owner-atoms:test','desktop-last-route-v1',?1)","{\"route\":\"/local/"+g2+"\",\"row\":{}}"),"global state route");
        Test(CodexState.LastActiveThread(stateHome,"acct-1")==g2 && CodexState.LastActiveThread(stateHome,"unknown")==g2,"last active chat route");

        Test(new Options().BackgroundPilot&&System.Text.Json.JsonSerializer.Deserialize<Options>("{}")!.BackgroundPilot,"background default");
        var wasBackground=options.BackgroundPilot;
        options.BackgroundPilot=false;
        var previous=options.NightMinutes;
        var savedNotices=options.Notices;
        var savedPrivate=options.Private;
        var savedChatId=options.NightChatId;
        var savedChatTitle=options.NightChatTitle;
        options.Notices=[];options.Private=false;Refresh();
        OpenExtra(5);
        Test(NightTab.Tag as string=="On" && CurrentPage.Text=="Автопилот","navigation");
        Test(Find<TextBlock>(Extra).Any(t=>t.Text.Contains("Автопилот")) &&
             Find<TextBlock>(Extra).Any(t=>t.Text.Contains("Когда лимит закончится")) &&
             !Find<TextBlock>(Extra).Any(t=>t.Text.Contains("Ночной")),"autopilot explanation");
        Click("Снять выбор");
        Test(nightStart?.IsEnabled==false,"empty selection");
        Click("Выбрать все");
        Test(night.Selected.Count==NightProfiles().Count() && nightStart?.IsEnabled==true,"select all");
        Click("Снять выбор");UpdateLayout();
        var rows=Find<Button>(Extra).Where(b=>b.Content is Border {Child:Grid}).Take(3).ToArray();
        Test(rows.Length==3,"profile controls");
        foreach(var row in rows)row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(night.Selected.Count==3,"select profiles");
        Shot("choose");

        // Chat picker: concrete chat, "last active" option and chosen chat card.
        var chatList=new List<CodexThread>{
            new(g2,"Подготовить инструменты для разработки…",@"D:\Codex game",DateTimeOffset.Now.AddMinutes(-5),latestChat),
            new(g1,"Codex Vault",@"D:\Deepseek codex vault",DateTimeOffset.Now.AddHours(-2),olderChat)};
        CodexThread? pickedChat=null;bool pickedAuto=false;
        var chatDialog=NightChatDialog(chatList,(thread,isAuto)=>{pickedChat=thread;pickedAuto=isAuto;});
        chatDialog.WindowStartupLocation=WindowStartupLocation.Manual;chatDialog.Left=chatDialog.Top=-16000;
        chatDialog.Show();chatDialog.UpdateLayout();
        var pickerButtons=Find<Button>(chatDialog).Where(b=>AutomationProperties.GetName(b) is {Length:>0}).ToList();
        Test(pickerButtons.Any(b=>AutomationProperties.GetName(b)=="Последний активный чат") &&
             pickerButtons.Any(b=>AutomationProperties.GetName(b)=="Подготовить инструменты для разработки…") &&
             pickerButtons.Any(b=>AutomationProperties.GetName(b)=="Codex Vault"),"chat picker list");
        capture((FrameworkElement)chatDialog.Content,Path.Combine(output,"night-chat.png"));
        pickerButtons.First(b=>AutomationProperties.GetName(b)=="Подготовить инструменты для разработки…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(pickedChat?.Id==g2 && !pickedAuto,"chat picker selects concrete chat");
        pickedChat=null;pickedAuto=false;
        pickerButtons.First(b=>AutomationProperties.GetName(b)=="Последний активный чат").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(pickedChat==null && pickedAuto,"chat picker selects last active chat");
        chatDialog.Close();
        options.NightChatId=g2;options.NightChatTitle="Подготовить инструменты для разработки…";
        RenderExtra();UpdateLayout();
        Test(Find<TextBlock>(Extra).Any(t=>t.Text.Contains("Чат для продолжения")) &&
             Find<TextBlock>(Extra).SelectMany(t=>t.Inlines.OfType<System.Windows.Documents.Run>())
                 .Any(r=>r.Text.Contains("Подготовить инструменты для разработки…")) &&
             Find<TextBlock>(Extra).Any(t=>t.Text.Contains("сразу отправит продолжение в этот чат")),"chosen chat card");
        Shot("chat-chosen");

        bool HasDefaultHint()=>Find<TextBlock>(Extra).Where(t=>t.IsVisible)
            .SelectMany(t=>t.Inlines.OfType<System.Windows.Documents.Run>())
            .Any(r=>r.Text.Contains("«Продолжи»"));
        Test(HasDefaultHint() && nightDraft=="" && PilotTextFor(nightDraft)=="Продолжи","default continuation shown");
        var editor=NightDraftDialog(out var field);
        editor.WindowStartupLocation=WindowStartupLocation.Manual;editor.Left=editor.Top=-16000;
        editor.Show();editor.UpdateLayout();
        Test(editor.Title=="Автопилот","continuation dialog title");
        field.Text="Проверь макет на двух размерах окна.\nЗапиши, какие кнопки требуют доработки.";
        editor.UpdateLayout();nightDraft=field.Text;
        Test(field.ActualHeight>90 && field.AcceptsReturn,"multiline editor");
        capture((FrameworkElement)editor.Content,Path.Combine(output,"night-draft.png"));editor.Close();
        Test(PilotTextFor(nightDraft)==nightDraft && PilotTextFor("   ")=="Продолжи","custom continuation");
        SetNightDuration(135);
        var win=NightDurationDialog();
        win.WindowStartupLocation=WindowStartupLocation.Manual;win.Left=win.Top=-16000;
        win.Show();win.UpdateLayout();
        Test(win.Tag is 135,"custom duration preview");
        capture((FrameworkElement)win.Content,Path.Combine(output,"night-duration.png"));win.Close();

        int opened=0;
        nightPreviewOpen=()=>opened++;
        Click("Начать  ↗");StartNight();
        Test(opened==1 && night.Running && night.Until!=null,"one launch");
        var chosen=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        var activeNow=store.ActiveIdentity()?.Id;
        var activeProfile=chosen.First(p=>p.Identity.Id==activeNow);
        var others=chosen.Where(p=>p.Identity.Id!=activeNow).ToList();

        var calls=new List<(string Target,string Text,string? Thread)>();
        pilotThreadsHook=()=>chatList;
        pilotAutoThreadHook=()=>g1;
        pilotChatHook=()=>new PilotChat(g2,latestChat,new FileInfo(latestChat).Length);
        pilotRefreshHook=(ids,token)=>Task.CompletedTask;
        pilotSwitchHook=(targetId,text,chat,token)=>{
            calls.Add((targetId,text,chat?.ThreadId));
            var target=store.Data.Profiles.Single(p=>p.Identity.Id==targetId);
            AtomicFile.Write(store.AuthPath,target.Auth);
            Refresh();
            return Task.CompletedTask;
        };
        QuotaSnapshot Snap(double s,double w)=>new(new(s,300,DateTimeOffset.Now.AddHours(4)),new(w,10080,DateTimeOffset.Now.AddDays(2)),DateTimeOffset.Now);
        void SetQuota(string id,QuotaSnapshot q)
        {
            int index=store.Data.Profiles.FindIndex(p=>p.Identity.Id==id);
            store.Data.Profiles[index]=store.Data.Profiles[index] with{Quotas=q};
        }

        // Pressing «Начать» immediately switches to the next available selected account.
        SetQuota(activeProfile.Identity.Id,Snap(80,80));
        SetQuota(others[0].Identity.Id,Snap(70,75));
        SetQuota(others[1].Identity.Id,Snap(0,30));
        PilotStartCoreAsync(CancellationToken.None).GetAwaiter().GetResult();
        Test(calls.Count==1 && calls[0].Target==others[0].Identity.Id && calls[0].Text==nightDraft && calls[0].Thread==g2 &&
             store.ActiveIdentity()?.Id==others[0].Identity.Id,"start switches account and immediately continues chosen chat");
        AtomicFile.Write(store.AuthPath,activeProfile.Auth);Refresh();calls.Clear();
        // The same immediate continuation works for "last active chat" (no concrete chat chosen).
        options.NightChatId="";options.NightChatTitle="";
        SetQuota(activeProfile.Identity.Id,Snap(80,80));
        SetQuota(others[0].Identity.Id,Snap(70,75));
        SetQuota(others[1].Identity.Id,Snap(0,30));
        PilotStartCoreAsync(CancellationToken.None).GetAwaiter().GetResult();
        Test(calls.Count==1 && calls[0].Target==others[0].Identity.Id && calls[0].Text==nightDraft && calls[0].Thread==g1 &&
             store.ActiveIdentity()?.Id==others[0].Identity.Id,"start switches and immediately continues last active chat");
        AtomicFile.Write(store.AuthPath,activeProfile.Auth);Refresh();calls.Clear();
        options.NightChatId=g2;options.NightChatTitle="Подготовить инструменты для разработки…";
        SetQuota(activeProfile.Identity.Id,Snap(80,80));
        SetQuota(others[0].Identity.Id,Snap(0,30));
        SetQuota(others[1].Identity.Id,Snap(0,20));
        PilotStartCoreAsync(CancellationToken.None).GetAwaiter().GetResult();
        Test(calls.Count==1 && calls[0].Target==activeProfile.Identity.Id && calls[0].Text==nightDraft && calls[0].Thread==g2 &&
             store.ActiveIdentity()?.Id==activeProfile.Identity.Id,"start stays on current account and continues chosen chat");
        calls.Clear();

        var firstBlock=Snap(0,45);
        SetQuota(activeProfile.Identity.Id,firstBlock);
        SetQuota(others[0].Identity.Id,Snap(85,90));
        SetQuota(others[1].Identity.Id,Snap(0,30));
        int noticesBefore=options.Notices.Count,eventsBefore=night.Events.Count;
        Report(activeProfile with{Quotas=firstBlock},firstBlock);
        Test(options.Notices.Count==noticesBefore,"exhaustion is not announced");
        Test(pilotNeedsContinue && pilotPendingReason=="5 часов","exhaustion flagged");
        Test(PilotSwitchCoreAsync(activeProfile.Identity.Id,"5 часов",CancellationToken.None).GetAwaiter().GetResult(),"first auto switch");
        Test(calls.Count==1 && calls[0].Target==others[0].Identity.Id && calls[0].Text==nightDraft && calls[0].Thread==g2,"first switch target and continuation");
        Test(store.ActiveIdentity()?.Id==others[0].Identity.Id && !pilotNeedsContinue && !night.WaitingReset,"first switch state");
        Test(night.Events.Count>eventsBefore && night.Events[0].Text.Contains("вход переключён") && night.Events.Any(e=>e.Text.Contains("Переключаю на")),"switch journal");
        RenderExtra();Shot("running");
        Test(Find<TextBlock>(Extra).Any(t=>t.Text.Contains("АВТОПИЛОТ РАБОТАЕТ")),"running heading");

        int beforeNotices=options.Notices.Count;
        Report(others[0],Snap(100,100));
        Test(options.Notices.Count==beforeNotices,"no recovery notice during autopilot");

        TogglePrivacy(this,new RoutedEventArgs());UpdateLayout();
        Test(Find<TextBlock>(Extra).Count(t=>t.Effect is BlurEffect)==3 &&
             !Find<TextBlock>(Extra).Any(t=>t.Text.Contains('@')) && !night.Events.Any(x=>x.Text.Contains('@')) &&
             !Find<TextBlock>(Extra).Any(t=>t.Text.Contains("Проверь макет")) &&
             !night.Events.Any(x=>x.Text.Contains("Проверь макет")) &&
             !options.Notices.Any(n=>n.Body.Contains("Проверь макет")),"privacy");
        Shot("private");
        TogglePrivacy(this,new RoutedEventArgs());UpdateLayout();
        Test(!options.Private,"privacy restored");

        nightDraft="";
        var second=others[1].Identity.Id;
        SetQuota(others[0].Identity.Id,Snap(0,60));
        SetQuota(second,Snap(70,80));
        SetQuota(activeProfile.Identity.Id,Snap(0,40));
        Report(others[0],Snap(0,60));
        Test(PilotSwitchCoreAsync(others[0].Identity.Id,"5 часов",CancellationToken.None).GetAwaiter().GetResult(),"second switch");
        Test(calls.Count==2 && calls[1].Target==second && calls[1].Text=="Продолжи","default continuation sent");
        Test(store.ActiveIdentity()?.Id==second,"second active account");

        QuotaSnapshot Blocked(double hours)=>new(new(0,300,DateTimeOffset.Now.AddHours(hours)),new(40,10080,DateTimeOffset.Now.AddDays(3)),DateTimeOffset.Now);
        SetQuota(second,Blocked(3));
        SetQuota(activeProfile.Identity.Id,Blocked(2));
        SetQuota(others[0].Identity.Id,Blocked(4));
        Test(!PilotSwitchCoreAsync(second,"5 часов",CancellationToken.None).GetAwaiter().GetResult(),"all exhausted waits");
        Test(night.WaitingReset && (night.WaitNote??"").Contains("Жду") && (night.WaitNote??"").Contains("Ближайший сброс") && calls.Count==2,"waiting state");
        int waitNotices=options.Notices.Count;
        Test(!PilotSwitchCoreAsync(second,"5 часов",CancellationToken.None).GetAwaiter().GetResult() && options.Notices.Count==waitNotices,"waiting notice not repeated");
        RenderExtra();UpdateLayout();
        Test(Find<TextBlock>(Extra).Any(t=>t.Text.Contains("Жду сброс")),"waiting note rendered");
        Shot("waiting");

        SetQuota(activeProfile.Identity.Id,Snap(80,70));
        Test(PilotSwitchCoreAsync(second,"лимит сброшен",CancellationToken.None).GetAwaiter().GetResult(),"resume after reset");
        Test(calls.Count==3 && calls[2].Target==activeProfile.Identity.Id && calls[2].Text=="Продолжи" && calls[2].Thread==g2,"reset account selected");
        Test(store.ActiveIdentity()?.Id==activeProfile.Identity.Id && !night.WaitingReset && night.WaitNote==null,"reset resume state");
        Test(night.Events[0].Text.Contains("продолжение отправлено") && night.Events.Any(e=>e.Text.Contains("Лимит сброшен")),"resume journal: "+string.Join(" || ",night.Events.Select(e=>e.Text)));

        // Autopilot watches the chat rollout: after a normal task_complete it sends the
        // continuation again; a usage-limit task_complete requests an account switch.
        nightDraft="";
        SetQuota(activeProfile.Identity.Id,Snap(80,70));
        SetQuota(others[0].Identity.Id,Snap(0,30));
        SetQuota(others[1].Identity.Id,Snap(0,20));
        pilotActiveChat=new PilotChatChoice(g2,"Подготовить инструменты для разработки…",new PilotChat(g2,latestChat,new FileInfo(latestChat).Length),true);
        pilotWatchedChat=new PilotChat(g2,latestChat,new FileInfo(latestChat).Length);
        pilotAwaitingCompletion=true;
        int loopCalls=calls.Count,loopEvents=night.Events.Count;
        var tick=DateTimeOffset.Now;
        File.AppendAllText(latestChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"loop-1\"}}\n");
        Test(PilotCompletionTick(tick) && pilotAutoContinuePending && !pilotAwaitingCompletion &&
             pilotAutoContinueNext>tick && night.Events.Count>loopEvents &&
             night.Events.Any(e=>e.Text.Contains("Codex завершил ход")) && calls.Count==loopCalls,"completed turn schedules auto continuation");
        Test(!PilotCompletionTick(tick.AddSeconds(1)) && pilotAutoContinuePending && calls.Count==loopCalls,"auto continuation waits a short pause");
        PilotAutoContinueCoreAsync(CancellationToken.None).GetAwaiter().GetResult();
        Test(calls.Count==loopCalls+1 && calls[^1].Target==activeProfile.Identity.Id && calls[^1].Text=="Продолжи" && calls[^1].Thread==g2 &&
             !pilotAutoContinuePending && pilotAwaitingCompletion &&
             (pilotWatchedChat?.Offset??-1)==new FileInfo(latestChat).Length,"auto continuation sent into tracked chat");
        int afterLoopEvents=night.Events.Count;
        File.AppendAllText(latestChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\"loop-2\"}}\n");
        Test(PilotCompletionTick(tick.AddSeconds(10)) && pilotAutoContinuePending && night.Events.Count>afterLoopEvents,"autopilot keeps watching after auto continuation");
        pilotAutoContinuePending=false;pilotAutoContinueNext=default;
        pilotWatchedChat=new PilotChat(g2,latestChat,new FileInfo(latestChat).Length);
        pilotAwaitingCompletion=true;pilotNeedsContinue=false;night.WaitingReset=false;night.WaitNote=null;pilotPendingReason=null;
        int limitEvents=night.Events.Count,limitCalls=calls.Count;
        File.AppendAllText(latestChat,"{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"error\":{\"message\":\"You’ve hit your usage limit.\",\"codex_error_info\":\"usage_limit_exceeded\"}}}\n");
        Test(PilotCompletionTick(tick.AddSeconds(11)) && pilotLimitSwitchPending && pilotNeedsContinue && !pilotAwaitingCompletion &&
             pilotPendingReason=="лимит" && night.Events.Count>limitEvents &&
             night.Events.Any(e=>e.Text.Contains("лимит активного аккаунта исчерпан")) && calls.Count==limitCalls,"limit completion requests account switch");
        Test(PilotCompletionTick(tick.AddSeconds(12)) && !pilotLimitSwitchPending,"limit completion handled once");
        pilotNeedsContinue=false;pilotPendingReason=null;night.WaitingReset=false;night.WaitNote=null;

        // A usage-limit event never picks the exhausted current account again, even if
        // its cached quota still looks available; when nobody else is available Vault waits.
        SetQuota(activeProfile.Identity.Id,Snap(80,80));
        SetQuota(others[0].Identity.Id,Snap(0,40));
        SetQuota(others[1].Identity.Id,Snap(0,40));
        calls.Clear();
        Test(!PilotSwitchCoreAsync(activeProfile.Identity.Id,"лимит исчерпан",CancellationToken.None,true).GetAwaiter().GetResult() &&
             calls.Count==0 && night.WaitingReset && (night.WaitNote??"").Contains("Жду сброс"),"limit event does not repick current account");

        Click("Остановить");
        Test(!night.Running && !night.WaitingReset && night.WaitNote==null && NightTab.ToolTip as string=="Автопилот","manual stop");
        Test(!NightReading(activeProfile.Identity.Id,Snap(0,0)),"no reactions after stop");
        AtomicFile.Write(store.AuthPath,activeProfile.Auth);
        SetQuota(activeProfile.Identity.Id,Snap(80,80));Refresh();
        var originalSelection=night.Selected.ToArray();
        options.NightChatId=g2;options.NightChatTitle=chatList[0].Title;
        Click("В фоне");
        Test(options.BackgroundPilot,"background mode selected");
        var testPath=Path.Combine(output,"pilot-history.jsonl");
        void WriteEvent(string kind,string turn){
            File.AppendAllText(testPath,System.Text.Json.JsonSerializer.Serialize(new{type="event_msg",payload=new{type=kind,turn_id=turn}})+"\n");
        }
        WriteEvent("task_started","initial");
        Test(PilotHistory.LastCompleted(testPath)==null,"busy desktop blocked");
        WriteEvent("task_complete","initial");
        var destination=chatList[0] with {RolloutPath=testPath};
        pilotThreadsHook=()=>[destination];
        var sent=0;
        backgroundTestSend=(job,valid,ok,token)=>{
            Test(valid()&&job.ThreadId==g2&&job.Account==activeProfile.Identity.Id&&job.FullAccess&&job.Text=="Продолжи","background target and rights");
            ok();sent++;WriteEvent("task_complete","turn"+sent);return Task.FromResult("turn"+sent);
        };
        Shot("background");
        int windowCalls=calls.Count;
        Click("Начать  ↗");
        Test(night.Running&&sent==1&&backgroundCompleted==1&&night.Selected.SetEquals([activeProfile.Identity.Id]),"background start");
        Shot("background-active");
        BackgroundTick(DateTimeOffset.Now);
        Test(sent==1,"no duplicate");
        BackgroundTick(DateTimeOffset.Now.AddSeconds(5));
        Test(sent==2&&backgroundCompleted==2&&calls.Count==windowCalls&&opened==1,"repeated without bringing desktop to front");
        WriteEvent("task_complete","outside");
        BackgroundTick(DateTimeOffset.Now.AddSeconds(6));
        Test(!night.Running&&sent==2&&night.Selected.SetEquals(originalSelection),"external message stops loop");
        backgroundTestSend=(job,valid,ok,token)=>throw new IOException();
        StartNight();
        Test(!night.Running&&opened==1&&calls.Count==windowCalls,"no foreground fallback");
        backgroundTestSend=null;
        options.BackgroundPilot=wasBackground;
        File.WriteAllText(Path.Combine(output,"background.txt"),"PASS: default, selection, pinned thread, exact completion, repeat, no duplicate, desktop activity, failure without fallback");
        night.Selected.Clear();night.Events.Clear();nightVisited=false;
        nightPreviewOpen=null;nightDraft="";
        pilotRefreshHook=null;pilotSwitchHook=null;pilotChatHook=null;pilotAutoThreadHook=null;pilotThreadsHook=null;
        pilotNeedsContinue=false;pilotPendingReason=null;pilotWaitNext=default;pilotBroken.Clear();
        pilotActiveChat=null;pilotWatchedChat=null;pilotAwaitingCompletion=false;pilotAutoContinuePending=false;
        pilotLimitSwitchPending=false;pilotAutoContinueNext=default;pilotAdoptNext=default;
        options.NightChatId=savedChatId;options.NightChatTitle=savedChatTitle;
        options.Notices=savedNotices;options.Private=savedPrivate;PaintBell();
        night.Minutes=options.NightMinutes=previous;
        SetView(true);
    }
}
