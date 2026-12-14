using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private readonly UpdateClient updateClient = new();
    private bool updateCheckRunning, updatePromptOpen, updateInstalling;
    private LocalRelease? pendingUpdateRelease;

    private sealed record UpdateDecision(bool Update, bool Skip);

    private async void StartStartupUpdateCheck()
    {
        if (preview) return;
        await Task.Delay(TimeSpan.FromSeconds(4));
        if (shuttingDown || preview || locked || !IsVisible || WindowState == WindowState.Minimized || operation != null) return;
        await CheckUpdatesOnStartupAsync();
    }

    private async Task CheckUpdatesOnStartupAsync()
    {
        if (updateCheckRunning || updatePromptOpen || updateInstalling || operation != null) return;
        updateCheckRunning = true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var manifest = await updateClient.CheckAsync(ShareServer, LocalRelease.Current, cts.Token);
            if (!manifest.IsNewerThan(LocalRelease.Current)) return;
            string version = manifest.NormalizedVersion;
            if (options.SkipUpdateVersion == version) return;
            if (shuttingDown || locked || !IsVisible || operation != null) return;
            var decision = ShowUpdatePrompt(this, manifest);
            if (decision.Skip) { options.SkipUpdateVersion = version; SaveOptions(); }
            if (decision.Update) await InstallUpdateAsync(manifest);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Startup checks stay silent: no network or server must never disturb local work.
        }
        finally { updateCheckRunning = false; }
    }

    private UpdateDecision ShowUpdatePrompt(Window owner, UpdateManifest manifest)
    {
        if (updatePromptOpen) return new UpdateDecision(false, false);
        updatePromptOpen = true;
        try
        {
            var dialog = BuildUpdatePrompt(owner, manifest, out var skipToggle);
            bool? result;
            try { result = dialog.ShowDialog(); }
            catch (InvalidOperationException) { result = false; }
            return new UpdateDecision(result == true, skipToggle.IsChecked == true);
        }
        finally { updatePromptOpen = false; }
    }

    internal Window BuildUpdatePrompt(Window owner, UpdateManifest manifest, out CheckBox skipToggle)
    {
        string current = LocalRelease.Current.ToString(3);
        string next = manifest.NormalizedVersion;
        var dialog = new Window
        {
            Title = "Обновление · Codex Vault", Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(640, SystemParameters.WorkArea.Width - 24), SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize,
            Resources = Resources, UseLayoutRounding = true, MaxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 40)
        };
        var box = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
        box.Children.Add(Caption("Доступно обновление", 24, null, true));
        var subtitle = Caption($"Сейчас установлена версия {current}. На сервере доступна версия {next}.", 14, Subtle);
        subtitle.TextWrapping = TextWrapping.Wrap; subtitle.Margin = new Thickness(0, 7, 0, 0);
        box.Children.Add(subtitle);
        string notes = manifest.Notes.Length > 0
            ? manifest.Notes
            : "Vault скачает новую версию с сервера, проверит контрольную сумму SHA-256, сохранит резервную копию профилей и запустит обновлённую версию.";
        var notesText = new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20, Foreground = Foreground };
        var notesBorder = new Border
        {
            Child = new ScrollViewer { Content = notesText, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 230 },
            Background = VaultArt.Paint("171B1E"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 11, 14, 11), Margin = new Thickness(0, 16, 0, 15)
        };
        box.Children.Add(notesBorder);

        var skipRow = new DockPanel { Margin = new Thickness(0, 0, 0, 17) };
        skipToggle = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(skipToggle, "Больше не предлагать это обновление");
        DockPanel.SetDock(skipToggle, Dock.Right); skipRow.Children.Add(skipToggle);
        var skipText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        skipText.Children.Add(new TextBlock { Text = "Больше не предлагать это обновление", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        skipText.Children.Add(new TextBlock { Text = $"При запуске версия {next} больше не будет предлагаться. Проверить вручную можно в «Настройки → О программе».", Foreground = Subtle, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        skipRow.Children.Add(skipText);
        box.Children.Add(skipRow);

        var buttons = new DockPanel { LastChildFill = false };
        var update = new Button { Content = $"Обновить до {next}", IsDefault = true, Style = (Style)FindResource("Silver") };
        var later = new Button { Content = "Позже", IsCancel = true, Style = (Style)FindResource("BoardAction"), Margin = new Thickness(0, 0, 9, 0) };
        update.Click += (_, _) => dialog.DialogResult = true;
        later.Click += (_, _) => dialog.DialogResult = false;
        DockPanel.SetDock(update, Dock.Right); buttons.Children.Add(update);
        DockPanel.SetDock(later, Dock.Right); buttons.Children.Add(later);
        box.Children.Add(buttons);
        var root = new Grid();
        root.Children.Add(box);
        dialog.Content = root;
        BindSwitches(dialog);
        return dialog;
    }

    private void AddUpdateActions(Window dialog, StackPanel stack)
    {
        string serverLabel;
        try { serverLabel = ShareServer; } catch (InvalidOperationException) { serverLabel = options.SharingServer; }
        var status = Caption("Проверка обновлений на сервере " + serverLabel, 13, Subtle);
        status.TextWrapping = TextWrapping.Wrap; status.Margin = new Thickness(0, 0, 0, 2);
        var actions = new WrapPanel { Margin = new Thickness(-6, 6, 0, 12) };
        Button? check = null;
        async void Check()
        {
            if (check == null || updateCheckRunning || updatePromptOpen || updateInstalling) return;
            updateCheckRunning = true;
            check.IsEnabled = false;
            status.Text = "Проверяю обновления на сервере…";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var manifest = await updateClient.CheckAsync(ShareServer, LocalRelease.Current, cts.Token);
                if (!manifest.IsNewerThan(LocalRelease.Current))
                {
                    status.Text = $"Установлена последняя версия ({LocalRelease.Current.ToString(3)}).";
                    return;
                }
                status.Text = $"Доступно обновление {manifest.NormalizedVersion}.";
                var decision = ShowUpdatePrompt(dialog, manifest);
                if (decision.Skip) { options.SkipUpdateVersion = manifest.NormalizedVersion; SaveOptions(); }
                if (decision.Update)
                {
                    dialog.Close();
                    Dispatcher.BeginInvoke(new Action(async () => await InstallUpdateAsync(manifest)));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                status.Text = "Не удалось проверить обновления: " + ex.Message;
            }
            finally
            {
                updateCheckRunning = false;
                if (dialog.IsVisible && check != null) check.IsEnabled = true;
            }
        }
        check = ActionButton("Проверить обновления", Check, true);
        check.MinWidth = 180;
        AutomationProperties.SetName(check, "Проверить обновления на сервере");
        actions.Children.Add(check);
        stack.Children.Add(status);
        stack.Children.Add(actions);
        Note(stack, "При запуске Vault сам проверяет манифест обновлений на сервере. Галочка «Больше не предлагать» скрывает только эту версию; ручная проверка в «О программе» показывает её снова. Локальные папки версий рядом больше не требуются.");
    }

    private async Task InstallUpdateAsync(UpdateManifest manifest)
    {
        if (preview || updateInstalling) return;
        updateInstalling = true;
        pendingUpdateRelease = null;
        try
        {
            await Run($"Скачиваю обновление {manifest.NormalizedVersion}…", async token =>
            {
                var release = await DownloadUpdateAsync(manifest, token);
                try
                {
                    if (store.Data.Profiles.Any(p => p.Share?.Incoming != true) || store.Data.PreviousAuth != null)
                    {
                        Directory.CreateDirectory(BackupFolder);
                        store.ExportLocal(Path.Combine(BackupFolder, $"Before-{LocalRelease.Current}-{DateTime.Now:yyyyMMdd-HHmmssfff}.cabak"));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    throw new InvalidOperationException("Не удалось сохранить резервную копию профилей. Обновление отменено.");
                }
                pendingUpdateRelease = release;
            }, TimeSpan.FromMinutes(10));
            if (pendingUpdateRelease is { } target)
            {
                ((App)Application.Current).NextRelease = target;
                Close();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say("Не удалось установить обновление: " + (ex is InvalidDataException or InvalidOperationException ? ex.Message : "проверь доступ к папке и серверу."), true);
        }
        finally { updateInstalling = false; }
    }

    private async Task<LocalRelease> DownloadUpdateAsync(UpdateManifest manifest, CancellationToken token)
    {
        var version = manifest.ParsedVersion ?? throw new InvalidDataException("Некорректная версия обновления.");
        string targetDir = UpdateTargetDirectory(version);
        Directory.CreateDirectory(targetDir);
        string targetExe = Path.Combine(targetDir, "CodexAccounts.exe");
        string expected = manifest.Sha256.ToLowerInvariant();
        bool validExisting = false;
        if (File.Exists(targetExe))
        {
            try
            {
                await using var existing = File.OpenRead(targetExe);
                validExisting = string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(existing, token)).ToLowerInvariant(), expected, StringComparison.Ordinal);
            }
            catch (IOException) { }
        }
        if (!validExisting)
        {
            string temp = targetExe + ".download";
            int lastPercent = -1;
            await updateClient.DownloadAsync(manifest, temp, (done, total) =>
            {
                int percent = total > 0 ? (int)Math.Clamp(done * 100 / total, 0, 100) : -1;
                if (percent == lastPercent) return;
                if (percent >= 0 && lastPercent >= 0 && percent < 100 && percent - lastPercent < 2) return;
                lastPercent = percent;
                Say($"Скачиваю обновление {version.ToString(3)}…" + (percent >= 0 ? $" {percent}%" : ""));
            }, token);
            if (File.Exists(targetExe)) File.Delete(targetExe);
            File.Move(temp, targetExe);
        }
        string digest = expected.ToUpperInvariant();
        AtomicFile.Write(targetExe + ".sha256", Encoding.ASCII.GetBytes(digest + Environment.NewLine));
        var release = new LocalRelease(version, targetExe, digest);
        using (release.Verified()) { }
        return release;
    }

    internal static string UpdateTargetDirectory(Version version)
    {
        string name = version.ToString(3);
        var current = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (current.Name == LocalRelease.Current.ToString(3) && current.Parent != null)
            return Path.Combine(current.Parent.FullName, name);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "CodexVault", "Releases", name);
    }
}
