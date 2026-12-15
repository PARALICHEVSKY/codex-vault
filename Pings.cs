using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, DateTimeOffset> autoPingRetry = new();
    private DateTimeOffset nextAutoPing = default;
    private bool autoPingRunning;

    private async void PingProfileClick(object sender, RoutedEventArgs e)
    {
        if (preview || locked || operation != null || Selected is not { } entry) return;
        var id = entry.Identity.Id;
        await Run("Пингую аккаунт…", async token =>
        {
            await PingAccountAsync(id, token, true);
        }, TimeSpan.FromSeconds(40));
    }

    internal static (string Kind, string Key, DateTimeOffset Reset, bool Fresh, double? WeeklyRemaining)? AutoPingWindow(QuotaSnapshot? quota, DateTimeOffset now)
    {
        if (quota == null) return null;
        var windows = quota.Windows;
        if (windows.Short is { Reset: { } shortReset, Minutes: > 0 } shortWindow)
        {
            if (windows.Long?.Remaining is { } weekly && weekly <= 0.5) return null;
            bool fresh = shortReset - now >= TimeSpan.FromMinutes(Math.Max(0, shortWindow.Minutes - 5));
            return ("session", $"session:{shortWindow.Minutes}:{shortReset.ToUnixTimeSeconds()}", shortReset, fresh, windows.Long?.Remaining);
        }
        if (windows.Long is { Reset: { } longReset, Minutes: > 0 } longWindow)
        {
            bool fresh = longReset - now >= TimeSpan.FromMinutes(Math.Max(0, longWindow.Minutes - 5));
            return ("weekly", $"weekly:{longWindow.Minutes}:{longReset.ToUnixTimeSeconds()}", longReset, fresh, null);
        }
        return null;
    }

    private async Task<bool> PingAccountAsync(string id, CancellationToken token, bool manual)
    {
        var profile = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == id);
        if (profile == null) return false;
        if (profile.Share?.Incoming == true && profile.Share.LeaseId == null)
            profile = await EnsureIncomingLeaseAsync(profile, token);
        var active = store.ActiveIdentity()?.Id == id;
        var input = active ? store.ReadActive() : profile.Auth;
        if (input == null || Identity.Read(input).Id != id)
            throw new InvalidDataException("Сменился текущий вход. Повтори проверку.");
        var original = input;
        bool otherManager = OtherSwitcherRunning();
        bool canRenew = !otherManager && (!active || !CodexClient.IsRunning()) && ShareAllowsRenewal(profile);
        bool ok = false;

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
            profile = store.Data.Profiles.Single(p => p.Identity.Id == id);
            if (profile.Share is { LeaseId: not null })
                await PushIncomingAuthAsync(profile, CancellationToken.None);
        }

        try
        {
            await usage.Warmup(input, canRenew ? OnRenewed : null, token);
            ok = true;
        }
        catch (ServiceUnavailable service)
        {
            schedule.Pause(service.Code, DateTimeOffset.UtcNow);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ex.Message.Contains("403", StringComparison.Ordinal))
                MarkProxyFailure(id, FailureLabel(ex));
            throw;
        }
        finally
        {
            if (!ok && manual) Journal.Write(EventKind.PingFailed);
        }

        bool quotaFresh = false;
        try
        {
            await CheckAccount(id, token);
            quotaFresh = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The ping itself succeeded; quota refresh will run again on schedule.
        }
        token.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        profile = store.Data.Profiles.First(p => p.Identity.Id == id);
        var previous = profile.Ping ?? new PingInfo();
        var candidate = AutoPingWindow(profile.Quotas, now);
        var next = previous with
        {
            LastSuccess = now,
            LastKind = candidate?.Kind ?? previous.LastKind,
            WindowKey = candidate is { Fresh: true } fresh ? fresh.Key : previous.WindowKey
        };
        store.SetPing(profile, next);
        autoPingRetry.Remove(id);
        if (manual)
        {
            Say("Пинг отправлен: окно 5 часов запущено." + (quotaFresh ? " Лимиты обновлены." : " Лимиты обновятся по расписанию."));
            UpdateRow(id);
            if (page == 4) RenderExtra();
        }
        return true;
    }

    internal static bool TryNormalizePingTimes(string? text, out string normalized, out string error)
    {
        var result = new List<string>();
        foreach (var raw in (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            if (!TimeOnly.TryParseExact(part, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                normalized = ""; error = $"Неверное время «{part}». Нужен формат ЧЧ:ММ, например 08:00."; return false;
            }
            var value = time.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (!result.Contains(value)) result.Add(value);
        }
        normalized = string.Join(", ", result.OrderBy(x => x, StringComparer.Ordinal));
        error = "";
        return true;
    }

    private void AutoPingTick()
    {
        if (preview || locked || shuttingDown || operation != null || pendingCheck != null || pendingShareSync != null || autoPingRunning) return;
        if (DateTimeOffset.UtcNow < nextAutoPing) return;
        nextAutoPing = DateTimeOffset.UtcNow.AddSeconds(20);
        var localNow = DateTimeOffset.Now;
        if (options.TimedPingEnabled && TryNormalizePingTimes(options.PingTimes, out var normalized, out _) && normalized.Length > 0)
        {
            var current = localNow.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (normalized.Split(", ").Contains(current, StringComparer.Ordinal))
            {
                options.PingLedger ??= new();
                var day = localNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                var ledgerKey = day + ":" + current;
                if (!options.PingLedger.ContainsKey(ledgerKey))
                {
                    var targets = store.Data.Profiles
                        .Where(p => p.Share?.Incoming != true && p.Quotas != null && !Old(p) &&
                                    !(p.Quotas.Windows.Long?.Remaining is { } weekly && weekly <= 0.5))
                        .Select(p => p.Identity.Id).ToList();
                    if (targets.Count > 0)
                    {
                        var cutoff = localNow.Date.AddDays(-7).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                        foreach (var old in options.PingLedger.Keys.Where(k => string.CompareOrdinal(k, cutoff) < 0).ToArray())
                            options.PingLedger.Remove(old);
                        options.PingLedger[ledgerKey] = localNow.ToString("O", CultureInfo.InvariantCulture);
                        try { SaveOptions(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                        autoPingRunning = true;
                        _ = TimedPingAllAsync(targets, current);
                        return;
                    }
                }
            }
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var p in store.Data.Profiles.ToArray())
        {
            if (p.Share?.Incoming == true) continue;
            if (!options.AutoPingAll && p.Ping?.Auto != true) continue;
            if (Old(p)) continue;
            var candidate = AutoPingWindow(p.Quotas, now);
            if (candidate is not { Fresh: true } due) continue;
            if (p.Ping?.WindowKey == due.Key) continue;
            if (autoPingRetry.TryGetValue(p.Identity.Id, out var retry) && retry > now) continue;
            if (p.Ping?.LastSuccess is { } last && now - last < TimeSpan.FromMinutes(60) &&
                (p.Ping.LastKind == null || p.Ping.LastKind == due.Kind)) continue;
            autoPingRunning = true;
            _ = AutoPingOneAsync(p.Identity.Id, p.Label);
            return;
        }
    }

    private async Task TimedPingAllAsync(List<string> ids, string time)
    {
        int ok = 0, failed = 0;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            foreach (var id in ids)
            {
                if (locked || shuttingDown || operation != null) break;
                cts.Token.ThrowIfCancellationRequested();
                try
                {
                    if (await PingAccountAsync(id, cts.Token, false)) ok++;
                    else failed++;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failed++;
                    autoPingRetry[id] = DateTimeOffset.UtcNow.AddMinutes(2);
                    if (ex is ServiceUnavailable) { schedule.Pause(429, DateTimeOffset.UtcNow); break; }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { autoPingRunning = false; }
        if (ok > 0 || failed == 0) Journal.Write(ok > 0 ? EventKind.Ping : EventKind.PingFailed);
        else Journal.Write(EventKind.PingFailed);
        Say($"Пинг по расписанию {time}: отправлено {ok}" + (failed > 0 ? $", ошибок {failed}" : "") + ".");
        if (!locked && !shuttingDown) Refresh(selectedId ?? activeId);
        if (page == 4) RenderExtra();
    }

    private async Task AutoPingOneAsync(string id, string label)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            bool ok = await PingAccountAsync(id, cts.Token, false);
            if (ok)
            {
                Journal.Write(EventKind.Ping);
                Say("Авто-пинг отправлен · " + (options.Private ? "аккаунт" : label));
                Refresh(selectedId ?? activeId);
                if (page == 4) RenderExtra();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            autoPingRetry[id] = DateTimeOffset.UtcNow.AddMinutes(2);
            Journal.Write(EventKind.PingFailed);
            if (ex is ServiceUnavailable) schedule.Pause(429, DateTimeOffset.UtcNow);
        }
        finally { autoPingRunning = false; }
    }
}
