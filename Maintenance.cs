using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace CodexAccounts;

internal enum EventKind { IntegrityOk, VaultFailure, Denied, SignIn, Network, Busy, Service, Client, Fallback, Settings, Operation, Desktop, DesktopRejected, Backup, TimeSave, Picture, Local, LocalFailed, Ping, PingFailed }
internal static class Journal
{
    private static string? file;
    private static readonly List<(DateTimeOffset At,EventKind Event)> rows=[];
    internal static void Use(string folder)
    {
        file=Path.Combine(folder,"events.log");rows.Clear();
        try
        {
            if(!File.Exists(file) || new FileInfo(file).Length>65536)return;
            foreach(var line in File.ReadLines(file).TakeLast(200))
            {
                var parts=line.Split(' ');
                if(parts.Length==2 && long.TryParse(parts[0],out var n) && n is >0 and <253402300800 &&
                    Enum.TryParse<EventKind>(parts[1],out var k) && Enum.IsDefined(k))rows.Add((DateTimeOffset.FromUnixTimeSeconds(n),k));
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
    internal static void Write(EventKind kind)
    {
        var now=DateTimeOffset.Now;
        if(rows.Count>0 && rows[^1].Event==kind && now-rows[^1].At<TimeSpan.FromMinutes(1))return;
        rows.Add((now,kind));
        if(rows.Count>200)rows.RemoveAt(0);
        if(file==null)return;
        try{AtomicFile.Write(file,System.Text.Encoding.UTF8.GetBytes(string.Join("\n",rows.Select(r=>$"{r.At.ToUnixTimeSeconds()} {r.Event}"))));}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
    internal static string Describe(EventKind k)=>k switch {
        EventKind.IntegrityOk=>"Целостность хранилища проверена",
        EventKind.VaultFailure=>"Проверка хранилища не пройдена. Проверь файл и копии",
        EventKind.Denied=>"ChatGPT API · запрос отклонён (403)",
        EventKind.Network=>"ChatGPT API · ошибка сети или тайм-аут",
        EventKind.SignIn=>"ChatGPT API · проверь вход",
        EventKind.Busy=>"Слишком много запросов (429)",
        EventKind.Service=>"Ошибка сервиса (5xx)",
        EventKind.Fallback=>"Не удалось получить данные Switcher",
        EventKind.Local=>"Получены лимиты из событий Codex",
        EventKind.LocalFailed=>"Не удалось проверить локальные замеры Codex",
        EventKind.Ping=>"Отправлен пинг квоты (Warm-up)",
        EventKind.PingFailed=>"Не удалось отправить пинг квоты",
        EventKind.Desktop=>"Получен локальный замер Codex Desktop",
        EventKind.DesktopRejected=>"Замер Desktop отклонён. Проверь время, формат и профиль",
        EventKind.Settings=>"Не удалось записать настройки",
        EventKind.Picture=>"Не удалось открыть фоновое изображение",
        EventKind.TimeSave=>"Не удалось сохранить время активности",
        EventKind.Backup=>"Не удалось сохранить копию или напоминание",
        EventKind.Client=>"Не удалось получить лимиты через API ChatGPT",
        _=>"Операция не выполнена"
    };
    internal static IEnumerable<string> Lines()=>rows.AsEnumerable().Reverse().Select(r=>$"{r.At.LocalDateTime:dd.MM.yyyy HH:mm:ss}   ·   {Describe(r.Event)}");
}

public sealed partial class MainWindow
{
    private DateTimeOffset nextIntegrity;
    private string? integrity;
    private void CheckIntegrity(bool manual=false)
    {
        if(locked || shuttingDown || operation!=null || (!manual && DateTimeOffset.Now<nextIntegrity))return;
        nextIntegrity=DateTimeOffset.Now.AddMinutes(30);
        try
        {
            store.VerifyDisk();
            integrity=$"Проверено в {DateTime.Now:HH:mm} · ошибок нет";
            Journal.Write(EventKind.IntegrityOk);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            integrity="Ошибка проверки · проверь файл и резервные копии";
            Journal.Write(EventKind.VaultFailure);
            Say(integrity,true);
        }
        if(manual && page==2)RenderExtra();
    }
    private void HealthTools()
    {
        var actions=new WrapPanel{Margin=new Thickness(-6,0,0,9)};
        actions.Children.Add(PageAction("Проверить хранилище",()=>CheckIntegrity(true)));
        actions.Children.Add(PageAction("Журнал",()=>ReportWindow("Журнал событий",Journal.Lines())));
        actions.Children.Add(PageAction("Импорт замера",ImportDesktop));
        actions.Children.Add(PageAction("Запрос для Codex",()=>{
            if(preview || locked)return;
            try
            {
                Clipboard.SetText(@"Вызови встроенный get_usage_limits для текущего аккаунта. Сохрани в %LOCALAPPDATA%\CodexAccounts\quota-snapshot.json только JSON с полями accountId, measuredAt (текущее Unix-время в секундах), rateLimits (из rateLimitsByLimitId.codex, только limitId, primary и secondary, у окон только usedPercent, windowDurationMins и resetsAt). Не читай файлы авторизации. Не выводи идентификатор. Если данных нет, не создавай файл.");
                Say("Запрос скопирован. Отправь его в Codex на этом ПК. Vault подхватит файл автоматически.");
            }
            catch(System.Runtime.InteropServices.COMException){Say("Буфер обмена занят. Повтори попытку.",true);}
        }));
        foreach(Button tool in actions.Children)
        {
            tool.FontSize=13;tool.Height=35;tool.Padding=new Thickness(11,0,11,0);
            tool.Margin=new Thickness(6,0,0,5);
        }
        Extra.Children.Add(actions);
        var status=Caption("Хранилище   ·   "+(integrity??"Проверка при запуске и каждые 30 минут"),13,Subtle);
        status.Margin=new Thickness(0,0,0,13);Extra.Children.Add(status);
    }

    private static string Inbox=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccounts","quota-snapshot.json");
    private long checkedWrite;
    private DateTimeOffset nextInbox;
    private void ImportDesktop()
    {
        if(locked || preview || operation!=null)return;
        var dialog=new Microsoft.Win32.OpenFileDialog{Title="Локальный замер Codex Desktop",Filter="Замер лимитов (*.json)|*.json",AddToRecent=false};
        if(dialog.ShowDialog(this)==true)ReadDesktop(dialog.FileName,true);
    }
    private void CheckInbox()
    {
        if(preview || locked || operation!=null || pendingCheck!=null)return;
        try
        {
            var stamp=File.GetLastWriteTimeUtc(Inbox).Ticks;
            if(stamp==checkedWrite || !File.Exists(Inbox))return;
            checkedWrite=stamp;ReadDesktop(Inbox,false);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Journal.Write(EventKind.DesktopRejected);}
    }
    internal static (Profile,QuotaSnapshot) DesktopSample(byte[] data,List<Profile> profiles,DateTimeOffset now)
    {
        using var doc=JsonDocument.Parse(data);
        var root=doc.RootElement;
        var key=root.GetProperty("accountId").GetString();
        if(string.IsNullOrWhiteSpace(key))throw new InvalidDataException();
        var profile=profiles.Single(p=>p.Identity.AccountId==key);
        var stamp=DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("measuredAt").GetInt64());
        if(stamp>now.AddSeconds(15) || stamp<now.AddMinutes(-5) || stamp<=profile.Quotas?.Checked)throw new InvalidDataException();
        var bucket=root.GetProperty("rateLimits");
        if(bucket.GetProperty("limitId").GetString()!="codex" || root.TryGetProperty("rateLimitsByLimitId",out _))throw new InvalidDataException();
        foreach(var name in new[]{"primary","secondary"})
        {
            if(!bucket.TryGetProperty(name,out var w) || w.ValueKind==JsonValueKind.Null)continue;
            if(w.GetProperty("usedPercent").GetDouble() is <0 or >100 ||
                w.GetProperty("windowDurationMins").GetInt32() is not (300 or 10080))throw new InvalidDataException();
        }
        var result=CodexClient.ParseLimits(root) with{Source="Desktop",Checked=stamp};
        if(result.First?.Reset<=now || result.Second?.Reset<=now)throw new InvalidDataException();
        return (profile,result);
    }
    private void ReadDesktop(string path,bool manual)
    {
        try
        {
            var info=new FileInfo(path);
            if(info.Length is <=0 or >8192 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
            var (p,q)=DesktopSample(File.ReadAllBytes(path),store.Data.Profiles,DateTimeOffset.Now);
            store.SaveQuota(p,q);
            UpdateRow(p.Identity.Id);
            Report(p,q);RefreshOrder();
            Journal.Write(EventKind.Desktop);
            if(manual)Say("Замер Codex Desktop принят.");
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            Journal.Write(EventKind.DesktopRejected);
            if(manual)Say("Нужен новый замер Codex до 5 минут с уникальным идентификатором профиля. См. инструкцию.",true);
        }
    }
    private static bool DesktopFresh(Profile p)=>p.Quotas is {Source:"Desktop"} q &&
        q.Checked>DateTimeOffset.Now.AddMinutes(-5) && !(q.First?.Reset<=DateTimeOffset.Now || q.Second?.Reset<=DateTimeOffset.Now);
}
