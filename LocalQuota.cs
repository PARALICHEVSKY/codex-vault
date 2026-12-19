using System.Buffers;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace CodexAccounts;

// Only the file's scoped creator and numeric token_count measurements are retained.
// No content, credentials, or identifiers are written to the event journal.
internal sealed class LocalQuota
{
    internal const string Source="Codex · событие";
    private const int HeaderLimit=128*1024,TailLimit=512*1024;
    private enum RolloutKind { Invalid, Scoped, Legacy }
    private readonly Dictionary<string,(long Stamp,long Size,string? Id,RolloutKind Kind,QuotaSnapshot? Value)> cache=new();
    private Dictionary<string,long> seenSizes=new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> lastAllowed=new(StringComparer.OrdinalIgnoreCase);
    internal sealed record Reading(string? Owner,bool Scoped,QuotaSnapshot Value);
    private static bool Recent(QuotaSnapshot value,DateTimeOffset now) =>
        value.Checked>now.AddMinutes(-5) && value.Checked<=now.AddSeconds(10) &&
        !(value.First?.Reset<=now || value.Second?.Reset<=now);

    internal static bool Fresh(Profile p)=>p.Quotas is {Source:Source} q && Recent(q,DateTimeOffset.UtcNow);

    // A resumed thread keeps its original creator. It is never a routing key for writes.
    // A scoped rollout written by the active account itself is trusted directly. A
    // rollout created by another account, and every legacy rollout without the
    // account_scoped flag, is applied only after its reset windows match the active
    // profile's fresh quota: that confirms the thread is being written by the active
    // login rather than by an old session that still holds another login.
    internal static QuotaSnapshot? ForActive(List<Profile> profiles,Identity active,DateTimeOffset login,
        IEnumerable<Reading> samples,DateTimeOffset now)
    {
        var p=profiles.SingleOrDefault(x=>x.Identity.Id==active.Id);
        if(p==null || !string.Equals(p.Identity.AccountId,active.AccountId,StringComparison.OrdinalIgnoreCase) ||
            profiles.Count(x=>string.Equals(x.Identity.AccountId,active.AccountId,StringComparison.OrdinalIgnoreCase))!=1)return null;
        var prior=p.Quotas;
        foreach(var reading in samples.OrderByDescending(row=>row.Value.Checked))
        {
            var q=reading.Value;
            if(q.Checked<=login || q.Checked<=prior?.Checked || !Recent(q,now))continue;
            bool SameWindows(QuotaSnapshot? other)
            {
                if(other==null || q.Windows.Short?.Reset is not {} a || q.Windows.Long?.Reset is not {} b ||
                    other.Windows.Short?.Reset is not {} x || other.Windows.Long?.Reset is not {} y)return false;
                int tolerance=other.Source=="Switcher"?61:2;
                return Math.Abs((a-x).TotalSeconds)<=tolerance && Math.Abs((b-y).TotalSeconds)<=tolerance;
            }
            if(profiles.Any(x=>x!=p && SameWindows(x.Quotas)))continue;
            bool ownScoped=reading.Scoped && reading.Owner!=null &&
                string.Equals(reading.Owner,active.AccountId,StringComparison.OrdinalIgnoreCase);
            if(!ownScoped)
            {
                if(prior==null || prior.Checked<login || prior.Source is not ("Desktop" or "Codex" or "Switcher" or ChatGptUsageClient.Source or Source) ||
                    !SameWindows(prior))continue;
            }
            if(SameWindows(prior) && (q.Windows.Short?.Remaining>prior?.Windows.Short?.Remaining ||
                q.Windows.Long?.Remaining>prior?.Windows.Long?.Remaining))continue;
            return q;
        }
        return null;
    }

    private static (string? Id,RolloutKind Kind) Owner(ReadOnlyMemory<byte> line)
    {
        using var doc=JsonDocument.Parse(line);
        var obj=doc.RootElement;
        if(obj.GetProperty("type").GetString()!="session_meta")return (null,RolloutKind.Invalid);
        var meta=obj.GetProperty("payload");
        if(meta.TryGetProperty("account_scoped",out var scoped))
        {
            // Explicit flag: only account-scoped rollouts are trusted by their creator.
            if(scoped.ValueKind!=JsonValueKind.True)return (null,RolloutKind.Invalid);
            if(!meta.TryGetProperty("creator_user_id",out var user) || user.ValueKind!=JsonValueKind.String ||
                string.IsNullOrWhiteSpace(user.GetString()))return (null,RolloutKind.Invalid);
            var owner=meta.TryGetProperty("creator_account_id",out var ownerEl) && ownerEl.ValueKind==JsonValueKind.String?ownerEl.GetString():null;
            return Guid.TryParseExact(owner,"D",out var guid) && guid!=Guid.Empty
                ?(guid.ToString("D"),RolloutKind.Scoped):(null,RolloutKind.Invalid);
        }
        // Codex versions before account_scoped wrote session_meta without that flag.
        // The creator is kept for reference only: a legacy thread can be resumed by a
        // different login, so such rollouts are never trusted by their creator alone.
        var legacy=meta.TryGetProperty("creator_account_id",out var legacyEl) && legacyEl.ValueKind==JsonValueKind.String?legacyEl.GetString():null;
        return Guid.TryParseExact(legacy,"D",out var legacyGuid) && legacyGuid!=Guid.Empty
            ?(legacyGuid.ToString("D"),RolloutKind.Legacy):(null,RolloutKind.Legacy);
    }

    private static QuotaWindow? Window(JsonElement limits,string key)
    {
        if(!limits.TryGetProperty(key,out var window) || window.ValueKind==JsonValueKind.Null)return null;
        var used=window.GetProperty("used_percent").GetDouble();
        var mins=window.GetProperty("window_minutes").GetInt32();
        if(!double.IsFinite(used) || used is <0 or >100 || mins is not (300 or 10080))throw new InvalidDataException();
        DateTimeOffset? reset=null;
        if(window.TryGetProperty("resets_at",out var value) && value.ValueKind!=JsonValueKind.Null)
            reset=DateTimeOffset.FromUnixTimeSeconds(value.GetInt64());
        return new QuotaWindow(100-used,mins,reset);
    }
    private static bool Malformed(Exception e)=> e is JsonException or InvalidOperationException or
        KeyNotFoundException or FormatException or ArgumentException or InvalidDataException or OverflowException;

    private static QuotaSnapshot? Measurement(ReadOnlyMemory<byte> line,DateTimeOffset now)
    {
        if(line.Length is <80 or >32768 || line.Span.IndexOf("\"token_count\""u8)<0 ||
            line.Span.IndexOf("\"rate_limits\""u8)<0)return null;
        try
        {
            using var doc=JsonDocument.Parse(line);
            var obj=doc.RootElement;
            if(obj.GetProperty("type").GetString()!="event_msg")return null;
            var payload=obj.GetProperty("payload");
            if(payload.GetProperty("type").GetString()!="token_count")return null;
            var limits=payload.GetProperty("rate_limits");
            if(limits.ValueKind!=JsonValueKind.Object || limits.GetProperty("limit_id").GetString()!="codex")return null;
            var time=obj.GetProperty("timestamp").GetDateTimeOffset();
            var a=Window(limits,"primary");var b=Window(limits,"secondary");
            if((a==null && b==null) || (a!=null && a.Minutes==b?.Minutes))return null;
            var q=new QuotaSnapshot(a,b,time,Source);
            return Recent(q,now)?q:null;
        }
        catch(Exception ex) when(Malformed(ex)){return null;}
    }

    private static (string? Id,RolloutKind Kind,QuotaSnapshot? Value) Read(FileInfo file,DateTimeOffset now,HashSet<string> allowed)
    {
        using var s=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        var size=s.Length;
        var bytes=ArrayPool<byte>.Shared.Rent(TailLimit);
        try
        {
            var n=s.ReadAtLeast(bytes.AsSpan(0,(int)Math.Min(size,HeaderLimit)),(int)Math.Min(size,HeaderLimit),throwOnEndOfStream:false);
            var end=bytes.AsSpan(0,n).IndexOf((byte)'\n');
            if(end<0 || end>HeaderLimit)return (null,RolloutKind.Invalid,null);
            var (id,kind)=Owner(bytes.AsMemory(0,end));
            if(kind==RolloutKind.Invalid)return (null,RolloutKind.Invalid,null);
            if(kind==RolloutKind.Scoped && (id==null || !allowed.Contains(id)))return (null,RolloutKind.Scoped,null);
            var start=Math.Max(end+1,size-TailLimit);
            s.Position=start;
            n=s.ReadAtLeast(bytes.AsSpan(0,(int)(size-start)),(int)(size-start),throwOnEndOfStream:false);
            var tail=bytes.AsSpan(0,n);
            int right=tail.LastIndexOf((byte)'\n');
            while(right>0)
            {
                int left=tail[..right].LastIndexOf((byte)'\n');
                if(left<0 && start!=end+1)break;
                var q=Measurement(bytes.AsMemory(left+1,right-left-1),now);
                if(q!=null)return (id,kind,q);
                right=left;
            }
            return (id,kind,null);
        }
        finally{ ArrayPool<byte>.Shared.Return(bytes,clearArray:true); }
    }

    internal List<Reading> Scan(string directory,string[] accountIds,DateTimeOffset now)
    {
        var result=new Dictionary<string,Reading>(StringComparer.Ordinal);
        var allowed=accountIds.GroupBy(x=>x,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1)
            .Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(allowed.Count==0 || !Directory.Exists(directory))return result.Values.ToList();
        var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=4,IgnoreInaccessible=true,
            AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System};
        // On Windows a long-running writer can leave LastWriteTime at the open time.
        // Discover changes by size as well. Only the event's timestamp sets freshness.
        if(!lastAllowed.SetEquals(allowed)){cache.Clear();lastAllowed=allowed;}
        var all=new DirectoryInfo(directory).EnumerateFiles("rollout-*.jsonl",options).ToArray();
        var sizes=all.ToDictionary(f=>f.FullName,f=>f.Length,StringComparer.OrdinalIgnoreCase);
        var files=all.Where(f=>seenSizes.TryGetValue(f.FullName,out var size) && size!=f.Length)
            .Concat(all.Where(f=>cache.TryGetValue(f.FullName,out var c) && c.Value!=null && Recent(c.Value,now)))
            .Concat(all.OrderByDescending(f=>f.LastWriteTimeUtc))
            .DistinctBy(f=>f.FullName).Take(32).ToList();
        seenSizes=sizes;
        var alive=files.Select(f=>f.FullName).ToHashSet();
        foreach(var old in cache.Keys.Where(path=>!alive.Contains(path)).ToArray())cache.Remove(old);
        foreach(var file in files)
        {
            try
            {
                long stamp=file.LastWriteTimeUtc.Ticks,size=file.Length;
                if(!cache.TryGetValue(file.FullName,out var row) || row.Stamp!=stamp || row.Size!=size)
                {
                    var (id,kind,sample)=Read(file,now,allowed);
                    row=(stamp,size,id,kind,sample);
                    cache[file.FullName]=row;
                }
                if(row.Value==null || row.Kind==RolloutKind.Invalid || !Recent(row.Value,now))continue;
                string key;
                if(row.Kind==RolloutKind.Scoped)
                {
                    if(row.Id==null || !allowed.Contains(row.Id))continue;
                    key="account:"+row.Id;
                }
                else
                {
                    // Legacy rollout: never routed to its header creator. It is kept as an
                    // unconfirmed reading and ForActive accepts it only after comparing the
                    // reset windows with the active profile's fresh quota.
                    key="file:"+file.FullName;
                }
                var reading=new Reading(row.Id,row.Kind==RolloutKind.Scoped,row.Value);
                if(!result.TryGetValue(key,out var prior) || prior.Value.Checked<row.Value.Checked)result[key]=reading;
            }
            catch(Exception e) when(Malformed(e)) {cache[file.FullName]=(file.LastWriteTimeUtc.Ticks,file.Length,null,RolloutKind.Invalid,null);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        return result.Values.ToList();
    }
}

public sealed partial class MainWindow
{
    private readonly LocalQuota localQuota=new();
    private DateTimeOffset nextLocal;
    private bool FreshLocal(Profile p)=>options.LocalUsage && p.Identity.Id==activeId && LocalQuota.Fresh(p)
        && p.Quotas!.Checked.UtcTicks>observedLogin;
    private bool LocalOrDesktop(Profile p)=>FreshLocal(p)||DesktopFresh(p);

    private async Task ReadLocal()
    {
        if(preview || locked || !options.LocalUsage || store.Data.Profiles.Count==0)return;
        var login=File.GetLastWriteTimeUtc(store.AuthPath);
        var active=store.ActiveIdentity();
        if(active==null || active.Id!=activeId)return;
        var accounts=store.Data.Profiles.Select(p=>p.Identity.AccountId).ToArray();
        var directory=Path.Combine(CodexClient.Home,"sessions");
        var version=lockVersion;
        var samples=await Task.Run(()=>localQuota.Scan(directory,accounts,DateTimeOffset.UtcNow));
        if(version!=lockVersion || locked || shuttingDown || !options.LocalUsage || samples.Count==0 ||
            active.Id!=activeId || active.Id!=store.ActiveIdentity()?.Id || login!=File.GetLastWriteTimeUtc(store.AuthPath))return;
        var q=LocalQuota.ForActive(store.Data.Profiles,active,login,samples,DateTimeOffset.UtcNow);
        if(q==null)return;
        var p=store.Data.Profiles.Single(x=>x.Identity.Id==active.Id);
        store.SaveQuota(p,q);
        UpdateRow(active.Id,false);Report(p,q);
        Journal.Write(EventKind.Local);
        SetSyncLabel();UpdateDetail();RefreshOrder();
    }
}
