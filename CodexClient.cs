using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace CodexAccounts;

internal sealed class CodexClient(string scratch)
{
    // Optional proxy for OpenAI requests made by Codex CLI (browser login/token exchange).
    internal static string Proxy { get; set; } = "";

    internal static string Home => Path.GetFullPath(
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } custom
            ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"));

    internal static bool IsRunning() => WindowsDesktop.Read().Busy;

    private static string CliPath()
    {
        // Prefer the same Codex distribution as the desktop app when it is running.
        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is not string executable ||
                        !executable.Contains("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)) continue;
                    var cli = Path.Combine(Path.GetDirectoryName(executable)!, "resources", "codex.exe");
                    if (File.Exists(cli)) return cli;
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        if (File.Exists(installed)) return installed;
        throw new InvalidOperationException("Не найден установленный Codex CLI. Открой официальный Codex Desktop или установи Codex CLI и повтори.");
    }

    private static Process Start(string home, string command, bool stdin = false)
    {
        var info = new ProcessStartInfo(CliPath())
        {
            WorkingDirectory = home,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = stdin,
            CreateNoWindow = true
        };
        info.ArgumentList.Add(command);
        info.Environment["CODEX_HOME"] = home;
        foreach (var name in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN",
                     "OPENAI_ACCESS_TOKEN", "OPENAI_IDENTITY_TOKEN_FILE", "OPENAI_BASE_URL",
                     "CODEX_CI", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE" })
            info.Environment.Remove(name);
        var childProxy = OpenAiProxy.ChildValue(Proxy);
        if (childProxy.Length > 0)
        {
            foreach (var name in new[] { "HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY", "https_proxy", "http_proxy", "all_proxy" })
                info.Environment[name] = childProxy;
            info.Environment["NO_PROXY"] = "127.0.0.1,localhost,::1";
            info.Environment["no_proxy"] = "127.0.0.1,localhost,::1";
        }
        return Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить Codex CLI.");
    }

    internal async Task<byte[]> Login(Action<Uri> ready, CancellationToken token)
    {
        using var sandbox = new Sandbox(scratch);
        using var process = Start(sandbox.Path, "app-server", stdin: true);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await Initialize(process, token);
            await Send(process, BrowserSignIn.Start);
            await BrowserSignIn.WaitAsync(process.StandardOutput, ready, token);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(sandbox.AuthPath))
                throw new InvalidOperationException("Codex не сохранил результат входа. Создай новую ссылку.");
            var auth = await File.ReadAllBytesAsync(sandbox.AuthPath, token);
            _ = Identity.Read(auth);
            return auth;
        }
        finally { Stop(process); await errors; }
    }

    // The active account is already signed in to the local Codex installation.
    internal static async Task<QuotaSnapshot> ReadCurrentLimits(CancellationToken token)
    {
        using var process=Start(Home,"app-server",stdin:true);
        var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await Initialize(process,token);
            return await RequestLimits(process,token);
        }
        finally { Stop(process);await errors; }
    }

    private static async Task Initialize(Process process,CancellationToken token)
    {
        await Send(process, """{"id":1,"method":"initialize","params":{"clientInfo":{"name":"codex_accounts","title":"Codex Vault","version":"2.10.6"},"capabilities":{"experimentalApi":true}}}""");
        await Receive(process,1,token);
        await Send(process, """{"method":"initialized"}""");
    }

    private static async Task<QuotaSnapshot> RequestLimits(Process process,CancellationToken token)
    {
        await Send(process, """{"id":2,"method":"account/rateLimits/read"}""");
        return ParseLimits(await Receive(process,2,token));
    }

    internal async Task<QuotaSnapshot> ReadQuotas(byte[] auth, Func<byte[], Task>? saveUpdatedAuth, CancellationToken token)
    {
        using var sandbox = new Sandbox(scratch);
        // An open Desktop owns its own session. Never copy a renewable login to a parallel CLI for it.
        bool readOnly = saveUpdatedAuth == null;
        if (!readOnly) File.WriteAllBytes(sandbox.AuthPath, auth);
        using var process = Start(sandbox.Path, "app-server", stdin: true);
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await Initialize(process,token);
            if (readOnly)
            {
                var identity = Identity.Read(auth);
                using var session = JsonDocument.Parse(auth);
                var request = new {
                    id = 3, method = "account/login/start",
                    @params = new {
                        type = "chatgptAuthTokens",
                        accessToken = session.RootElement.GetProperty("tokens").GetProperty("access_token").GetString(),
                        chatgptAccountId = identity.AccountId,
                        chatgptPlanType = identity.Plan
                    }
                };
                await Send(process, JsonSerializer.Serialize(request));
                await Receive(process, 3, token);
            }
            return await RequestLimits(process,token);
        }
        finally
        {
            Stop(process);
            await errors;
            if (saveUpdatedAuth != null && File.Exists(sandbox.AuthPath))
            {
                var latest = File.ReadAllBytes(sandbox.AuthPath);
                if (!latest.AsSpan().SequenceEqual(auth) && Identity.Read(latest).Id == Identity.Read(auth).Id)
                    await saveUpdatedAuth(latest);
            }
        }
    }

    internal static QuotaSnapshot ParseLimits(JsonElement result)
    {
        JsonElement limits;
        if (!(result.TryGetProperty("rateLimitsByLimitId", out var all) && all.ValueKind == JsonValueKind.Object &&
            (all.TryGetProperty("codex", out limits) || all.TryGetProperty("work", out limits))) &&
            !result.TryGetProperty("rateLimits", out limits))
            throw new InvalidDataException("OpenAI не вернул данные о квотах.");

        QuotaWindow? ReadWindow(string name)
        {
            if (limits.ValueKind != JsonValueKind.Object || !limits.TryGetProperty(name, out var item) ||
                item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("usedPercent", out var percentage) ||
                percentage.ValueKind != JsonValueKind.Number) return null;
            var duration = item.TryGetProperty("windowDurationMins", out var raw) && raw.ValueKind == JsonValueKind.Number && raw.TryGetInt32(out int parsed) ? parsed : 0;
            DateTimeOffset? reset = item.TryGetProperty("resetsAt", out var ts) && ts.ValueKind == JsonValueKind.Number &&
                ts.TryGetInt64(out long stamp) && stamp is > 0 and < 253402300800 ? DateTimeOffset.FromUnixTimeSeconds(stamp) : null;
            return new(Math.Clamp(100 - percentage.GetDouble(), 0, 100), duration, reset);
        }

        var snapshot=new QuotaSnapshot(ReadWindow("primary"),ReadWindow("secondary"),DateTimeOffset.Now);
        if(snapshot.First==null && snapshot.Second==null)
            throw new InvalidDataException("Сервис не вернул окна лимитов.");
        return snapshot;
    }

    private static async Task Send(Process process, string line)
    {
        await process.StandardInput.WriteLineAsync(line);
        await process.StandardInput.FlushAsync();
    }

    private static async Task<JsonElement> Receive(Process process, int id, CancellationToken token)
    {
        // This subprocess is dedicated to a single profile. Only trust Codex
        // notifications sent after initialization and completed sign-in.
        JsonElement? update=null;
        while (await process.StandardOutput.ReadLineAsync(token) is { } line)
        {
            using var json = JsonDocument.Parse(line);
            var obj = json.RootElement;
            if (obj.TryGetProperty("method", out var method) && method.GetString() == "account/chatgptAuthTokens/refresh")
                throw new InvalidOperationException("Обнови вход через Codex, затем проверь лимиты ещё раз.");
            if(id==2 && TryLimitEvent(obj,out var payload)) {update=payload;continue;}
            if (!obj.TryGetProperty("id", out var found) || found.ValueKind != JsonValueKind.Number || found.GetInt32() != id) continue;
            if (obj.TryGetProperty("result", out var result))
            {
                if(update!=null)
                {
                    try {ParseLimits(result);}
                    catch(InvalidDataException){return update.Value;}
                }
                return result.Clone();
            }
            var error = obj.TryGetProperty("error", out var err) ? err : default;
            string detail = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message)
                ? message.GetString() ?? "" : "";
            var failure=QuotaError(detail);
            if(failure.Message.StartsWith("Codex не получил лимиты",StringComparison.Ordinal))
            {
                string stage=id switch {1=>"инициализация",3=>"проверка профиля",_=>"чтение лимитов"};
                string kind=error.ValueKind==JsonValueKind.Object && error.TryGetProperty("code",out var code) &&
                    code.ValueKind==JsonValueKind.Number && code.TryGetInt32(out int n) && n is >=-32768 and <=-32000 ? $" ({n})":"";
                throw new InvalidOperationException($"Ошибка CLI · {stage}{kind}");
            }
            if(update!=null && failure is not ServiceUnavailable && !failure.Message.Contains("вход") &&
                !failure.Message.Contains("403"))return update.Value;
            throw failure;
        }
        throw new IOException("Codex CLI завершился до получения ответа.");
    }

    internal static bool TryLimitEvent(JsonElement obj,out JsonElement payload)
    {
        payload=default;
        if(!obj.TryGetProperty("method",out var method) || method.GetString()!="account/rateLimits/updated" ||
           !obj.TryGetProperty("params",out var body) || body.ValueKind!=JsonValueKind.Object ||
           !body.TryGetProperty("rateLimits",out var rate) || rate.ValueKind!=JsonValueKind.Object ||
           (rate.TryGetProperty("limitId",out var bucket) && bucket.ValueKind==JsonValueKind.String &&
           bucket.GetString() is not ("codex" or "work")))return false;
        try { ParseLimits(body); }
        catch(InvalidDataException) { return false; }
        payload=body.Clone();
        return true;
    }

    internal static InvalidOperationException QuotaError(string detail)
    {
        // Never show raw server error bodies. Their HTML can include unrelated numbers and private details.
        var prefix = detail.Split('<', 2)[0];
        bool Has(string term) => prefix.Contains(term,StringComparison.OrdinalIgnoreCase);
        if (Has("403") || Has("forbidden"))
            return detail.Contains("<html",StringComparison.OrdinalIgnoreCase) || detail.Contains("<!doctype",StringComparison.OrdinalIgnoreCase) ||
                   detail.Contains("Unable to load site",StringComparison.OrdinalIgnoreCase)
                ? new InvalidOperationException("ChatGPT вернул HTML вместо лимитов (403). Проверь доступность ChatGPT в своей сети.") : new InvalidOperationException("ChatGPT отклонил запрос (403). Проверь подключение.");
        if (Has("429") || Has("too many requests")) return new ServiceUnavailable(429);
        if (Has("401") || Has("expired") || Has("unauthorized") || Has("authentication required"))
            return new InvalidOperationException("Проверь вход в этот аккаунт через ChatGPT.");
        if (Has("workspace") && Has("failed"))
            return new InvalidOperationException("Codex не смог проверить рабочее пространство.");
        if (Has("500") || Has("502") || Has("503") || Has("504"))
            return new InvalidOperationException("Сервис временно недоступен (5xx). Повторим автоматически.");
        if(Has("timed out") || Has("timeout"))return new InvalidOperationException("Тайм-аут запроса.");
        if(Has("connection") || Has("network") || Has("dns") || Has("connect error"))
            return new InvalidOperationException("Проверь сеть и доступность ChatGPT.");
        return new InvalidOperationException("Codex не получил лимиты. Повтори проверку позже.");
    }

    private static void Stop(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree: true); process.WaitForExit(); }
        catch (InvalidOperationException) when (process.HasExited) { }
    }

    private sealed class Sandbox : IDisposable
    {
        private readonly string root;
        internal string Path { get; }
        internal string AuthPath => System.IO.Path.Combine(Path, "auth.json");

        internal Sandbox(string folder)
        {
            root = System.IO.Path.GetFullPath(folder);
            Path = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
            File.WriteAllText(System.IO.Path.Combine(Path, "config.toml"),
                """
                cli_auth_credentials_store = "file"
                model_provider = "openai"
                [features]
                apps = false
                """);
        }

        public void Dispose()
        {
            var info = new DirectoryInfo(Path);
            if (!info.Exists || info.Parent?.FullName != root || !Guid.TryParseExact(info.Name, "N", out _) ||
                (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Не удалось безопасно очистить временный вход.");
            try
            {
                DeleteTemporaryTree(Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Codex app-server may leave read-only git pack files under .tmp/plugins.
                // Never let cleanup turn a completed sign-in into an error: erase the
                // credentials/config at least, the leftover plugin cache is harmless.
                foreach (var name in new[] { "auth.json", "config.toml" })
                {
                    try
                    {
                        var file = System.IO.Path.Combine(Path, name);
                        if (!File.Exists(file)) continue;
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                    }
                    catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
                }
            }
        }
    }

    // Windows refuses to delete read-only files (git pack objects under .tmp/plugins),
    // which used to abort Login after the browser had already completed sign-in.
    internal static void DeleteTemporaryTree(string path)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        };
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options).ToArray())
        {
            try
            {
                if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
                    entry.Attributes &= ~FileAttributes.ReadOnly;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Directory.Delete(path, recursive: true);
    }
}

