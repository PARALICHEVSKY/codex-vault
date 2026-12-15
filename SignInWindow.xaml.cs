using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Net.Mail;
using System.Windows;

namespace CodexAccounts;

internal sealed record SignInRequest(string Email)
{
    internal static bool IsEmail(string value) =>
        !value.Any(char.IsWhiteSpace) && !value.Contains(':') &&
        MailAddress.TryCreate(value, out var address) &&
        address.Address.Equals(value, StringComparison.OrdinalIgnoreCase);

    internal bool Matches(Identity identity) =>
        string.Equals(Email, identity.Email, StringComparison.OrdinalIgnoreCase);
}

internal partial class SignInWindow : Window
{
    private readonly string? activeEmail;
    private readonly bool byEmail;
    private readonly CancellationToken parent;
    private CancellationTokenSource? active;
    private Uri? link;
    private bool closed;
    internal required Func<SignInRequest, Action<Uri>, CancellationToken, Task> Attempt { get; init; }
    internal Action<Exception>? Failed { get; init; }
    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal SignInWindow(MainWindow owner, bool byEmail, string? activeEmail, CancellationToken parent)
    {
        this.activeEmail = activeEmail;
        this.byEmail = byEmail;
        this.parent = parent;
        InitializeComponent();
        Owner = owner;
        Resources = owner.Resources;
        EmailPanel.Visibility = byEmail ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            if (byEmail) EmailField.Focus();
            else Generate.Focus();
        };
        Closed += (_, _) =>
        {
            closed = true;
            link = null;
            active?.Cancel();
        };
    }

    private void Continue(object sender, RoutedEventArgs args)
    {
        if (closed || active != null || parent.IsCancellationRequested) return;
        var email = EmailField.Text.Trim();
        if (byEmail && !SignInRequest.IsEmail(email))
        {
            ShowError("Введи email аккаунта без пароля и кодов.");
            EmailField.Focus();
            return;
        }
        if (byEmail && string.Equals(email, activeEmail, StringComparison.OrdinalIgnoreCase))
        {
            ShowError("Этот аккаунт уже используется. В менеджере нажми «Сохранить текущий вход».");
            return;
        }
        Pending = StartAttempt(new SignInRequest(email));
    }

    private async Task StartAttempt(SignInRequest request)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(parent);
        active = cts;
        cts.CancelAfter(TimeSpan.FromMinutes(8));
        InputError.Visibility = Visibility.Collapsed;
        Form.IsEnabled = Generate.IsEnabled = false;
        Generate.Content = "Создаём ссылку…";
        try
        {
            await Attempt(request, ShowReady, cts.Token);
            if (!closed) DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            if (!closed && parent.IsCancellationRequested) Close();
            else if (!closed) ShowError("Прошло 8 минут. Создай новую ссылку для входа.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Failed?.Invoke(ex);
            if (!closed) ShowError(ex switch
            {
                InvalidOperationException or InvalidDataException => ex.Message,
                System.Text.Json.JsonException => "Не удалось прочитать ответ Codex. Проверь версию приложения.",
                System.ComponentModel.Win32Exception => "Не удалось запустить Codex CLI. Проверь установку Codex.",
                _ => "Не удалось завершить вход. Проверь доступ к Codex и локальному хранилищу."
            });
        }
        finally
        {
            active = null;
            link = null;
            if (!closed)
            {
                ReadyPanel.Visibility = Visibility.Collapsed;
                Form.Visibility = Generate.Visibility = Visibility.Visible;
                Form.IsEnabled = Generate.IsEnabled = true;
                Generate.Content = "Создать новую ссылку";
                Status.Text = "";
                Generate.Focus();
            }
        }
    }

    private void ShowReady(Uri uri)
    {
        if (closed || active?.IsCancellationRequested != false) return;
        link = uri;
        HostName.Text = uri.Host;
        Status.Text = "Время на вход — 8 минут";
        Form.Visibility = Generate.Visibility = Visibility.Collapsed;
        ReadyPanel.Visibility = Visibility.Visible;
        CopyButton.Focus();
    }

    private void ShowError(string text)
    {
        InputError.Text = text;
        InputError.Visibility = Visibility.Visible;
    }

    private void CopyLink(object sender, RoutedEventArgs e)
    {
        if (link == null || active?.IsCancellationRequested != false) return;
        try
        {
            var data = new DataObject();
            data.SetText(link.AbsoluteUri);
            // Keep the sign-in link out of Windows clipboard history and cloud sync.
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, true);
            Status.Text = "Ссылка скопирована";
        }
        catch (COMException) { Status.Text = "Буфер обмена занят. Повтори попытку."; }
    }

    private void OpenLink(object sender, RoutedEventArgs e)
    {
        if (link == null || active?.IsCancellationRequested != false) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true });
            Status.Text = "Заверши вход в браузере";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status.Text = "Скопируй ссылку и открой её вручную.";
        }
    }
}
