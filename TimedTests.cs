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
        Test(WaitForTimer(job,job.Due.AddSeconds(-1),false)&&!WaitForTimer(job,job.Due,false)&&
            WaitForTimer(job,job.Due.AddMinutes(2),true)&&!WaitForTimer(job,job.Due.AddMinutes(6),true),"deadline and grace");
        job.Save(file);
        Test(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(job.Text),"encrypted storage");
        var read=TimedMessage.Read(file);
        Test(read.Text==job.Text&&read.ThreadId==chat&&read.Images.Length==2&&read.Images[1].Bytes.SequenceEqual(sample.Bytes),"restore");
        var editor=TimerEditor("demo",job);
        var panel=(FrameworkElement)editor.Content;
        panel.Margin=new Thickness(0);((Panel)panel).Background=Background;
        panel.Measure(new Size(580,710));panel.Arrange(new Rect(0,0,580,710));panel.UpdateLayout();
        capture(panel,Path.Combine(output,"timer-editor.png"));editor.Close();
        scheduledMessage=job;options.Private=true;
        var card=TimedMessageCard();
        var text=(TextBlock)((StackPanel)((DockPanel)card.Child!).Children[1]).Children[1];
        Test(!text.Text.Contains(job.Title)&&!text.Text.Contains(job.Text),"private card");
        ClearTimedMessage();options.Private=false;
        var calls=new List<string>();
        bool accepted=false;
        void Simulate(string id,string status,bool allowed){
            var reply=JsonSerializer.SerializeToElement(new{thread=new{id,status=new{type=status},turns=Array.Empty<object>()}});
            var responses=new Queue<string>([
                JsonSerializer.Serialize(new{id=72,result=new{turn=new{id="t"}}}),
                JsonSerializer.Serialize(new{method="turn/completed",@params=new{threadId="other",turn=new{id="t",status="failed"}}}),
                JsonSerializer.Serialize(new{method="turn/completed",@params=new{threadId=chat,turn=new{id="t",status="completed"}}})]);
            CodexClient.SubmitTurn(job,reply,()=>allowed,()=>accepted=true,
                line=>{calls.Add(line);return Task.CompletedTask;},()=>ValueTask.FromResult<string?>(responses.Dequeue())).GetAwaiter().GetResult();
        }
        foreach(var sampleCase in new[]{("wrong","idle",true),(chat,"active",true),(chat,"idle",false)}){
            try{Simulate(sampleCase.Item1,sampleCase.Item2,sampleCase.Item3);throw new Exception("unexpected delivery");}
            catch(InvalidOperationException){}
        }
        Test(!accepted&&calls.Count==0,"refuse busy or wrong chat and changed login");
        Simulate(chat,"idle",true);
        using var request=JsonDocument.Parse(calls.Single());
        var args=request.RootElement.GetProperty("params");var input=args.GetProperty("input");
        Test(accepted&&args.GetProperty("threadId").GetString()==chat&&input.GetArrayLength()==3&&
            input[0].GetProperty("text").GetString()==job.Text&&input[2].GetProperty("url").GetString()!.StartsWith("data:image/png;base64,"),"message with images");
        File.WriteAllText(Path.Combine(output,"timer.txt"),"PASS: synthetic app-server, exact thread, images, busy, changed login, privacy and DPAPI");
    }
}
