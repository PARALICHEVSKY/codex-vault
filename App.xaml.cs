using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexAccounts;

public sealed partial class App : Application
{
    private Mutex? instance;
    internal LocalRelease? NextRelease {get;set;}

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [ "--verify", var output ])
        {
            Verify(output);
            return;
        }

        instance = new Mutex(true, @"Local\CodexAccounts_v1", out bool ownInstance);
        if (!ownInstance)
        {
            MessageBox.Show("Codex Vault уже открыт.", "Codex Vault");
            Shutdown();
            return;
        }

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexAccounts");
        Journal.Use(folder);
        var vault = new Vault(folder);
        try { vault.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException or FormatException)
        {
            Journal.Write(EventKind.VaultFailure);
            MessageBox.Show("Не удалось открыть локальное хранилище. Проверь доступ к папке CodexAccounts под текущим пользователем Windows.",
                "Codex Vault", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        Journal.Write(EventKind.IntegrityOk);
        var store = new AccountStore(CodexClient.Home, vault, CodexClient.IsRunning);
        MainWindow = new MainWindow(store, new CodexClient(Path.Combine(folder, "temporary")));
        if (e.Args is ["--tray"]) { MainWindow.ShowActivated=false; MainWindow.WindowState=WindowState.Minimized; }
        MainWindow.Show();
        if (e.Args is ["--tray"]) Dispatcher.BeginInvoke(new Action(MainWindow.Hide),System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        if (NextRelease is {} target)
        {
            try {target.Launch();}
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                MessageBox.Show("Не удалось запустить выбранную версию. Обе сборки сохранены. Открой прежнюю версию вручную.", "Codex Vault");
            }
        }
        base.OnExit(e);
    }

    private void Verify(string output)
    {
        try
        {
            Directory.CreateDirectory(output);
            Journal.Use(output);
            var vault = new Vault(Path.Combine(output, "test-vault"));
            var home = Path.Combine(output, "test-home");
            bool busy = false;
            var store = new AccountStore(home, vault, () => busy);
            string labelOne = "Основной";
            byte[] primary = Example("demo-primary", "main@example.test", "pro");
            byte[] primaryRotated = Example("demo-primary", "main@example.test", "pro", "rotated");
            byte[] second = Example("demo-second", "studio@example.test", "plus");
            Need(SignInRequest.IsEmail("studio@example.test") &&
                !SignInRequest.IsEmail("studio@example.test:password:code"), "expected email input");
            var request = new SignInRequest("STUDIO@example.test");
            Need(request.Matches(Identity.Read(second)) && !request.Matches(Identity.Read(primary)), "browser account check");
            AtomicFile.Write(store.AuthPath, primary);
            store.Save(primary);
            Need(store.Data.Profiles.Single().Label == "main", "automatic profile name");
            store.Save(primary, labelOne);
            store.Save(primary);
            Need(store.Data.Profiles.Single().Label == labelOne, "preserve custom profile name on sign-in");
            using var json = JsonDocument.Parse("""
                {"rateLimits":{"primary":{"usedPercent":29,"windowDurationMins":300,"resetsAt":1797282000},
                "secondary":{"usedPercent":15,"windowDurationMins":10080,"resetsAt":1797558000}}}
                """);
            var quotas = CodexClient.ParseLimits(json.RootElement);
            using var empty=JsonDocument.Parse("""{"rateLimits":{"primary":null,"secondary":null}}""");
            try {CodexClient.ParseLimits(empty.RootElement);throw new Exception("empty quota accepted");}
            catch(InvalidDataException){}
            var dummy=new LocalRelease(new Version(2,0,0),Path.Combine(output,"sample.bin"),new string('0',64));
            File.WriteAllText(dummy.Exe,"test file");
            try {using var invalid=dummy.Verified();throw new Exception("changed release accepted");}
            catch(InvalidDataException){}
            if(new DirectoryInfo(AppContext.BaseDirectory) is {Name:"2.12.1",Parent:{} parent} && File.Exists(Path.Combine(parent.FullName,"2.12.0","CodexAccounts.exe")))
            {
                var releases=LocalRelease.Find(parent.FullName).ToList();
                using var current=releases.Single(x=>x.Number==LocalRelease.Current).Verified();
                using var prior=releases.Single(x=>x.Number==new Version(2,12,0)).Verified();
                File.WriteAllText(Path.Combine(output,"releases.txt"),"PASS 2.12.0 / 2.12.1 file versions, paths and SHA-256");
            }
            using var eventJson=JsonDocument.Parse("""{"method":"account/rateLimits/updated","params":{"rateLimits":{"limitId":"codex","primary":{"usedPercent":18,"windowDurationMins":300}}}}""");
            Need(CodexClient.TryLimitEvent(eventJson.RootElement,out var eventBody) && CodexClient.ParseLimits(eventBody).First?.Remaining==82,"official limit event");
            Need(quotas.First?.Remaining == 71 && quotas.Second?.Remaining == 85, "quota parsing");
            store.Save(second, "Студия", quotas);
            var reloaded = new Vault(Path.Combine(output, "test-vault"));
            reloaded.Load();
            Need(reloaded.Data.Profiles.Count == 2, "DPAPI roundtrip");
            Need(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(output, "test-vault", "accounts.vault")))
                .Contains("main@example.test", StringComparison.Ordinal), "profile metadata is encrypted");
            AtomicFile.Write(store.AuthPath, primaryRotated);
            busy = true;
            try { store.Switch(vault.Data.Profiles[1]); throw new Exception("running guard"); }
            catch (InvalidOperationException) { }
            Need(store.ReadActive()!.SequenceEqual(primaryRotated), "guard left active login unchanged");
            VerifyDesktopCycle(()=>store.Switch(vault.Data.Profiles[1]),value=>busy=value);
            Need(store.ActiveIdentity()?.Email == "studio@example.test", "account switch");
            Need(store.Data.Profiles[1].Activations?.Count==1,"switch logged");
            Need(vault.Data.Profiles[0].Auth.SequenceEqual(primaryRotated), "latest active credentials backed up");
            store.Restore();
            Need(store.ReadActive()!.SequenceEqual(primaryRotated), "rollback restored updated login");
            try { _ = Identity.Read(Encoding.UTF8.GetBytes("""{"OPENAI_API_KEY":"test"}""")); throw new Exception("reject API login"); }
            catch (InvalidDataException) { }

            ChatGptUsageClientTests.Verify();
            SharingAndPingTests.Verify(output);
            UpdateTests.Verify(output);
            ProxyTests.Verify();
            Verify22Storage(output);
            var migrationVault = new Vault(Path.Combine(output,"migration-vault"));
            var migration = new AccountStore(home, migrationVault, () => true);
            migration.Save(second, "Своё имя");
            var sample = Path.Combine(output,"synthetic.cswf");
            using (var stream = typeof(App).Assembly.GetManifestResourceStream("CodexAccounts.Synthetic.cswf")!)
            using (var file = File.Create(sample)) stream.CopyTo(file);
            var batch = SwitcherFormat.Read(sample,migration.Data.Profiles, migration.ReadActive());
            Need(batch.Profiles.Count == 2 && batch.Current == 1 && batch.Skipped == 2 && batch.Duplicates == 2, "batch accounting");
            Need(migration.Data.Profiles.Count == 1, "preview before merge");
            migration.Merge(batch);
            migrationVault.Load();
            Need(migration.Data.Profiles.Count == 3 && migration.Data.Profiles[0].Label == "Своё имя" &&
                migration.Data.Profiles[1].Auth.SequenceEqual(primaryRotated) && migration.Data.Profiles[2].Label == "Тест" &&
                store.ReadActive()!.SequenceEqual(primaryRotated), "CSWF merge and active login");
            Need(SwitcherFormat.Read(sample,migration.Data.Profiles,migration.ReadActive()).Profiles.Count == 0,"repeated import");
            var corrupt = File.ReadAllBytes(sample);
            corrupt[^1] ^= 0x80;
            File.WriteAllBytes(Path.Combine(output,"bad.cswf"),corrupt);
            try { SwitcherFormat.Read(Path.Combine(output,"bad.cswf"),[],null); throw new Exception("accepted tampered file"); }
            catch (InvalidDataException) { }
            store.Save(Example("demo-spare", "backup@example.test", "plus"), "Резервный");
            store.Save(primaryRotated, labelOne, quotas);
            var activeId = Identity.Read(primaryRotated).Id;
            var schedule = new QuotaSchedule();
            var now = DateTimeOffset.UtcNow;
            var profiles = store.Data.Profiles;
            Need(schedule.Next(profiles,activeId,now) == activeId, "priority for active account");
            schedule.Complete(activeId, now, false);
            Need(schedule.Failed(activeId) && schedule.Next(profiles,activeId,now) != activeId,"failure isolation");
            foreach (var other in profiles.Skip(1)) schedule.Complete(other.Identity.Id, now, true);
            Need(schedule.Next(profiles,activeId,now.AddSeconds(299)) == null, "no early retry");
            Need(schedule.Next(profiles,activeId,now.AddMinutes(5)) == activeId, "five minute interval");
            schedule.Complete(activeId,now.AddMinutes(5),true);
            Need(!schedule.Failed(activeId), "retry clears error");
            Need(CodexClient.QuotaError("failed to fetch: 403 Forbidden <!doctype html><svg>401</svg>") is not ServiceUnavailable, "HTML denial");
            var pageError=CodexClient.QuotaError("403 Forbidden <!doctype html><svg>401 429</svg> private");
            Need(pageError.Message.Contains("HTML") && !pageError.Message.Contains("private") &&
                !pageError.Message.Contains("Switcher") && CodexAccounts.MainWindow.FailureLabel(pageError)=="ChatGPT API · 403 HTML","redacted HTML denial");
            var automatic=new QuotaSchedule();
            automatic.SetMinutes(1);
            automatic.Complete(activeId,now,true);
            Need(automatic.Retry(activeId)==now.AddMinutes(1),"one minute polling");
            Need(CodexClient.QuotaError("401 unauthorized") is not ServiceUnavailable, "account-specific failure");
            schedule.Pause(429, now.AddMinutes(5));
            Need(schedule.Next(profiles,activeId,now.AddMinutes(9)) == null, "service pause");
            Need(schedule.Next(profiles,activeId,now.AddMinutes(10)) == activeId, "service recovery");
            schedule.Complete(activeId,now.AddMinutes(10),true);
            Need(schedule.ServiceError == null, "clear outage");
            var weekly = new QuotaSnapshot(new(8,10080,null),null,now);
            Need(weekly.Windows.Short == null && weekly.Windows.Long?.Remaining == 8, "weekly-only limit");
            store.SaveQuota(profiles[2], new(new(92,300,null), new(22,10080,null), now));
            store.SaveQuota(profiles[1], new(new(9,300,null), new(58,10080,null), now));
            var afterPoll = new Vault(Path.Combine(output,"test-vault"));
            afterPoll.Load();
            Need(afterPoll.Data.Profiles[2].Quotas?.First?.Remaining == 92 &&
                afterPoll.Data.Profiles[1].Quotas?.First?.Remaining == 9 &&
                afterPoll.Data.PreviousAuth!.SequenceEqual(second) && store.ReadActive()!.SequenceEqual(primaryRotated),
                "quota cache and active login preserved");
            var sampleRow = new MainWindow.ProfileRow(profiles[2], false, 1, false, false);
            sampleRow.Set(afterPoll.Data.Profiles[2], false, false);
            Need(sampleRow.ShortText == "92%" && sampleRow.LongText == "22%", "sidebar values");
            sampleRow.Set(afterPoll.Data.Profiles[2], false, true);
            Need(sampleRow.ShortText == "92%" && sampleRow.Mark == "!", "stale indicator");
            MainWindow = new MainWindow(store, new CodexClient(Path.Combine(output, "unused-scratch")), preview: true);
            MainWindow.Left = -16000;
            MainWindow.Top = -16000;
            MainWindow.WindowStartupLocation = WindowStartupLocation.Manual;
            MainWindow.ShowInTaskbar = false;
            MainWindow.Show();
            MainWindow.UpdateLayout();
            var activeEmail = (System.Windows.Controls.TextBlock)MainWindow.FindName("ActiveEmail");
            Need(activeEmail.Text == "main@example.test", "initial active account display");
            AtomicFile.Write(store.AuthPath, second);
            ((MainWindow)MainWindow).SyncActiveAccount();
            Need(activeEmail.Text == "studio@example.test", "external login update in UI");
            AtomicFile.Write(store.AuthPath, primaryRotated);
            ((MainWindow)MainWindow).SyncActiveAccount();
            Need(activeEmail.Text == "main@example.test", "external rollback update in UI");
            var confirm = new ImportWindow((MainWindow)MainWindow, batch) {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000 };
            confirm.Show();
            confirm.UpdateLayout();
            SavePreview((FrameworkElement)confirm.Content, Path.Combine(output, "import.png"));
            confirm.Close();
            VerifyBrowserSignIn(output, activeEmail.Text);
            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            MainWindow.UpdateLayout();
            SavePreview((FrameworkElement)MainWindow.Content, Path.Combine(output, "preview.png"));
            var list = (System.Windows.Controls.ListBox)MainWindow.FindName("ProfileList");
            list.SelectedIndex = 1;
            MainWindow.UpdateLayout();
            SavePreview((FrameworkElement)MainWindow.Content, Path.Combine(output, "inactive.png"));
            list.SelectedIndex = 0;
            for (int i=0; i<5; i++)
            {
                string mail = $"profile-{i+1}@example.test";
                store.Save(Example("extra-"+i,mail,"plus"),mail);
            }
            ((MainWindow)MainWindow).Refresh(Identity.Read(primaryRotated).Id);
            ((MainWindow)MainWindow).VerifyPolling();
            MainWindow.UpdateLayout();
            SavePreview((FrameworkElement)MainWindow.Content, Path.Combine(output, "eight.png"));
            var settings=((MainWindow)MainWindow).VerifyDashboard(output);
            settings.Show();
            settings.UpdateLayout();
            SavePreview((FrameworkElement)settings.Content,Path.Combine(output,"settings.png"));
            settings.Close();
            MainWindow.UpdateLayout();
            SavePreview((FrameworkElement)MainWindow.Content,Path.Combine(output,"dashboard.png"));
            ((MainWindow)MainWindow).VerifyVersionTwo(output,SavePreview);
            MainWindow.Width = MainWindow.MinWidth;
            MainWindow.Height = MainWindow.MinHeight;
            MainWindow.UpdateLayout();
            SavePreview((FrameworkElement)MainWindow.Content, Path.Combine(output, "compact.png"));
            var last=list.ItemContainerGenerator.ContainerFromIndex(7) as FrameworkElement;
            Need(last!=null && last.TranslatePoint(new Point(0,last.ActualHeight),list).Y<=list.ActualHeight,"eight compact rows");
            for (int i=0; i<10; i++)
                store.Save(Example("long-"+i, "long-address-for-preview-"+i+"@example.test", "business"), "Длинное имя для проверки в узком окне "+i);
            ((MainWindow)MainWindow).Refresh("long-0|long-0");
            MainWindow.UpdateLayout();
            SavePreview((FrameworkElement)MainWindow.Content, Path.Combine(output, "long.png"));
            var search = (System.Windows.Controls.TextBox)MainWindow.FindName("Search");
            search.Text = "long-address";
            Need(list.Items.Count == 10, "filter accounts by email");
            search.Text = "abcxyz";
            Need(list.Items.Count == 0, "empty search");
            search.Clear();
            Need(list.Items.Count == 18, "restore list");
            for(int i=18;i<50;i++)store.Save(Example("bulk-"+i,$"demo-{i}@example.test","plus"),"Профиль "+i);
            ((MainWindow)MainWindow).Refresh();MainWindow.UpdateLayout();
            Need(list.Items.Count==50 && Equals(list.Tag,"Tight"),"compact rail with fifty profiles");
            SavePreview((FrameworkElement)MainWindow.Content,Path.Combine(output,"bulk.png"));
            File.WriteAllText(Path.Combine(output, "result.txt"), "PASS: autopilot start switch, autopilot immediate continuation for chosen and last active chat, autopilot turn completion detection, autopilot auto continuation after completed turn, autopilot limit event switch, autopilot account switching, chat picker, chosen chat deep link, login validation, continuation delivery, waiting for reset, unlimited/custom timer, continuation text and privacy, latest chat rollout, 50 profiles, mini confirmation, availability filter, reset disclosures in privacy, later recovery, quiet hours, notices, elapsed time, automatic profile name, preserved custom name, browser link generation, trusted origins, matching completion, region rejection redaction, retry, cancel, email check, direct ChatGPT API quota endpoint, Chrome user agent and browser headers, account header, OAuth token refresh, single-use refresh rotation before retry, rotated token persistence, expired ID token handling, 401 refresh retry, 403 HTML without refresh, 429 pause, 5xx and malformed response mapping, weekly-only and reversed windows, quota warm-up payload and headers, warm-up 401 retry, 403 without refresh and 429 pause, auto-ping after reset policy, weekly exhausted skip, timed ping schedule parsing, incoming shared profiles excluded from backups and restore, shared-only vault backup skip without crash, reload incoming shared profile, share flags survive token rotation, ping settings survive save, server URL validation, sharing page render and error state, update manifest parsing, version comparison, HTTPS validation, SHA-256 download verification, wrong hash and size cleanup, update HTTP errors, skip-version setting, update prompt render, OpenAI proxy normalization and opt-in default empty, Codex child socks5h environment, read-only nested sandbox cleanup, automatic forced Codex close without confirmation, reduced motion, press feedback, glass and solid materials, command search, profile drawer, collapsed menu and undo, context menu and privacy, Orbit icon sizes, global and per-profile wallpapers survive privacy, zero brightness recovery, failed image preservation, appearance panels, private blur, busy account list, labelled toolbar, Chrome and custom palettes, quota colors, five profile layouts from 930x610 to 2560x1440, other tabs at minimum and maximum tested sizes, overview action sizes, filtered sort labels, narrow and wide layouts, smart recommendations and sorting, profile accent and background, privacy, direct API polling, 403 HTML redaction, one-minute intervals, desktop close/switch/reopen, CLI guard, cancel, timeout, relaunch failure, resumed chat and active account validation, account-scoped local Codex usage, updated files, partial records, stale, ambiguous, wrong bucket, rejected owner, CLI priority, 12-month heatmap, active time and idle gaps, mini-mode and lock, three widget sizes, wallpaper and privacy, event redaction, integrity checks, quota import validation, calendar navigation, leap year, date selection, avatar privacy, widget render, API statuses, empty quota rejection, changed EXE rejection, overview, grouped reset times, private schedule, expiry, groups, notes, manual order, encrypted daily backups, switching history, interval, graph, theme, privacy and lock overlay, compact layout, analytics, timers, pins, sort modes, dates, privacy, notifications logic, DPAPI backup restore and tamper rejection, tray text, 8 simulated profiles, network pause and recovery, schedule, retry, stale badge, weekly-only, cache, search, CSWF merge, duplicate and corruption checks, active login preservation, email matching, DPAPI, switch, rollback, rotated login preservation, quota parsing, external-login sync and WPF render");
            Shutdown();
        }
        catch (Exception ex)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "result.txt"), ex.ToString());
            Shutdown(1);
        }
    }

    internal static void SavePreview(FrameworkElement content, string dest)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(17, 21, 21)), null, bounds);
            var brush = new VisualBrush(content) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds };
            context.DrawRectangle(brush, null, bounds);
        }
        bitmap.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(dest);
        enc.Save(output);
    }

    internal static byte[] Example(string id, string email, string plan, string refresh = "synthetic")
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["sub"] = id, ["email"] = email,
            ["https://api.openai.com/auth"] = new { chatgpt_plan_type = plan }
        });
        var idToken = "e30." + Convert.ToBase64String(body).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".signature";
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            auth_mode = "chatgpt",
            tokens = new { account_id = id, access_token = "synthetic", refresh_token = refresh, id_token = idToken }
        });
    }

    private static void Need(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }
}

