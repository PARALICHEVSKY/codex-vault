using System.Net;
using System.Net.Http;

namespace CodexAccounts;

// Optional local proxy for OpenAI-bound traffic (quota API, warm-up pings and the
// Codex CLI login subprocess). When empty, direct/system proxy behavior is unchanged.
internal static class OpenAiProxy
{
    internal const string DefaultProxy = "socks5://127.0.0.1:10808";

    internal static string Normalize(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return "";
        if (!text.Contains("://", StringComparison.Ordinal)) text = "socks5://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
            uri.Scheme is not ("socks5" or "socks4" or "socks4a" or "http" or "https"))
            throw new InvalidOperationException("Прокси должен быть в формате socks5://127.0.0.1:10808 или http://127.0.0.1:7890.");
        if (uri.Port is <= 0 or > 65535 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new InvalidOperationException("Укажи только схему, адрес и порт прокси, например socks5://127.0.0.1:10808.");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    // Codex CLI uses reqwest; socks5h:// makes it resolve DNS through the proxy.
    internal static string ChildValue(string? value)
    {
        var normalized = Normalize(value);
        if (normalized.Length == 0) return "";
        return normalized.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase)
            ? "socks5h://" + normalized["socks5://".Length..]
            : normalized;
    }

    internal static HttpClient CreateHttpClient(string? rawProxy)
    {
        var normalized = Normalize(rawProxy);
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        if (normalized.Length > 0)
        {
            handler.Proxy = new WebProxy(normalized);
            handler.UseProxy = true;
        }
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal static async Task<string> ProbeAsync(string? rawProxy, CancellationToken token)
    {
        var normalized = Normalize(rawProxy);
        using var http = CreateHttpClient(normalized);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var response = await http.GetAsync("https://chatgpt.com/cdn-cgi/trace", timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(normalized.Length == 0
                    ? $"ChatGPT вернул ошибку {(int)response.StatusCode} для прямого подключения."
                    : $"ChatGPT вернул ошибку {(int)response.StatusCode} через этот прокси.");
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            string ip = Line(text, "ip="), loc = Line(text, "loc="), colo = Line(text, "colo=");
            if (ip.Length == 0) return "Соединение установлено.";
            return $"IP {ip} · регион {loc} · узел {colo}";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException(normalized.Length == 0 ? "Прямое подключение не ответило вовремя." : "Прокси не ответил вовремя.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException(normalized.Length == 0
                ? "Не удалось подключиться к ChatGPT напрямую."
                : "Не удалось подключиться через прокси. Проверь адрес, порт и что VPN-клиент запущен.");
        }
    }

    private static string Line(string text, string prefix)
    {
        foreach (var line in text.Split('\n'))
            if (line.StartsWith(prefix, StringComparison.Ordinal)) return line[prefix.Length..].Trim();
        return "";
    }
}
