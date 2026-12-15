using System.IO;
using System.Text.Json;

namespace CodexAccounts;

// Codex owns the browser callback. Only expose the initial URL from this request.
internal static class BrowserSignIn
{
    internal const string Start = """{"id":4,"method":"account/login/start","params":{"type":"chatgpt"}}""";

    private static string? Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var item) &&
        item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    private static Uri CheckLink(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
            url.Host is not ("auth.openai.com" or "chatgpt.com") ||
            url.Query.Length < 2 || url.Fragment.Length != 0 ||
            (url.Host == "auth.openai.com" && url.AbsolutePath != "/oauth/authorize") ||
            url.AbsolutePath.Contains("callback", StringComparison.OrdinalIgnoreCase) ||
            url.Query[1..].Split('&').Any(pair => pair.StartsWith("code=", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Codex вернул неожиданную ссылку. Обнови Codex и повтори вход.");
        return url;
    }

    internal static async Task WaitAsync(TextReader output, Action<Uri> ready, CancellationToken token)
    {
        string? loginId = null;
        while (await output.ReadLineAsync(token) is { } line)
        {
            token.ThrowIfCancellationRequested();
            using var json = JsonDocument.Parse(line);
            var msg = json.RootElement;
            if (msg.ValueKind != JsonValueKind.Object) continue;
            if (loginId == null)
            {
                if (!msg.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
                    !id.TryGetInt32(out int request) || request != 4) continue;
                if (msg.TryGetProperty("error", out var error))
                    throw Failure(Field(error, "message"));
                if (!msg.TryGetProperty("result", out var result) || Field(result, "type") != "chatgpt" ||
                    string.IsNullOrWhiteSpace(loginId = Field(result, "loginId")))
                    throw new InvalidOperationException("Codex не создал ссылку. Проверь версию Codex CLI.");
                ready(CheckLink(Field(result, "authUrl")));
                continue;
            }
            if (Field(msg, "method") != "account/login/completed" ||
                !msg.TryGetProperty("params", out var data) || Field(data, "loginId") != loginId) continue;
            if (data.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True) return;
            throw Failure(Field(data, "error"));
        }
        throw new InvalidOperationException("Codex завершил работу до окончания входа. Создай новую ссылку.");
    }

    // Server errors may include private URLs. Never echo the original message.
    internal static InvalidOperationException Failure(string? detail)
    {
        bool Has(string term) => detail?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
        if (Has("unsupported_country") || Has("country, region, or territory not supported") ||
            Has("unsupported region") || Has("region is not supported"))
            return new("OpenAI не поддерживает вход из этого региона (403). Если регион определён неверно, обратись в поддержку OpenAI.");
        if (Has("403") || Has("forbidden"))
            return new("OpenAI отклонил вход (403). Проверь причину на странице входа в браузере.");
        if (Has("address already in use") || Has("port 1455") || Has("10048"))
            return new("Порт входа занят. Заверши другую попытку входа в Codex и создай новую ссылку.");
        if (Has("expired") || Has("timed out") || Has("timeout"))
            return new("Время ожидания истекло. Создай новую ссылку.");
        if (Has("token exchange") || Has("token_exchange_failed"))
            return new("OpenAI не завершил обмен кода. Проверь сообщение в браузере и создай новую ссылку.");
        return new("Не удалось завершить вход. Проверь сообщение в браузере и версию Codex CLI.");
    }
}
