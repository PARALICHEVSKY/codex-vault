using System.Windows;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private bool proxyOfferPending, proxyOfferShown, proxyOfferRunning;
    private readonly HashSet<string> proxyFailedProfiles = [];

    private void MarkProxyFailure(string id, string? failureLabel)
    {
        if (!string.IsNullOrEmpty(options.OpenAiProxy)) return;
        if (failureLabel?.Contains("403", StringComparison.Ordinal) != true) return;
        proxyOfferPending = true;
        proxyFailedProfiles.Add(id);
    }

    private void ProxyOfferTick()
    {
        if (!proxyOfferPending || proxyOfferShown || proxyOfferRunning || preview || locked || shuttingDown ||
            operation != null || pendingCheck != null || pendingShareSync != null || exitAfterCheck) return;
        if (!string.IsNullOrEmpty(options.OpenAiProxy)) { proxyOfferPending = false; return; }
        proxyOfferPending = false;
        proxyOfferShown = true;
        Dispatcher.BeginInvoke(new Action(async () => await OfferProxyAsync()));
    }

    private async Task OfferProxyAsync()
    {
        if (preview || locked || shuttingDown) return;
        if (operation != null || pendingCheck != null)
        {
            proxyOfferPending = true;
            proxyOfferShown = false;
            return;
        }
        proxyOfferRunning = true;
        try
        {
            var answer = MessageBox.Show(this,
                "ChatGPT вернул 403 с вашего IP. Обычно это значит, что VPN работает только в браузере, а Vault идёт напрямую.\n\nВключить прокси Happ socks5://127.0.0.1:10808?",
                "Лимиты не обновляются", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) return;
            await EnableProxyAutomaticallyAsync();
        }
        finally { proxyOfferRunning = false; }
    }

    private async Task EnableProxyAutomaticallyAsync()
    {
        if (preview || locked || shuttingDown || operation != null) return;
        await Run("Включаю прокси и проверяю подключение…", async token =>
        {
            string probe = await OpenAiProxy.ProbeAsync(OpenAiProxy.DefaultProxy, token);
            options.OpenAiProxy = OpenAiProxy.DefaultProxy;
            ApplyOpenAiProxy();
            SaveOptions();
            var ids = proxyFailedProfiles.Where(id => store.Data.Profiles.Any(p => p.Identity.Id == id)).Distinct().ToArray();
            int ok = 0;
            foreach (var id in ids)
            {
                token.ThrowIfCancellationRequested();
                try { await CheckAccount(id, token); ok++; }
                catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested) { }
            }
            proxyFailedProfiles.Clear();
            if (ids.Length > 0) Success($"Прокси включён ({probe}). Лимиты обновлены: {ok} из {ids.Length}.");
            else Success($"Прокси включён ({probe}). Нажми «Обновить», чтобы загрузить лимиты.");
        }, TimeSpan.FromSeconds(70));
    }
}
