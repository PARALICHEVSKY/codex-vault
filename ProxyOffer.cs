using System.Windows;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private bool proxyOfferPending, proxyOfferShown, proxyOfferRunning, proxyOfferForLogin;
    private readonly HashSet<string> proxyFailedProfiles = [];

    private void RequestProxyOffer()
    {
        if (string.IsNullOrEmpty(options.OpenAiProxy)) proxyOfferPending = true;
    }

    private void MarkProxyFailure(string id, string? failureLabel)
    {
        if (!string.IsNullOrEmpty(options.OpenAiProxy)) return;
        string label = failureLabel ?? "";
        bool relevant = label.Contains("403", StringComparison.Ordinal) ||
                        label.Contains("5xx", StringComparison.Ordinal) ||
                        label.Contains("сеть", StringComparison.OrdinalIgnoreCase) ||
                        label.Contains("Тайм-аут", StringComparison.Ordinal) ||
                        label.Contains("недоступен", StringComparison.OrdinalIgnoreCase) ||
                        label.Contains("Нет показаний", StringComparison.Ordinal);
        if (!relevant) return;
        proxyFailedProfiles.Add(id);
        RequestProxyOffer();
    }

    // Sign-in errors caused by the region/VPN or by an unexpected network failure
    // are also a reason to offer the local proxy. User mistakes and missing Codex
    // CLI are not.
    private void ConsiderProxyOfferForLogin(Exception ex)
    {
        if (!string.IsNullOrEmpty(options.OpenAiProxy)) return;
        if (ex is OperationCanceledException or System.ComponentModel.Win32Exception) return;
        string message = ex.Message ?? "";
        if (message.Contains("другой аккаунт", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("email", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Порт входа", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Не удалось запустить Codex CLI", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Не найден установленный Codex CLI", StringComparison.OrdinalIgnoreCase))
            return;
        proxyOfferForLogin = true;
        RequestProxyOffer();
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
                "ChatGPT отклонил вход или запрос с вашего IP (403). Обычно это значит, что VPN работает только в браузере, а Vault идёт напрямую.\n\nВключить прокси Happ socks5://127.0.0.1:10808?",
                "ChatGPT не отвечает", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) { proxyOfferForLogin = false; return; }
            await EnableProxyAutomaticallyAsync();
        }
        finally { proxyOfferRunning = false; }
    }

    private async Task EnableProxyAutomaticallyAsync()
    {
        if (preview || locked || shuttingDown || operation != null) return;
        bool forLogin = proxyOfferForLogin;
        proxyOfferForLogin = false;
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
            else if (forLogin) Success($"Прокси включён ({probe}). Теперь снова нажми «Войти через ChatGPT» и создай новую ссылку.");
            else Success($"Прокси включён ({probe}). Нажми «Обновить», чтобы загрузить лимиты.");
        }, TimeSpan.FromSeconds(70));
    }
}
