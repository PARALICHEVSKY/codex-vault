using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexAccounts;

// Direct ChatGPT quota reader. The endpoint, headers, OAuth refresh flow and response
// mapping follow Lampese/codex-switcher v0.2.25 (MIT), src/api/usage.rs and
// src/auth/token_refresh.rs. Tokens and response bodies are never written to logs.
internal sealed class ChatGptUsageClient
{
    internal const string Source = "ChatGPT API";
    internal const string UsageUrl = "https://chatgpt.com/backend-api/wham/usage";
    internal const string ResponsesUrl = "https://chatgpt.com/backend-api/codex/responses";
    internal const string TokenUrl = "https://auth.openai.com/oauth/token";
    internal const string ClientId = "app_EMoamEEZ73f0CkXaXp7hrann";
    internal const string BrowserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36";
    private const int MaxResponseBytes = 1024 * 1024;
    private const int ExpirySkewSeconds = 60;

    private static readonly HttpClient SharedHttp = OpenAiProxy.CreateHttpClient("");
    private readonly HttpClient http;
    private readonly Func<DateTimeOffset> now;

    internal ChatGptUsageClient(HttpMessageHandler? handler = null, Func<DateTimeOffset>? clock = null, string? proxy = null)
    {
        http = handler != null
            ? new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan }
            : string.IsNullOrWhiteSpace(proxy)
                ? SharedHttp
                : OpenAiProxy.CreateHttpClient(proxy);
        now = clock ?? (() => DateTimeOffset.UtcNow);
    }

    // Same contract as CodexClient.ReadQuotas: saveUpdatedAuth is the permission to renew
    // an expiring session. It must persist the rotated refresh token before the next call.
    internal async Task<QuotaSnapshot> ReadQuotas(byte[] auth, Func<byte[], Task>? saveUpdatedAuth, CancellationToken token)
    {
        var identity = Identity.Read(auth);
        var current = auth;
        var access = TokenValue(current, "access_token");
        if (access.Length == 0) throw new InvalidDataException("Файл входа неполный.");
        bool canRefresh = saveUpdatedAuth != null;
        var stamp = now();

        if (NeedsRefresh(access, stamp) && canRefresh)
        {
            current = await Refresh(current, identity.Id, saveUpdatedAuth!, stamp, token);
            access = TokenValue(current, "access_token");
        }

        var (status, body, html) = await RequestUsage(current, identity, token);
        if (status == HttpStatusCode.Unauthorized)
        {
            // Refresh only on 401. A 403 is a Cloudflare/network refusal; rotating a
            // single-use refresh token there would break the stored login.
            if (!canRefresh) throw new InvalidOperationException("Проверь вход в этот аккаунт через ChatGPT.");
            current = await Refresh(current, identity.Id, saveUpdatedAuth!, now(), token);
            identity = Identity.Read(current);
            (status, body, html) = await RequestUsage(current, identity, token);
        }

        return Interpret(status, body, html);
    }

    // Codex Desktop expects a fresh login when its ID token has expired. Refresh the
    // session before switching accounts so an account whose refresh token was revoked
    // is detected in advance instead of opening Codex on a sign-in screen.
    internal async Task<byte[]> EnsureFreshLogin(byte[] auth, Func<byte[], Task> saveUpdatedAuth, CancellationToken token)
    {
        var identity = Identity.Read(auth);
        var access = TokenValue(auth, "access_token");
        var idToken = TokenValue(auth, "id_token");
        if (access.Length == 0) throw new InvalidDataException("Файл входа неполный.");
        var stamp = now();
        if (!NeedsRefresh(access, stamp) && IdTokenUsable(idToken, stamp)) return auth;
        return await Refresh(auth, identity.Id, saveUpdatedAuth, stamp, token);
    }

    internal static string WarmupPayload => """
        {"model":"gpt-6-luna","instructions":"You are Codex.","input":[{"type":"message","role":"user","content":[{"type":"input_text","text":"Thanks"}]}],"tools":[],"tool_choice":"auto","parallel_tool_calls":false,"reasoning":{"effort":"low"},"store":false,"stream":true}
        """;

    // Quota ping ("warm-up"): sends the minimal Codex request used by Codex Switcher
    // so a freshly reset 5-hour window starts counting from now.
    internal async Task Warmup(byte[] auth, Func<byte[], Task>? saveUpdatedAuth, CancellationToken token)
    {
        var identity = Identity.Read(auth);
        var current = auth;
        var access = TokenValue(current, "access_token");
        if (access.Length == 0) throw new InvalidDataException("Файл входа неполный.");
        bool canRefresh = saveUpdatedAuth != null;
        var stamp = now();
        if (NeedsRefresh(access, stamp) && canRefresh)
        {
            current = await Refresh(current, identity.Id, saveUpdatedAuth!, stamp, token);
            access = TokenValue(current, "access_token");
        }
        var (status, html) = await RequestWarmup(current, identity, token);
        if (status == HttpStatusCode.Unauthorized)
        {
            if (!canRefresh) throw new InvalidOperationException("Проверь вход в этот аккаунт через ChatGPT.");
            current = await Refresh(current, identity.Id, saveUpdatedAuth!, now(), token);
            identity = Identity.Read(current);
            (status, html) = await RequestWarmup(current, identity, token);
        }
        InterpretWarmup(status, html);
    }

    private static HttpRequestMessage BrowserRequest(HttpMethod method, string url, string access, Identity identity)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserAgent);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + access);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        request.Headers.TryAddWithoutValidation("Origin", "https://chatgpt.com");
        request.Headers.TryAddWithoutValidation("Referer", "https://chatgpt.com/");
        request.Headers.TryAddWithoutValidation("sec-fetch-dest", "empty");
        request.Headers.TryAddWithoutValidation("sec-fetch-mode", "cors");
        request.Headers.TryAddWithoutValidation("sec-fetch-site", "same-origin");
        if (identity.AccountId.Length > 0)
            request.Headers.TryAddWithoutValidation("chatgpt-account-id", identity.AccountId);
        return request;
    }

    private async Task<(HttpStatusCode Status, bool Html)> RequestWarmup(byte[] auth, Identity identity, CancellationToken token)
    {
        var access = TokenValue(auth, "access_token");
        if (access.Length == 0) throw new InvalidDataException("Файл входа неполный.");
        using var request = BrowserRequest(HttpMethod.Post, ResponsesUrl, access, identity);
        request.Content = new StringContent(WarmupPayload, Encoding.UTF8, "application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return (response.StatusCode, false);
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                string sample = "";
                try { sample = await ReadLimited(response.Content, 16384, timeout.Token); }
                catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException) { }
                string media = response.Content.Headers.ContentType?.MediaType ?? "";
                bool html = media.Contains("html", StringComparison.OrdinalIgnoreCase) || sample.TrimStart().StartsWith('<');
                return (response.StatusCode, html);
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new ServiceUnavailable(429);
            int code = (int)response.StatusCode;
            if (code >= 500) throw new InvalidOperationException("Сервис временно недоступен (5xx). Повторим автоматически.");
            if (code is < 200 or >= 300) throw new InvalidOperationException($"ChatGPT API вернул ошибку {code}.");
            try { await ReadLimited(response.Content, 512 * 1024, timeout.Token); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException) { }
            return (response.StatusCode, false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Тайм-аут запроса.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Проверь сеть и доступность ChatGPT.");
        }
    }

    private void InterpretWarmup(HttpStatusCode status, bool html)
    {
        int code = (int)status;
        if (status == HttpStatusCode.Unauthorized) throw new InvalidOperationException("Проверь вход в этот аккаунт через ChatGPT.");
        if (status == HttpStatusCode.Forbidden)
            throw new InvalidOperationException(html
                ? "ChatGPT вернул HTML вместо ответа на пинг (403). Проверь доступность ChatGPT в своей сети."
                : "ChatGPT отклонил пинг (403). Проверь подключение.");
        if (status == HttpStatusCode.TooManyRequests) throw new ServiceUnavailable(429);
        if (code >= 500) throw new InvalidOperationException("Сервис временно недоступен (5xx). Повторим автоматически.");
        if (code is < 200 or >= 300) throw new InvalidOperationException($"ChatGPT API вернул ошибку {code}.");
    }

    private async Task<(HttpStatusCode Status, string Body, bool Html)> RequestUsage(byte[] auth, Identity identity, CancellationToken token)
    {
        var access = TokenValue(auth, "access_token");
        if (access.Length == 0) throw new InvalidDataException("Файл входа неполный.");
        using var request = BrowserRequest(HttpMethod.Get, UsageUrl, access, identity);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return (response.StatusCode, "", false);
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                string sample = "";
                try { sample = await ReadLimited(response.Content, 16384, timeout.Token); }
                catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException) { }
                string media = response.Content.Headers.ContentType?.MediaType ?? "";
                bool html = media.Contains("html", StringComparison.OrdinalIgnoreCase) ||
                    sample.TrimStart().StartsWith('<');
                return (response.StatusCode, "", html);
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new ServiceUnavailable(429);
            int code = (int)response.StatusCode;
            if (code >= 500) throw new InvalidOperationException("Сервис временно недоступен (5xx). Повторим автоматически.");
            if (code is < 200 or >= 300) throw new InvalidOperationException($"ChatGPT API вернул ошибку {code}.");
            return (response.StatusCode, await ReadLimited(response.Content, MaxResponseBytes, timeout.Token), false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Тайм-аут запроса.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Проверь сеть и доступность ChatGPT.");
        }
    }

    private async Task<byte[]> Refresh(byte[] auth, string expectedId, Func<byte[], Task> saveUpdatedAuth, DateTimeOffset stamp, CancellationToken token)
    {
        var refreshToken = TokenValue(auth, "refresh_token");
        if (refreshToken.Length == 0) throw new InvalidOperationException("Проверь вход в этот аккаунт через ChatGPT.");
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new StringContent(
                "grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(refreshToken) +
                "&client_id=" + Uri.EscapeDataString(ClientId),
                Encoding.UTF8, "application/x-www-form-urlencoded")
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded");
        request.Headers.TryAddWithoutValidation("Accept", "application/json");

        string body;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new ServiceUnavailable(429);
                if (code >= 500) throw new InvalidOperationException("Сервис временно недоступен (5xx). Повторим автоматически.");
                if (code is 400 or 401 or 403)
                    throw new InvalidOperationException("Вход в этот аккаунт истёк или отозван. Войди через ChatGPT заново.");
                throw new InvalidOperationException($"Сервис входа вернул ошибку {code}.");
            }
            body = await ReadLimited(response.Content, MaxResponseBytes, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Тайм-аут запроса.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Проверь сеть и доступность ChatGPT.");
        }

        string accessToken;
        string? idToken = null;
        string? newRefresh = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Сервис входа вернул неожиданный ответ.");
            accessToken = StringProperty(root, "access_token");
            if (accessToken.Length == 0) throw new InvalidDataException("Сервис входа не вернул новый токен.");
            idToken = StringProperty(root, "id_token");
            if (idToken.Length == 0) idToken = null;
            newRefresh = StringProperty(root, "refresh_token");
            if (newRefresh.Length == 0) newRefresh = null;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Сервис входа вернул неожиданный ответ.");
        }

        // A single-use refresh token may already be rotated even when the returned ID token
        // is unusable. Persist the rotated credentials first and keep the old ID token.
        string? idTokenError = null;
        if (idToken != null && !IdTokenUsable(idToken, stamp))
        {
            idToken = null;
            idTokenError = "Сервис входа вернул некорректный id_token. Если проверка не пройдёт, войди через ChatGPT заново.";
        }
        var updated = MergeAuth(auth, accessToken, idToken, newRefresh, stamp);
        if (Identity.Read(updated).Id != expectedId)
            throw new InvalidDataException("Сервис входа вернул данные другого аккаунта.");
        await saveUpdatedAuth(updated);
        if (idTokenError != null) throw new InvalidOperationException(idTokenError);
        return updated;
    }

    private QuotaSnapshot Interpret(HttpStatusCode status, string body, bool html)
    {
        int code = (int)status;
        if (status == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Проверь вход в этот аккаунт через ChatGPT.");
        if (status == HttpStatusCode.Forbidden)
            throw html
                ? new InvalidOperationException("ChatGPT вернул HTML вместо лимитов (403). Проверь доступность ChatGPT в своей сети.")
                : new InvalidOperationException("ChatGPT отклонил запрос (403). Проверь подключение.");
        if (status == HttpStatusCode.TooManyRequests) throw new ServiceUnavailable(429);
        if (code >= 500) throw new InvalidOperationException("Сервис временно недоступен (5xx). Повторим автоматически.");
        if (code is < 200 or >= 300) throw new InvalidOperationException($"ChatGPT API вернул ошибку {code}.");
        try
        {
            using var doc = JsonDocument.Parse(body);
            return ParseUsage(doc.RootElement, now());
        }
        catch (JsonException)
        {
            throw new InvalidDataException("ChatGPT API вернул неожиданный ответ.");
        }
    }

    internal static QuotaSnapshot ParseUsage(JsonElement root, DateTimeOffset checkedAt)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ChatGPT API вернул неожиданный ответ.");
        if (!root.TryGetProperty("rate_limit", out var limits) || limits.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Сервис не вернул окна лимитов.");

        QuotaWindow? ReadWindow(string name)
        {
            if (!limits.TryGetProperty(name, out var window) || window.ValueKind == JsonValueKind.Null) return null;
            if (window.ValueKind != JsonValueKind.Object) throw new InvalidDataException("ChatGPT API вернул неожиданный ответ.");
            if (!window.TryGetProperty("used_percent", out var usedElement) || usedElement.ValueKind != JsonValueKind.Number ||
                !usedElement.TryGetDouble(out double used) || !double.IsFinite(used) || used is < 0 or > 100)
                throw new InvalidDataException("ChatGPT API вернул некорректный процент лимита.");
            int minutes = 0;
            if (window.TryGetProperty("limit_window_seconds", out var secondsElement) && secondsElement.ValueKind != JsonValueKind.Null)
            {
                if (secondsElement.ValueKind != JsonValueKind.Number || !secondsElement.TryGetDouble(out double seconds) ||
                    !double.IsFinite(seconds) || seconds < 0 || seconds > 10_000_000_000d)
                    throw new InvalidDataException("ChatGPT API вернул некорректную длительность окна.");
                if (seconds > 0) minutes = (int)Math.Min(int.MaxValue, Math.Ceiling(seconds / 60d));
            }
            DateTimeOffset? reset = null;
            if (window.TryGetProperty("reset_at", out var resetElement) && resetElement.ValueKind != JsonValueKind.Null)
            {
                if (resetElement.ValueKind != JsonValueKind.Number || !resetElement.TryGetInt64(out long stamp) ||
                    stamp is <= 0 or >= 253402300800)
                    throw new InvalidDataException("ChatGPT API вернул некорректное время сброса.");
                reset = DateTimeOffset.FromUnixTimeSeconds(stamp);
            }
            return new QuotaWindow(Math.Clamp(100 - used, 0, 100), minutes, reset);
        }

        var primary = ReadWindow("primary_window");
        var secondary = ReadWindow("secondary_window");
        if (primary == null && secondary == null) throw new InvalidDataException("Сервис не вернул окна лимитов.");
        return new QuotaSnapshot(primary, secondary, checkedAt, Source);
    }

    internal static bool NeedsRefresh(string accessToken, DateTimeOffset now)
    {
        var expiry = JwtExpiry(accessToken);
        return expiry.HasValue && expiry.Value <= now.ToUnixTimeSeconds() + ExpirySkewSeconds;
    }

    internal static bool IdTokenUsable(string idToken, DateTimeOffset now)
    {
        var expiry = JwtExpiry(idToken);
        return expiry.HasValue && expiry.Value > now.ToUnixTimeSeconds() + ExpirySkewSeconds;
    }

    private static long? JwtExpiry(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) return null;
        try
        {
            string body = parts[1].Replace('-', '+').Replace('_', '/');
            body = body.PadRight((body.Length + 3) / 4 * 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(body));
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("exp", out var expiry) || expiry.ValueKind != JsonValueKind.Number ||
                !expiry.TryGetInt64(out long seconds)) return null;
            return seconds;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or OverflowException)
        {
            return null;
        }
    }

    internal static byte[] MergeAuth(byte[] auth, string accessToken, string? idToken, string? refreshToken, DateTimeOffset now)
    {
        var root = JsonNode.Parse(Encoding.UTF8.GetString(auth)) as JsonObject
            ?? throw new InvalidDataException("Файл входа неполный.");
        if (root["tokens"] is not JsonObject tokens) throw new InvalidDataException("Файл входа неполный.");
        tokens["access_token"] = accessToken;
        if (!string.IsNullOrEmpty(idToken)) tokens["id_token"] = idToken;
        if (!string.IsNullOrEmpty(refreshToken)) tokens["refresh_token"] = refreshToken;
        root["last_refresh"] = now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture);
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    private static string TokenValue(byte[] auth, string name)
    {
        using var doc = JsonDocument.Parse(auth);
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object
            ? StringProperty(tokens, name) : "";
    }

    private static string StringProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";

    private static async Task<string> ReadLimited(HttpContent content, int limit, CancellationToken token)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > limit)
            throw new InvalidDataException("Слишком большой ответ сервиса.");
        await using var stream = await content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + read > limit) throw new InvalidDataException("Слишком большой ответ сервиса.");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
