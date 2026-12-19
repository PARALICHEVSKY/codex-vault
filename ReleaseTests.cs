using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text.Json;

namespace CodexAccounts;

public sealed partial class App
{
    private static void VerifyLocalQuota(string output)
    {
        var dir=Path.Combine(output,"demo-sessions");Directory.CreateDirectory(dir);
        var account=Guid.NewGuid().ToString("D");var other=Guid.NewGuid().ToString("D");
        var now=DateTimeOffset.UtcNow;
        var path=Path.Combine(dir,"rollout-demo.jsonl");
        string Header(string accountId,bool scoped=true)=>JsonSerializer.Serialize(new{type="session_meta",payload=new{
            creator_account_id=accountId,creator_user_id="demo",account_scoped=scoped}})+"\n";
        string Sample(int age=3,int percent=22,string bucket="codex",int until=7200,string type="event_msg")=>
            JsonSerializer.Serialize(new {timestamp=now.AddSeconds(-age),type,payload=new {type="token_count",rate_limits=new{
                limit_id=bucket,primary=new{window_minutes=300,used_percent=percent,resets_at=now.AddSeconds(until).ToUnixTimeSeconds()},
                secondary=new{window_minutes=10080,used_percent=45,resets_at=now.AddDays(1).ToUnixTimeSeconds()}
            }}})+"\n";
        var feed=new LocalQuota();
        File.WriteAllText(path,Header(account)+new string('x',800000)+"\n"+Sample()+"{");
        File.SetLastWriteTimeUtc(path,now.UtcDateTime.AddDays(-3));
        var live=feed.Scan(dir,[account],now).Single();
        Need(live.Owner==account && live.Scoped && live.Value.First?.Remaining==78 && live.Value.Second?.Remaining==55 &&
            live.Value.Source==LocalQuota.Source,"local windows, large file and partial tail");
        Need(feed.Scan(dir,[other],now).Count==0 && feed.Scan(dir,[account,account],now).Count==0,"foreign and ambiguous profiles");
        Need(feed.Scan(dir,[account],now.AddMinutes(6)).Count==0,"cached age");
        File.AppendAllText(path,"\n"+Sample(1,38));
        File.SetLastWriteTimeUtc(path,now.UtcDateTime.AddDays(-3));
        Need(feed.Scan(dir,[account],now).Single().Value.First?.Remaining==62,"appended measurement");
        File.WriteAllText(Path.Combine(dir,"rollout-new.jsonl"),Header(account)+Sample(0,42));
        Need(feed.Scan(dir,[account],now).Single().Value.First?.Remaining==58,"newest across files");
        var bad=new[]{Header(other)+Sample(),Header(account,false)+Sample(),Header(account)+Sample(301),
            Header(account)+Sample(-85),Header(account)+Sample(percent:109),Header(account)+Sample(bucket:"other"),
            Header(account)+Sample(until:-1),Header(account)+Sample(type:"message"),Header(account)+Sample().TrimEnd(),
            Header(account)+"""{"type":"event_msg","payload":{"type":"token_count","rate_limits":null}}"""+"\n"};
        var rejected=Path.Combine(output,"rejected");Directory.CreateDirectory(rejected);
        for(int i=0;i<bad.Length;i++)File.WriteAllText(Path.Combine(rejected,"rollout-"+i+".jsonl"),bad[i]);
        Need(feed.Scan(rejected,[account],now).Count==0,"reject stale, future, foreign, malformed, reset and other buckets");
        var demo=new Profile(new Identity("a","demo@example.test","plus",account),"test",[1],now,live.Value);
        var second=demo with {Identity=demo.Identity with{Id="b",AccountId=other},Quotas=null};
        var sample=live.Value;
        var login=now.AddMinutes(-1);
        var events=new List<LocalQuota.Reading>{new(account,true,sample)};
        var first=demo with {Quotas=null};
        Need(LocalQuota.ForActive([first,second],first.Identity,login,events,now)==sample,"active scoped creator");
        Need(LocalQuota.ForActive([first,second],second.Identity,login,events,now)==null,"resumed thread cannot write to old or unverified account");
        Need(LocalQuota.ForActive([first,second],first.Identity,now,events,now)==null,"reject pre-login sample");
        var anchored=second with{Quotas=sample with{Source="Desktop",Checked=login.AddSeconds(1)}};
        Need(LocalQuota.ForActive([first,anchored],second.Identity,login,events,now)==sample,"resumed thread with both windows confirmed");
        Need(LocalQuota.ForActive([demo,anchored],second.Identity,login,events,now)==null,"ambiguous reset timestamps");
        var diff=anchored with{Quotas=anchored.Quotas! with{Second=sample.Second! with{Reset=now.AddDays(2)}}};
        Need(LocalQuota.ForActive([first,diff],second.Identity,login,events,now)==null,"different weekly reset");
        var dup=second with{Identity=second.Identity with{AccountId=account}};
        Need(LocalQuota.ForActive([first,dup],first.Identity,login,events,now)==null,"two local identities on the same account");

        // Legacy rollouts written before Codex added account_scoped (including long-lived
        // threads resumed under another login and threads of removed profiles) are not
        // trusted by their header creator. They are applied only after the reset windows
        // are confirmed by the active profile's fresh quota.
        var legacyDir=Path.Combine(output,"legacy-sessions");Directory.CreateDirectory(legacyDir);
        string LegacyHeader(string accountId)=>JsonSerializer.Serialize(new{type="session_meta",payload=new{
            creator_account_id=accountId,creator_user_id="demo"}})+"\n";
        var unknown=Guid.NewGuid().ToString("D");
        var legacyPath=Path.Combine(legacyDir,"rollout-legacy.jsonl");
        File.WriteAllText(legacyPath,LegacyHeader(unknown)+Sample(1,35));
        var legacy=feed.Scan(legacyDir,[other],now).Single();
        Need(!legacy.Scoped && legacy.Owner==unknown && legacy.Value.First?.Remaining==65,"legacy rollout reading for unknown creator");
        var legacyEvents=new List<LocalQuota.Reading>{legacy};
        Need(LocalQuota.ForActive([first,anchored],second.Identity,login,legacyEvents,now)==legacy.Value,"legacy rollout confirmed by matching windows");
        Need(LocalQuota.ForActive([first,second],second.Identity,login,legacyEvents,now)==null,"legacy rollout rejected without fresh prior");
        var stalePrior=second with{Quotas=anchored.Quotas! with{Checked=login.AddSeconds(-1)}};
        Need(LocalQuota.ForActive([first,stalePrior],second.Identity,login,legacyEvents,now)==null,"legacy rollout rejected with pre-login prior");
        var shifted=anchored with{Quotas=anchored.Quotas! with{First=sample.First! with{Reset=now.AddHours(6)}}};
        Need(LocalQuota.ForActive([first,shifted],second.Identity,login,legacyEvents,now)==null,"legacy rollout rejected when windows differ");
        File.Delete(legacyPath);
        File.WriteAllText(Path.Combine(legacyDir,"rollout-legacy-own.jsonl"),LegacyHeader(account)+Sample(1,35));
        var ownLegacy=feed.Scan(legacyDir,[account],now).Single();
        Need(!ownLegacy.Scoped && ownLegacy.Owner==account,"legacy header keeps creator for reference");
        var ownLegacyEvents=new List<LocalQuota.Reading>{ownLegacy};
        Need(LocalQuota.ForActive([first,second],first.Identity,login,ownLegacyEvents,now)==null,"legacy own creator still needs confirmation");
        var ownPrior=first with{Quotas=sample with{Source=LocalQuota.Source,Checked=login.AddSeconds(1)}};
        Need(LocalQuota.ForActive([ownPrior,second],first.Identity,login,ownLegacyEvents,now)==ownLegacy.Value,"legacy own creator confirmed by fresh prior");
        var cycle=new QuotaSchedule();
        Need(cycle.Next([demo,second],"a",now,LocalQuota.Fresh)=="b" && cycle.Next([demo],"a",now,LocalQuota.Fresh)==null,"skip redundant CLI request");
    }

    private static void Verify22Storage(string output)
    {
        VerifyLocalQuota(output);
        var path=Path.Combine(output,"isolated");
        var vault=new Vault(path);
        var store=new AccountStore(path,vault,()=>false);
        var p=Example("example-22","preview@example.test","plus");
        store.Save(p,"Fictional");
        var profile=store.Data.Profiles.Single();
        var id=profile.Identity.Id;
        var today=DateOnly.FromDateTime(DateTime.Today);
        store.AddTime(id,today.AddDays(-40),300);
        store.AddTime(id,today,12);
        store.AddTime(id,today,20);
        store.VerifyDisk();
        var other=new Vault(path);other.Load();
        Need(other.Data.Profiles.Single().History!.Sum(d=>d.Seconds)==332,"active time survives restart");
        var check=new DateTimeOffset(DateTime.Today.AddHours(11));
        var retained=Metrics.Record([new(today.AddDays(-370),4,2),new(today.AddDays(-150),2,1),new(today,3,2,70)],
            new(new(81,300,null),null,check),new(new(71,300,null),null,check.AddMinutes(2)));
        Need(retained.Count==2 && retained.Last().Seconds==70 && retained.Last().Short==13,"year retention and time merge");
        try {Vault.Validate(new VaultData{Profiles=[profile,profile]});throw new Exception("duplicate accepted");}
        catch(InvalidDataException){}
        var bytes=vault.EncryptedCopy();bytes[20]^=1;
        var filename=Path.Combine(path,"accounts.vault");
        File.WriteAllBytes(filename,bytes);
        try{store.VerifyDisk();throw new Exception("changed vault accepted");}
        catch(InvalidDataException){}
        try {store.AddTime(id,today,5);throw new Exception("overwrote changed vault");}
        catch(InvalidDataException){}
        Need(File.ReadAllBytes(filename).SequenceEqual(bytes),"corrupt vault preserved");
        Journal.Write(EventKind.VaultFailure);Journal.Write(EventKind.VaultFailure);
        Journal.Use(output);
        Need(Journal.Lines().Count()==1 && !File.ReadAllText(Path.Combine(output,"events.log")).Contains("example"),"safe events without identity");
        byte[] Data(string who,int lag,double used)=>JsonSerializer.SerializeToUtf8Bytes(new {
            accountId=who,measuredAt=check.AddSeconds(-lag).ToUnixTimeSeconds(),
            rateLimits=new {limitId="codex",primary=new {usedPercent=used,windowDurationMins=300,resetsAt=check.AddMinutes(90).ToUnixTimeSeconds()}}
        });
        var sample=CodexAccounts.MainWindow.DesktopSample(Data(profile.Identity.AccountId,1,25),[profile],check);
        Need(sample.Item2.First?.Remaining==75 && sample.Item2.Source=="Desktop","desktop-only quota");
        foreach(var bad in new[]{Data("other",1,22),Data(profile.Identity.AccountId,301,22),Data(profile.Identity.AccountId,1,101)})
        {
            try { CodexAccounts.MainWindow.DesktopSample(bad,[profile],check);throw new Exception("unsafe sample accepted"); }
            catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException){}
        }
    }
}

public sealed partial class MainWindow
{
    private void Verify22(string output,Action<FrameworkElement,string> capture)
    {
        void Test(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        void Shot(string name){UpdateLayout();capture((FrameworkElement)Content,Path.Combine(output,name+".png"));}
        var p=Selected!;var id=p.Identity.Id;
        var now=new DateTimeOffset(DateTime.Today.AddHours(11));
        var today=DateOnly.FromDateTime(DateTime.Today);
        TrackTime(now,id);TrackTime(now.AddSeconds(4),id);TrackTime(now.AddHours(1),id);
        TrackTime(now.AddHours(1).AddSeconds(4),null);
        Test(elapsed.Count==1 && elapsed.Single().Value==4,"exclude gaps and idle");
        FlushTime();Test(elapsed.Count==0 && Selected!.History!.Single(d=>d.Day==today).Seconds==4,"record active time");
        p=Selected!;
        var history=p.History!.ToList();
        var rng=new Random(138);p.History!.Clear();
        for(int i=360;i>=0;i--)
        {
            var day=today.AddDays(-i);
            if(i>0 && rng.Next(6)==0)continue;
            int minutes=rng.Next(12,285)/(day.DayOfWeek is DayOfWeek.Sunday or DayOfWeek.Saturday?3:1);
            p.History.Add(new(day,Math.Round(minutes*.39),Math.Round(minutes*.07),minutes*60));
        }
        OpenExtra(3);Shot("activity");
        Test(ActivityTab.Tag as string=="On" && Extra.Children.Count>=6,"activity screen");
        heatMetric=1;RenderExtra();Shot("heatmap");heatMetric=0;
        p.History!.Clear();p.History.AddRange(history);
        SetView(true);
        var cached=ChartArea.Children[0];RenderOverview();
        Test(ReferenceEquals(cached,ChartArea.Children[0]),"skip chart rebuild");
        var saved=Width;
        SetMini(true);Shot("mini");
        Test(MiniView.IsVisible && !Workspace.IsVisible && Width<=450,"mini-mode");
        options.Hello=true;Lock();UpdateLayout();
        Test(!MiniView.IsVisible && ScreenLock.IsVisible,"mini lock");
        locked=false;ScreenLock.Visibility=Visibility.Collapsed;options.Hello=false;
        SetMini(false);UpdateLayout();
        Test(Workspace.IsVisible && Width==saved,"restore full size");
        options.AccentHex="FFC48B";options.Wallpaper=Path.Combine(output,"widget.png");
        ApplyTheme();UpdateLayout();
        Test(Backdrop.Source!=null && Backdrop.Visibility==Visibility.Visible && Backdrop.Effect!=null,"wallpaper loaded");
        options.Private=true;ApplyTheme();Test(Backdrop.Visibility==Visibility.Visible && Backdrop.Effect!=null,"private wallpaper");
        options.Private=false;options.Wallpaper=null;options.AccentHex=null;ApplyTheme();
        var styled=Selected!;
        var original=styled.Info;
        var style=(original??new Details()) with{AccentHex="FAFAFA",BackgroundPath=Path.Combine(output,"widget.png")};
        store.Rename(styled,styled.Label,styled.ManualEnd,style);Refresh(styled.Identity.Id);
        Test(Backdrop.Visibility==Visibility.Visible && profileStyle.accent=="FAFAFA","individual background and accent");
        Refresh(store.Data.Profiles.First(x=>x.Identity.Id!=styled.Identity.Id).Identity.Id);
        Test(profileStyle.accent==null && Backdrop.Visibility==Visibility.Collapsed,"switch appearance");
        Refresh(styled.Identity.Id);
        var originalPhoto=Backdrop.Source;
        TogglePrivacy(this,new RoutedEventArgs());UpdateLayout();
        Test(profileStyle.accent==null && profileStyle.background==style.BackgroundPath &&
             Backdrop.IsVisible && originalPhoto!=null && ReferenceEquals(originalPhoto,Backdrop.Source),"personal wallpaper in privacy");
        SetMini(true);Test(!Backdrop.IsVisible,"mini hides wallpaper");
        SetMini(false);UpdateLayout();Test(Backdrop.IsVisible,"private wallpaper after mini");
        locked=true;ApplyTheme();Test(!Backdrop.IsVisible && Backdrop.Source==null,"lock hides wallpaper");
        locked=false;ApplyTheme();Test(Backdrop.IsVisible && Backdrop.Source!=null,"private wallpaper after unlock");
        TogglePrivacy(this,new RoutedEventArgs());store.Rename(styled,styled.Label,styled.ManualEnd,original??new Details());
        Refresh(styled.Identity.Id);ApplyTheme();
        for(int i=0;i<3;i++)
        {
            options.WidgetSize=i;options.Rings=i!=0;
            var content=WidgetContent(p);
            content.Measure(new Size(WidgetWidth,double.PositiveInfinity));
            content.Arrange(new Rect(0,0,WidgetWidth,content.DesiredSize.Height));
            content.UpdateLayout();
            capture(content,Path.Combine(output,$"widget-{i}.png"));
        }
        options.WidgetSize=1;options.Rings=true;
        CheckIntegrity();Test(integrity?.Contains("ошибок нет")==true,"integrity status");
        SetView(true);
    }
}
