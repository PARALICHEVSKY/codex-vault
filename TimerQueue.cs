using System.IO;

namespace CodexAccounts;

// Keep attachment bytes on disk until an item is edited or dispatched.
internal sealed record TimerEntry(Guid Key, string Account, string ThreadId, string Title,
    string Preview, int Images, DateTimeOffset Due, DateTime Created, bool FullAccess, int Step, int Total, bool Held)
{
    internal static TimerEntry From(Guid key, TimedMessage job, DateTime created)
    {
        var preview=job.Text[..Math.Min(job.Text.Length,120)].ReplaceLineEndings(" ");
        return new(key,job.Account,job.ThreadId,job.Title,preview,job.Images.Length,job.Due,created,job.FullAccess,job.CompletedSteps+1,job.CompletedSteps+1+job.Next.Length,job.Held);
    }
}

internal sealed class TimerQueue(string folder)
{
    private readonly Dictionary<Guid,TimerEntry> entries=new();
    private readonly HashSet<Guid> queuedBehindTurn=new();
    internal IEnumerable<TimerEntry> Pending=>entries.Values.OrderBy(x=>x.Due).ThenBy(x=>x.Created).ThenBy(x=>x.Key);
    internal int Count=>entries.Count;
    internal bool Contains(TimerEntry item)=>entries.TryGetValue(item.Key,out var value)&&ReferenceEquals(value,item);
    private string PathFor(Guid key)=>Path.Combine(folder,key==Guid.Empty?"timed-message.bin":$"timed-message-{key:N}.bin");

    // The single legacy timer keeps its old file, so an interrupted upgrade cannot duplicate it.
    internal int Load()
    {
        entries.Clear();queuedBehindTurn.Clear();
        if(!Directory.Exists(folder))return 0;
        int failed=0;
        foreach(var path in Directory.EnumerateFiles(folder,"timed-message*.bin")){
            var stem=Path.GetFileNameWithoutExtension(path);
            Guid key=Guid.Empty;
            if(stem!="timed-message" && (!stem.StartsWith("timed-message-",StringComparison.Ordinal)||
               !Guid.TryParseExact(stem["timed-message-".Length..],"N",out key)||key==Guid.Empty))continue;
            try{entries[key]=TimerEntry.From(key,TimedMessage.Read(path),File.GetCreationTimeUtc(path));}
            catch(Exception ex) when(ex is not OutOfMemoryException){failed++;}
        }
        return failed;
    }

    internal TimerEntry Put(TimedMessage job,TimerEntry? previous=null)
    {
        if(previous!=null&&(!Contains(previous)||previous.Account!=job.Account))throw new InvalidOperationException();
        var key=previous?.Key??Guid.NewGuid();
        job.Save(PathFor(key));queuedBehindTurn.Remove(key);
        return entries[key]=TimerEntry.From(key,job,previous?.Created??DateTime.UtcNow);
    }

    internal TimedMessage Read(TimerEntry entry)
    {
        if(!Contains(entry))throw new InvalidOperationException();
        var job=TimedMessage.Read(PathFor(entry.Key));
        if(TimerEntry.From(entry.Key,job,entry.Created)!=entry)throw new InvalidDataException();
        return job;
    }

    // Commit a non-runnable remainder before delivery. A restart can never replay a sent step.
    internal TimerEntry? Begin(TimerEntry item,TimedMessage job)
    {
        if(item.Held)throw new InvalidOperationException();
        if(job.Next.Length==0){Remove(item);return null;}
        return Put(job.Advance(DateTimeOffset.Now,true),item);
    }

    internal TimerEntry Complete(TimerEntry held,TimedMessage job,DateTimeOffset now)
    {
        if(!held.Held||!Contains(held))throw new InvalidOperationException();
        return Put(job.Advance(now,false),held);
    }

    internal void Suspend(TimerEntry entry)
    {
        if(Contains(entry))entries.Remove(entry.Key);
        queuedBehindTurn.Remove(entry.Key);
    }

    internal void Remove(TimerEntry entry)
    {
        if(!Contains(entry))throw new InvalidOperationException();
        File.Delete(PathFor(entry.Key));
        entries.Remove(entry.Key);
        queuedBehindTurn.Remove(entry.Key);
    }

    // Only extend the grace window when Vault itself is waiting on this chat.
    internal void NoteWaiting(DateTimeOffset now,string[] running,Guid? editing)
    {
        if(running.Length==0)return;
        foreach(var entry in Pending){
            if(entry.Due>now)break;
            if(entry.Key!=editing&&!entry.Held&&now-entry.Due<=TimedMessage.Grace&&
                running.Contains(entry.ThreadId,StringComparer.OrdinalIgnoreCase))queuedBehindTurn.Add(entry.Key);
        }
    }

    internal void ReleaseWaiting(string chat,DateTimeOffset now,bool completed,Guid? editing)
    {
        var waiting=Pending.Where(e=>queuedBehindTurn.Contains(e.Key)&&
            string.Equals(e.ThreadId,chat,StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach(var entry in waiting){
            queuedBehindTurn.Remove(entry.Key);
            if(entry.Key==editing)continue;
            Put(Read(entry) with {Due=now,Held=!completed},entry);
            now=now.AddTicks(1);
        }
    }

    internal IEnumerable<TimerEntry> Due(DateTimeOffset now,IEnumerable<string> running,bool busy,Guid? editing)
    {
        var active=new HashSet<string>(running,StringComparer.OrdinalIgnoreCase);
        var reserved=new HashSet<string>(active,StringComparer.OrdinalIgnoreCase);
        int slots=busy?0:Math.Max(0,4-reserved.Count);
        foreach(var item in Pending){
            if(item.Due>now)break;
            if(item.Held||(queuedBehindTurn.Contains(item.Key)&&active.Contains(item.ThreadId)))continue;
            if(item.Key==editing){reserved.Add(item.ThreadId);continue;}
            if(now-item.Due>TimedMessage.Grace){yield return item;continue;}
            if(slots==0||!reserved.Add(item.ThreadId))continue;
            slots--;
            yield return item;
        }
    }
}
