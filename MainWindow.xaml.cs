using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace CodexAccounts;

public sealed partial class MainWindow : Window
{
    private readonly AccountStore store;
    private readonly CodexClient client;
    private readonly bool preview;
    private CancellationTokenSource? operation;
    private string? activeId;
    private bool syncing;
    private string? selectedId;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private Forms.ContextMenuStrip? trayMenu;
    private DispatcherTimer? activeMonitor;
    private Identity? displayedIdentity;

    internal MainWindow(AccountStore store, CodexClient client, bool preview = false)
    {
        this.store = store;
        this.client = client;
        this.preview = preview;
        options=preview ? new Options {Overview=false} : Options.Read();
        if (!Enum.IsDefined(options.Sort)) options.Sort=SortMode.Active;
        if(!preview)ApplyOpenAiProxy();
        InitializeComponent();
        options.Notices??=[]; options.ContactLabels??=[];
        if(options.AlertThreshold is not (5 or 10 or 20))options.AlertThreshold=10;
        if(options.ReminderDays is not (1 or 3 or 7))options.ReminderDays=3;
        options.QuietFrom=Math.Clamp(options.QuietFrom,0,23);options.QuietUntil=Math.Clamp(options.QuietUntil,0,23);
        night.Minutes=options.NightMinutes is >=0 and <=59999999?options.NightMinutes:480;
        PaintBell();
        gifClock.Tick+=(_,_)=>{try{FrameAdvance();}catch(Exception){MediaError();}};
        Film.MediaFailed+=(_,_)=>MediaError();
        Film.MediaEnded+=(_,_)=>{if(motionPath!=null){Film.Position=TimeSpan.Zero;MediaBackdrop();}};
        SetupInteraction();SetupShell();
        schedule.SetMinutes(options.Minutes);
        options.Minutes=(int)schedule.Interval.TotalMinutes;
        ApplyTheme();
        PreviewKeyDown+=Shortcuts;
        StateChanged+=(_,_)=>{if(IsLoaded && WindowState!=WindowState.Minimized) QueueRender();};
        SizeChanged+=(_,e)=>{
            if(!IsLoaded)return;
            FitScale();ResizeBoard();
            if(page==0 && options.Overview && !mini &&
                ((e.PreviousSize.Width<1140)!=(e.NewSize.Width<1140) ||
                 (e.PreviousSize.Height<750)!=(e.NewSize.Height<750))) QueueRender();
            if(page!=0 && ((e.PreviousSize.Width<1320)!=(e.NewSize.Width<1320) ||
                          (e.PreviousSize.Height<750)!=(e.NewSize.Height<750) ||
                          (e.PreviousSize.Width<1140)!=(e.NewSize.Width<1140)))
            {
                lastActivity=null;QueueRender();
            }
            ProfilePortrait.Visibility=Selected==null || EffectiveWidth<1040?Visibility.Collapsed:Visibility.Visible;
        };
        if(options.Hello) Lock();
        Reopen.IsChecked=options.Reopen;
        FirstBar.Animate=SecondBar.Animate=Motion;
        if (!preview)
        {
            var area = SystemParameters.WorkArea;
            Height = Math.Min(Height,area.Height);
            Width = Math.Min(Width,area.Width);
            if (area.Width < MinWidth || area.Height < MinHeight) WindowState = WindowState.Maximized;
        }
        Loaded += (_, _) =>
        {
            FitScale();Refresh();
            ShowView();
            if (!preview)
            {
                SetupTray();
                UpdateTools();
                activeMonitor = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
                activeMonitor.Tick += (_, _) => { if(!locked) SyncActiveAccount();SampleTime(); };
                activeMonitor.Start();
                StartDesktopFeatures();CheckIntegrity();
                LoadTimedMessage();
                StartMonitor();
                StartStartupUpdateCheck();StartShell();
            }
        };
        Closed += (_, _) =>
        {
            backgroundRequest?.Cancel();
            foreach(var entry in sending.Values.ToArray())entry.Cancel.Cancel();
            StopShell();StopMedia();CleanInteraction();
            StopDesktopFeatures();FlushTime();
            quotaTimer.Stop();
            activeMonitor?.Stop();
            tray?.Dispose();
            trayMenu?.Dispose();
            meterIcon?.Dispose();
            trayIcon?.Dispose();
        };
        Activated += (_, _) => { if (!locked && IsLoaded && operation is null) SyncActiveAccount(); };
        Closing += (_, args) =>
        {
            if (operation == null)
            {
                if (pendingCheck == null) return;
                exitAfterCheck = true;
                quotaTimer.Stop();
                args.Cancel = true;
                Hide();
                return;
            }
            operation.Cancel();
            args.Cancel = true;
        };
    }

    private Profile? Selected => (ProfileList.SelectedItem as ProfileRow)?.Profile;

    private long observedLogin=-1;
    internal void SyncActiveAccount()
    {
        if (operation is not null) return;
        if(!preview)
        {
            try
            {
                var stamp=File.GetLastWriteTimeUtc(store.AuthPath).Ticks;
                if(stamp==observedLogin)return;
                observedLogin=stamp;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){observedLogin=-1;}
        }
        var current = store.ActiveIdentity();
        if(current==null && File.Exists(store.AuthPath))observedLogin=-1;
        if (!Equals(current, displayedIdentity)) Refresh(current?.Id);
    }

    internal void Refresh(string? select = null)
    {
        if (SearchHint is null) return;
        syncing = true;
        try
        {
            var active = store.ActiveIdentity();
            displayedIdentity = active;
            activeId = active?.Id;
            var query = Search.Text.Trim();
            SearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if(options.Private || (group!=null && !store.Data.Profiles.Any(p=>(p.Info?.Group??"")==group)))group=null;
            GroupButton.Visibility=options.Private?Visibility.Collapsed:Visibility.Visible;
            GroupLabel.Text=group==null?T("Все группы"):group==""?T("Без группы"):group;
            var filtered=store.Data.Profiles.Where(p => (group==null || (p.Info?.Group??"")==group) &&
                (NameFor(p).Contains(query,StringComparison.OrdinalIgnoreCase) ||
                (!options.Private && p.Identity.Email.Contains(query,StringComparison.OrdinalIgnoreCase))));
            var rows = Ordered(filtered,activeId)
                .Select(p => new ProfileRow(p, p.Identity.Id == activeId, store.Data.Profiles.IndexOf(p), checkingId == p.Identity.Id, MissingOrStale(p),options.Private,options.Compact)).ToList();
            var id = select ?? selectedId ?? activeId;
            ProfileList.ItemsSource = rows;
            ProfileList.SelectedItem = rows.Find(p => p.Profile.Identity.Id == id) ?? rows.FirstOrDefault();
            if (select != null && ProfileList.SelectedItem is {} picked) ProfileList.ScrollIntoView(picked);
            SetSyncLabel();
            ProfileCount.Text = store.Data.Profiles.Count.ToString(CultureInfo.CurrentCulture);
            EmptyList.Text = rows.Count == 0
                ? store.Data.Profiles.Count == 0 ? "Здесь появятся твои аккаунты." : "По этому запросу ничего нет."
                : "";
            RestoreButton.IsEnabled = store.Data.PreviousAuth is not null && operation is null;
        }
        finally { syncing = false; }
        UpdateDetail();
    }

    private string? portraitId;
    private void UpdateDetail()
    {
        if (ActiveBadge is null) return;
        if(!syncing && profileStyle!=SelectedStyle())ApplyTheme();
        UpdateTools();
        QueueRender();
        var item = Selected;
        if (item != null) selectedId = item.Identity.Id;
        bool active = activeId != null && (item == null || item.Identity.Id == activeId);
        bool hasSearch = !string.IsNullOrWhiteSpace(Search.Text);
        var identity = active ? displayedIdentity : item?.Identity;
        ActiveBadge.Text = active ? (item?.Share?.Incoming == true ? "Общий доступ · активен в Codex" : "Активен в Codex") :
            item != null ? (item.Share?.Incoming == true ? "Общий доступ · " + (options.Private ? "участник" : item.Share.OwnerName ?? "владелец") : "Сохранённый аккаунт") : "Нет активного входа";
        ActiveBadge.Text=T(ActiveBadge.Text);
        ActiveDot.Fill = active ? new SolidColorBrush(Color.FromRgb(65,231,178)) : Brushes.SlateGray;
        DetailName.Text = item!=null ? NameFor(item) : (active ? "Аккаунт ChatGPT" : "Добавь аккаунт");
        DetailName.ToolTip = DetailName.Text;
        ProfileInitial.Text=item==null?"":options.Private?$"{store.Data.Profiles.IndexOf(item)+1:00}":item.Info?.Portrait==null && item.Info?.Scene==null?InitialFor(NameFor(item)):"";
        if(portraitId!=item?.Identity.Id && Motion && !locked && DetailsView.IsVisible){
            Fade(DetailName);Fade(ActiveEmail);Fade(ProfilePortrait);Fade(ProfileInitial);
        }
        portraitId=item?.Identity.Id;
        ProfilePortrait.Fill=item==null?null:ChromeAvatar(item,store.Data.Profiles.IndexOf(item),options.Private);
        ProfilePortrait.Visibility=item==null || EffectiveWidth<1040 ?Visibility.Collapsed:Visibility.Visible;
        ActivePlan.Text = identity?.Plan.ToUpperInvariant() ?? "";
        PlanBorder.Visibility = ActivePlan.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActiveEmail.Text = options.Private && identity != null ? "Почта скрыта" : identity?.Email is { Length: >0 } email ? email : identity != null ?
            "ChatGPT" : "Войди через ChatGPT или перенеси профили.";
        ActiveEmail.ToolTip = ActiveEmail.Text;
        BlurIdentity(DetailName,item!=null);
        BlurIdentity(ActiveEmail,identity!=null);
        FitName();
        ActiveEmail.Visibility=DetailName.Text.Equals(ActiveEmail.Text,StringComparison.OrdinalIgnoreCase)?Visibility.Collapsed:Visibility.Visible;
        if(UsagePreview.Visibility==Visibility.Visible)RenderProfileGraph(item);
        EditButton.Visibility = item != null ? Visibility.Visible : Visibility.Collapsed;
        PinButton.Visibility=EditButton.Visibility;
        PinButton.Content=item?.Pinned==true?"★":"☆";
        PinButton.Foreground=item?.Pinned==true ? Brushes.Gold : Brushes.White;
        PinButton.ToolTip=item?.Pinned==true?"Открепить":"Закрепить";
        var today=DateOnly.FromDateTime(DateTime.Today);
        Period.Text=Metrics.Period(item,identity,today);
        Period.Visibility=Period.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        DayTime.Text=ActiveTime(item,1,today) is "—"?"Нет замера":ActiveTime(item,1,today);
        DayUse.Text="5 ч  "+Metrics.Total(item,1,today).Replace("  /  ","  ·  нед.  ")+" п. п.";
        WeekTime.Text=ActiveTime(item,7,today) is "—"?"Нет замера":ActiveTime(item,7,today);
        WeekUse.Text="5 ч  "+Metrics.Total(item,7,today).Replace("  /  ","  ·  нед.  ")+" п. п.";
        MonthTime.Text=ActiveTime(item,30,today) is "—"?"Нет замера":ActiveTime(item,30,today);
        MonthUse.Text="5 ч  "+Metrics.Total(item,30,today).Replace("  /  ","  ·  нед.  ")+" п. п.";
        SwitchButton.Visibility = !active && item != null ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.IsEnabled = item != null && operation == null;
        RefreshCaption.Text = "Обновить";
        ShareButton.Visibility = item != null && item.Share?.Incoming != true ? Visibility.Visible : Visibility.Collapsed;
        PingButton.IsEnabled = item != null && operation == null;
        bool autoPing = item != null && (item.Ping?.Auto == true || options.AutoPingAll);
        PingCaption.Text = autoPing ? "Пинг · авто" : "Пинг";
        PingButton.ToolTip = "Пинг квоты (Warm-up): минимальный запрос запускает окно 5 часов." + (autoPing ? " Авто-пинг включён." : "");
        var limits = item?.Quotas;
        var first = limits?.Windows.Short;
        var second = limits?.Windows.Long;
        bool archive=item!=null && limits!=null && Old(item);
        FirstBar.Accent=FirstQuota.Foreground=QuotaTone.For(first?.Remaining,archive);
        SecondBar.Accent=SecondQuota.Foreground=QuotaTone.For(second?.Remaining,archive);
        SetQuota(FirstQuota, FirstTitle, FirstBar, FirstReset, first, "5 часов");
        SetQuota(SecondQuota, SecondTitle, SecondBar, SecondReset, second, "Неделя");
        FirstBar.InvalidateVisual();SecondBar.InvalidateVisual();
        QuotaStatus.Text = item == null ? hasSearch ? "Измени запрос, чтобы выбрать профиль." :
            active ? "Нажми «Сохранить текущий вход», чтобы посмотреть лимиты." :
            "Импортируй файл .cswf через «Импорт из Codex Switcher»." :
            checkingId == item.Identity.Id ? "Обновляем лимиты…" :
            limits!=null && Old(item) ? $"Замер устарел · {limits.Checked.ToLocalTime():dd.MM HH:mm}   ·   "+DirectStatus(item.Identity.Id) :
            LocalOrDesktop(item) ? Diagnosis(item) :
            schedule.ServiceError is {} code ? $"ChatGPT вернул {code}. Повтор в {schedule.PauseUntil.ToLocalTime():HH:mm}." +
                (limits == null ? "" : $" Последние данные на {limits.Checked.ToLocalTime():dd.MM HH:mm}.") :
            schedule.Failed(item.Identity.Id) ? limits == null ? issues.GetValueOrDefault(item.Identity.Id,"Не удалось обновить. Проверь вход и соединение.") :
                $"Не удалось обновить. Данные на {limits.Checked.ToLocalTime():dd.MM в HH:mm}." :
            limits == null ? "Ждём данные Codex. Лимиты обновляются автоматически." :
            limits.First == null && limits.Second == null ? "Codex пока не вернул лимиты для этого аккаунта." :
            limits.Checked.LocalDateTime.Date == DateTime.Today ?
            $"{SourceName(limits.Source)} · сегодня в {limits.Checked.ToLocalTime():HH:mm}" :
            $"Обновлено {limits.Checked.ToLocalTime():dd.MM в HH:mm}";
    }

    private static string SourceName(string source) => source switch
    {
        ChatGptUsageClient.Source => "ChatGPT API",
        "Codex" => "Codex CLI",
        _ => source
    };

    private void FitName(object? sender=null,SizeChangedEventArgs? e=null)
    {
        if(NameRow==null || NameRow.ActualWidth<1 || (e!=null && !e.WidthChanged))return;
        PlanBorder.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        double room=Math.Max(54,NameRow.ActualWidth-PlanBorder.DesiredSize.Width-3);
        DetailName.MaxWidth=room;
        double max=ActualWidth>=1640?34:ActualWidth<1150?22:28;
        var font=new Typeface(DetailName.FontFamily,DetailName.FontStyle,DetailName.FontWeight,DetailName.FontStretch);
        var text=new FormattedText(DetailName.Text,Russian,FlowDirection.LeftToRight,font,max,Foreground,
            VisualTreeHelper.GetDpi(DetailName).PixelsPerDip);
        DetailName.FontSize=Math.Clamp(Math.Floor(max*room/Math.Max(text.Width,1)),17,max);
    }

    private void SetQuota(TextBlock label, TextBlock title, Meter meter, TextBlock reset, QuotaWindow? window, string name)
    {
        title.Text = T(window?.Name ?? name);
        meter.DisplayLabel=label;meter.Update(window?.Remaining);
        label.Text = window == null ? "—" : $"{window.Remaining:0}%";
        reset.Text = window?.Reset is {} time ? UiCountdown(time,DateTimeOffset.Now)+"\n" + time.ToLocalTime().ToString("d MMM, HH:mm", options.English?CultureInfo.InvariantCulture:CultureInfo.GetCultureInfo("ru-RU")).Replace(".,",",")
            : window == null ? "Нет данных" : "Сброс\nне указан";
    }

    private void DismissClick(object sender, RoutedEventArgs e) => Notice.Visibility = Visibility.Collapsed;

    private void SearchChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) Refresh(); }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if(syncing)return;
        UpdateDetail();
        if(!options.Overview) Fade(DetailsView);
    }
    private void Say(string message, bool error = false)
    {
        HideBanner();
        bool entering=!Notice.IsVisible;
        Notice.Visibility = Visibility.Visible;
        if(entering)Fade(Notice);
        if(mini && MiniView.FindName("MiniStatus") is TextBlock miniStatus)miniStatus.Text=message;
        Status.Text = message;
        Status.Foreground = new SolidColorBrush(error ? Color.FromRgb(255, 177, 172) : Color.FromRgb(171, 182, 177));
    }

    private void BusyState(bool busy)
    {
        AddActions.IsEnabled=RefreshButton.IsEnabled=SwitchButton.IsEnabled=EditButton.IsEnabled=
            PinButton.IsEnabled=ProfileList.IsEnabled=Search.IsEnabled=RefreshAction.IsEnabled=ShareButton.IsEnabled=PingButton.IsEnabled=!busy;
        if(busy)RestoreButton.IsEnabled=false;
    }

    private async Task Run(string status, Func<CancellationToken, Task> action, TimeSpan? timeout = null)
    {
        if (operation is not null || preview || locked) return;
        using var cts = timeout is { } time ? new CancellationTokenSource(time) : new CancellationTokenSource();
        operation = cts;
        BusyState(true);
        Dismiss.Visibility = Visibility.Collapsed;
        CancelOperation.Visibility = Visibility.Visible;
        Say(status);
        try
        {
            if (pendingCheck is {} task)
            {
                Say("Завершаю проверку лимитов…");
                await task;
                cts.Token.ThrowIfCancellationRequested();
                Say(status);
            }
            if(locked) throw new OperationCanceledException();
            await action(cts.Token);
        }
        catch (OperationCanceledException) { Say("Операция остановлена."); }
        catch (InvalidOperationException ex) { Say(ex.Message, true); }
        catch (InvalidDataException ex) { Journal.Write(EventKind.Operation);Say(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or System.Net.Http.HttpRequestException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or
            System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or FormatException)
        { Journal.Write(EventKind.Operation);Say("Не удалось выполнить операцию. Проверь файл входа и доступ к локальному хранилищу.", true); }
        finally
        {
            operation = null;
            Dismiss.Visibility = Visibility.Visible;
            CancelOperation.Visibility = Visibility.Collapsed;
            BusyState(false);
            Refresh();
        }
    }

    private void CancelClick(object sender, RoutedEventArgs e) => operation?.Cancel();

    private async void AddLogin(object sender, RoutedEventArgs e) => await BrowserLogin(false);

    private async void AddByEmail(object sender, RoutedEventArgs e)
    {
        if (options.Private) { Say("Чтобы ввести адрес, сначала отключи приватный режим."); return; }
        await BrowserLogin(true);
    }

    private Task BrowserLogin(bool byEmail) =>
        Run("Добавление аккаунта ChatGPT…", async token =>
        {
            MoreActions.IsChecked = false;
            var dialog = new SignInWindow(this, byEmail, byEmail ? store.ActiveIdentity()?.Email : null, token)
            {
                Failed = ConsiderProxyOfferForLogin,
                Attempt = async (request, ready, ct) =>
                {
                    var auth = await client.Login(ready, ct);
                    ct.ThrowIfCancellationRequested();
                    var identity = Identity.Read(auth);
                    if (byEmail && !request.Matches(identity))
                        throw new InvalidOperationException("В браузере выбран другой аккаунт. Выбери нужный email и повтори вход.");
                    if (store.ActiveIdentity()?.Id == identity.Id)
                        Say("Этот аккаунт уже используется. Для него нажми «Сохранить текущий вход».");
                    else
                    {
                        store.Save(auth);
                        schedule.Reset(identity.Id);
                        group = null;
                        Search.Clear();
                        selectedId = identity.Id;
                        Say("Вход подтверждён. Профиль сохранён.");
                    }
                }
            };
            bool added = dialog.ShowDialog() == true;
            await dialog.Pending;
            if (!added) Say("Добавление отменено.");
        });

    private async void SaveActive(object sender, RoutedEventArgs e) => await Run("Сохраняю вход…", _ =>
    {
        var auth = store.ReadActive() ?? throw new InvalidOperationException("Сначала выполни вход через ChatGPT в Codex.");
        selectedId = Identity.Read(auth).Id;
        store.Save(auth);
        schedule.Reset(selectedId);group=null;
        Search.Clear();
        Say("Текущий вход сохранён.");
        return Task.CompletedTask;
    });

    private async void ImportSwitcher(object sender, RoutedEventArgs e)
    {
        if (preview || operation != null) return;
        var dialog = new OpenFileDialog {
            Title = "Codex Switcher  →  Account  →  Export Full Encrypted File",
            Filter = "Резервная копия Codex Switcher (*.cswf)|*.cswf",
            AddToRecent = false
        };
        if (dialog.ShowDialog(this) != true) return;
        await Run("Проверяю резервную копию локально…", async token =>
        {
            var live = store.ReadActive();
            var saved = store.Data.Profiles;
            var path = dialog.FileName;
            var batch = await Task.Run(() => SwitcherFormat.Read(path, saved, live), token);
            token.ThrowIfCancellationRequested();
            string summary = $"В файле {batch.Total}. Уже сохранено {batch.Duplicates}. Неподдерживаемых или неполных {batch.Skipped}.";
            if (batch.Profiles.Count == 0) { Say("Новых профилей нет. " + summary); return; }
            var confirm = new ImportWindow(this, batch);
            if (confirm.ShowDialog() != true) { Say("Импорт отменён. Аккаунты не изменены."); return; }
            token.ThrowIfCancellationRequested();
            if (batch.Current > 0 && (live == null || store.ReadActive() is not {} now || !live.AsSpan().SequenceEqual(now)))
                throw new InvalidDataException("Текущий вход изменился. Открой файл ещё раз.");
            store.Merge(batch);group=null;
            Search.Clear();
            Refresh(batch.Profiles.FirstOrDefault(p => p.Identity.Id == activeId)?.Identity.Id ?? batch.Profiles[0].Identity.Id);
            Say($"Добавлено {batch.Profiles.Count}. " + summary);
        });
    }

    private async void ImportFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Файлы входа Codex (*.json)|*.json", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        await Run("Проверяю файлы…", _ =>
        {
            int accepted = 0, skipped = 0;
            foreach (var path in dialog.FileNames)
            {
                try
                {
                    if (new FileInfo(path).Length > 256 * 1024) { skipped++; continue; }
                    var bytes = File.ReadAllBytes(path);
                    var identity = Identity.Read(bytes);
                    if (store.ActiveIdentity()?.Id == identity.Id || store.Data.Profiles.Any(p => p.Identity.Id == identity.Id))
                    { skipped++; continue; }
                    store.Save(bytes);
                    selectedId = identity.Id;
                    accepted++;
                }
                catch (Exception ex) when (ex is InvalidDataException or FormatException or System.Text.Json.JsonException) { skipped++; }
            }
            if (accepted > 0){group=null;Search.Clear();}
            Say($"Добавлено {accepted}. Пропущено {skipped}.", accepted == 0 && skipped != 0);
            return Task.CompletedTask;
        });
    }

    private async void SwitchProfile(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item) return;
        await Run("Переключаю аккаунт…", async token =>
        {
            if(store.ActiveIdentity()?.Id==item.Identity.Id){Say("Этот аккаунт уже активен.");return;}
            await SwitchToProfileAsync(item,token);
        }, TimeSpan.FromSeconds(75));
    }

    private async void RestoreLogin(object sender, RoutedEventArgs e) => await Run("Возвращаю вход…",
        token=>ChangeWithDesktop(store.Restore,"Предыдущий вход восстановлен",token));

    private async void CheckLimits(object sender, RoutedEventArgs e)
    {
        if (locked || Selected is not { } entry) return;
        await Run("Проверяю лимиты…", async token =>
        {
            if(schedule.PauseUntil>DateTimeOffset.UtcNow)
                throw new InvalidOperationException($"Пауза до {schedule.PauseUntil.LocalDateTime:HH:mm} после 429.");
            await CheckAccount(entry.Identity.Id,token);
            Success("Лимиты обновлены через API ChatGPT.");
        }, TimeSpan.FromSeconds(35));
    }

    private async void EditProfile(object sender, RoutedEventArgs e)
    {
        if(locked || operation!=null || Selected is not {} entry)return;
        var dialog=ProfileEditor(entry,out var commit);
        if(Present(dialog)!=true)return;
        await Run("Сохраняю изменения…",_=>{commit();return Task.CompletedTask;});
    }

    private Window ProfileEditor(Profile entry,out Action commit)
    {
        var dialog = new Window
        {
            Title="Профиль · Codex Vault",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(596,SystemParameters.WorkArea.Width),SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            Background=Background,Foreground=Foreground,FontFamily=FontFamily,FontSize=FontSize,Resources=Resources,
            UseLayoutRounding=true
        };
        var body=new DockPanel{Background=Background};
        var box=new StackPanel{Margin=new Thickness(26,22,26,12)};
        var heading=Caption("Профиль",25,null,true);heading.Margin=new Thickness(0,0,0,20);box.Children.Add(heading);
        box.Children.Add(Caption("Название аккаунта",14,null,true));
        var field = new TextBox { IsReadOnly=options.Private, IsTabStop=!options.Private, Text = NameFor(entry), MaxLength = 72, Margin = new Thickness(0, 8, 0, 16) };
        System.Windows.Automation.AutomationProperties.SetName(field, "Название аккаунта");
        BlurIdentity(field);box.Children.Add(field);
        box.Children.Add(new TextBlock { Text="Дата подписки вручную · ДД.ММ.ГГГГ",FontWeight=FontWeights.SemiBold });
        var date = new TextBox { Text=entry.ManualEnd?.ToString("dd.MM.yyyy")??"", MaxLength=10,Margin=new Thickness(0,8,0,6) };
        box.Children.Add(date);
        box.Children.Add(new TextBlock { Text="Оставь пустым для даты из профиля.", Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,0,0,14) });
        var pingRow=new DockPanel{Margin=new Thickness(0,0,0,16)};
        var pingToggle=new CheckBox{Style=(Style)FindResource("Switch"),IsChecked=entry.Ping?.Auto==true};
        System.Windows.Automation.AutomationProperties.SetName(pingToggle,"Авто-пинг после сброса окна");
        DockPanel.SetDock(pingToggle,Dock.Right);pingRow.Children.Add(pingToggle);
        var pingText=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
        pingText.Children.Add(new TextBlock{Text="Авто-пинг после сброса окна",FontWeight=FontWeights.SemiBold});
        pingText.Children.Add(new TextBlock{Text="Минимальный запрос запускает новое окно 5 часов (Warm-up, как в Codex Switcher).",Foreground=(Brush)FindResource("Muted"),FontSize=12,TextWrapping=TextWrapping.Wrap});
        pingRow.Children.Add(pingText);
        box.Children.Add(pingRow);
        var info=entry.Info??new Details();
        TextBox Input(Panel parent,string caption,string value,int max)
        {
            parent.Children.Add(new TextBlock{Text=caption,FontWeight=FontWeights.SemiBold});
            var input=new TextBox{MaxLength=max,Text=options.Private?"":value,Margin=new Thickness(0,4,0,10)};
            parent.Children.Add(input);return input;
        }
        var extraAt=box.Children.Count;
        var category=Input(box,"Группа",info.Group,32);
        var pair=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
        var left=new StackPanel{Margin=new Thickness(0,0,7,0)};
        var right=new StackPanel{Margin=new Thickness(7,0,0,0)};
        pair.Children.Add(left);pair.Children.Add(right);box.Children.Add(pair);
        var purchase=Input(left,"Дата покупки · ДД.ММ.ГГГГ",info.Purchase?.ToString("dd.MM.yyyy")??"",10);
        var cost=Input(right,"Стоимость с валютой",info.Cost,35);
        var notes=Input(box,"Заметка · без паролей и кодов",info.Notes,600);
        notes.Height=64;notes.TextWrapping=TextWrapping.Wrap;notes.AcceptsReturn=true;
        notes.VerticalContentAlignment=VerticalAlignment.Top;
        notes.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        if(options.Private)for(int j=extraAt;j<box.Children.Count;j++)box.Children[j].Visibility=Visibility.Collapsed;
        DateOnly? until=null;
        var buttons = new DockPanel{LastChildFill=false};
        var save = new Button { Content="Сохранить",IsDefault=true,Style=(Style)FindResource("Silver") };
        var cancel = new Button {Content="Отмена",IsCancel=true,Style=(Style)FindResource("BoardAction"),Margin=new Thickness(0,0,9,0)};
        var remove = new Button { Content="Убрать из списка",Foreground=Brushes.LightSalmon,Style=(Style)FindResource("BoardAction") };
        bool forget = false;
        save.Click += (_, _) => {
            if (field.Text.Trim().Length==0) return;
            until=null;
            if(date.Text.Trim().Length>0)
            {
                if (!DateOnly.TryParseExact(date.Text.Trim(),"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out var chosen))
                {MessageBox.Show(dialog,"Введи дату в формате ДД.ММ.ГГГГ.");return;}
                until=chosen;
            }
            if(!options.Private)
            {
                DateOnly? bought=null;
                if(purchase.Text.Trim().Length!=0)
                {
                    if(!DateOnly.TryParseExact(purchase.Text.Trim(),"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out var value))
                    { MessageBox.Show(dialog,"Проверь дату покупки."); return; }
                    bought=value;
                }
                info=info with{Group=category.Text.Trim(),Notes=notes.Text.Trim(),Purchase=bought,Cost=cost.Text.Trim()};
            }
            dialog.DialogResult=true;
        };
        remove.Click += (_, _) =>
        {
            if (MessageBox.Show(dialog, "Убрать сохранённый профиль из этого менеджера?", "Убрать профиль", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            forget = true;
            dialog.DialogResult = true;
        };
        DockPanel.SetDock(save,Dock.Right);buttons.Children.Add(save);
        DockPanel.SetDock(cancel,Dock.Right);buttons.Children.Add(cancel);
        buttons.Children.Add(remove);
        var foot=new Border{Child=buttons,Padding=new Thickness(26,14,26,14),BorderThickness=new Thickness(0,1,0,0),BorderBrush=(Brush)FindResource("Line")};
        DockPanel.SetDock(foot,Dock.Bottom);body.Children.Add(foot);
        if(!options.Private)Note(box,"Аватар, цвет и фон можно изменить в разделе «Оформление».");
        dialog.MaxHeight=SystemParameters.WorkArea.Height;
        body.Children.Add(new ScrollViewer{Content=box,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        dialog.Content=body;
        dialog.Loaded += (_, _) => { if(options.Private)date.Focus();else {field.Focus();field.SelectAll();} };
        commit=()=>
        {
            if (forget) store.Forget(entry);
            else
            {
                store.Rename(entry, options.Private ? entry.Label : field.Text.Trim(),until,info);
                var updated=store.Data.Profiles.FirstOrDefault(p=>p.Identity.Id==entry.Identity.Id);
                bool wantPing=pingToggle.IsChecked==true;
                if(updated!=null && (updated.Ping?.Auto ?? false)!=wantPing)
                    store.SetPing(updated,(updated.Ping??new PingInfo()) with {Auto=wantPing});
            }
            if(group!=null && info.Group!=group)group=null;
            Say(forget ? "Профиль убран." : "Профиль сохранён.");
        };
        return dialog;
    }

    private void OpenCodex(object sender, RoutedEventArgs e) => WindowsDesktop.Open();

    private void HideToTray(object sender, RoutedEventArgs e) { Lock();Hide(); }

    private void SetupTray()
    {
        using var icon = Application.GetResourceStream(new Uri("app.ico", UriKind.Relative))!.Stream;
        trayIcon = new System.Drawing.Icon(icon);
        var menu = trayMenu = new Forms.ContextMenuStrip();
        menu.Opening += (_, _) =>
        {
            foreach(var old in menu.Items.Cast<Forms.ToolStripItem>().ToArray()) old.Dispose();
            menu.Items.Clear();
            menu.Items.Add("Открыть менеджер", null, (_, _) => ShowManager());
            menu.Items.Add(new Forms.ToolStripSeparator());
            if(locked)
            {
                menu.Items.Add("Выход",null,(_,_)=>Close());
                return;
            }
            menu.Items.Add("Виджет",null,(_,_)=>WidgetClick(this,new RoutedEventArgs()));
            var active = store.ActiveIdentity()?.Id;
            foreach (var profile in Ordered(store.Data.Profiles,active))
            {
                var button = new Forms.ToolStripMenuItem(NameFor(profile).Replace("&", "&&")+"    "+TrayLine(profile)) { Checked = profile.Identity.Id == active };
                button.Click += (_, _) =>
                {
                    ShowManager();
                    if (operation is not null || locked) return;
                    group=null;Search.Clear();SetView(false);
                    Refresh(profile.Identity.Id);
                };
                menu.Items.Add(button);
            }
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Выход", null, (_, _) => Close());
        };
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "Codex Vault", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowManager();
    }

    private void ShowManager()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if(!locked){if(mini)SetMini(false);ShowView();nextLocal=default;}
    }

}
