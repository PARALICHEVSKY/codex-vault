using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    private void VerifyTimer(string output,Action<FrameworkElement,string> capture)
    {
        if(!preview)throw new InvalidOperationException();
        static void Test(bool ok,string msg){if(!ok)throw new InvalidOperationException("Timer: "+msg);}
        var chat=Guid.NewGuid().ToString();
        var sample=LoadTimerImage(Path.Combine(output,"tour-small.png"));
        var job=new TimedMessage("demo",chat,"Обновить макет","Проверь отступы на скриншоте",new[]{sample,sample},DateTimeOffset.Now.AddMinutes(15));
        var file=Path.Combine(output,"timed-message.bin");
        // The 2.14.1 payload had no access field.
        var legacy=JsonSerializer.SerializeToUtf8Bytes(new{job.Account,job.ThreadId,job.Title,job.Text,job.Images,job.Due});
        File.WriteAllBytes(file,System.Security.Cryptography.ProtectedData.Protect(legacy,"VaultTimer-v1"u8.ToArray(),System.Security.Cryptography.DataProtectionScope.CurrentUser));
        Test(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(job.Text),"encrypted storage");
        var read=TimedMessage.Read(file);
        Test(!read.FullAccess&&read.Text==job.Text&&read.ThreadId==chat&&read.Images.Length==2&&read.Images[1].Bytes.SequenceEqual(sample.Bytes),"restore");
        static CheckBox SwitchFor(Window window) => (CheckBox)window.FindName("FullAccessSwitch");
        var blank=TimerEditor("demo",null);
        Test(SwitchFor(blank).IsChecked==true,"new messages default to full access");
        blank.Close();
        var editor=TimerEditor("demo",read);
        var access=SwitchFor(editor);
        Test(access.IsChecked==false,"old messages stay read-only");
        access.IsChecked=true;
        var panel=(FrameworkElement)editor.Content;
        panel.Margin=new Thickness(0);((Panel)panel).Background=Background;
        panel.Measure(new Size(580,710));panel.Arrange(new Rect(0,0,580,710));panel.UpdateLayout();
        capture(panel,Path.Combine(output,"timer-editor.png"));editor.Close();
        var plan=job with {Next=[new("Проверь результат и запусти тесты",[],10),new("Подготовь отчёт",[sample],0)]};
        var editor2=TimerEditor("demo",plan with {FullAccess=true});
        var body=(FrameworkElement)editor2.Content;
        body.Margin=new Thickness(0);((Panel)body).Background=Background;
        body.Measure(new Size(670,910));body.Arrange(new Rect(0,0,670,910));body.UpdateLayout();
        capture(body,Path.Combine(output,"scenario.png"));editor2.Close();
        timers=new TimerQueue(output);
        Test(timers.Load()==0&&timers.Pending.Single().Key==Guid.Empty,"restore legacy timer");
        var other=job with {FullAccess=true,ThreadId=Guid.NewGuid().ToString(),Title="Отчёт за неделю",Text="Собери список изменений по дням",Images=[]};
        var b=timers.Put(other);
        var c=timers.Put(other with {ThreadId=chat,Title=job.Title,Text="Проверь мобильную версию",Due=job.Due.AddMinutes(2)});
        var d=timers.Put(other with {Next=plan.Next,ThreadId=Guid.NewGuid().ToString(),Title="Документация",Text="Каких примеров не хватает в README?",Due=job.Due.AddHours(1)});
        Test(!timers.Due(job.Due.AddSeconds(-1),[],false,null).Any(),"no early send");
        Test(timers.Due(job.Due,[],false,null).Count()==2,"different chats in parallel");
        Test(timers.Due(c.Due,[chat],false,null).Single()==b,"one at a time per chat");
        Test(timers.Due(c.Due,[],false,Guid.Empty).Single()==b,"editing holds just this chat");
        Test(!timers.Due(c.Due,[],true,null).Any()&&timers.Due(job.Due.AddMinutes(6),[],true,null).Count()==2,"busy grace");
        Test(!timers.Due(c.Due,["a","b","c","d"],false,null).Any(),"parallel limit");
        var edited=timers.Put(other with {Due=job.Due.AddMinutes(-8)},b);
        Test(edited.Key==b.Key&&!timers.Contains(b)&&timers.Pending.First()==edited,"independent edit");
        var bad=Path.Combine(output,$"timed-message-{Guid.NewGuid():N}.bin");
        File.WriteAllText(bad,"invalid");
        Test(timers.Load()==1&&timers.Count==4,"damaged entry isolated");
        File.Delete(bad);
        Test(timers.Load()==0&&timers.Count==4&&timers.Read(timers.Pending.First()).ThreadId==other.ThreadId,"reload");
        Test(timers.Read(timers.Pending.First()).FullAccess&&timers.Pending.First().FullAccess&&!timers.Pending.Single(x=>x.Key==Guid.Empty).FullAccess,"independent permissions after reload");
        options.Private=false;OpenExtra(7);UpdateLayout();timerAnchor!.BringIntoView();UpdateLayout();
        capture(Stage,Path.Combine(output,"message-queue.png"));
        Test(PlannerTab.Tag as string=="On"&&CurrentPage.Text=="Планировщик","planner navigation");
        var islandShot=IslandContent(Selected,true);
        islandShot.Measure(new Size(380,260));islandShot.Arrange(new Rect(0,0,380,260));islandShot.UpdateLayout();
        capture(islandShot,Path.Combine(output,"island-planner.png"));
        Width=930;Height=610;UpdateLayout();ResizeBoard();RenderExtra();UpdateLayout();
        Test(SettingsTab.TranslatePoint(new Point(0,SettingsTab.ActualHeight),Stage).Y<=Stage.ActualHeight+1,"sidebar fits");
        capture(Stage,Path.Combine(output,"planner-small.png"));
        Width=1456;Height=940;UpdateLayout();ResizeBoard();RenderExtra();UpdateLayout();
        static IEnumerable<string> Labels(DependencyObject node){
            if(node is TextBlock t)yield return t.Text;
            for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var label in Labels(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))yield return label;
        }
        Test(Labels(Extra).Contains(job.Title),"visible titles");
        options.Private=true;RenderExtra();UpdateLayout();
        var hiddenIsland=IslandContent(Selected,true);
        Test(!Labels(hiddenIsland).Any(x=>x.Contains(other.Title)||x.Contains(other.Text)),"island privacy");
        Test(!Labels(Extra).Any(x=>x.Contains(job.Title)||x.Contains(job.Text)||x.Contains(other.Title)||x.Contains(other.Text)),"privacy");
        timers.Remove(timers.Pending.Single(x=>x.Key==c.Key));
        Test(timers.Load()==0&&timers.Count==3&&!timers.Pending.Any(x=>x.Key==c.Key),"cancel only one");
        foreach(var entry in timers.Pending.ToArray())timers.Remove(entry);
        Test(timers.Load()==0&&timers.Count==0,"no replay");
        var first=timers.Put(plan);
        Test(!MoveTimer(first,plan.Due.LocalDateTime.AddMinutes(10)),"no dragging in privacy");
        options.Private=false;
        Test(DragMinutes(60,360)==60&&DragMinutes(-15,360)==-15,"timeline snap");
        Test(!MoveTimer(first,DateTime.Now.AddHours(-1))&&MoveTimer(first,plan.Due.LocalDateTime.AddMinutes(10)),"move future only");
        var moved=timers.Pending.Single();
        Test(moved.Key==first.Key&&moved.Due==plan.Due.AddMinutes(10)&&moved.Total==3,"drag preserved steps");
        var startJob=timers.Read(moved);
        var held=timers.Begin(moved,startJob)!;
        Test(held.Held&&held.Step==2&&!timers.Due(DateTimeOffset.Now.AddDays(1),[],false,null).Any(),"no early step");
        Test(timers.Load()==0&&timers.Pending.Single().Held&&timers.Read(timers.Pending.Single()).Text==plan.Next[0].Text,"restart cannot replay");
        var step2=timers.Complete(timers.Pending.Single(),startJob,plan.Due);
        Test(step2.Step==2&&step2.Due==plan.Due.AddMinutes(10)&&!step2.Held,"delay from completion");
        var secondJob=timers.Read(step2);
        var tail=timers.Begin(step2,secondJob)!;
        var step3=timers.Complete(tail,secondJob,step2.Due);
        Test(step3.Due==step2.Due&&step3.Images==1&&step3.Step==3,"third step and attachments");
        Test(timers.Begin(step3,timers.Read(step3))==null&&timers.Load()==0&&timers.Count==0,"final step consumed");
        timers.Put(job);
        timers.NoteWaiting(job.Due,[chat],null);
        var late=job.Due.AddMinutes(17);
        Test(!timers.Due(late,[chat],false,null).Any(),"same chat still generating after five minutes");
        timers.ReleaseWaiting(chat,late,true,null);
        var released=timers.Due(late,[],false,null).Single();
        Test(released.Due==late,"same chat resumes after completion");
        timers.NoteWaiting(late,[chat],null);timers.ReleaseWaiting(chat,late,false,null);
        Test(timers.Pending.Single().Held&&!timers.Due(late,[],false,null).Any(),"no follow-up on lost response");
        timers.Remove(timers.Pending.Single());
        timers=null;options.Private=false;RenderExtra();
        var calls=new List<string>();
        bool accepted=false;
        void Simulate(string id,string status,bool allowed,bool full=false,string sandbox="readOnly"){
            var reply=JsonSerializer.SerializeToElement(new{approvalPolicy="never",sandbox=new{type=sandbox},thread=new{id,status=new{type=status},turns=Array.Empty<object>()}});
            var responses=new Queue<string>([
                JsonSerializer.Serialize(new{id=72,result=new{turn=new{id="t"}}}),
                JsonSerializer.Serialize(new{method="turn/completed",@params=new{threadId="other",turn=new{id="t",status="failed"}}}),
                JsonSerializer.Serialize(new{method="turn/completed",@params=new{threadId=chat,turn=new{id="t",status="completed"}}})]);
            CodexClient.SubmitTurn(job with {FullAccess=full},reply,()=>allowed,()=>accepted=true,
                line=>{calls.Add(line);return Task.CompletedTask;},()=>ValueTask.FromResult<string?>(responses.Dequeue())).GetAwaiter().GetResult();
        }
        foreach(var sampleCase in new[]{("wrong","idle",true),(chat,"active",true),(chat,"idle",false)}){
            try{Simulate(sampleCase.Item1,sampleCase.Item2,sampleCase.Item3);throw new Exception("unexpected delivery");}
            catch(InvalidOperationException){}
        }
        Test(!accepted&&calls.Count==0,"refuse busy or wrong chat and changed login");
        foreach(bool full in new[]{true,false}){
            try{Simulate(chat,"idle",true,full,full?"readOnly":"dangerFullAccess");throw new Exception("permissions mismatch accepted");}
            catch(TimerPermissionsException){}
        }
        Test(!accepted&&calls.Count==0,"reject incorrect rights before sending");
        Simulate(chat,"idle",true,true,"dangerFullAccess");
        Test(accepted&&calls.Count==1,"full permission delivery");
        accepted=false;calls.Clear();
        Simulate(chat,"idle",true);
        using var request=JsonDocument.Parse(calls.Single());
        var args=request.RootElement.GetProperty("params");var input=args.GetProperty("input");
        Test(accepted&&args.GetProperty("threadId").GetString()==chat&&input.GetArrayLength()==3&&
            input[0].GetProperty("text").GetString()==job.Text&&input[2].GetProperty("url").GetString()!.StartsWith("data:image/png;base64,"),"message with images");
        File.WriteAllText(Path.Combine(output,"timer.txt"),"PASS: sequence, interruption, delay, timeline drag, legacy read-only, full access, permission mismatches, queue, legacy migration, ordering, edit, cancel, grace, concurrent chats, synthetic app-server, exact thread, images, busy, changed login, privacy and DPAPI");
    }
}
