using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    internal Window VerifyDashboard(string output)
    {
        if(!preview) throw new InvalidOperationException();
        static void Assert(bool ok,string name){if(!ok) throw new InvalidOperationException(name);}
        var now = new DateTimeOffset(DateTime.Today.AddHours(12));
        var today=DateOnly.FromDateTime(now.LocalDateTime);
        var q = new QuotaSnapshot(new(20,300,now.AddHours(1)),new(61,10080,now.AddDays(1)),now);
        var next = new QuotaSnapshot(new(8,300,now.AddHours(1)),new(59,10080,now.AddDays(1)),now.AddMinutes(2));
        var profile = store.Data.Profiles[0] with {Quotas=q, History=null};
        var balanced=profile with {Label="Both",Quotas=new(new(64,300,null),new(60,10080,null),now)};
        var weak=profile with {Label="Low",Quotas=new(new(100,300,null),new(1,10080,null),now)};
        var unmeasured=profile with {Label="Missing",Quotas=null};
        var weeklyOnly=profile with {Label="Weekly",Quotas=new(new(54,10080,null),null,now)};
        var empty=profile with {Label="Empty",Pinned=true,Quotas=new(new(0,300,null),new(75,10080,null),now)};
        var stale=profile with {Label="Stale",Pinned=true,Quotas=new(new(100,300,null),new(100,10080,null),now)};
        var smart=SmartProfiles.Order([stale,weak,empty,balanced,unmeasured,weeklyOnly],null,x=>x==stale).ToList();
        Assert(smart.SequenceEqual([balanced,weeklyOnly,weak,stale,unmeasured,empty]),"smart grouping, tighter window and weekly-only");
        Assert(Suggested([unmeasured,empty])==null,"no unusable suggestion");
        var measured = profile.Record(next);
        Assert(Metrics.Total(measured,1,today)=="12  /  2" && Metrics.Total(measured,7,today.AddDays(5))=="12  /  2"
            && Metrics.Total(measured,30,today.AddDays(30))=="—  /  —","observed usage");
        Assert(measured.Record(q)==measured && Metrics.Total(profile.Record(next with{Checked=now.AddMinutes(36)}),1,today)=="—  /  —","stale and gap");
        Assert(Metrics.Alert(q.First,next.First,next.Checked)!=null && Metrics.Alert(next.First,next.First,next.Checked)==null,"threshold alert");
        Assert(Metrics.Alert(next.First,new(100,300,now.AddHours(6)),now.AddHours(1))!=null,"reset alert");
        Assert(Metrics.Countdown(now.AddMinutes(134),now)=="через 2 ч 14 мин" && Metrics.Countdown(now,now)=="Ждём сброса","reset timer");
        var holdoff=new QuotaSchedule();
        holdoff.Complete(profile.Identity.Id,now,false,true);
        Assert(holdoff.Next([profile],null,now.AddMinutes(29))==null && holdoff.Next([profile],null,now.AddMinutes(30))!=null,"denial cooldown");
        var second=store.Data.Profiles[1] with {Quotas=new(new(77,300,now.AddMinutes(33)),new(44,10080,null),now)};
        Assert(Metrics.Sort([profile,second],SortMode.Short,null,now).First()==second &&
            Metrics.Sort([profile,second],SortMode.Week,null,now).First()==profile &&
            Metrics.Sort([profile,second],SortMode.Reset,null,now).First()==second &&
            Metrics.Sort([profile,second],SortMode.Plan,null,now).First()==second,"quota, plan and reset sort");
        var authBefore=store.ReadActive()!;
        store.Pin(profile);
        store.Rename(profile,profile.Label,today.AddDays(14));
        store.Save(profile.Auth);
        var original=store.Data.Profiles[0];
        Assert(original.Pinned && original.ManualEnd==today.AddDays(14) &&
            Metrics.Sort(store.Data.Profiles,SortMode.Name,null,now).First()==original,"persistent pin and date");
        var backup=Path.Combine(output,"demo.cabak");
        store.ExportLocal(backup);
        Assert(store.ReadBackup(backup).Count==0,"backup deduplication");
        store.Forget(original);
        var missing=store.ReadBackup(backup);
        Assert(missing.Count==1 && missing[0].Pinned && missing[0].ManualEnd==original.ManualEnd,"backup restore");
        store.Merge(new(missing,0,0,0));
        Assert(store.ReadActive()!.SequenceEqual(authBefore),"backup active identity");
        var raw=File.ReadAllBytes(backup);
        raw[^1]^=1; File.WriteAllBytes(backup,raw);
        try{store.ReadBackup(backup);throw new Exception("tamper accepted");}
        catch(System.Security.Cryptography.CryptographicException){}
        store.ExportLocal(backup);
        var stamp=DateTimeOffset.Now.AddSeconds(1);
        store.SaveUsage(store.Data.Profiles.ToDictionary(p=>p.Identity.Id,p=>new QuotaSnapshot(
            new(p.Identity.Id==activeId?71:p.Quotas?.Windows.Short?.Remaining??15,300,stamp.AddMinutes(133)),
            new(p.Identity.Id==activeId?85:p.Quotas?.Windows.Long?.Remaining??55,10080,stamp.AddDays(3).AddHours(2)),stamp)));
        foreach(var p in store.Data.Profiles) schedule.Complete(p.Identity.Id,stamp,true);
        Refresh(activeId);
        TogglePrivacy(this,new RoutedEventArgs());
        Assert(ProfileList.Items.Cast<ProfileRow>().All(row=>!row.Label.Contains('@')&&row.Email.Length==0) &&
            ActiveEmail.Text=="Почта скрыта" && DetailName.Text.StartsWith("Аккаунт "),"private list and detail");
        TogglePrivacy(this,new RoutedEventArgs());
        Assert(Period.Text.Contains("14 дн.") && FirstReset.Text.Contains("через") && TrayLine(Selected!).Contains("71%"),"profile dashboard");
        var dialog=SettingsDialog(out _,out _);
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        dialog.Left=-16000; dialog.Top=-16000; dialog.ShowInTaskbar=false;
        return dialog;
    }
}
