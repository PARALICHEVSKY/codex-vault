using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace CodexAccounts;

internal enum SortMode { Active, Short, Week, Plan, Reset, Name, Manual, Smart }
internal sealed class Options
{
    public bool BackgroundPilot {get;set;}=true;
    public bool BackgroundFullAccess {get;set;}=true;
    public int NightMinutes {get;set;} = 480;
    public string NightChatId {get;set;} = "";
    public string NightChatTitle {get;set;} = "";
    public bool GroupRows {get;set;} = true;
    public bool ConfirmMini {get;set;} = true;
    public int WidgetOpacity {get;set;} = 96;
    public bool WidgetHistory {get;set;} = true;
    public int AlertThreshold {get;set;} = 10;
    public bool Quiet {get;set;}
    public int QuietFrom {get;set;} = 23;
    public int QuietUntil {get;set;} = 8;
    public int ReminderDays {get;set;} = 3;
    public List<VaultNotice> Notices {get;set;} = [];
    public List<string> ContactLabels {get;set;} = [];
    public bool Frost {get;set;}=true;
    public int Atmosphere {get;set;}
    public int SceneLight {get;set;}=92;
    public int Saturation {get;set;}=100;
    public int FlowSpeed {get;set;}=100;
    public string? MotionFile {get;set;}
    public bool PlannerPaused {get;set;}
    public bool Island {get;set;}=true;
    public string? IslandMonitor {get;set;}
    public double IslandX {get;set;}=.5;
    public double IslandY {get;set;}=.5;
    public int IslandDock {get;set;}
    public int UiScale {get;set;}=100;
    public bool English {get;set;}
    public bool GlobalCommands {get;set;}
    public string KeyMap {get;set;}="FDAKWPRILM";
    public string? LastWelcome {get;set;}
    public List<DeckItem>? BoardLayout {get;set;}
    public bool Ribbon {get;set;}=true;
    public bool Drift {get;set;}
    public int Density {get;set;}=84;
    public int Movement {get;set;}=70;
    public bool SlimMenu {get;set;}
    public bool Banners {get;set;}=true;
    public bool Motion {get;set;}=true;
    public bool TrackTime {get;set;}=true;
    public int WidgetSize {get;set;}=1;
    public bool Rings {get;set;}=true;
    public bool WidgetName {get;set;}=true;
    public bool WidgetReset {get;set;}=true;
    public string? AccentHex {get;set;}
    public string? Wallpaper {get;set;}
    public int PhotoOpacity {get;set;}=34;
    public int WindowOpacity {get;set;}=100;
    public int Blur {get;set;}=8;
    public bool Hello {get;set;}
    public bool AutoCopy {get;set;} = true;
    public bool ShowWidget {get;set;}
    public bool Overview {get;set;}=true;
    public bool CustomPalette {get;set;}
    public int Theme {get;set;}
    public int Minutes {get;set;}=1;
    public SortMode Sort { get; set; }=SortMode.Smart;
    public bool Compact { get; set; } = true;
    public bool Private { get; set; }
    public bool Alerts { get; set; } = true;
    public bool LocalUsage {get;set;}=true;
    public bool AutoPingAll { get; set; }
    public bool TimedPingEnabled { get; set; }
    public string PingTimes { get; set; } = "";
    public Dictionary<string, string> PingLedger { get; set; } = new();
    public string SharingServer
    {
        get;
        set => field = SharingClient.IsLegacyDefault(value) ? SharingClient.DefaultServer : value;
    } = SharingClient.DefaultServer;
    public string SharingDeviceName { get; set; } = "";
    public string OpenAiProxy { get; set; } = "";
    public string SkipUpdateVersion { get; set; } = "";

    public bool Reopen { get; set; } = true;

    private static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodexAccounts","settings.json");
    internal static Options Read()
    {
        try { return JsonSerializer.Deserialize<Options>(File.ReadAllBytes(FileName)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    internal void Write() => AtomicFile.Write(FileName,JsonSerializer.SerializeToUtf8Bytes(this));

    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "CodexAccounts";
    internal static bool Startup
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(Key); return key?.GetValue(Name) is string; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if(value) key.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue(Name,false);
        }
    }
}

internal record UsageDay(DateOnly Day, double? Short, double? Week, int Seconds=0);
internal static class Metrics
{
    internal static List<UsageDay> Record(List<UsageDay>? history, QuotaSnapshot? previous, QuotaSnapshot next)
    {
        var date = DateOnly.FromDateTime(next.Checked.LocalDateTime);
        var days = history?.Where(d=>d.Day>=date.AddYears(-1).AddDays(1) && d.Day<=date).ToList() ?? [];
        if (previous == null || next.Checked <= previous.Checked || next.Checked-previous.Checked>TimeSpan.FromMinutes(35)
            || DateOnly.FromDateTime(previous.Checked.LocalDateTime)!=date) return days;
        var prior = days.Find(d=>d.Day==date);
        double? Count(QuotaWindow? a, QuotaWindow? b, int mins, double? total)
        {
            if (a?.Minutes!=mins || b?.Minutes!=mins || a.Reset<=next.Checked ||
                (a.Reset.HasValue && b.Reset.HasValue && Math.Abs((a.Reset.Value-b.Reset.Value).TotalMinutes)>2))
                return total;
            return (total??0) + Math.Max(0,a.Remaining-b.Remaining);
        }
        var result = new UsageDay(date,Count(previous.Windows.Short,next.Windows.Short,300,prior?.Short),
            Count(previous.Windows.Long,next.Windows.Long,10080,prior?.Week),prior?.Seconds??0);
        if (prior!=null) days.Remove(prior);
        if(result.Seconds>0 || result.Short!=null || result.Week!=null) days.Add(result);
        return days;
    }

    internal static string Total(Profile? p, int days, DateOnly today)
    {
        var rows=p?.History?.Where(d=>d.Day>today.AddDays(-days) && d.Day<=today).ToArray() ?? [];
        string F(IEnumerable<double?> values) => values.Any(v=>v.HasValue) ? $"{values.Sum():0.#}" : "—";
        return F(rows.Select(d=>d.Short))+"  /  "+F(rows.Select(d=>d.Week));
    }

    internal static string Countdown(DateTimeOffset reset, DateTimeOffset now)
    {
        var diff=reset-now;
        if(diff<=TimeSpan.Zero) return "Ждём сброса";
        var span=TimeSpan.FromMinutes(Math.Ceiling(diff.TotalMinutes));
        if(span.Days>0)return $"через {span.Days} д"+(span.Hours>0?$" {span.Hours} ч":"");
        if(span.Hours>0)return $"через {span.Hours} ч"+(span.Minutes>0?$" {span.Minutes} мин":"");
        return $"через {span.Minutes} мин";
    }

    internal static string Period(Profile? profile, Identity? identity, DateOnly today)
    {
        if(profile==null) return "";
        DateOnly? date = profile.ManualEnd ?? (identity?.SubscriptionUntil is {} until ? DateOnly.FromDateTime(until.LocalDateTime) : null);
        if (date==null) return identity?.Plan.ToLowerInvariant() is "free" or "" ? "" : "Дата подписки не указана";
        var left = date.Value.DayNumber-today.DayNumber;
        return $"Период до {date:dd.MM.yyyy}  ·  " + (left>0 ? $"{left} дн." : left==0 ? "сегодня" : "проверь продление")
            + (profile.ManualEnd.HasValue ? "  ·  вручную" : "");
    }

    internal static IEnumerable<Profile> Sort(IEnumerable<Profile> list, SortMode mode, string? active, DateTimeOffset now)
    {
        DateTimeOffset NextReset(Profile p) => new[] {p.Quotas?.First?.Reset,p.Quotas?.Second?.Reset}
            .Where(d=>d>now).Min() ?? DateTimeOffset.MaxValue;
        var sorted = list.OrderByDescending(p=>p.Pinned);
        if(mode==SortMode.Manual) return sorted;
        return (mode switch {
            SortMode.Short => sorted.ThenByDescending(p=>p.Quotas?.Windows.Short?.Remaining),
            SortMode.Week => sorted.ThenByDescending(p=>p.Quotas?.Windows.Long?.Remaining),
            SortMode.Plan => sorted.ThenBy(p=>p.Identity.Plan.Length==0).ThenBy(p=>p.Identity.Plan,StringComparer.OrdinalIgnoreCase),
            SortMode.Reset => sorted.ThenBy(NextReset),
            SortMode.Name => sorted,
            _ => sorted.ThenByDescending(p=>p.Identity.Id==active)
        }).ThenBy(p=>p.Label,StringComparer.CurrentCultureIgnoreCase);
    }

    internal static string? Alert(QuotaWindow? before, QuotaWindow? after, DateTimeOffset at, int threshold=10)
    {
        if(before==null || after==null || before.Minutes!=after.Minutes) return null;
        if(before.Remaining>=threshold && after.Remaining<threshold) return $"{after.Name} · осталось {after.Remaining:0.#}%";
        if(after.Remaining>before.Remaining && (before.Remaining==0 ||
            before.Reset is {} due && due<=at.AddMinutes(1) && (after.Reset==null || after.Reset>due.AddMinutes(2))))
            return $"{after.Name} · лимит восстановлен до {after.Remaining:0.#}%";
        return null;
    }
}
