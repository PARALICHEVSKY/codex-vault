namespace CodexAccounts;

// Only quota readings and in-memory identifiers belong here. No chat or login data.
internal sealed class NightWatch
{
    internal HashSet<string> Selected { get; } = new(StringComparer.Ordinal);
    internal int Minutes { get; set; } = 480; // Zero means no deadline.
    internal static bool TryMinutes(string hours,string minutes,out int result)
    {
        result=0;
        if(!int.TryParse(hours.Trim() is ""?"0":hours,out int h) || h is <0 or >999999 ||
           !int.TryParse(minutes.Trim() is ""?"0":minutes,out int m) || m is <0 or >59)return false;
        result=h*60+m;
        return result>0;
    }
    internal static string Duration(int n)=> n==0?"Без ограничения":n<60?$"{n} мин":
        n%60==0?$"{n/60} ч":$"{n/60} ч {n%60} мин";
    internal static string Continuation(string draft)=>string.IsNullOrWhiteSpace(draft)?"Продолжи":draft.Trim();
    internal DateTimeOffset? Until { get; private set; }
    internal DateTimeOffset NextReview { get; private set; }
    internal bool Running { get; private set; }
    internal bool WaitingReset { get; set; }
    internal string? WaitNote { get; set; }
    internal List<(DateTimeOffset At,string Text)> Events { get; } = [];

    internal void Log(DateTimeOffset now,string text)
    {
        Events.Insert(0,(now,text));
        if(Events.Count>80)Events.RemoveAt(80);
    }

    internal bool Begin(DateTimeOffset now)
    {
        if(Running || Selected.Count==0)return false;
        Running=true;
        WaitingReset=false;
        WaitNote=null;
        Until=Minutes==0?null:now.AddMinutes(Minutes);
        NextReview=now;
        Events.Clear();
        Log(now,$"Старт  ·  {Duration(Minutes)}. Профилей выбрано — {Selected.Count}.");
        return true;
    }

    internal void Reviewed(DateTimeOffset now)=>NextReview=now.AddMinutes(1);

    internal bool Stop(DateTimeOffset now,string reason)
    {
        if(!Running)return false;
        Running=false;
        WaitingReset=false;
        WaitNote=null;
        Log(now,reason);
        return true;
    }

    internal void Retain(IEnumerable<string> available)=>Selected.IntersectWith(available);

    // True when the account has just run out of one of its two quota windows.
    // The reading must be fresh, otherwise a stale zero could trigger a needless switch.
    internal static bool Exhausted(QuotaSnapshot? sample,DateTimeOffset now,TimeSpan maxAge,out string window)
    {
        window="";
        if(sample==null || sample.Checked>now.AddSeconds(15) || now-sample.Checked>maxAge)return false;
        var (a,b)=sample.Windows;
        if(a?.Minutes!=300)a=null;
        if(b?.Minutes!=10080)b=null;
        bool shortDone=a?.Remaining<=0.5 && !(a.Reset is {} sr && sr<=now);
        bool weekDone=b?.Remaining<=0.5 && !(b.Reset is {} wr && wr<=now);
        if(shortDone && weekDone)window="5 часов и неделя";
        else if(shortDone)window="5 часов";
        else if(weekDone)window="Неделя";
        return window.Length>0;
    }

    // An account is available when neither window is exhausted. Once the reset time has
    // passed, the window is treated as available even if the last reading still shows zero.
    internal static bool Available(QuotaSnapshot? sample,DateTimeOffset now)
    {
        if(sample==null)return true; // unknown: try it, the switch step refreshes the quota first
        var (a,b)=sample.Windows;
        bool Free(QuotaWindow? w)=>w==null || (w.Reset is {} r && r<=now) || w.Remaining>0.5;
        return Free(a) && Free(b);
    }

    // Picks the next available account in the selected order, starting after the current
    // account and wrapping around. The current account itself is considered last, so an
    // account whose own window has reset can be used again.
    internal static string? NextAvailable(IReadOnlyList<(string Id,QuotaSnapshot? Quota)> order,string? currentId,DateTimeOffset now)
    {
        int n=order.Count;
        if(n==0)return null;
        int start=0;
        if(currentId!=null)
        {
            int at=-1;
            for(int i=0;i<n;i++)if(order[i].Id==currentId){at=i;break;}
            if(at>=0)start=(at+1)%n;
        }
        for(int k=0;k<n;k++)
        {
            var item=order[(start+k)%n];
            if(Available(item.Quota,now))return item.Id;
        }
        return null;
    }

    internal static (string Id,DateTimeOffset At)? NearestReset(IReadOnlyList<(string Id,QuotaSnapshot? Quota)> order,DateTimeOffset now)
    {
        (string Id,DateTimeOffset At)? best=null;
        foreach(var item in order)
        {
            if(item.Quota==null)continue;
            var (a,b)=item.Quota.Windows;
            foreach(var w in new[]{a,b})
                if(w?.Remaining<=0.5 && w.Reset is {} r && r>now && (best==null || r<best.Value.At))best=(item.Id,r);
        }
        return best;
    }
}
