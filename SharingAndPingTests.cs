using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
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
        VerifyServerMove(folder);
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
        try { SharingClient.NormalizeServer("http://insecure.example"); throw new Exception("http accepted"); }
        catch (InvalidOperationException) { }
    }

    private sealed class ShareStub(string expectedServer) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Need(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == expectedServer + "/v1/shares",
                "expected shares only, no registration or other host");
            Need(request.Headers.Authorization?.ToString() == "Bearer synthetic-token", "existing device token reused");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    private static void VerifyServerMove(string folder)
    {
        const string old = "https://48-102-142-158.sslip.io";
        const string current = "https://vault.oreoai.online";
        const string custom = old + ":8443/team";
        Need(new Options().SharingServer == current && SharingClient.NormalizeServer(null) == current, "new default");
        foreach (var legacy in new[] { old, " " + old.ToUpperInvariant() + "/ ", old + ":443/" })
        {
            var settings = JsonSerializer.Deserialize<Options>(JsonSerializer.Serialize(new { SharingServer = legacy, Island = false }))!;
            var saved = JsonSerializer.Deserialize<Options>(JsonSerializer.Serialize(settings))!;
            Need(settings.SharingServer == current && saved.SharingServer == current && !saved.Island, "saved default migrated");
            Need(UpdateClient.ManifestUrl(legacy) == current + "/updates/win-x64.json", "legacy update URL migrated");
        }
        foreach (var other in new[] { custom, old + ":8443", old + "/team", old + ".example.test", old + "@example.test",
                                      old + "?q=1", old + "#fragment", "https://private.example.test" })
        {
            Need(new Options { SharingServer = other }.SharingServer == other &&
                 SharingClient.NormalizeServer(other + "/") == other, "custom endpoint not migrated");
        }

        var vaultPath = Path.Combine(folder, "accounts.vault");
        var accounts = File.ReadAllBytes(vaultPath);
        var path = Path.Combine(folder, "sharing.bin");
        var purpose = Encoding.UTF8.GetBytes("CodexAccounts/share/v1");
        byte[] Binding(string server, string id = "dev_test")
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(new { Server = server, DeviceId = id, DeviceToken = "synthetic-token", DeviceName = "TestPC" });
            return ProtectedData.Protect(data, purpose, DataProtectionScope.CurrentUser);
        }
        void Sync(HttpClient http, string server) =>
            new SharingClient(http, path).GetSharesAsync(server, "OtherPC", CancellationToken.None).GetAwaiter().GetResult();

        var stub = new ShareStub(current);
        using var http = new HttpClient(stub);
        File.WriteAllBytes(path, Binding(old + "/"));
        Sync(http, current);
        var migrated = File.ReadAllBytes(path);
        var raw = ProtectedData.Unprotect(migrated, purpose, DataProtectionScope.CurrentUser);
        try
        {
            Need(JsonSerializer.Deserialize<SharingIdentity>(raw) is
                { Server: current, DeviceId: "dev_test", DeviceToken: "synthetic-token", DeviceName: "TestPC" }, "DPAPI binding migrated");
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
        Sync(http, old);
        Need(stub.Calls == 2 && migrated.SequenceEqual(File.ReadAllBytes(path)), "restart without rewriting or registration");
        using var customHttp = new HttpClient(new ShareStub(custom));
        var original = Binding(custom);
        File.WriteAllBytes(path, original);
        Sync(customHttp, custom);
        Need(original.SequenceEqual(File.ReadAllBytes(path)), "custom binding unchanged");
        foreach (var invalid in new[] { new byte[] { 1, 2, 3 }, Binding(old, ""), Binding("") })
        {
            File.WriteAllBytes(path, invalid);
            try { Sync(http, current); throw new Exception("invalid binding accepted"); }
            catch (SharingException ex) when (ex.Code == "identity_read") { }
            Need(stub.Calls == 2 && invalid.SequenceEqual(File.ReadAllBytes(path)), "invalid binding preserved without requests");
        }
        Need(accounts.SequenceEqual(File.ReadAllBytes(vaultPath)), "account vault byte-for-byte unchanged");
        File.WriteAllText(Path.Combine(folder, "migration.txt"), "PASS: settings, manifest, DPAPI, no registration, restart, custom server, invalid binding, accounts");
    }
}
