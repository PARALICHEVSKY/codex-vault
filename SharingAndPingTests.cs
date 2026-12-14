using System.IO;
using System.Text.Json;

namespace CodexAccounts;

internal static class SharingAndPingTests
{
    private static void Need(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Sharing/ping: " + name);
    }

    private static byte[] ExampleAuth(string id, string email, string refreshToken = "synthetic")
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["sub"] = id, ["email"] = email,
            ["https://api.openai.com/auth"] = new { chatgpt_plan_type = "plus", chatgpt_account_id = id }
        });
        var idToken = "e30." + Convert.ToBase64String(body).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".signature";
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            auth_mode = "chatgpt",
            tokens = new { account_id = id, access_token = "synthetic", refresh_token = refreshToken, id_token = idToken }
        });
    }

    internal static void Verify(string output)
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var fresh = MainWindow.AutoPingWindow(new QuotaSnapshot(new(100, 300, now.AddMinutes(300)), new(80, 10080, now.AddDays(3)), now), now);
        Need(fresh is { Fresh: true, Kind: "session" } && fresh.Value.Key.StartsWith("session:300:"), "fresh 5h window is due");
        var running = MainWindow.AutoPingWindow(new QuotaSnapshot(new(100, 300, now.AddMinutes(294)), new(80, 10080, now.AddDays(3)), now), now);
        Need(running is { Fresh: false }, "window older than 5 minutes is not due");
        var exhausted = MainWindow.AutoPingWindow(new QuotaSnapshot(new(100, 300, now.AddMinutes(300)), new(0, 10080, now.AddDays(3)), now), now);
        Need(exhausted == null, "weekly exhausted suppresses auto ping");
        var weekly = MainWindow.AutoPingWindow(new QuotaSnapshot(new(55, 10080, now.AddDays(7).AddMinutes(-2)), null, now), now);
        Need(weekly is { Fresh: true, Kind: "weekly" } && weekly.Value.Key.StartsWith("weekly:10080:"), "weekly-only auto ping");
        var weeklyLater = MainWindow.AutoPingWindow(new QuotaSnapshot(new(55, 10080, now.AddDays(6)), null, now), now);
        Need(weeklyLater is { Fresh: false }, "old weekly window is not due");
        Need(MainWindow.TryNormalizePingTimes("8:00, 13:00; 8:00 18:30", out var normalizedTimes, out _) && normalizedTimes == "08:00, 13:00, 18:30", "timed ping normalization");
        Need(MainWindow.TryNormalizePingTimes("", out var emptyTimes, out _) && emptyTimes == "", "empty timed ping schedule");
        Need(!MainWindow.TryNormalizePingTimes("25:00", out _, out var timeError) && timeError.Contains("ЧЧ:ММ"), "invalid timed ping rejected");

        var folder = Path.Combine(output, "sharing-test");
        var vault = new Vault(folder);
        var store = new AccountStore(Path.Combine(output, "sharing-home"), vault, () => false);
        byte[] local = ExampleAuth("sub-local", "local@example.test");
        byte[] guest = ExampleAuth("sub-guest", "guest@example.test");
        store.Save(local, "Локальный");
        store.SetPing(store.Data.Profiles[0], new PingInfo(Auto: true, WindowKey: "session:300:1", LastKind: "session", LastSuccess: now));
        store.Save(local);
        Need(store.Data.Profiles[0].Ping?.Auto == true && store.Data.Profiles[0].Ping?.WindowKey == "session:300:1", "ping settings survive token save");
        var share = new ShareInfo("shr_test", true, "dev_owner", "OwnerPC", "lease_1", 4, now.AddMinutes(15), "hash");
        store.SaveShared(guest, "Общий", share);
        Need(store.Data.Profiles.Count == 2 && store.Data.Profiles[1].Share == share, "incoming shared profile saved");
        byte[] guestRotated = ExampleAuth("sub-guest", "guest@example.test", "synthetic-2");
        store.Save(guestRotated);
        Need(store.Data.Profiles[1].Share == share && store.Data.Profiles[1].Ping == null, "share fields survive token rotation");
        var backup = Path.Combine(output, "sharing-backup.cabak");
        store.ExportLocal(backup);
        var exported = Vault.Decode(File.ReadAllBytes(backup));
        Need(exported.Profiles.Count == 1 && exported.Profiles[0].Label == "Локальный" &&
             exported.Profiles.All(p => p.Share?.Incoming != true), "backup excludes incoming shared profiles");
        Need(store.Data.Profiles.Count == 2, "live vault keeps incoming shared profile");
        var reloadVault = new Vault(folder); reloadVault.Load();
        Need(reloadVault.Data.Profiles.Count == 2 && reloadVault.Data.Profiles[1].Share?.ShareId == "shr_test" &&
             reloadVault.Data.Profiles[1].Share?.Incoming == true, "reload incoming shared profile");
        // Regression: a fresh Vault with only a borrowed account crashed on restart
        // because startup auto-backup called ExportLocal and got "Сначала добавь аккаунт".
        var sharedOnlyVault = new Vault(Path.Combine(output, "shared-only"));
        var sharedOnly = new AccountStore(Path.Combine(output, "shared-only-home"), sharedOnlyVault, () => false);
        sharedOnly.SaveShared(guest, "Общий", share);
        var sharedOnlyBackup = Path.Combine(output, "shared-only-backup.cabak");
        Need(!sharedOnly.ExportLocal(sharedOnlyBackup) && !File.Exists(sharedOnlyBackup), "shared-only vault has nothing to back up");
        var dailyDir = Path.Combine(output, "shared-only-daily");
        MainWindow.DailyCopy(sharedOnly, dailyDir, DateOnly.FromDateTime(DateTime.Today));
        Need(!Directory.Exists(dailyDir) || Directory.GetFiles(dailyDir, "*.cabak").Length == 0, "startup backup is skipped for shared-only vault");
        var copyVault = new Vault(Path.Combine(output, "sharing-copy"));
        var copyStore = new AccountStore(Path.Combine(output, "sharing-copy-home"), copyVault, () => false);
        copyStore.Save(local, "Локальный");
        Need(copyStore.ReadBackup(backup).Count == 0, "restore does not resurrect shared or duplicate local");
        var emptyVault = new Vault(Path.Combine(output, "sharing-empty"));
        var emptyStore = new AccountStore(Path.Combine(output, "sharing-empty-home"), emptyVault, () => false);
        var restored = emptyStore.ReadBackup(backup);
        Need(restored.Count == 1 && restored[0].Share == null && restored[0].Label == "Локальный", "restore only local profile");
        Need(SharingClient.NormalizeServer("https://48-102-142-158.sslip.io/") == "https://48-102-142-158.sslip.io", "server URL normalization");
        try { SharingClient.NormalizeServer("http://insecure.example"); throw new Exception("http accepted"); }
        catch (InvalidOperationException) { }
    }
}
