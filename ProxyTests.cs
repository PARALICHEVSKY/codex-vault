using System.IO;

namespace CodexAccounts;

internal static class ProxyTests
{
    private static void Need(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Proxy: " + name);
    }

    internal static void Verify()
    {
        Need(OpenAiProxy.Normalize("") == "" && OpenAiProxy.Normalize("   ") == "", "empty proxy means direct");
        Need(new Options().OpenAiProxy == "socks5://127.0.0.1:10808" && OpenAiProxy.DefaultProxy == "socks5://127.0.0.1:10808", "default proxy is Happ socks5 10808");
        Need(OpenAiProxy.Normalize(new Options().OpenAiProxy) == "socks5://127.0.0.1:10808", "default proxy normalizes cleanly");
        Need(OpenAiProxy.Normalize("127.0.0.1:10808") == "socks5://127.0.0.1:10808", "bare host:port becomes socks5");
        Need(OpenAiProxy.Normalize("socks5://127.0.0.1:10808/") == "socks5://127.0.0.1:10808", "socks5 proxy normalized");
        Need(OpenAiProxy.Normalize("http://127.0.0.1:7890") == "http://127.0.0.1:7890", "http proxy");
        Need(OpenAiProxy.ChildValue("socks5://127.0.0.1:10808") == "socks5h://127.0.0.1:10808", "Codex child receives remote-DNS socks5h");
        Need(OpenAiProxy.ChildValue("http://127.0.0.1:7890") == "http://127.0.0.1:7890", "Codex child keeps http proxy");
        foreach (var bad in new[] { "ftp://127.0.0.1:21", "socks5://127.0.0.1", "socks5://127.0.0.1:10808/path", "socks5://:10808" })
        {
            try { _ = OpenAiProxy.Normalize(bad); throw new Exception("accepted " + bad); }
            catch (InvalidOperationException) { }
        }
        // With a proxy configured, the quota client must be constructible without touching the network.
        var client = new ChatGptUsageClient(proxy: "socks5://127.0.0.1:10808");
        Need(client != null, "quota client accepts proxy");
        // Regression: Codex app-server leaves read-only git pack files under .tmp/plugins;
        // sandbox cleanup must remove them instead of failing a completed login.
        var sandbox = Path.Combine(Path.GetTempPath(), "cv-sandbox-test-" + Guid.NewGuid().ToString("N"));
        var pack = Path.Combine(sandbox, ".tmp", "plugins", ".git", "objects", "pack");
        Directory.CreateDirectory(pack);
        var readOnly = Path.Combine(pack, "pack-test.pack");
        File.WriteAllBytes(readOnly, [1, 2, 3]);
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        CodexClient.DeleteTemporaryTree(sandbox);
        Need(!Directory.Exists(sandbox), "sandbox with read-only nested files is deleted");
    }
}
