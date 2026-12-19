using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace CodexAccounts;

internal sealed class ServiceUnavailable(int code) : InvalidOperationException(
    code == 403 ? "ChatGPT отклонил запрос (403). Проверь подключение." : "Слишком много запросов (429).")
{
    internal int Code => code;
}

internal sealed class QuotaSchedule
{
    internal TimeSpan Interval {get;private set;}=TimeSpan.FromMinutes(5);
    private readonly HashSet<string> deniedProfiles=new();
    internal void SetMinutes(int minutes)
    {
        var before=Interval;
        Interval=TimeSpan.FromMinutes(minutes is 1 or 2 or 5 or 10 or 15 or 30?minutes:5);
        foreach(var id in due.Keys.Where(id=>!deniedProfiles.Contains(id)).ToArray())
            due[id]=due[id]-before+Interval;
    }
    internal DateTimeOffset Retry(string id) => due.GetValueOrDefault(id)>PauseUntil ? due.GetValueOrDefault(id):PauseUntil;
    private readonly Dictionary<string,DateTimeOffset> due = new();
    private readonly HashSet<string> errors = new();

    internal DateTimeOffset PauseUntil { get; private set; }
    internal int? ServiceError { get; private set; }
    internal void Pause(int code, DateTimeOffset now)
    {
        PauseUntil = now + TimeSpan.FromMinutes(5);
        ServiceError = code;
    }

    internal bool Failed(string id) => errors.Contains(id);
    internal void Complete(string id, DateTimeOffset now, bool success, bool denied=false)
    {
        if(denied) deniedProfiles.Add(id); else deniedProfiles.Remove(id);
        due[id] = now + (denied ? TimeSpan.FromMinutes(30) : Interval);
        if (success) { errors.Remove(id); ServiceError = null; } else errors.Add(id);
    }
    internal void Reset(string id) { due.Remove(id); errors.Remove(id); deniedProfiles.Remove(id); }
    internal string? Next(List<Profile> profiles, string? active, DateTimeOffset now, Func<Profile,bool>? skip=null)
    {
        if (ServiceError != null && now < PauseUntil) return null;
        if(now>=PauseUntil) ServiceError=null;
        if(profiles.Count>0 && due.Count==profiles.Count && due.Values.All(x=>x>now) &&
            profiles.TrueForAll(p=>due.ContainsKey(p.Identity.Id)))return null;
        foreach (var id in due.Keys.Where(k => profiles.All(p=>p.Identity.Id != k)).ToArray()) Reset(id);
        return profiles.Where(p => (!due.TryGetValue(p.Identity.Id, out var time) || time <= now) && skip?.Invoke(p)!=true)
            .OrderByDescending(p=>p.Identity.Id == active)
            .ThenBy(p=>due.GetValueOrDefault(p.Identity.Id))
            .Select(p=>p.Identity.Id).FirstOrDefault();
    }
}

public sealed partial class MainWindow
{
    private readonly QuotaSchedule schedule = new();
    private ChatGptUsageClient usage = new();

    private void ApplyOpenAiProxy()
    {
        string proxy = "";
        try { proxy = OpenAiProxy.Normalize(options.OpenAiProxy); }
        catch (InvalidOperationException) { proxy = ""; }
        options.OpenAiProxy = proxy;
        CodexClient.Proxy = preview ? "" : proxy;
        if (!preview) usage = new ChatGptUsageClient(proxy: proxy);
    }
    private readonly DispatcherTimer quotaTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private Task? pendingCheck;
    private bool exitAfterCheck;
    private string? checkingId;
    private readonly Dictionary<string,string> issues = new();

    private readonly Dictionary<string,string> directErrors=new();
    private string DirectStatus(string id) => directErrors.GetValueOrDefault(id,"Ждём ChatGPT API");

    private static bool OtherSwitcherRunning()
    {
        var processes=System.Diagnostics.Process.GetProcessesByName("codex-switcher");
        try { return processes.Length!=0; }
        finally { foreach(var process in processes) process.Dispose(); }
    }
    private void Report(Profile profile, QuotaSnapshot next)
    {
        if(NightReading(profile.Identity.Id,next))return;
        if(tray==null || profile.Quotas is not {} old || next.Checked<=old.Checked ||
            DateTimeOffset.UtcNow-next.Checked>TimeSpan.FromMinutes(4)) return;
        var alerts=new[]{Metrics.Alert(old.Windows.Short,next.Windows.Short,next.Checked,options.AlertThreshold),Metrics.Alert(old.Windows.Long,next.Windows.Long,next.Checked,options.AlertThreshold)}
            .Where(s=>s!=null).ToArray();
        if(alerts.Length==0) return;
        var number=store.Data.Profiles.FindIndex(p=>p.Identity.Id==profile.Identity.Id)+1;
        Notify($"Аккаунт {number:00}",string.Join("\n",alerts));
    }

    private void RefreshOrder()
    {
        if(options.Sort is SortMode.Short or SortMode.Week or SortMode.Reset or SortMode.Smart)
        {
            var rows=ProfileList.Items.Cast<ProfileRow>().Select(r=>r.Profile).ToArray();
            if(!rows.SequenceEqual(Ordered(rows,activeId))) Refresh();
        }
    }
    private void StartMonitor()
    {
        var minute=DateTime.Now.Minute;
        quotaTimer.Tick += (_,_) => {
            TickTimedMessage(DateTimeOffset.Now);
            if(!locked&&!shuttingDown){
                if(island!=null&&plannerSuccess!=default&&DateTimeOffset.Now-plannerSuccess>=TimeSpan.FromSeconds(6)){
                    plannerSuccess=default;UpdateIsland();
                }
                if(minute!=DateTime.Now.Minute)PlannerChanged();
            }
            if(!locked && night.Running)NightTick(DateTimeOffset.Now);
            if(!locked && minute!=DateTime.Now.Minute) {
                minute=DateTime.Now.Minute;
                Maintenance();CheckIntegrity();FlushTime();
                if((options.Sort is SortMode.Reset or SortMode.Smart) && operation==null) Refresh();
                else
                {
                    foreach(ProfileRow row in ProfileList.Items)
                        row.Set(row.Profile,checkingId==row.Profile.Identity.Id,MissingOrStale(row.Profile));
                    UpdateDetail();SetSyncLabel();
                }
            }
            Poll();
        };
        quotaTimer.Start();
        Poll();
    }

    private void Poll()
    {
        if (preview || locked || operation != null || pendingCheck != null || exitAfterCheck || pilotSwitching) return;
        if(options.LocalUsage && DateTimeOffset.UtcNow>=nextLocal && store.Data.Profiles.Count!=0)
        {
            // Local rollout readings are cheap: only files whose size changed are re-read.
            // Poll every two seconds so Vault follows Codex almost live.
            nextLocal=DateTimeOffset.UtcNow.AddSeconds(2);
            pendingCheck=BackgroundCheck(null,true);
            return;
        }
        if(DateTimeOffset.UtcNow>=nextInbox){nextInbox=DateTimeOffset.UtcNow.AddSeconds(5);CheckInbox();}
        ProxyOfferTick();
        ShareSyncTick();
        AutoPingTick();
        if (preview || locked || operation != null || pendingCheck != null) return;
        // While autopilot is active, keep the active account's quota fresh every minute
        // instead of waiting for the regular polling interval.
        if(night.Running && !pilotNeedsContinue && schedule.PauseUntil<=DateTimeOffset.UtcNow &&
           DateTimeOffset.UtcNow>=pilotNextActiveCheck)
        {
            var currentActive=store.ActiveIdentity()?.Id;
            if(currentActive!=null)
            {
                pilotNextActiveCheck=DateTimeOffset.UtcNow.AddSeconds(55);
                pendingCheck=BackgroundCheck(currentActive);
                return;
            }
        }
        var id = schedule.Next(store.Data.Profiles,activeId,DateTimeOffset.UtcNow);
        if (id == null) return;
        pendingCheck = BackgroundCheck(id);
    }

    private async Task BackgroundCheck(string? id,bool local=false)
    {
        await Task.Yield();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        try
        {
            if(local)await ReadLocal();
            else if(id!=null)await CheckAccount(id,cts.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if(local)Journal.Write(EventKind.LocalFailed);
        }
        finally
        {
            pendingCheck = null;
            if (exitAfterCheck) Close();
        }
    }

    private void CheckAllLimits()=>CheckBatch(null);
    private void UpdateMissing(object sender,RoutedEventArgs e)
    {
        if(locked || operation!=null || boardFilter!=2)return;
        var ids=ProfileList.Items.Cast<ProfileRow>().Select(r=>r.Profile).Where(p=>Category(p)==2)
            .Select(p=>p.Identity.Id).ToHashSet();
        if(ids.Count>0)CheckBatch(ids);
    }
    private async void CheckBatch(HashSet<string>? scope)
    {
        await Run(scope==null?"Проверяю лимиты всех профилей…":"Проверяю недоступные профили…",async token=>{
            var ids=store.Data.Profiles.Where(p=>scope==null || scope.Contains(p.Identity.Id)).OrderByDescending(p=>p.Identity.Id==activeId)
                .Select(p=>p.Identity.Id).ToArray();
            int ok=0,attempted=0,denied=0;
            foreach(string id in ids)
            {
                token.ThrowIfCancellationRequested();
                if(schedule.PauseUntil>DateTimeOffset.UtcNow)break;
                Say($"Запрос к API ChatGPT · {++attempted}/{ids.Length}");
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(22));
                try{await CheckAccount(id,timeout.Token);ok++;}
                catch(Exception ex) when(ex is not OutOfMemoryException && !token.IsCancellationRequested)
                {
                    if(directErrors.GetValueOrDefault(id)?.Contains("403")==true)denied++;
                }
            }
            var pause=schedule.PauseUntil>DateTimeOffset.UtcNow?$" · Пауза до {schedule.PauseUntil.LocalDateTime:HH:mm}":"";
            if(ok==ids.Length && ok>0)Success($"Лимиты обновлены · {ok} из {ids.Length}");
            else Say($"Через API · {ok}/{ids.Length}  ·  Отказ 403 · {denied}"+pause,ok!=ids.Length);
        });
    }

    private async Task CheckAccount(string id, CancellationToken token,
        Func<byte[],Func<byte[], Task>?,CancellationToken,Task<QuotaSnapshot>>? read = null)
    {
        bool ok = false, denied=false;
        checkingId = id;SetSpin(true);
        UpdateRow(id);
        try
        {
            var profile = store.Data.Profiles.Single(p => p.Identity.Id == id);
            var active = store.ActiveIdentity()?.Id == id;
            var input = active ? store.ReadActive() : profile.Auth;
            if (input == null || Identity.Read(input).Id != id)
                throw new InvalidDataException("Сменился текущий вход. Повтори проверку.");
            QuotaSnapshot snapshot;
            if(read!=null)
            {
                // Preview simulation keeps the active account read-only.
                snapshot = await read(input, active ? null : _ => Task.CompletedTask, token);
            }
            else
            {
                var original = input;
                bool otherManager=OtherSwitcherRunning();
                // Do not rotate a single-use refresh token while another manager or a
                // running Codex owns the same login.
                bool canRenew = !otherManager && (!active || !CodexClient.IsRunning()) && ShareAllowsRenewal(profile);

                async Task OnRenewed(byte[] renewed)
                {
                    if (Identity.Read(renewed).Id != id)
                        throw new InvalidOperationException("Сменился текущий вход. Повтори проверку.");
                    if (active)
                    {
                        if (store.ActiveIdentity()?.Id != id)
                            throw new InvalidOperationException("Сменился текущий вход. Повтори проверку.");
                        if (CodexClient.IsRunning())
                            throw new InvalidOperationException("Codex запущен. Закрой его, чтобы обновить вход.");
                        var live = store.ReadActive();
                        if (live == null || !live.AsSpan().SequenceEqual(original))
                            throw new InvalidOperationException("Файл входа изменился. Повтори проверку.");
                        AtomicFile.Write(store.AuthPath, renewed);
                        store.Save(renewed);
                        original = renewed;
                    }
                    else
                    {
                        if (store.ActiveIdentity()?.Id == id)
                            throw new InvalidOperationException("Сменился текущий вход. Повтори проверку.");
                        store.Save(renewed);
                    }
                    profile = store.Data.Profiles.Single(p=>p.Identity.Id == id);
                    if (profile.Share is { LeaseId: not null })
                        await PushIncomingAuthAsync(profile, CancellationToken.None);
                    return;
                }

                snapshot = await usage.ReadQuotas(input, canRenew ? OnRenewed : null, token);
                if (active && store.ActiveIdentity()?.Id != id)
                    throw new InvalidOperationException("Сменился текущий вход. Повтори проверку.");
            }
            token.ThrowIfCancellationRequested();
            store.SaveQuota(profile, snapshot);
            directErrors.Remove(id);
            Report(profile,snapshot);
            issues.Remove(id);
            ok = true;
        }
        catch (Exception ex)
        {
            if (ex is ServiceUnavailable service) schedule.Pause(service.Code,DateTimeOffset.UtcNow);
            issues[id] = ex switch {
                InvalidOperationException or InvalidDataException => ex.Message,
                OperationCanceledException => "Время ожидания истекло. Повторим автоматически.",
                _ => "Не удалось обновить. Проверь соединение и доступность ChatGPT API."
            };
            denied=ex.Message.Contains("403");
            directErrors[id]=FailureLabel(ex);
            MarkProxyFailure(id,directErrors[id]);
            Journal.Write(directErrors[id] switch {
                var s when s.EndsWith("· 403",StringComparison.Ordinal) || s.EndsWith("· 403 HTML",StringComparison.Ordinal)=>EventKind.Denied,
                var s when s.EndsWith("· 429",StringComparison.Ordinal)=>EventKind.Busy,
                var s when s.EndsWith("· 5xx",StringComparison.Ordinal)=>EventKind.Service,
                "Проверь вход"=>EventKind.SignIn,
                "Тайм-аут" or "Проверь сеть"=>EventKind.Network,_=>EventKind.Client});
            throw;
        }
        finally
        {
            schedule.Complete(id,DateTimeOffset.UtcNow,ok,denied);
            checkingId = null;SetSpin(false);
            UpdateRow(id);
            if(ok || options.Sort==SortMode.Smart) RefreshOrder();
        }
    }

    internal static string FailureLabel(Exception error)
    {
        bool Has(string value)=>error.Message.Contains(value,StringComparison.OrdinalIgnoreCase);
        if(error is ServiceUnavailable service)return $"{ChatGptUsageClient.Source} · {service.Code}";
        if(Has("403"))return Has("HTML")?$"{ChatGptUsageClient.Source} · 403 HTML":$"{ChatGptUsageClient.Source} · 403";
        if(Has("рабочее пространство"))return "Не удалось проверить рабочее пространство";
        if(error.Message.StartsWith("Ошибка CLI · ",StringComparison.Ordinal))return error.Message;
        if(Has("5xx"))return $"{ChatGptUsageClient.Source} · 5xx";
        if(Has("вход"))return "Проверь вход";
        if(Has("сеть"))return "Проверь сеть";
        if(error is OperationCanceledException || Has("Тайм-аут"))return "Тайм-аут";
        if(Has("окна лимитов") || Has("данные о квотах") || Has("неожиданный ответ") || Has("некорректн") || Has("Слишком большой ответ"))return "Нет показаний";
        return "ChatGPT API недоступен";
    }

    internal void VerifyPolling()
    {
        if (!preview || store.Data.Profiles.Count != 8) throw new InvalidOperationException("test profiles");
        var seen = new HashSet<string>();
        Task<QuotaSnapshot> Simulate(byte[] input,Func<byte[],Task>? change,CancellationToken token)
        {
            var id = Identity.Read(input).Id;
            if (!seen.Add(id) || (change == null) != (id == activeId))
                throw new InvalidOperationException("duplicate or misdirected update");
            if (seen.Count == 3) throw new IOException("test");
            return Task.FromResult(new QuotaSnapshot(new(100-9*seen.Count,300,null), new(95-5*seen.Count,10080,null),DateTimeOffset.UtcNow));
        }
        while (schedule.Next(store.Data.Profiles,activeId,DateTimeOffset.UtcNow) is {} next)
        {
            try { CheckAccount(next,CancellationToken.None,Simulate).GetAwaiter().GetResult(); }
            catch (IOException ex) when (ex.Message == "test") { }
        }
        var rows = (List<ProfileRow>)ProfileList.ItemsSource;
        if (seen.Count != 8 || rows.Count(r=>r.Mark=="!") != 1 || rows.Any(r=>r.ShortText=="—") ||
            rows.Count(r=>r.ShortText=="91%") != 1 || FirstQuota.Text != "91%" || SecondQuota.Text != "90%")
            throw new InvalidOperationException("auto-refresh of eight rows");
    }

    private bool MissingOrStale(Profile p) => (p.Quotas!=null && Old(p)) ||
        (schedule.Failed(p.Identity.Id) && !LocalOrDesktop(p));
    private void UpdateRow(string id,bool render=true)
    {
        if (ProfileList.ItemsSource is List<ProfileRow> rows && rows.FirstOrDefault(r=>r.Profile.Identity.Id == id) is {} row
            && store.Data.Profiles.FirstOrDefault(p=>p.Identity.Id == id) is {} latest)
            row.Set(latest, checkingId == id, MissingOrStale(latest));
        if(render){UpdateDetail();SetSyncLabel();}
    }

    private void SetSyncLabel()=>ShowSyncLabel(store.Data.Profiles);
    private void ShowSyncLabel(IReadOnlyCollection<Profile> profiles)
    {
        var fresh=profiles.Where(p=>!Old(p)).ToList();
        int total=profiles.Count,count=total-fresh.Count;
        int desktop=fresh.Count(DesktopFresh),local=fresh.Count(FreshLocal);
        int direct=fresh.Count-local-desktop;
        SyncLabel.Text = checkingId!=null ? "Обновление…" : schedule.ServiceError is {} code ? $"Пауза · {code}" :
            total==0 ? $"Авто · {options.Minutes} мин" : $"Свежие {fresh.Count}/{total}";
        SyncLabel.ToolTip=$"ChatGPT API · {direct}    /    События · {local}    /    Импорт · {desktop}    /    Нет свежих · {count}";
        SyncLabel.Foreground = count > 0 && checkingId == null ? System.Windows.Media.Brushes.PeachPuff : (System.Windows.Media.Brush)FindResource("Muted");
    }

    internal sealed class ProfileRow(Profile profile, bool active, int index, bool checking, bool failed, bool privacy=false, bool compact=false) : INotifyPropertyChanged
    {
        public Profile Profile { get; private set; } = profile;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Set(Profile current, bool busy, bool error)
        {
            if(ReferenceEquals(Profile,current) && checking==busy && failed==error)return;
            Profile = current;
            checking = busy;
            failed = error;
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
        }
        public System.Windows.Media.Brush Avatar=>ChromeAvatar(Profile,index,privacy);
        public string Tint => active ? "#92EECE" : (index % 5) switch {
            1 => "#D2B8FF", 2 => "#FFD1A3", 3 => "#A0CFFF", 4 => "#FFBACA", _ => "#BBE8D6" };
        public string Outline => active ? "#92EECE" : "#7F898C";
        public Visibility PlanVisibility => Plan.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        public bool IsPrivate=>privacy;
        public string Label => privacy ? $"Аккаунт {index+1:00}" : Profile.Label;
        public override string ToString() => Label;
        public int NameSize => compact ? 15 : 17;
        public Visibility Star => Profile.Pinned ? Visibility.Visible : Visibility.Collapsed;
        public double ShortValue => Short?.Remaining??0;
        public double LongValue => Long?.Remaining??0;
        public string Email => privacy ? "" : Profile.Identity.Email;
        public string Plan => Profile.Identity.Plan.ToUpperInvariant();
        public string AvatarText => privacy || (Profile.Info?.Portrait==null && Profile.Info?.Scene==null)?Initial:"";
        public string Initial => privacy ? $"{index+1:00}" : Label.Length == 0 ? "?" : System.Globalization.StringInfo.GetNextTextElement(Label).ToUpperInvariant();
        public Visibility ActiveVisibility => active ? Visibility.Visible : Visibility.Hidden;
        public Visibility EmailVisibility => compact || Email.Length == 0 || Label.Equals(Email,StringComparison.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;
        private QuotaWindow? Short => Profile.Quotas?.Windows.Short;
        private QuotaWindow? Long => Profile.Quotas?.Windows.Long;
        private static string Caption(QuotaWindow? q, string fallback) => q == null ? fallback : q.Minutes switch {
            300 => "5 ч", 10080 => "7 дн", _ => q.Name };
        private static string Amount(QuotaWindow? q) => q == null ? "—" : $"{q.Remaining:0}%";
        public string ShortName => Caption(Short,"5 ч");
        public string LongName => Caption(Long,"7 дн");
        public string ShortText => Amount(Short);
        public string LongText => Amount(Long);
        public System.Windows.Media.Brush ShortColor => QuotaTone.For(Short?.Remaining,failed);
        public System.Windows.Media.Brush LongColor => QuotaTone.For(Long?.Remaining,failed);
        public string Mark => checking ? "…" : failed ? "!" : "";
        public string Hint => (checking ? "Обновляем лимиты. " : failed ? "Нет свежих данных. " : "") +
            (Profile.Quotas is {} q ? $"{(q.Source == "Switcher" ? "Сверка" : "Остаток на")} {q.Checked.ToLocalTime():dd.MM HH:mm}  ·  {ShortName} {ShortText}  ·  {LongName} {LongText}" :
              failed ? "Проверь вход и соединение." : "Ожидаем данные Codex.");
    }
}
