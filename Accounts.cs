using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexAccounts;

internal record Identity(string Id, string Email, string Plan, string AccountId, DateTimeOffset? SubscriptionUntil = null)
{
    internal static Identity Read(byte[] data)
    {
        if (data.Length > 256 * 1024) throw new InvalidDataException("Слишком большой файл входа.");
        using var root = JsonDocument.Parse(data);
        var obj = root.RootElement;
        var mode = Value(obj, "auth_mode");
        if (obj.ValueKind != JsonValueKind.Object || (mode.Length > 0 && mode != "chatgpt") || !obj.TryGetProperty("tokens", out var tokens) ||
            Value(tokens, "access_token").Length == 0 || Value(tokens, "refresh_token").Length == 0)
            throw new InvalidDataException("Нужен файл auth.json от входа Codex через ChatGPT.");

        var idToken = Value(tokens, "id_token").Split('.');
        if (idToken.Length != 3) throw new InvalidDataException("Файл входа неполный.");
        string body = idToken[1].Replace('-', '+').Replace('_', '/');
        using var claims = JsonDocument.Parse(Convert.FromBase64String(body.PadRight((body.Length + 3) / 4 * 4, '=')));
        var payload = claims.RootElement;
        if (payload.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Проверь данные профиля.");
        payload.TryGetProperty("https://api.openai.com/auth", out var auth);
        var accountId = Value(tokens, "account_id");
        if (accountId.Length == 0) accountId = Value(auth, "chatgpt_account_id");
        var subject = Value(payload, "sub");
        if (accountId.Length == 0 || subject.Length == 0) throw new InvalidDataException("Codex не указал идентификатор аккаунта.");
        var email = Value(payload, "email");
        if (email.Length == 0 && payload.TryGetProperty("https://api.openai.com/profile", out var profile))
            email = Value(profile, "email");
        var until = DateTimeOffset.TryParse(Value(auth, "chatgpt_subscription_active_until"),
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var end)
            ? end : (DateTimeOffset?)null;
        return new(subject + "|" + accountId, email, Value(auth, "chatgpt_plan_type"), accountId, until);
    }

    private static string Value(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var item) &&
        item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
}

internal record QuotaWindow(double Remaining, int Minutes, DateTimeOffset? Reset)
{
    public string Name => Minutes switch { 300 => "5 часов", 10080 => "Неделя", 0 => "Лимит", _ => TimeSpan.FromMinutes(Minutes).TotalHours is double h && h >= 1 ? $"{h:0.#} ч" : $"{Minutes} мин" };
    public string Line => $"{Name}  {Remaining:0}%";
    public string ResetText => Reset is { } time ? $"Сброс {time.ToLocalTime():dd.MM HH:mm}" : "";
}
internal record QuotaSnapshot(QuotaWindow? First, QuotaWindow? Second, DateTimeOffset Checked, string Source = "Codex")
{
    internal (QuotaWindow? Short, QuotaWindow? Long) Windows =>
        First?.Minutes == 10080 || (Second?.Minutes == 300 && First == null) ? (Second, First) : (First, Second);
}
internal sealed record Details(string Group="",string Notes="",DateOnly? Purchase=null,string Cost="",int? Scene=null,byte[]? Portrait=null,
    string? AccentHex=null,string? BackgroundPath=null);
internal sealed record ShareInfo(string ShareId, bool Incoming, string? OwnerDeviceId = null, string? OwnerName = null,
    string? LeaseId = null, int AuthVersion = 0, DateTimeOffset? LeaseUntil = null, string? AuthHash = null);
internal sealed record PingInfo(bool Auto = false, string? WindowKey = null, string? LastKind = null, DateTimeOffset? LastSuccess = null);
internal record Profile(Identity Identity, string Label, byte[] Auth, DateTimeOffset Updated, QuotaSnapshot? Quotas = null,
    bool Pinned = false, DateOnly? ManualEnd = null, List<UsageDay>? History = null,
    Details? Info = null, List<DateTimeOffset>? Activations = null, string? Reminder = null,
    ShareInfo? Share = null, PingInfo? Ping = null)
{
    internal Profile Record(QuotaSnapshot next)
    {
        if (Quotas != null && next.Checked < Quotas.Checked) return this;
        return this with { Quotas = next, History = Metrics.Record(History, Quotas, next) };
    }
}

internal sealed class VaultData
{
    public List<Profile> Profiles { get; set; } = [];
    public byte[]? PreviousAuth { get; set; }
}

internal sealed class Vault(string folder)
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("CodexAccounts/v1");
    private string VaultFile => Path.Combine(folder, "accounts.vault");
    internal VaultData Data { get; private set; } = new();

    internal void Load()
    {
        if (!File.Exists(VaultFile)) return;
        var bytes=EncryptedCopy();
        Data = Decode(bytes);
        expectedDigest=SHA256.HashData(bytes);
        for(int i=0;i<Data.Profiles.Count;i++)
        {
            var p=Data.Profiles[i];
            if(p.Identity.SubscriptionUntil!=null) continue;
            try
            {
                var identity=Identity.Read(p.Auth);
                if(identity.Id==p.Identity.Id && identity.SubscriptionUntil.HasValue)
                    Data.Profiles[i]=p with {Identity=identity};
            }
            catch(Exception ex) when(ex is InvalidDataException or FormatException or JsonException) { }
        }
    }

    private byte[]? expectedDigest;
    internal byte[] EncryptedCopy()
    {
        if(new FileInfo(VaultFile).Length is <=0 or > 67108864)
            throw new InvalidDataException("Проверь размер хранилища.");
        var bytes=File.ReadAllBytes(VaultFile);
        if(expectedDigest!=null && !SHA256.HashData(bytes).AsSpan().SequenceEqual(expectedDigest))
            throw new InvalidDataException("Файл хранилища изменился. Запись остановлена. Проверь резервную копию.");
        return bytes;
    }
    internal void VerifyDisk()
    {
        if(expectedDigest==null && !File.Exists(VaultFile) && Data.Profiles.Count==0)return;
        var copy=Decode(EncryptedCopy());
        if(!copy.Profiles.Select(x=>x.Identity.Id).SequenceEqual(Data.Profiles.Select(x=>x.Identity.Id)))
            throw new InvalidDataException("Состав хранилища изменился.");
    }
    internal static void Validate(VaultData data)
    {
        if(data.Profiles==null)throw new InvalidDataException("Отсутствует список профилей.");
        var ids=new HashSet<string>();
        foreach(var p in data.Profiles)
        {
            if(p?.Identity==null || string.IsNullOrWhiteSpace(p.Identity.Id) || !ids.Add(p.Identity.Id) ||
               p.Auth is not {Length:>0 and <=262144} || p.Label==null || p.Identity.Plan==null || p.Identity.Email==null ||
               p.History?.Any(d=>d==null || d.Seconds is <0 or >90000 || d.Short<0 || d.Week<0)==true ||
               p.Quotas?.First?.Remaining is <0 or >100 || p.Quotas?.Second?.Remaining is <0 or >100)
                throw new InvalidDataException("Обнаружена некорректная запись профиля.");
        }
    }

    internal static VaultData Decode(byte[] encrypted)
    {
        byte[] raw = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
        try
        {
            var data=JsonSerializer.Deserialize<VaultData>(raw) ?? throw new InvalidDataException("Хранилище повреждено.");
            Validate(data);return data;
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal static byte[] Protect(VaultData data)
    {
        Validate(data);
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(data);
        try
        {
            var encrypted = ProtectedData.Protect(raw, Purpose, DataProtectionScope.CurrentUser);
            if(encrypted.Length>67108864)throw new InvalidDataException("Хранилище больше 64 МБ.");
            return encrypted;
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal void Commit(VaultData data)
    {
        if(expectedDigest!=null) _=EncryptedCopy();
        else if(File.Exists(VaultFile))throw new InvalidDataException("Открой существующее хранилище перед записью.");
        var encrypted = Protect(data);
        AtomicFile.Write(VaultFile, encrypted);
        expectedDigest=SHA256.HashData(encrypted);
        Data = data;
    }
}

internal static class AtomicFile
{
    internal static void Write(string path, byte[] data)
    {
        var folder = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".codex-accounts-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed class AccountStore(string home, Vault vault, Func<bool> isCodexRunning)
{
    internal string AuthPath => Path.Combine(home, "auth.json");
    internal VaultData Data => vault.Data;
    internal void VerifyDisk()=>vault.VerifyDisk();
    internal void AddTime(string id, DateOnly day, int seconds)
    {
        var p=Data.Profiles.Find(p=>p.Identity.Id==id);
        if(p==null || seconds<=0)return;
        var days=p.History?.Where(d=>d.Day>day.AddYears(-1)).ToList()??[];
        var old=days.Find(d=>d.Day==day)??new UsageDay(day,null,null);
        days.RemoveAll(d=>d.Day==day);
        days.Add(old with {Seconds=Math.Min(90000,old.Seconds+seconds)});
        vault.Commit(new VaultData{Profiles=Data.Profiles.Select(x=>x==p?p with{History=days}:x).ToList(), PreviousAuth=Data.PreviousAuth});
    }

    internal byte[]? ReadActive() => File.Exists(AuthPath) ? File.ReadAllBytes(AuthPath) : null;

    internal Identity? ActiveIdentity()
    {
        try { return ReadActive() is { } data ? Identity.Read(data) : null; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or FormatException or UnauthorizedAccessException) { return null; }
    }

    private static List<Profile> Insert(List<Profile> profiles, byte[] auth, string? label = null, QuotaSnapshot? quota = null)
    {
        var identity = Identity.Read(auth);
        var previous = profiles.FirstOrDefault(p => p.Identity.Id == identity.Id);
        var preferred = string.IsNullOrWhiteSpace(label) ? previous?.Label : label.Trim();
        var profile = new Profile(identity, preferred ?? (identity.Email.Length == 0 ? "Аккаунт ChatGPT" : identity.Email.Split('@')[0]),
            auth, DateTimeOffset.Now, previous?.Quotas, previous?.Pinned ?? false, previous?.ManualEnd, previous?.History, previous?.Info, previous?.Activations,previous?.Reminder,previous?.Share,previous?.Ping);
        if (quota != null) profile = profile.Record(quota);
        List<Profile> copy = [.. profiles];
        int index = copy.FindIndex(p => p.Identity.Id == identity.Id);
        if (index >= 0) copy[index] = profile; else copy.Add(profile);
        return copy;
    }

    internal void Save(byte[] auth, string? label = null, QuotaSnapshot? quota = null) =>
        vault.Commit(new VaultData { Profiles = Insert(Data.Profiles, auth, label, quota), PreviousAuth = Data.PreviousAuth });

    internal void SaveQuota(Profile profile, QuotaSnapshot snapshot)
    {
        if (snapshot.First == null && snapshot.Second == null)
            throw new InvalidDataException("Codex пока не вернул лимиты.");
        var current = Data.Profiles.FirstOrDefault(p => p.Identity.Id == profile.Identity.Id);
        if (current == null || !ReferenceEquals(current.Auth,profile.Auth))
            throw new InvalidOperationException("Профиль изменился. Повтори проверку.");
        vault.Commit(new VaultData {
            Profiles = Data.Profiles.Select(p => p == current ? current.Record(snapshot) : p).ToList(),
            PreviousAuth = Data.PreviousAuth
        });
    }

    internal void SaveUsage(IReadOnlyDictionary<string,QuotaSnapshot> byId)
    {
        if (byId.Count == 0) return;
        vault.Commit(new VaultData {
            Profiles = Data.Profiles.Select(p => byId.TryGetValue(p.Identity.Id, out var q) ? p.Record(q) : p).ToList(),
            PreviousAuth = Data.PreviousAuth
        });
    }

    internal void Merge(SwitcherFormat.Batch batch)
    {
        if (batch.Profiles.Count == 0) return;
        var ids = Data.Profiles.Select(p => p.Identity.Id).ToHashSet(StringComparer.Ordinal);
        List<Profile> next = [.. Data.Profiles];
        foreach (var item in batch.Profiles)
        {
            if (Identity.Read(item.Auth).Id != item.Identity.Id || !ids.Add(item.Identity.Id))
                throw new InvalidDataException("Список аккаунтов изменился. Открой файл ещё раз.");
            next.Add(item);
        }
        vault.Commit(new VaultData { Profiles = next, PreviousAuth = Data.PreviousAuth });
    }

    internal void Pin(Profile profile) => vault.Commit(new VaultData {
        Profiles = Data.Profiles.Select(p => p.Identity.Id == profile.Identity.Id ? p with { Pinned = !p.Pinned } : p).ToList(),
        PreviousAuth = Data.PreviousAuth
    });

    internal bool ExportLocal(string path)
    {
        if (!path.EndsWith(".cabak",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Выбери файл .cabak");
        var local = Data.Profiles.Where(p => p.Share?.Incoming != true).ToList();
        // A Vault that contains only incoming shared profiles has nothing to back up.
        // This is a normal state (not an error): otherwise startup auto-backup would
        // throw every launch and make the app impossible to open.
        if (local.Count == 0 && Data.PreviousAuth == null) return false;
        // Incoming shared logins never go into user-visible backups: after revocation
        // a restored copy would silently keep working outside the owner's control.
        var export = new VaultData { Profiles = local, PreviousAuth = Data.PreviousAuth };
        AtomicFile.Write(path, Vault.Protect(export));
        return true;
    }

    internal Profile SaveShared(byte[] auth, string label, ShareInfo share)
    {
        var identity = Identity.Read(auth);
        var next = Insert(Data.Profiles, auth, label)
            .Select(p => p.Identity.Id == identity.Id ? p with { Share = share } : p).ToList();
        vault.Commit(new VaultData { Profiles = next, PreviousAuth = Data.PreviousAuth });
        return Data.Profiles.Single(p => p.Identity.Id == identity.Id);
    }

    internal void SetShare(Profile profile, ShareInfo? share) =>
        vault.Commit(new VaultData
        {
            Profiles = Data.Profiles.Select(p => p.Identity.Id == profile.Identity.Id ? p with { Share = share } : p).ToList(),
            PreviousAuth = Data.PreviousAuth
        });

    internal void ClearLease(string profileId)
    {
        var current = Data.Profiles.FirstOrDefault(p => p.Identity.Id == profileId);
        if (current?.Share is not { Incoming: true } share || (share.LeaseId == null && share.LeaseUntil == null)) return;
        SetShare(current, share with { LeaseId = null, LeaseUntil = null });
    }

    internal void SetPing(Profile profile, PingInfo ping) =>
        vault.Commit(new VaultData
        {
            Profiles = Data.Profiles.Select(p => p.Identity.Id == profile.Identity.Id ? p with { Ping = ping } : p).ToList(),
            PreviousAuth = Data.PreviousAuth
        });

    internal List<Profile> ReadBackup(string path)
    {
        if (new FileInfo(path).Length is <=0 or > 64*1024*1024) throw new InvalidDataException("Проверь размер копии.");
        var copy = Vault.Decode(File.ReadAllBytes(path));
        var ids = Data.Profiles.Select(p=>p.Identity.Id).ToHashSet(StringComparer.Ordinal);
        List<Profile> missing=[];
        foreach(var p in copy.Profiles)
        {
            if (p.Share?.Incoming == true) continue;
            var id = Identity.Read(p.Auth);
            if(id.Id != p.Identity.Id) throw new InvalidDataException("Ошибка проверки профиля.");
            if(ids.Add(id.Id)) missing.Add(p with { Identity=id, Share=null });
        }
        return missing;
    }

    internal void Rename(Profile profile, string name, DateOnly? manualEnd = null, Details? info=null) =>
        vault.Commit(new VaultData
        {
            Profiles = Data.Profiles.Select(p => p.Identity.Id == profile.Identity.Id ? p with { Label = name, ManualEnd = manualEnd, Info=info??p.Info } : p).ToList(),
            PreviousAuth = Data.PreviousAuth
        });

    internal void Forget(Profile profile) =>
        vault.Commit(new VaultData
        {
            Profiles = Data.Profiles.Where(p => p.Identity.Id != profile.Identity.Id).ToList(),
            PreviousAuth = Data.PreviousAuth
        });

    internal void Move(string id,string target,SortMode order=SortMode.Manual,string? active=null,Func<Profile,bool>? old=null)
    {
        if(id==target) return;
        var list=(order==SortMode.Smart && old!=null ? SmartProfiles.Order(Data.Profiles,active,old) : Metrics.Sort(Data.Profiles,order,active,DateTimeOffset.Now)).ToList();
        var a=list.FindIndex(p=>p.Identity.Id==id);
        var b=list.FindIndex(p=>p.Identity.Id==target);
        if(a<0 || b<0 || list[a].Pinned!=list[b].Pinned)
            throw new InvalidOperationException("Перетаскивай внутри одной категории закрепления.");
        var moved=list[a];
        list.RemoveAt(a);
        list.Insert(b,moved);
        vault.Commit(new VaultData{Profiles=list,PreviousAuth=Data.PreviousAuth});
    }

    internal void Acknowledge(Dictionary<string,string> reminders) =>
        vault.Commit(new VaultData{Profiles=Data.Profiles.Select(p=>reminders.TryGetValue(p.Identity.Id,out var key)?
            p with {Reminder=key}:p).ToList(), PreviousAuth=Data.PreviousAuth});

    internal void RequireClosed()
    {
        if (isCodexRunning())
            throw new InvalidOperationException("Codex снова запущен. Заверши работу в Codex и повтори переключение.");
    }

    internal void Switch(Profile profile)
    {
        if (ActiveIdentity()?.Id == profile.Identity.Id) return;
        Replace(profile.Auth, profile.Identity);
    }

    internal void Restore()
    {
        var backup = Data.PreviousAuth ?? throw new InvalidOperationException("Копия предыдущего входа появится после переключения.");
        Identity? known;
        try { known = Identity.Read(backup); }
        catch (InvalidDataException) { known = null; }
        Replace(backup, known);
    }

    private void Replace(byte[] next, Identity? expected)
    {
        RequireClosed();
        var config = Path.Combine(home, "config.toml");
        if (File.Exists(config))
        {
            var setting = Regex.Match(File.ReadAllText(config), """(?m)^[ \t]*cli_auth_credentials_store[ \t]*=[ \t]*["'](?<value>[^"']+)["']""");
            if (setting.Success && setting.Groups["value"].Value != "file")
                throw new InvalidOperationException("В Codex задано другое хранилище входа. Для переключения по auth.json нужен режим file.");
        }
        var original = ReadActive();
        List<Profile> profiles = Data.Profiles;
        if (original is not null)
        {
            using var validJson = JsonDocument.Parse(original);
            try { profiles = Insert(profiles, original); }
            catch (InvalidDataException) { /* API-key sessions still get an encrypted rollback copy. */ }
        }
        // Persist the recovery copy before any live write. A failed write leaves a usable recovery copy.
        vault.Commit(new VaultData { Profiles = profiles, PreviousAuth = original });
        RequireClosed();
        var current = ReadActive();
        if (original is null ? current is not null : current is null || !original.AsSpan().SequenceEqual(current))
            throw new InvalidOperationException("Файл входа изменился во время операции. Повтори переключение.");
        AtomicFile.Write(AuthPath, next);
        var installed = ReadActive();
        if (installed is null || !installed.AsSpan().SequenceEqual(next) ||
            (expected is not null && Identity.Read(installed).Id != expected.Id))
        {
            if (original is not null && !isCodexRunning()) AtomicFile.Write(AuthPath, original);
            throw new IOException("Codex изменил файл входа. Проверь активный аккаунт или воспользуйся возвратом входа.");
        }
        if(expected!=null)
        {
            var time=DateTimeOffset.Now;
            var log=Data.Profiles.Select(p=>p.Identity.Id==expected.Id ? p with {
                Activations=(p.Activations??[]).Append(time).TakeLast(50).ToList() } : p).ToList();
            try { vault.Commit(new VaultData{Profiles=log, PreviousAuth=Data.PreviousAuth}); }
            catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            { throw new InvalidOperationException("Вход изменён. Не удалось сохранить историю переключений."); }
        }
    }
}

