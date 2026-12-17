using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexAccounts;

internal static class UpdateTests
{
    private sealed class Stub : HttpMessageHandler
    {
        internal readonly List<string> Requests = [];
        internal Func<HttpRequestMessage, HttpResponseMessage>? Reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!.ToString());
            if (Reply == null) throw new InvalidOperationException("unexpected request");
            return Task.FromResult(Reply(request));
        }
    }

    private static void Need(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Update: " + name);
    }

    private static async Task<Exception?> Failure(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return ex; }
    }

    internal static void Verify(string output)
    {
        var payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Codex Vault update payload 2.11.0\n", 4000)));
        var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string json = JsonSerializer.Serialize(new
        {
            version = "2.11.0", url = "/updates/Codex-Vault-Setup-2.11.0-win-x64.exe", sha256 = sha.ToUpperInvariant(),
            size = payload.Length, notes = "  Что нового: серверные обновления.  ", publishedAt = "2026-12-14T19:30:00Z"
        });
        var stub = new Stub { Reply = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") } };
        var client = new UpdateClient(stub);
        var manifest = client.CheckAsync("https://updates.example.test/", new Version(2, 10, 0), CancellationToken.None).GetAwaiter().GetResult();
        Need(stub.Requests.Single().StartsWith("https://updates.example.test/updates/win-x64.json?t=", StringComparison.Ordinal), "manifest URL and cache buster");
        Need(manifest.NormalizedVersion == "2.11.0" && manifest.IsNewerThan(new Version(2, 10, 0)), "newer version detected");
        Need(!manifest.IsNewerThan(new Version(2, 11, 0)) && !manifest.IsNewerThan(new Version(2, 12, 0)), "same or older version not newer");
        Need(manifest.Sha256 == sha && manifest.Notes == "Что нового: серверные обновления.", "manifest normalized");
        Need(manifest.Url == "https://updates.example.test/updates/Codex-Vault-Setup-2.11.0-win-x64.exe", "relative URL resolved against server");
        Need(UpdateClient.TryParseVersion("v2.11.0", out var parsed) && parsed == new Version(2, 11, 0), "v-prefixed version");
        Need(!UpdateClient.TryParseVersion("2.11", out _) && !UpdateClient.TryParseVersion("abc", out _), "incomplete or non-numeric version rejected");

        foreach (var bad in new[]
        {
            """{"version":"2.11.0","url":"http://updates.example.test/x.exe","sha256":""" + "\"" + sha + "\"" + """}""",
            """{"version":"2.11.0","url":"https://updates.example.test/x.exe","sha256":"1234"}""",
            """{"version":"two","url":"https://updates.example.test/x.exe","sha256":""" + "\"" + sha + "\"" + """}""",
            """{"version":"2.11.0","url":"https://updates.example.test/x.exe","sha256":""" + "\"" + sha + "\"" + ""","size":-1}""",
            """not json"""
        })
        {
            var badStub = new Stub { Reply = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(bad, Encoding.UTF8, "application/json") } };
            var badClient = new UpdateClient(badStub);
            var error = Failure(() => badClient.CheckAsync("https://updates.example.test", new Version(2, 10, 0), CancellationToken.None)).GetAwaiter().GetResult();
            Need(error is InvalidDataException, "invalid manifest rejected: " + bad[..Math.Min(30, bad.Length)]);
        }
        var missingStub = new Stub { Reply = _ => new HttpResponseMessage(HttpStatusCode.NotFound) };
        var missingError = Failure(() => new UpdateClient(missingStub).CheckAsync("https://updates.example.test", new Version(2, 10, 0), CancellationToken.None)).GetAwaiter().GetResult();
        Need(missingError is InvalidOperationException && missingError.Message.Contains("404"), "manifest HTTP error");

        var dir = Path.Combine(output, "update-test");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "CodexAccounts.exe");
        var downloadStub = new Stub { Reply = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) } };
        var downloader = new UpdateClient(downloadStub);
        long lastDone = 0, lastTotal = 0;
        downloader.DownloadAsync(manifest, target, (done, total) => { lastDone = done; lastTotal = total; }, CancellationToken.None).GetAwaiter().GetResult();
        Need(File.ReadAllBytes(target).SequenceEqual(payload) && lastDone == payload.Length && lastTotal == payload.Length, "download written and verified");
        Need(downloadStub.Requests.Single() == manifest.Url, "download URL");
        Need(Directory.GetFiles(dir, "*.part-*").Length == 0, "no partial files after success");

        var badHash = new UpdateManifest { Version = "2.11.0", ParsedVersion = manifest.ParsedVersion, Url = manifest.Url, Sha256 = new string('0', 64), Size = payload.Length };
        var badFile = Path.Combine(dir, "bad.exe");
        downloadStub = new Stub { Reply = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) } };
        var errorBad = Failure(() => new UpdateClient(downloadStub).DownloadAsync(badHash, badFile, null, CancellationToken.None)).GetAwaiter().GetResult();
        Need(errorBad is InvalidDataException && errorBad.Message.Contains("Контрольная сумма") && !File.Exists(badFile) && Directory.GetFiles(dir, "*.part-*").Length == 0,
            "hash mismatch removes download");

        var wrongSize = new UpdateManifest { Version = "2.11.0", ParsedVersion = manifest.ParsedVersion, Url = manifest.Url, Sha256 = sha, Size = payload.Length + 1 };
        downloadStub = new Stub { Reply = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) } };
        var errorSize = Failure(() => new UpdateClient(downloadStub).DownloadAsync(wrongSize, badFile, null, CancellationToken.None)).GetAwaiter().GetResult();
        Need(errorSize is InvalidDataException && !File.Exists(badFile), "size mismatch rejected");

        var notFound = new Stub { Reply = _ => new HttpResponseMessage(HttpStatusCode.NotFound) };
        var errorDownload = Failure(() => new UpdateClient(notFound).DownloadAsync(manifest, badFile, null, CancellationToken.None)).GetAwaiter().GetResult();
        Need(errorDownload is InvalidOperationException && errorDownload.Message.Contains("404") && !File.Exists(badFile), "download HTTP error");

        Need(MainWindow.UpdateTargetDirectory(new Version(2, 11, 0)).EndsWith(Path.Combine("CodexVault", "Installers", "2.11.0"), StringComparison.Ordinal), "update target folder named by version");
        var skipped = new Options { SkipUpdateVersion = "2.11.0" };
        Need(skipped.SkipUpdateVersion == "2.11.0" && new Options().SkipUpdateVersion == "", "skip-version setting default and value");
    }
}
