using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace CodexAccounts;

internal static class ChatGptUsageClientTests
{
    internal sealed record RequestRecord(string Method, string Url, Dictionary<string, string> Headers, string Body);

    internal sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> replies = new();
        internal readonly List<RequestRecord> Requests = [];
        internal void Add(Func<HttpResponseMessage> reply) => replies.Enqueue(_ => reply());
        internal void Add(HttpStatusCode status, string body, string media = "application/json") =>
            replies.Enqueue(_ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, media) });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var headers = request.Headers.ToDictionary(x => x.Key,
                x => string.Join(x.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ? " " : ",", x.Value),
                StringComparer.OrdinalIgnoreCase);
            if (request.Content != null)
                foreach (var header in request.Content.Headers)
                    headers[header.Key] = string.Join(",", header.Value);
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new(request.Method.Method, request.RequestUri!.ToString(), headers, body));
            if (replies.Count == 0) throw new InvalidOperationException("Unexpected HTTP request in test.");
            return replies.Dequeue()(request);
        }
    }

    private static string B64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Jwt(object payload) => "e30." + B64(JsonSerializer.SerializeToUtf8Bytes(payload)) + ".signature";

    private static string IdToken(string accountId, long exp) => Jwt(new Dictionary<string, object>
    {
        ["sub"] = "subject-1",
        ["exp"] = exp,
        ["email"] = "demo@example.test",
        ["https://api.openai.com/auth"] = new { chatgpt_plan_type = "plus", chatgpt_account_id = accountId }
    });

    private static byte[] Auth(string accessToken, string refreshToken = "refresh-old", string? idToken = null)
    {
        var token = idToken ?? Jwt(new Dictionary<string, object>
        {
            ["sub"] = "subject-1",
            ["email"] = "demo@example.test",
            ["https://api.openai.com/auth"] = new { chatgpt_plan_type = "plus", chatgpt_account_id = "acct-1" }
        });
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            auth_mode = "chatgpt",
            OPENAI_API_KEY = (string?)null,
            tokens = new { id_token = token, access_token = accessToken, refresh_token = refreshToken, account_id = "acct-1" },
            last_refresh = "2026-01-01T00:00:00Z",
            custom_field = "keep-me"
        });
    }

    private const string UsageJson = """
        {"plan_type":"plus","rate_limit":{"primary_window":{"used_percent":27,"limit_window_seconds":18000,"reset_at":1800003600},"secondary_window":{"used_percent":82,"limit_window_seconds":604800,"reset_at":1800604800}}}
        """;

    private static void Need(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Direct API: " + name);
    }

    private static async Task<Exception?> Failure(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return ex; }
    }

    internal static void Verify()
    {
        var fixedNow = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        long exp = fixedNow.ToUnixTimeSeconds() + 3600;

        // Parsing follows the Switcher response shape.
        using (var doc = JsonDocument.Parse(UsageJson))
        {
            var snapshot = ChatGptUsageClient.ParseUsage(doc.RootElement, fixedNow);
            Need(snapshot.Source == "ChatGPT API" && snapshot.Checked == fixedNow, "source and timestamp");
            Need(snapshot.First?.Remaining == 73 && snapshot.First.Minutes == 300 &&
                 snapshot.Second?.Remaining == 18 && snapshot.Second.Minutes == 10080, "primary and secondary windows");
            Need(snapshot.Windows.Short?.Remaining == 73 && snapshot.Windows.Long?.Remaining == 18, "semantic windows");
        }
        using (var doc = JsonDocument.Parse("""{"rate_limit":{"primary_window":{"used_percent":35,"limit_window_seconds":604800,"reset_at":1800604800}}}"""))
        {
            var snapshot = ChatGptUsageClient.ParseUsage(doc.RootElement, fixedNow);
            Need(snapshot.Windows.Short == null && snapshot.Windows.Long?.Remaining == 65, "weekly-only primary");
        }
        using (var doc = JsonDocument.Parse("""{"rate_limit":{"primary_window":{"used_percent":82,"limit_window_seconds":604800,"reset_at":1800604800},"secondary_window":{"used_percent":27,"limit_window_seconds":18000,"reset_at":1800003600}}}"""))
        {
            var snapshot = ChatGptUsageClient.ParseUsage(doc.RootElement, fixedNow);
            Need(snapshot.Windows.Short?.Remaining == 73 && snapshot.Windows.Long?.Remaining == 18, "reversed windows");
        }
        foreach (var bad in new[]
        {
            """{"rate_limit":null}""",
            """{"rate_limit":{"primary_window":null,"secondary_window":null}}""",
            """{"rate_limit":{"primary_window":{"used_percent":101,"limit_window_seconds":18000}}}""",
            """{"rate_limit":{"primary_window":{"limit_window_seconds":18000}}}""",
            """{"rate_limit":{"primary_window":{"used_percent":10,"reset_at":-5}}}""",
            """[]"""
        })
        {
            using var doc = JsonDocument.Parse(bad);
            Need(Failure(() => { ChatGptUsageClient.ParseUsage(doc.RootElement, fixedNow); return Task.CompletedTask; }).GetAwaiter().GetResult() is InvalidDataException, "reject " + bad);
        }

        // A valid token calls wham/usage with the browser-like headers from Switcher.
        var handler = new StubHandler();
        handler.Add(HttpStatusCode.OK, UsageJson);
        var client = new ChatGptUsageClient(handler, () => fixedNow);
        byte[] auth = Auth(Jwt(new { exp }));
        int saved = 0;
        var snap = client.ReadQuotas(auth, _ => { saved++; return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
        Need(snap.First?.Remaining == 73 && snap.Second?.Remaining == 18 && saved == 0, "direct request result");
        var call = handler.Requests.Single();
        Need(call.Method == "GET" && call.Url == ChatGptUsageClient.UsageUrl, "usage method and URL");
        Need(call.Headers["Authorization"] == "Bearer " + JsonDocument.Parse(auth).RootElement.GetProperty("tokens").GetProperty("access_token").GetString(), "bearer header");
        Need(call.Headers["User-Agent"] == ChatGptUsageClient.BrowserAgent, "browser user agent");
        Need(call.Headers["chatgpt-account-id"] == "acct-1" && call.Headers["Origin"] == "https://chatgpt.com" &&
             call.Headers["Referer"] == "https://chatgpt.com/" && call.Headers["Accept-Language"].Replace(" ", "") == "en-US,en;q=0.9" &&
             call.Headers["sec-fetch-dest"] == "empty" && call.Headers["sec-fetch-mode"] == "cors" &&
             call.Headers["sec-fetch-site"] == "same-origin", "browser headers");

        // Near-expiry access token refreshes first, persists rotated credentials and uses the new access token.
        handler = new StubHandler();
        long oldAccessExp = fixedNow.ToUnixTimeSeconds() + 20;
        byte[] expiring = Auth(Jwt(new { exp = oldAccessExp }));
        string newId = IdToken("acct-1", exp + 7200);
        handler.Add(HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = "access-new", refresh_token = "refresh-rotated", id_token = newId }));
        handler.Add(HttpStatusCode.OK, UsageJson);
        client = new ChatGptUsageClient(handler, () => fixedNow);
        byte[]? persisted = null;
        snap = client.ReadQuotas(expiring, bytes => { persisted = bytes; return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
        Need(snap.First?.Remaining == 73 && handler.Requests.Count == 2, "refresh before usage");
        Need(handler.Requests[0].Method == "POST" && handler.Requests[0].Url == ChatGptUsageClient.TokenUrl &&
             handler.Requests[0].Body.Contains("grant_type=refresh_token") && handler.Requests[0].Body.Contains("refresh_token=refresh-old") &&
             handler.Requests[0].Body.Contains("client_id=" + ChatGptUsageClient.ClientId), "refresh form");
        Need(persisted != null, "rotated credentials saved");
        using (var doc = JsonDocument.Parse(persisted!))
        {
            var tokens = doc.RootElement.GetProperty("tokens");
            Need(tokens.GetProperty("access_token").GetString() == "access-new" &&
                 tokens.GetProperty("refresh_token").GetString() == "refresh-rotated" &&
                 tokens.GetProperty("id_token").GetString() == newId &&
                 doc.RootElement.GetProperty("custom_field").GetString() == "keep-me" &&
                 doc.RootElement.GetProperty("last_refresh").GetString() != "2026-01-01T00:00:00Z", "merged auth preserves unrelated fields");
        }
        Need(Identity.Read(persisted!).Email == "demo@example.test" && Identity.Read(persisted!).AccountId == "acct-1", "merged identity");
        Need(handler.Requests[1].Headers["Authorization"] == "Bearer access-new", "retry uses fresh token");
        Need(handler.Requests[1].Headers["chatgpt-account-id"] == "acct-1", "fresh account header");

        // A 401 on a still-valid access token refreshes once and retries once.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Unauthorized, "");
        handler.Add(HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = "access-after-401", refresh_token = "refresh-after-401" }));
        handler.Add(HttpStatusCode.OK, UsageJson);
        client = new ChatGptUsageClient(handler, () => fixedNow);
        int saves = 0;
        snap = client.ReadQuotas(Auth(Jwt(new { exp })), _ => { saves++; return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
        Need(snap.First?.Remaining == 73 && saves == 1 && handler.Requests.Count == 3, "401 refresh and single retry");
        Need(handler.Requests[2].Headers["Authorization"] == "Bearer access-after-401", "retry after 401 token");

        // A 401 without renewal permission reports a sign-in problem and does not call OAuth.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Unauthorized, "");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        var error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp })), null, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && error.Message.Contains("вход") && handler.Requests.Count == 1, "no refresh without permission");
        Need(MainWindow.FailureLabel(error!) == "Проверь вход", "sign-in failure label");

        // A persistent 401 after refresh fails with a sign-in problem and saves the rotated token once.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Unauthorized, "");
        handler.Add(HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = "access-x", refresh_token = "refresh-x" }));
        handler.Add(HttpStatusCode.Unauthorized, "");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        saves = 0;
        error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp })), _ => { saves++; return Task.CompletedTask; }, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && error.Message.Contains("вход") && saves == 1 && handler.Requests.Count == 3, "persistent 401");

        // 403 is never refreshed (avoids burning a single-use refresh token) and HTML is recognised.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Forbidden, "<!doctype html><html><body>Just a moment...</body></html>", "text/html");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp })), _ => Task.CompletedTask, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && error.Message.Contains("403") && error.Message.Contains("HTML") &&
             handler.Requests.Count == 1 && handler.Requests[0].Method == "GET", "403 HTML without refresh");
        Need(MainWindow.FailureLabel(error!) == "ChatGPT API · 403 HTML", "403 HTML label");
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Forbidden, """{"detail":"forbidden"}""");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp })), _ => Task.CompletedTask, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && MainWindow.FailureLabel(error!) == "ChatGPT API · 403", "403 JSON label");

        // 429 pauses the schedule; 5xx and malformed responses keep their categories.
        foreach (var (status, body, label) in new[]
        {
            (HttpStatusCode.TooManyRequests, "{}", "ChatGPT API · 429"),
            (HttpStatusCode.ServiceUnavailable, "<html>busy</html>", "ChatGPT API · 5xx"),
            (HttpStatusCode.OK, "<html>not json</html>", "Нет показаний")
        })
        {
            handler = new StubHandler();
            handler.Add(status, body, status == HttpStatusCode.OK ? "text/html" : "text/plain");
            client = new ChatGptUsageClient(handler, () => fixedNow);
            error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp })), _ => Task.CompletedTask, CancellationToken.None)).GetAwaiter().GetResult();
            Need(error != null && MainWindow.FailureLabel(error) == label, "status label " + (int)status);
            if (status == HttpStatusCode.TooManyRequests) Need(error is ServiceUnavailable { Code: 429 }, "service pause type");
        }

        // A rejected refresh token maps to sign-in without retrying usage.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.BadRequest, """{"error":"refresh_token_reused"}""");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp = oldAccessExp })), _ => Task.CompletedTask, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && error.Message.Contains("истёк или отозван") && handler.Requests.Count == 1, "refresh rejection");

        // A rotated refresh token is persisted even if the returned ID token is expired; old ID token is kept.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            access_token = "access-y", refresh_token = "refresh-y", id_token = IdToken("acct-1", fixedNow.ToUnixTimeSeconds() - 10)
        }));
        client = new ChatGptUsageClient(handler, () => fixedNow);
        persisted = null;
        error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp = oldAccessExp })), bytes => { persisted = bytes; return Task.CompletedTask; }, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && persisted != null && handler.Requests.Count == 1, "invalid id_token after rotation");
        using (var doc = JsonDocument.Parse(persisted!))
        {
            var tokens = doc.RootElement.GetProperty("tokens");
            Need(tokens.GetProperty("refresh_token").GetString() == "refresh-y" &&
                 tokens.GetProperty("access_token").GetString() == "access-y" &&
                 tokens.GetProperty("id_token").GetString() != IdToken("acct-1", fixedNow.ToUnixTimeSeconds() - 10), "old id_token retained for rotated credentials");
        }

        // Autopilot login validation: refresh when the ID token has expired, skip when it is fresh.
        var expiredId = IdToken("acct-1", fixedNow.ToUnixTimeSeconds() - 10);
        var freshId = IdToken("acct-1", fixedNow.ToUnixTimeSeconds() + 3600);
        handler = new StubHandler();
        handler.Add(HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = "access-new", refresh_token = "refresh-new", id_token = freshId }));
        client = new ChatGptUsageClient(handler, () => fixedNow);
        persisted = null;
        var refreshedLogin = client.EnsureFreshLogin(Auth("access-old", "refresh-old", expiredId), bytes => { persisted = bytes; return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
        Need(persisted != null && handler.Requests.Count == 1 && handler.Requests[0].Url == ChatGptUsageClient.TokenUrl &&
             handler.Requests[0].Body.Contains("grant_type=refresh_token") &&
             Encoding.UTF8.GetString(refreshedLogin).Contains("refresh-new"), "autopilot login refresh");
        handler = new StubHandler();
        client = new ChatGptUsageClient(handler, () => fixedNow);
        saves = 0;
        var unchanged = Auth("access-old", "refresh-old", freshId);
        var same = client.EnsureFreshLogin(unchanged, _ => { saves++; return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
        Need(saves == 0 && handler.Requests.Count == 0 && same.AsSpan().SequenceEqual(unchanged), "fresh login kept without refresh");
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Unauthorized, "{}");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        error = Failure(() => client.EnsureFreshLogin(Auth("access-old", "refresh-old", expiredId), _ => Task.CompletedTask, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && error.Message.Contains("истёк или отозван"), "revoked login detected before switching");

        // Quota ping (warm-up) sends the same minimal Codex request as Switcher.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.OK, "data: [DONE]\n\n", "text/event-stream");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        client.Warmup(Auth(Jwt(new { exp })), null, CancellationToken.None).GetAwaiter().GetResult();
        call = handler.Requests.Single();
        Need(call.Method == "POST" && call.Url == ChatGptUsageClient.ResponsesUrl, "warmup method and URL");
        Need(call.Headers["Authorization"] == "Bearer " + JsonDocument.Parse(auth).RootElement.GetProperty("tokens").GetProperty("access_token").GetString(), "warmup bearer");
        Need(call.Headers["User-Agent"] == ChatGptUsageClient.BrowserAgent && call.Headers["chatgpt-account-id"] == "acct-1" &&
             call.Headers["Origin"] == "https://chatgpt.com", "warmup browser headers");
        Need(call.Headers["Content-Type"].StartsWith("application/json", StringComparison.OrdinalIgnoreCase), "warmup content type");
        using (var doc = JsonDocument.Parse(call.Body))
        {
            var root = doc.RootElement;
            Need(root.GetProperty("model").GetString() == "gpt-6-luna" && root.GetProperty("stream").GetBoolean() &&
                 root.GetProperty("instructions").GetString() == "You are Codex." &&
                 root.GetProperty("input")[0].GetProperty("content")[0].GetProperty("text").GetString() == "Thanks",
                 "warmup payload");
        }

        // Warm-up refreshes on 401 and retries once.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Unauthorized, "");
        handler.Add(HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = "access-warm", refresh_token = "refresh-warm" }));
        handler.Add(HttpStatusCode.OK, "data: [DONE]\n\n", "text/event-stream");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        saves = 0;
        client.Warmup(Auth(Jwt(new { exp })), _ => { saves++; return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
        Need(handler.Requests.Count == 3 && saves == 1 && handler.Requests[2].Headers["Authorization"] == "Bearer access-warm", "warmup 401 refresh and retry");

        // Warm-up 403 never refreshes and 429 pauses the schedule.
        handler = new StubHandler();
        handler.Add(HttpStatusCode.Forbidden, """{"detail":"forbidden"}""");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        error = Failure(() => client.Warmup(Auth(Jwt(new { exp })), _ => Task.CompletedTask, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is InvalidOperationException && error.Message.Contains("403") && handler.Requests.Count == 1 &&
             MainWindow.FailureLabel(error) == "ChatGPT API · 403", "warmup 403 without refresh");
        handler = new StubHandler();
        handler.Add(HttpStatusCode.TooManyRequests, "{}");
        client = new ChatGptUsageClient(handler, () => fixedNow);
        error = Failure(() => client.Warmup(Auth(Jwt(new { exp })), _ => Task.CompletedTask, CancellationToken.None)).GetAwaiter().GetResult();
        Need(error is ServiceUnavailable { Code: 429 }, "warmup 429");

        // Timeouts are reported without exposing raw transport errors.
        handler = new StubHandler();
        client = new ChatGptUsageClient(handler, () => fixedNow);
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            error = Failure(() => client.ReadQuotas(Auth(Jwt(new { exp })), _ => Task.CompletedTask, cts.Token)).GetAwaiter().GetResult();
            Need(error is OperationCanceledException, "caller cancellation propagates");
        }
    }
}
