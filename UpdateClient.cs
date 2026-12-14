using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexAccounts;

internal sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string Notes { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    [JsonIgnore] internal Version? ParsedVersion { get; set; }
    [JsonIgnore] internal string NormalizedVersion => ParsedVersion?.ToString(3) ?? Version;
    internal bool IsNewerThan(Version current)
    {
        if (ParsedVersion == null) return false;
        var normalized = new Version(Math.Max(current.Major, 0), Math.Max(current.Minor, 0), Math.Max(current.Build, 0));
        return ParsedVersion > normalized;
    }
}

internal sealed class UpdateClient
{
    private const int MaxManifestBytes = 128 * 1024;
    private const long MaxUpdateBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static readonly HttpClient Shared = CreateClient();
    private readonly HttpClient http;

    internal UpdateClient(HttpMessageHandler? handler = null)
    {
        http = handler == null
            ? Shared
            : new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static string ManifestUrl(string server) => SharingClient.NormalizeServer(server) + "/updates/win-x64.json";

    internal static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        var value = (text ?? "").Trim().TrimStart('v', 'V');
        if (!Version.TryParse(value, out var parsed) || parsed.Major < 0 || parsed.Minor < 0 || parsed.Build < 0) return false;
        version = new Version(parsed.Major, parsed.Minor, parsed.Build);
        return true;
    }

    internal async Task<UpdateManifest> CheckAsync(string server, Version current, CancellationToken token)
    {
        string baseServer = SharingClient.NormalizeServer(server);
        string url = ManifestUrl(baseServer) + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        string text;
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Сервер обновлений вернул ошибку {(int)response.StatusCode}.");
            text = await ReadTextLimited(response.Content, MaxManifestBytes, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Сервер обновлений не ответил вовремя.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Не удалось связаться с сервером обновлений.");
        }
        UpdateManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(text, Json) ?? throw new InvalidDataException("Сервер обновлений вернул пустой манифест.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Сервер обновлений вернул некорректный ответ.");
        }
        Validate(manifest, baseServer);
        return manifest;
    }

    internal static void Validate(UpdateManifest manifest, string baseServer)
    {
        if (!TryParseVersion(manifest.Version, out var version))
            throw new InvalidDataException("Сервер обновлений указал некорректную версию.");
        manifest.ParsedVersion = version;
        manifest.Sha256 = (manifest.Sha256 ?? "").Trim().ToLowerInvariant();
        if (manifest.Sha256.Length != 64 || !manifest.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Сервер обновлений указал некорректную SHA-256.");
        if (manifest.Size < 0 || manifest.Size > MaxUpdateBytes)
            throw new InvalidDataException("Сервер обновлений указал некорректный размер файла.");
        string url = (manifest.Url ?? "").Trim();
        if (url.StartsWith('/'))
            url = new Uri(new Uri(SharingClient.NormalizeServer(baseServer) + "/"), url).ToString();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0)
            throw new InvalidDataException("Сервер обновлений указал некорректную ссылку.");
        manifest.Url = uri.ToString();
        manifest.Notes = (manifest.Notes ?? "").Trim();
        if (manifest.Notes.Length > 4000) manifest.Notes = manifest.Notes[..4000];
    }

    internal async Task DownloadAsync(UpdateManifest manifest, string destination, Action<long, long>? progress, CancellationToken token)
    {
        if (manifest.ParsedVersion == null || manifest.Sha256.Length != 64 || !Uri.TryCreate(manifest.Url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Некорректные данные обновления.");
        string directory = Path.GetDirectoryName(destination) ?? throw new InvalidOperationException("Некорректная папка обновления.");
        Directory.CreateDirectory(directory);
        string temp = destination + ".part-" + Guid.NewGuid().ToString("N");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(8));
            try
            {
                using var response = await http.GetAsync(manifest.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"Сервер обновлений вернул ошибку {(int)response.StatusCode} при скачивании.");
                long? declared = response.Content.Headers.ContentLength;
                if (declared.HasValue && manifest.Size > 0 && declared.Value != manifest.Size)
                    throw new InvalidDataException("Размер обновления на сервере не совпадает с манифестом.");
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                await using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    total += read;
                    if (total > MaxUpdateBytes || (manifest.Size > 0 && total > manifest.Size))
                        throw new InvalidDataException("Обновление оказалось больше, чем указано в манифесте.");
                    file.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                    progress?.Invoke(total, manifest.Size);
                }
                file.Flush(flushToDisk: true);
                if (manifest.Size > 0 && total != manifest.Size)
                    throw new InvalidDataException("Размер скачанного обновления не совпадает с манифестом.");
                string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actual, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма обновления не совпала. Скачанный файл удалён.");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new InvalidOperationException("Скачивание обновления заняло слишком много времени.");
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("Не удалось скачать обновление с сервера.");
            }
            if (File.Exists(destination)) File.Delete(destination);
            File.Move(temp, destination);
            progress?.Invoke(manifest.Size, manifest.Size);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> ReadTextLimited(HttpContent content, int limit, CancellationToken token)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > limit)
            throw new InvalidDataException("Слишком большой манифест обновления.");
        await using var stream = await content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + read > limit) throw new InvalidDataException("Слишком большой манифест обновления.");
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }
}
