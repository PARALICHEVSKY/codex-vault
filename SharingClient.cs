using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexAccounts;

internal sealed class SharingException : InvalidOperationException
{
    internal int Status { get; }
    internal string Code { get; }
    internal string? HolderName { get; }
    internal bool HolderIsOwner { get; }
    internal long? ExpiresAt { get; }
    internal int? CurrentVersion { get; }
    internal SharingException(int status, string code, string message, ServerErrorDto? error = null) : base(message)
    {
        Status = status; Code = code;
        HolderName = error?.HolderName; HolderIsOwner = error?.HolderIsOwner == true;
        ExpiresAt = error?.ExpiresAt; CurrentVersion = error?.CurrentVersion;
    }
}

internal sealed class SharingIdentity
{
    public string Server { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceToken { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

internal sealed class ShareLeaseDto
{
    public string? LeaseId { get; set; }
    public string HolderDeviceId { get; set; } = "";
    public string HolderName { get; set; } = "";
    public bool IsOwner { get; set; }
    public bool Mine { get; set; }
    public long ExpiresAt { get; set; }
}

internal sealed class ShareMemberDto
{
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public string State { get; set; } = "";
    public long JoinedAt { get; set; }
    public long? RevokedAt { get; set; }
}

internal sealed class ShareInviteDto
{
    public string Id { get; set; } = "";
    public string? Code { get; set; }
    public long CreatedAt { get; set; }
    public long ExpiresAt { get; set; }
    public int MaxUses { get; set; }
    public int Uses { get; set; }
    public string State { get; set; } = "";
}

internal sealed class OwnedShareDto
{
    public string Id { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Plan { get; set; } = "";
    public string Email { get; set; } = "";
    public string State { get; set; } = "";
    public int AuthVersion { get; set; }
    public long CreatedAt { get; set; }
    public long? ClosedAt { get; set; }
    public List<ShareMemberDto> Members { get; set; } = [];
    public List<ShareInviteDto> Invites { get; set; } = [];
    public ShareLeaseDto? Lease { get; set; }
}

internal sealed class SharedAccessDto
{
    public string ShareId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Plan { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string OwnerDeviceId { get; set; } = "";
    public string State { get; set; } = "";
    public long JoinedAt { get; set; }
    public long? RevokedAt { get; set; }
    public int AuthVersion { get; set; }
    public ShareLeaseDto? Lease { get; set; }
}

internal sealed class SharesDto
{
    public long ServerTime { get; set; }
    public List<OwnedShareDto> Owned { get; set; } = [];
    public List<SharedAccessDto> Shared { get; set; } = [];
}

internal sealed class CreateShareResultDto
{
    public string ShareId { get; set; } = "";
    public bool Created { get; set; }
    public ShareInviteDto Invite { get; set; } = new();
    public OwnedShareDto? Share { get; set; }
}

internal sealed class InviteResultDto
{
    public ShareInviteDto Invite { get; set; } = new();
    public OwnedShareDto? Share { get; set; }
}

internal sealed class AcceptInviteResultDto
{
    public string ShareId { get; set; } = "";
    public bool Owned { get; set; }
    public bool AlreadyOwner { get; set; }
    public string Label { get; set; } = "";
    public string Plan { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string State { get; set; } = "";
}

internal sealed class LeaseResultDto
{
    public string ShareId { get; set; } = "";
    public string LeaseId { get; set; } = "";
    public long ExpiresAt { get; set; }
    public int AuthVersion { get; set; }
    public string AuthBlob { get; set; } = "";
    public string Label { get; set; } = "";
    public string Plan { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public bool IsOwner { get; set; }
}

internal sealed class LeaseRenewDto
{
    public string LeaseId { get; set; } = "";
    public long ExpiresAt { get; set; }
}

internal sealed class AuthVersionDto
{
    public int Version { get; set; }
}

internal sealed class ServerErrorDto
{
    public string? Error { get; set; }
    public string? Message { get; set; }
    public int? CurrentVersion { get; set; }
    public string? HolderName { get; set; }
    public bool? HolderIsOwner { get; set; }
    public long? ExpiresAt { get; set; }
}

internal sealed class SharingClient(HttpClient? transport = null, string? identityFile = null)
{
    internal const string DefaultServer = "https://vault.oreoai.online";
    private const string LegacyDefault = "https://48-102-142-158.sslip.io";
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("CodexAccounts/share/v1");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private SharingIdentity? identity;
    private string? identityPath;

    internal SharingIdentity? Identity => identity;

    private string IdentityFile =>
        (identityFile ?? Environment.GetEnvironmentVariable("CODEX_VAULT_SHARE_IDENTITY")) is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexAccounts", "sharing.bin");

    private void LoadIdentity()
    {
        if (identity != null && identityPath == IdentityFile) return;
        identityPath = IdentityFile;
        identity = null;
        try
        {
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(IdentityFile), Purpose, DataProtectionScope.CurrentUser);
            try
            {
                var saved = JsonSerializer.Deserialize<SharingIdentity>(raw, Json);
                if (saved == null || string.IsNullOrWhiteSpace(saved.Server) ||
                    string.IsNullOrWhiteSpace(saved.DeviceId) || string.IsNullOrWhiteSpace(saved.DeviceToken))
                    throw new JsonException();
                identity = saved;
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            // An unreadable binding is not a new device. Never overwrite it via registration.
            throw new SharingException(0, "identity_read", "Не удалось прочитать привязку устройства. Проверь доступ к sharing.bin и учётную запись Windows.");
        }
    }

    private void SaveIdentity(SharingIdentity next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IdentityFile)!);
        var raw = JsonSerializer.SerializeToUtf8Bytes(next, Json);
        try { AtomicFile.Write(IdentityFile, ProtectedData.Protect(raw, Purpose, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(raw); }
        identityPath = IdentityFile;
        identity = next;
    }

    internal static bool IsLegacyDefault(string? value)
    {
        var url = value?.Trim().TrimEnd('/');
        return string.Equals(url, LegacyDefault, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(url, LegacyDefault + ":443", StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizeServer(string? value)
    {
        var url = (value ?? "").Trim().TrimEnd('/');
        if (url.Length == 0 || IsLegacyDefault(url)) return DefaultServer;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Адрес сервера должен начинаться с https://");
        return url;
    }

    private async Task<SharingIdentity> EnsureAsync(string server, string deviceName, CancellationToken token)
    {
        server = NormalizeServer(server);
        deviceName = (deviceName ?? "").Trim();
        if (deviceName.Length == 0) deviceName = Environment.MachineName;
        await Gate.WaitAsync(token);
        try
        {
            LoadIdentity();
            if (identity != null)
            {
                if (string.Equals(identity.Server, server, StringComparison.OrdinalIgnoreCase)) return identity;
                if (string.Equals(server, DefaultServer, StringComparison.OrdinalIgnoreCase) && IsLegacyDefault(identity.Server))
                {
                    // Keep the cached binding unchanged until the atomic DPAPI write succeeds.
                    var migrated = new SharingIdentity
                    {
                        Server = DefaultServer, DeviceId = identity.DeviceId,
                        DeviceToken = identity.DeviceToken, DeviceName = identity.DeviceName
                    };
                    try { SaveIdentity(migrated); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
                    {
                        throw new SharingException(0, "identity_write", "Не удалось сохранить привязку устройства. Проверь доступ к sharing.bin.");
                    }
                    return migrated;
                }
            }
            var result = await SendAsync<SharingIdentity>(HttpMethod.Post, server + "/v1/register", null, new { name = deviceName }, token);
            if (result == null || string.IsNullOrWhiteSpace(result.DeviceId) || string.IsNullOrWhiteSpace(result.DeviceToken))
                throw new SharingException(0, "bad_server", "Сервер не выдал ключ устройства.");
            result.Server = server;
            result.DeviceName = deviceName;
            SaveIdentity(result);
            return result;
        }
        finally { Gate.Release(); }
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string url, SharingIdentity? auth, object? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, url);
        if (auth != null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + auth.DeviceToken);
        if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try { response = await (transport ?? Http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new SharingException(0, "network", "Сервер общих доступов не ответил вовремя."); }
        catch (HttpRequestException)
        { throw new SharingException(0, "network", "Не удалось связаться с сервером общих доступов. Проверь интернет и адрес сервера."); }
        using (response)
        {
            string text;
            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                using var memory = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = await stream.ReadAsync(buffer, token)) > 0)
                {
                    if (memory.Length + read > 2 * 1024 * 1024) throw new SharingException(0, "bad_server", "Слишком большой ответ сервера.");
                    memory.Write(buffer, 0, read);
                }
                text = Encoding.UTF8.GetString(memory.ToArray());
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new SharingException(0, "network", "Сервер общих доступов не ответил вовремя."); }
            catch (HttpRequestException)
            { throw new SharingException(0, "network", "Соединение с сервером общих доступов прервано."); }
            if (!response.IsSuccessStatusCode)
            {
                ServerErrorDto? error = null;
                try { error = JsonSerializer.Deserialize<ServerErrorDto>(text, Json); } catch (JsonException) { }
                string message = error?.Message is { Length: > 0 } m ? m : $"Сервер вернул ошибку {(int)response.StatusCode}.";
                throw new SharingException((int)response.StatusCode, error?.Error ?? "error", message, error);
            }
            try { return JsonSerializer.Deserialize<T>(text, Json); }
            catch (JsonException) { throw new SharingException(0, "bad_server", "Сервер вернул неожиданный ответ."); }
        }
    }

    private async Task<T?> AuthedAsync<T>(HttpMethod method, string server, string deviceName, string path, object? body, CancellationToken token)
    {
        var id = await EnsureAsync(server, deviceName, token);
        return await SendAsync<T>(method, id.Server + path, id, body, token);
    }

    internal static string EncodeAuth(byte[] auth) => Convert.ToBase64String(auth);
    internal static byte[] DecodeAuth(string blob) => Convert.FromBase64String(blob);

    internal async Task<SharesDto> GetSharesAsync(string server, string deviceName, CancellationToken token) =>
        await AuthedAsync<SharesDto>(HttpMethod.Get, server, deviceName, "/v1/shares", null, token)
        ?? throw new SharingException(0, "bad_server", "Пустой список доступов.");

    internal async Task<CreateShareResultDto> CreateShareAsync(string server, string deviceName, string label, string plan,
        byte[] auth, int ttlHours, int maxUses, CancellationToken token) =>
        await AuthedAsync<CreateShareResultDto>(HttpMethod.Post, server, deviceName, "/v1/shares",
            new { label, plan, authBlob = EncodeAuth(auth), inviteTtlHours = ttlHours, maxUses }, token)
        ?? throw new SharingException(0, "bad_server", "Сервер не вернул приглашение.");

    internal async Task<InviteResultDto> CreateInviteAsync(string server, string deviceName, string shareId, int ttlHours, int maxUses, CancellationToken token) =>
        await AuthedAsync<InviteResultDto>(HttpMethod.Post, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}/invites",
            new { ttlHours, maxUses }, token)
        ?? throw new SharingException(0, "bad_server", "Сервер не вернул приглашение.");

    internal async Task<AcceptInviteResultDto> AcceptInviteAsync(string server, string deviceName, string code, CancellationToken token) =>
        await AuthedAsync<AcceptInviteResultDto>(HttpMethod.Post, server, deviceName, "/v1/invites/accept", new { code }, token)
        ?? throw new SharingException(0, "bad_server", "Сервер не подтвердил приглашение.");

    internal async Task RenameMemberAsync(string server, string deviceName, string shareId, string deviceId, string label, CancellationToken token) =>
        await AuthedAsync<JsonElement>(HttpMethod.Put, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}/members/{Uri.EscapeDataString(deviceId)}", new { label }, token);

    internal async Task RevokeMemberAsync(string server, string deviceName, string shareId, string deviceId, CancellationToken token) =>
        await AuthedAsync<JsonElement>(HttpMethod.Delete, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}/members/{Uri.EscapeDataString(deviceId)}", null, token);

    internal async Task RevokeInviteAsync(string server, string deviceName, string inviteId, CancellationToken token) =>
        await AuthedAsync<JsonElement>(HttpMethod.Delete, server, deviceName, $"/v1/invites/{Uri.EscapeDataString(inviteId)}", null, token);

    internal async Task CloseShareAsync(string server, string deviceName, string shareId, CancellationToken token) =>
        await AuthedAsync<JsonElement>(HttpMethod.Delete, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}", null, token);

    internal async Task<LeaseResultDto> AcquireLeaseAsync(string server, string deviceName, string shareId, CancellationToken token) =>
        await AuthedAsync<LeaseResultDto>(HttpMethod.Post, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}/lease", new { }, token)
        ?? throw new SharingException(0, "bad_server", "Сервер не выдал вход.");

    internal async Task<LeaseRenewDto> RenewLeaseAsync(string server, string deviceName, string shareId, string leaseId, CancellationToken token) =>
        await AuthedAsync<LeaseRenewDto>(HttpMethod.Post, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}/lease/renew", new { leaseId }, token)
        ?? throw new SharingException(0, "bad_server", "Сервер не продлил аренду.");

    internal async Task ReleaseLeaseAsync(string server, string deviceName, string shareId, string leaseId, CancellationToken token) =>
        await AuthedAsync<JsonElement>(HttpMethod.Post, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}/lease/release", new { leaseId }, token);

    internal async Task<int> PushAuthAsync(string server, string deviceName, string shareId, byte[] auth, int baseVersion, string? leaseId, CancellationToken token)
    {
        var result = await AuthedAsync<AuthVersionDto>(HttpMethod.Put, server, deviceName, $"/v1/shares/{Uri.EscapeDataString(shareId)}/auth",
            new { authBlob = EncodeAuth(auth), baseVersion, leaseId }, token);
        return result?.Version ?? baseVersion + 1;
    }
}
