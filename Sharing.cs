using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private readonly SharingClient sharingClient = new();
    private SharesDto? sharesSnapshot;
    private Task? pendingShareSync;
    private DateTimeOffset nextShareSync;
    private string sharingError = "";
    private string acceptCodeDraft = "";
    private readonly Dictionary<string, string> lastInviteCodes = [];
    private readonly HashSet<string> recoveryQueued = [];
    private readonly HashSet<string> revokedWarningShown = [];

    private string ShareServer => SharingClient.NormalizeServer(options.SharingServer);
    private string ShareDevice => string.IsNullOrWhiteSpace(options.SharingDeviceName) ? Environment.MachineName : options.SharingDeviceName.Trim();
    private static string AuthFingerprint(byte[] auth) => Convert.ToHexString(SHA256.HashData(auth));
    // Only the device holding a live lease may rotate a shared refresh token.
    private bool ShareAllowsRenewal(Profile profile)
    {
        if (profile.Share is not { } share) return true;
        if (share.Incoming) return share.LeaseId != null && share.LeaseUntil is { } until && until > DateTimeOffset.UtcNow;
        var owned = sharesSnapshot?.Owned.FirstOrDefault(o => o.Id == share.ShareId);
        return owned?.Lease == null || owned.Lease.Mine || owned.Lease.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    private static string ShortTime(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("dd.MM HH:mm");
    private static string LeaseState(ShareLeaseDto? lease, DateTimeOffset now)
    {
        if (lease == null || lease.ExpiresAt <= now.ToUnixTimeSeconds()) return "свободен";
        if (lease.Mine) return lease.IsOwner ? "у вас (владелец)" : "у вас";
        return (lease.IsOwner ? "владелец" : lease.HolderName) + " до " + ShortTime(lease.ExpiresAt);
    }

    private void SharingClick(object sender, RoutedEventArgs e)
    {
        if (locked) return;
        OpenExtra(4);
        nextShareSync = default;
    }

    private void ScheduleShareSync(TimeSpan delay) => nextShareSync = DateTimeOffset.UtcNow + delay;

    private void RefreshSharingPage()
    {
        if (page != 4 || !IsLoaded) return;
        // Do not rebuild the page while the user is typing or pasting an invite code.
        if (Keyboard.FocusedElement is TextBox && Extra.IsKeyboardFocusWithin) return;
        RenderExtra();
    }

    private void ShareSyncTick()
    {
        if (preview || locked || shuttingDown || operation != null || pendingShareSync != null) return;
        if (DateTimeOffset.UtcNow < nextShareSync) return;
        nextShareSync = DateTimeOffset.UtcNow.AddSeconds(15);
        pendingShareSync = SharingBackgroundSync();
    }

    private async Task SharingBackgroundSync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var snapshot = await sharingClient.GetSharesAsync(ShareServer, ShareDevice, cts.Token);
            if (preview || locked || shuttingDown || operation != null) return;
            sharesSnapshot = snapshot;
            sharingError = "";
            await ApplySharesSnapshotAsync(snapshot, cts.Token, false);
            RefreshSharingPage();
        }
        catch (Exception ex) when (ex is SharingException or OperationCanceledException or IOException or InvalidOperationException or InvalidDataException)
        {
            sharingError = ex is OperationCanceledException ? "Сервер не ответил вовремя." : ex.Message;
            RefreshSharingPage();
        }
        finally { pendingShareSync = null; }
    }

    private async Task ReloadSharesAsync(CancellationToken token)
    {
        sharesSnapshot = await sharingClient.GetSharesAsync(ShareServer, ShareDevice, token);
        sharingError = "";
    }

    private async Task ApplySharesSnapshotAsync(SharesDto snapshot, CancellationToken token, bool explicitAction)
    {
        if (preview || locked || shuttingDown) return;
        if (!explicitAction && operation != null) return;
        bool changed = false;
        var active = store.ActiveIdentity();
        // 1. Remove revoked/closed incoming memberships and schedule active-profile recovery.
        foreach (var profile in store.Data.Profiles.Where(p => p.Share is { Incoming: true }).ToArray())
        {
            var remote = snapshot.Shared.FirstOrDefault(s => s.ShareId == profile.Share!.ShareId);
            if (remote != null && remote.State == "active") continue;
            if (active?.Id == profile.Identity.Id)
            {
                if (revokedWarningShown.Add(profile.Identity.Id)) QueueRevokedRecovery(profile.Identity.Id);
            }
            else
            {
                store.Forget(profile);
                changed = true;
                if (selectedId == profile.Identity.Id) selectedId = null;
            }
        }

        // 2. Renew leases held on this device and reconcile lost leases.
        foreach (var profile in store.Data.Profiles.Where(p => p.Share is { LeaseId: not null }).ToArray())
        {
            var share = profile.Share!;
            ShareLeaseDto? remoteLease = share.Incoming
                ? (snapshot.Shared.FirstOrDefault(s => s.ShareId == share.ShareId) is { State: "active" } rs ? rs.Lease : null)
                : (snapshot.Owned.FirstOrDefault(o => o.Id == share.ShareId) is { State: "active" } ro ? ro.Lease : null);
            if (remoteLease == null || !remoteLease.Mine || remoteLease.LeaseId != share.LeaseId)
            {
                store.ClearLease(profile.Identity.Id);
                if (active?.Id == profile.Identity.Id && share.Incoming)
                    Say("Аренда общего аккаунта прервана. Переключись на другой профиль или подключись снова.", true);
                continue;
            }
            try
            {
                var renewed = await sharingClient.RenewLeaseAsync(ShareServer, ShareDevice, share.ShareId, share.LeaseId, token);
                if (!explicitAction && operation != null) return;
                var current = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == profile.Identity.Id);
                if (current?.Share is { LeaseId: not null } now && now.ShareId == share.ShareId && now.LeaseId == share.LeaseId)
                {
                    var until = DateTimeOffset.FromUnixTimeSeconds(renewed.ExpiresAt);
                    if (now.LeaseUntil != until) store.SetShare(current, now with { LeaseUntil = until });
                }
            }
            catch (SharingException ex) when (ex.Code == "lease_lost")
            {
                store.ClearLease(profile.Identity.Id);
                if (active?.Id == profile.Identity.Id && share.Incoming)
                    Say("Аренда общего аккаунта прервана. Переключись на другой профиль или подключись снова.", true);
            }
            catch (SharingException ex) when (ex.Code is "network" or "bad_server")
            {
                sharingError = ex.Message;
            }
        }

        // 3. Push freshly rotated tokens for the active profile while this device holds its lease.
        if (!explicitAction && operation != null) return;
        active = store.ActiveIdentity();
        var activeProfile = active == null ? null : store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == active.Id);
        if (activeProfile?.Share is { LeaseId: not null } activeShare)
        {
            var live = store.ReadActive();
            if (live != null && !live.AsSpan().SequenceEqual(activeProfile.Auth))
            {
                try
                {
                    if (Identity.Read(live).Id == activeProfile.Identity.Id)
                    {
                        store.Save(live);
                        activeProfile = store.Data.Profiles.First(p => p.Identity.Id == active.Id);
                        changed = true;
                    }
                }
                catch (InvalidDataException) { }
            }
            if (activeProfile.Share?.AuthHash != AuthFingerprint(activeProfile.Auth))
                await PushIncomingAuthAsync(activeProfile, token);
        }

        // 4. Push changed local tokens for owned shares when nobody else holds the lease.
        foreach (var owned in snapshot.Owned.Where(o => o.State == "active"))
        {
            var local = store.Data.Profiles.FirstOrDefault(p => p.Share?.ShareId == owned.Id && p.Share.Incoming == false)
                ?? store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == owned.ProfileId && p.Share?.Incoming != true);
            if (local == null) continue;
            var hash = AuthFingerprint(local.Auth);
            var share = local.Share;
            if (share == null || share.ShareId != owned.Id || share.AuthHash == null)
            {
                // Adopt an already existing outgoing share after reinstall/recovery.
                share = new ShareInfo(owned.Id, false, AuthVersion: owned.AuthVersion, AuthHash: share?.ShareId == owned.Id ? share.AuthHash : null);
                store.SetShare(local, share);
                local = store.Data.Profiles.First(p => p.Identity.Id == local.Identity.Id);
            }
            if (owned.Lease != null && !owned.Lease.Mine) continue;
            if (share.AuthHash == hash)
            {
                if (share.AuthVersion != owned.AuthVersion && owned.Lease == null)
                    store.SetShare(local, share with { AuthVersion = owned.AuthVersion });
                continue;
            }
            if (!explicitAction && operation != null) return;
            try
            {
                var version = await sharingClient.PushAuthAsync(ShareServer, ShareDevice, owned.Id, local.Auth, owned.AuthVersion,
                    owned.Lease?.Mine == true ? owned.Lease.LeaseId : null, token);
                var current = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == local.Identity.Id);
                if (current?.Share is { Incoming: false } now && now.ShareId == owned.Id)
                    store.SetShare(current, now with { AuthVersion = version, AuthHash = hash });
            }
            catch (SharingException ex) when (ex.Code is "version_conflict" or "lease_busy" or "lease_lost")
            {
                sharingError = ex.Message;
            }
            catch (SharingException ex) when (ex.Code is "network" or "bad_server")
            {
                sharingError = ex.Message;
            }
        }
        if (changed)
        {
            Refresh(selectedId ?? activeId);
            if (page == 4) RenderExtra();
        }
    }

    private async Task PushIncomingAuthAsync(Profile profile, CancellationToken token, bool force = false)
    {
        if (profile.Share is not { LeaseId: not null } share) return;
        var hash = AuthFingerprint(profile.Auth);
        if (!force && share.AuthHash == hash) return;
        try
        {
            var version = await sharingClient.PushAuthAsync(ShareServer, ShareDevice, share.ShareId, profile.Auth, share.AuthVersion, share.LeaseId, token);
            var current = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == profile.Identity.Id);
            if (current?.Share is { LeaseId: not null } now && now.ShareId == share.ShareId)
                store.SetShare(current, now with { AuthVersion = version, AuthHash = hash });
        }
        catch (SharingException ex) when (ex.Code is "lease_lost" or "lease_busy")
        {
            store.ClearLease(profile.Identity.Id);
            sharingError = ex.Message;
        }
        catch (SharingException ex) when (ex.Code is "version_conflict" or "share_closed" or "network" or "bad_server")
        {
            sharingError = ex.Message;
        }
    }

    private void QueueRevokedRecovery(string profileId)
    {
        if (!recoveryQueued.Add(profileId)) return;
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await RecoverRevokedActiveAsync(profileId); }
            finally { recoveryQueued.Remove(profileId); }
        }));
    }

    private async Task RecoverRevokedActiveAsync(string profileId)
    {
        if (preview || locked || shuttingDown) return;
        if (operation != null) { revokedWarningShown.Remove(profileId); return; }
        if (store.ActiveIdentity()?.Id != profileId)
        {
            var gone = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == profileId);
            if (gone != null) store.Forget(gone);
            Refresh(selectedId ?? activeId);
            if (page == 4) RenderExtra();
            return;
        }
        Action? change = null;
        string title = "";
        if (store.Data.PreviousAuth != null) { change = store.Restore; title = "Доступ отозван. Возвращаю прошлый вход…"; }
        else
        {
            var other = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id != profileId && p.Share?.Incoming != true);
            if (other != null) { var target = other; change = () => store.Switch(target); title = "Доступ отозван. Переключаю на локальный профиль…"; }
        }
        if (change == null)
        {
            Say("Доступ к общему аккаунту отозван. Закрой Codex и войди в свой аккаунт вручную.", true);
            revokedWarningShown.Remove(profileId);
            return;
        }
        await Run(title, async token =>
        {
            await ChangeWithDesktop(change, "Общий доступ отозван, вход восстановлен", token);
            var gone = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == profileId);
            if (gone != null && store.ActiveIdentity()?.Id != profileId) store.Forget(gone);
            Refresh();
            if (page == 4) RenderExtra();
        }, TimeSpan.FromSeconds(45));
    }

    private void InstallSharedLease(LeaseResultDto lease, SharedAccessDto? remote = null)
    {
        var auth = SharingClient.DecodeAuth(lease.AuthBlob);
        var identity = Identity.Read(auth);
        var existing = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == identity.Id);
        if (existing != null && existing.Share is not { Incoming: true })
            throw new InvalidOperationException("Этот аккаунт уже есть в Vault как твой локальный профиль — общий доступ для него не нужен.");
        var info = new ShareInfo(lease.ShareId, true, remote?.OwnerDeviceId ?? existing?.Share?.OwnerDeviceId,
            lease.OwnerName, lease.LeaseId, lease.AuthVersion, DateTimeOffset.FromUnixTimeSeconds(lease.ExpiresAt), AuthFingerprint(auth));
        var saved = store.SaveShared(auth, lease.Label, info);
        selectedId = saved.Identity.Id;
        group = null;
        Search.Clear();
        Refresh(saved.Identity.Id);
    }

    private async Task<Profile> EnsureIncomingLeaseAsync(Profile profile, CancellationToken token)
    {
        if (profile.Share is not { Incoming: true } share) return profile;
        try
        {
            var lease = await sharingClient.AcquireLeaseAsync(ShareServer, ShareDevice, share.ShareId, token);
            InstallSharedLease(lease, sharesSnapshot?.Shared.FirstOrDefault(s => s.ShareId == share.ShareId));
            return store.Data.Profiles.First(p => p.Identity.Id == profile.Identity.Id);
        }
        catch (SharingException ex) when (ex.Code == "lease_busy")
        {
            throw new InvalidOperationException($"Аккаунт сейчас использует {ex.HolderName}. Попробуй позже или попроси владельца освободить доступ.");
        }
        catch (SharingException ex) when (ex.Code == "not_member" || ex.Code == "blocked")
        {
            throw new InvalidOperationException("Доступ к этому общему аккаунту отозван.");
        }
    }

    private async Task SwitchToProfileAsync(Profile item, CancellationToken token)
    {
        var target = store.Data.Profiles.Single(p => p.Identity.Id == item.Identity.Id);
        var before = store.ActiveIdentity()?.Id == target.Identity.Id;
        if (before) return;
        var activeBefore = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == activeId);
        if (target.Share?.Incoming == true)
            target = await EnsureIncomingLeaseAsync(target, token);
        else if (target.Share is { Incoming: false } outgoing && sharesSnapshot?.Owned.Any(o => o.Id == outgoing.ShareId) == true)
        {
            try
            {
                var lease = await sharingClient.AcquireLeaseAsync(ShareServer, ShareDevice, outgoing.ShareId, token);
                var auth = SharingClient.DecodeAuth(lease.AuthBlob);
                if (Identity.Read(auth).Id == target.Identity.Id)
                {
                    store.SaveShared(auth, target.Label, outgoing with
                    {
                        LeaseId = lease.LeaseId, AuthVersion = lease.AuthVersion,
                        LeaseUntil = DateTimeOffset.FromUnixTimeSeconds(lease.ExpiresAt), AuthHash = AuthFingerprint(auth)
                    });
                    target = store.Data.Profiles.First(p => p.Identity.Id == target.Identity.Id);
                }
            }
            catch (SharingException ex) when (ex.Code is "network" or "bad_server")
            {
                // The server is temporarily unavailable: local switching still works.
            }
            catch (SharingException ex) when (ex.Code is "auth_expired" or "auth_missing")
            {
                throw new InvalidOperationException("Вход на сервере истёк. Войди в этот аккаунт через ChatGPT заново или создай общий доступ заново.");
            }
        }
        await ChangeWithDesktop(() => store.Switch(target), $"Активный аккаунт · {NameFor(item)}", token);
        // After a successful switch, hand the previous shared login back with its latest tokens.
        if (activeBefore?.Share is { LeaseId: not null } oldShare)
        {
            var storedOld = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == activeBefore.Identity.Id && p.Share?.ShareId == oldShare.ShareId);
            if (storedOld?.Share is { LeaseId: not null } latest)
            {
                try { await PushIncomingAuthAsync(storedOld, token, force: true); } catch (SharingException) { }
                try { await sharingClient.ReleaseLeaseAsync(ShareServer, ShareDevice, latest.ShareId, latest.LeaseId, token); }
                catch (SharingException) { }
                store.ClearLease(storedOld.Identity.Id);
            }
        }
    }

    private void ShareProfileClick(object sender, RoutedEventArgs e)
    {
        if (preview || locked || operation != null || Selected is not { } entry) return;
        if (entry.Share?.Incoming == true) { Say("Этим аккаунтом поделились с вами — переподелиться им нельзя."); return; }
        _ = ShareProfileAsync(entry.Identity.Id);
    }

    private async Task ShareProfileAsync(string profileId)
    {
        await Run("Создаю общий доступ…", async token =>
        {
            var profile = store.Data.Profiles.FirstOrDefault(p => p.Identity.Id == profileId);
            if (profile == null) return;
            if (profile.Share?.Incoming == true) throw new InvalidOperationException("Этим аккаунтом поделились с вами — переподелиться им нельзя.");
            var auth = store.ActiveIdentity()?.Id == profile.Identity.Id ? (store.ReadActive() ?? profile.Auth) : profile.Auth;
            var result = await sharingClient.CreateShareAsync(ShareServer, ShareDevice, profile.Label, profile.Identity.Plan, auth, 24, 1, token);
            store.SetShare(profile, new ShareInfo(result.ShareId, false, AuthVersion: result.Share?.AuthVersion ?? 1, AuthHash: AuthFingerprint(auth)));
            if (!string.IsNullOrEmpty(result.Invite.Code)) lastInviteCodes[result.Invite.Id] = result.Invite.Code!;
            try { Clipboard.SetText(result.Invite.Code ?? ""); } catch (System.Runtime.InteropServices.COMException) { }
            await ReloadSharesAsync(token);
            page = 4;
            ShowView();
            Success("Приглашение скопировано в буфер обмена: действует 24 часа, одно использование.");
        }, TimeSpan.FromSeconds(35));
    }

    private void CreateInviteFor(OwnedShareDto share)
    {
        if (operation != null || preview || locked) return;
        _ = Run("Создаю новое приглашение…", async token =>
        {
            var result = await sharingClient.CreateInviteAsync(ShareServer, ShareDevice, share.Id, 24, 1, token);
            if (!string.IsNullOrEmpty(result.Invite.Code))
            {
                lastInviteCodes[result.Invite.Id] = result.Invite.Code!;
                try { Clipboard.SetText(result.Invite.Code!); } catch (System.Runtime.InteropServices.COMException) { }
            }
            await ReloadSharesAsync(token);
            RenderExtra();
            Success("Новый код скопирован. Действует 24 часа, одно использование.");
        }, TimeSpan.FromSeconds(25));
    }

    private void RenameMemberFor(string shareId, ShareMemberDto member)
    {
        if (operation != null || preview || locked) return;
        var dialog = new Window
        {
            Title = "Имя участника · Codex Vault", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(520, SystemParameters.WorkArea.Width - 24), SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize, Resources = Resources,
            UseLayoutRounding = true
        };
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 16) };
        root.Children.Add(Caption("Кто использует доступ", 21, null, true));
        var hint = Caption($"Устройство: {member.Name}. Имя видно только тебе в «Мои доступы» и при показе, кто сейчас использует аккаунт. Оставь поле пустым, чтобы вернуть имя устройства.", 13, Subtle);
        hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(0, 6, 0, 10);
        root.Children.Add(hint);
        TextBox box = null!;
        box = new TextBox { Text = (member.Label ?? "").Trim(), MaxLength = 64, Height = 36, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, "Имя участника");
        root.Children.Add(box);
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
        var save = new Button { Content = "Сохранить", IsDefault = true, Style = (Style)FindResource("Silver") };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Style = (Style)FindResource("BoardAction"), Margin = new Thickness(0, 0, 9, 0) };
        save.Click += (_, _) => dialog.DialogResult = true;
        cancel.Click += (_, _) => dialog.DialogResult = false;
        DockPanel.SetDock(save, Dock.Right); buttons.Children.Add(save);
        DockPanel.SetDock(cancel, Dock.Right); buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        var wrap = new Grid(); wrap.Children.Add(root); dialog.Content = wrap;
        BindSwitches(dialog);
        if (Present(dialog) != true) return;
        string label = box.Text.Trim();
        _ = Run("Сохраняю имя участника…", async token =>
        {
            await sharingClient.RenameMemberAsync(ShareServer, ShareDevice, shareId, member.DeviceId, label, token);
            await ReloadSharesAsync(token);
            RenderExtra();
            Say(label.Length == 0 ? "Имя участника сброшено на имя устройства." : "Имя участника сохранено: " + label);
        }, TimeSpan.FromSeconds(25));
    }

    private void RevokeMemberFor(string shareId, ShareMemberDto member)
    {
        if (operation != null || preview || locked) return;
        if (MessageBox.Show(this, $"Отозвать доступ у устройства «{member.Name}»?\nОно перестанет получать вход и аренду, а Vault удалит общий профиль при синхронизации.",
                "Отзыв доступа", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _ = Run("Отзываю доступ…", async token =>
        {
            await sharingClient.RevokeMemberAsync(ShareServer, ShareDevice, shareId, member.DeviceId, token);
            await ReloadSharesAsync(token);
            RenderExtra();
            Say("Доступ участника отозван.");
        }, TimeSpan.FromSeconds(25));
    }

    private void RevokeInviteFor(ShareInviteDto invite)
    {
        if (operation != null || preview || locked) return;
        _ = Run("Отзываю приглашение…", async token =>
        {
            await sharingClient.RevokeInviteAsync(ShareServer, ShareDevice, invite.Id, token);
            lastInviteCodes.Remove(invite.Id);
            await ReloadSharesAsync(token);
            RenderExtra();
            Say("Приглашение отозвано.");
        }, TimeSpan.FromSeconds(25));
    }

    private void CloseShareFor(OwnedShareDto share)
    {
        if (operation != null || preview || locked) return;
        if (MessageBox.Show(this, $"Закрыть общий доступ «{share.Label}» для всех?\nСервер удалит токены, участники потеряют доступ, а локальный профиль останется у тебя.",
                "Закрыть доступ", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _ = Run("Закрываю общий доступ…", async token =>
        {
            await sharingClient.CloseShareAsync(ShareServer, ShareDevice, share.Id, token);
            var local = store.Data.Profiles.FirstOrDefault(p => p.Share?.ShareId == share.Id && p.Share.Incoming == false);
            if (local != null) store.SetShare(local, null);
            await ReloadSharesAsync(token);
            RenderExtra();
            Say("Общий доступ закрыт, токены на сервере удалены.");
        }, TimeSpan.FromSeconds(25));
    }

    private void AcceptInviteFrom(string rawCode)
    {
        if (operation != null || preview || locked) return;
        acceptCodeDraft = rawCode.Trim();
        if (acceptCodeDraft.Length == 0) { Say("Вставь код приглашения.", true); return; }
        _ = Run("Принимаю приглашение…", async token =>
        {
            var accepted = await sharingClient.AcceptInviteAsync(ShareServer, ShareDevice, acceptCodeDraft, token);
            if (accepted.AlreadyOwner)
            {
                await ReloadSharesAsync(token);
                RenderExtra();
                Say("Это твоё собственное приглашение — аккаунт уже есть в Vault.");
                return;
            }
            try
            {
                var lease = await sharingClient.AcquireLeaseAsync(ShareServer, ShareDevice, accepted.ShareId, token);
                await ReloadSharesAsync(token);
                try { InstallSharedLease(lease, sharesSnapshot?.Shared.FirstOrDefault(s => s.ShareId == accepted.ShareId)); }
                catch
                {
                    try { await sharingClient.ReleaseLeaseAsync(ShareServer, ShareDevice, accepted.ShareId, lease.LeaseId, token); } catch (SharingException) { }
                    throw;
                }
                RenderExtra();
                Success("Доступ принят. Аккаунт добавлен в список — нажми «Переключить».");
            }
            catch (SharingException ex) when (ex.Code == "lease_busy")
            {
                await ReloadSharesAsync(token);
                RenderExtra();
                Say($"Доступ принят, но аккаунт сейчас использует {ex.HolderName}. Подключишься, когда он освободится.");
            }
        }, TimeSpan.FromSeconds(40));
    }

    private void ConnectShared(SharedAccessDto remote)
    {
        if (operation != null || preview || locked) return;
        _ = Run("Подключаю общий аккаунт…", async token =>
        {
            try
            {
                var lease = await sharingClient.AcquireLeaseAsync(ShareServer, ShareDevice, remote.ShareId, token);
                await ReloadSharesAsync(token);
                try { InstallSharedLease(lease, sharesSnapshot?.Shared.FirstOrDefault(s => s.ShareId == remote.ShareId)); }
                catch
                {
                    try { await sharingClient.ReleaseLeaseAsync(ShareServer, ShareDevice, remote.ShareId, lease.LeaseId, token); } catch (SharingException) { }
                    throw;
                }
                RenderExtra();
                Success("Вход получен. Нажми «Переключить», чтобы открыть Codex под этим аккаунтом.");
            }
            catch (SharingException ex) when (ex.Code == "lease_busy")
            {
                await ReloadSharesAsync(token);
                RenderExtra();
                throw new InvalidOperationException($"Аккаунт сейчас использует {ex.HolderName}. Попробуй позже.");
            }
        }, TimeSpan.FromSeconds(35));
    }

    private void ReleaseShared(SharedAccessDto remote)
    {
        if (operation != null || preview || locked) return;
        _ = Run("Освобождаю общий аккаунт…", async token =>
        {
            var local = store.Data.Profiles.FirstOrDefault(p => p.Share is { Incoming: true } s && s.ShareId == remote.ShareId);
            if (local?.Share is { Incoming: true, LeaseId: not null } share)
            {
                if (store.ActiveIdentity()?.Id == local.Identity.Id)
                {
                    var live = store.ReadActive();
                    if (live != null && Identity.Read(live).Id == local.Identity.Id) { store.Save(live); local = store.Data.Profiles.First(p => p.Identity.Id == local.Identity.Id); }
                    await PushIncomingAuthAsync(local, token, force: true);
                }
                try { await sharingClient.ReleaseLeaseAsync(ShareServer, ShareDevice, share.ShareId, share.LeaseId, token); } catch (SharingException) { }
                store.ClearLease(local.Identity.Id);
            }
            await ReloadSharesAsync(token);
            RenderExtra();
            Say("Аренда освобождена.");
        }, TimeSpan.FromSeconds(25));
    }

    private void RefreshSharesManual()
    {
        if (operation != null || preview || locked) return;
        _ = Run("Обновляю общие доступы…", async token =>
        {
            await ReloadSharesAsync(token);
            await ApplySharesSnapshotAsync(sharesSnapshot!, token, true);
            RenderExtra();
        }, TimeSpan.FromSeconds(25));
    }

    private void EditShareServer()
    {
        if (preview || locked || operation != null) return;
        var dialog = new Window
        {
            Title = "Сервер общих доступов · Codex Vault", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(560, SystemParameters.WorkArea.Width), SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize, Resources = Resources,
            UseLayoutRounding = true
        };
        var box = new StackPanel { Margin = new Thickness(24, 20, 24, 16) };
        box.Children.Add(Caption("Сервер общих доступов", 22, null, true));
        Note(box, "Адрес твоего HTTPS-сервера. По умолчанию используется развёрнутый сервер Codex Vault. Ключ устройства хранится локально в DPAPI.");
        box.Children.Add(Caption("Адрес сервера", 13, null, true));
        var serverBox = new TextBox { Text = ShareServer, Margin = new Thickness(0, 6, 0, 12) };
        AutomationProperties.SetName(serverBox, "Адрес сервера общих доступов");
        box.Children.Add(serverBox);
        box.Children.Add(Caption("Имя этого устройства", 13, null, true));
        var nameBox = new TextBox { Text = ShareDevice, MaxLength = 64, Margin = new Thickness(0, 6, 0, 12) };
        AutomationProperties.SetName(nameBox, "Имя устройства");
        box.Children.Add(nameBox);
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        var save = new Button { Content = "Сохранить", IsDefault = true, Style = (Style)FindResource("Silver") };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Style = (Style)FindResource("BoardAction"), Margin = new Thickness(0, 0, 9, 0) };
        save.Click += (_, _) =>
        {
            try
            {
                options.SharingServer = SharingClient.NormalizeServer(serverBox.Text);
                options.SharingDeviceName = nameBox.Text.Trim();
            }
            catch (InvalidOperationException ex) { MessageBox.Show(dialog, ex.Message, "Codex Vault"); return; }
            SaveOptions();
            sharesSnapshot = null;
            dialog.DialogResult = true;
        };
        DockPanel.SetDock(save, Dock.Right); buttons.Children.Add(save);
        DockPanel.SetDock(cancel, Dock.Right); buttons.Children.Add(cancel);
        box.Children.Add(buttons);
        dialog.Content = box;
        if (Present(dialog) == true)
        {
            nextShareSync = default;
            Say("Сервер сохранён.");
            if (page == 4) RenderExtra();
        }
    }

    private void RenderSharing()
    {
        if (locked || Extra == null) return;
        Extra.Children.Clear();
        var now = DateTimeOffset.UtcNow;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var refresh = PageAction("Обновить", RefreshSharesManual, false, true);
        DockPanel.SetDock(refresh, Dock.Right); header.Children.Add(refresh);
        var settings = PageAction("Сервер…", EditShareServer, false, true);
        DockPanel.SetDock(settings, Dock.Right); header.Children.Add(settings);
        var titles = new StackPanel();
        var contacts = PageAction("Ники", OpenContactNotes, false, true);
        contacts.ToolTip = options.Private ? "Список скрыт в режиме приватности" : "Личные заметки на этом компьютере";
        contacts.IsEnabled = !options.Private;
        DockPanel.SetDock(contacts, Dock.Right); header.Children.Add(contacts);
        titles.Children.Add(Caption(T("Поделиться"), 27, null, true));
        var status = !string.IsNullOrEmpty(sharingError) ? "Обновление не удалось" :
            sharesSnapshot == null ? "Обновляем список…" :
            $"Входящие   {sharesSnapshot.Shared.Count(s=>s.State=="active")}      ·      Мои   {sharesSnapshot.Owned.Count(s=>s.State=="active")}";
        var sub = Caption(status, 13, Subtle);
        sub.TextTrimming = TextTrimming.CharacterEllipsis;
        titles.Children.Add(sub);
        header.Children.Add(titles);
        header.Margin = new Thickness(0);
        var banner = Tile(header, new Thickness(18));
        banner.Margin = new Thickness(0,0,0,16);
        Extra.Children.Add(banner);

        if (!string.IsNullOrEmpty(sharingError))
        {
            var err = Caption(sharingError, 13, Brushes.PeachPuff);
            err.TextWrapping = TextWrapping.Wrap; err.Margin = new Thickness(4, 0, 4, 12);
            Extra.Children.Add(err);
        }

        // Accept invitation
        var accept = GroupPanel(Extra, "Принять приглашение");
        Note(accept, "Вставь код вида cv1_… или ссылку vaultshare://invite/…, которую прислал владелец. После принятия Vault сразу получит вход и добавит аккаунт в список.");
        var acceptRow = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
        TextBox acceptBox = null!;
        var acceptButton = PageAction("Принять", () => AcceptInviteFrom(acceptBox.Text), true, true);
        DockPanel.SetDock(acceptButton, Dock.Right); acceptRow.Children.Add(acceptButton);
        acceptBox = new TextBox { Text = acceptCodeDraft, Height = 36, Margin = new Thickness(0, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(acceptBox, "Код приглашения");
        acceptBox.TextChanged += (_, _) => acceptCodeDraft = acceptBox.Text;
        acceptRow.Children.Add(acceptBox);
        accept.Children.Add(acceptRow);

        // Shared with me
        var sharedPanel = GroupPanel(Extra, "Со мной поделились");
        var sharedRows = sharesSnapshot?.Shared.Where(s => s.State == "active").ToList() ?? [];
        if (sharesSnapshot == null) Note(sharedPanel, "Подключение к серверу…");
        else if (sharedRows.Count == 0) Note(sharedPanel, "Пока никто не поделился аккаунтом. Прими приглашение выше.");
        foreach (var s in sharedRows)
        {
            var line = new DockPanel { Margin = new Thickness(0, 6, 0, 8) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);
            var isActiveProfile = store.Data.Profiles.FirstOrDefault(p => p.Share is { Incoming: true } sh && sh.ShareId == s.ShareId)?.Identity.Id == activeId;
            if (s.State == "active")
            {
                if (s.Lease == null || s.Lease.ExpiresAt <= now.ToUnixTimeSeconds())
                {
                    var btn = PageAction("Подключить", () => ConnectShared(s), true, true);
                    actions.Children.Add(btn);
                }
                else if (s.Lease.Mine)
                {
                    if (!isActiveProfile)
                    {
                        var release = PageAction("Освободить", () => ReleaseShared(s), false, true);
                        actions.Children.Add(release);
                    }
                }
            }
            line.Children.Add(actions);
            var avatar = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Margin = new Thickness(0, 0, 11, 0),
                Background = VaultArt.Paint("2A2F33"), BorderBrush = VaultArt.Paint("4EFFFFFF"), BorderThickness = new Thickness(1) };
            avatar.Child = new TextBlock { Text = InitialFor(options.Private ? "?" : s.Label), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(avatar);
            var info = new StackPanel();
            var name = options.Private ? "Общий аккаунт" : s.Label;
            var title = Caption(name + (s.Plan.Length > 0 ? "  ·  " + s.Plan.ToUpperInvariant() : ""), 15, null, true);
            info.Children.Add(title);
            string stateText = s.State != "active" ? "Доступ отозван" : "Владелец: " + s.OwnerName + "   ·   " + LeaseState(s.Lease, now);
            if (s.State == "active" && s.Lease is { Mine: true } && isActiveProfile) stateText += "   ·   активен в Codex";
            info.Children.Add(Caption(stateText, 12.5, s.State == "active" ? Subtle : Brushes.PeachPuff));
            if (s.Lease is { Mine: true } && s.Lease.ExpiresAt > now.ToUnixTimeSeconds())
                info.Children.Add(Caption("Аренда до " + ShortTime(s.Lease.ExpiresAt) + " · продлевается автоматически, пока Vault открыт", 12, Subtle));
            line.Children.Add(info);
            sharedPanel.Children.Add(new Border { Child = line, BorderBrush = VaultArt.Paint("2C2C2C"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 7, 0, 2) });
        }

        // Owned shares
        var ownedPanel = GroupPanel(Extra, "Мои доступы");
        var ownedRows = (sharesSnapshot?.Owned ?? []).Where(o => o.State == "active").ToList();
        if (sharesSnapshot == null) Note(ownedPanel, "Подключение к серверу…");
        else if (ownedRows.Count == 0) Note(ownedPanel, "Ты ещё не делился аккаунтами. Открой профиль и нажми «Поделиться».");
        foreach (var o in ownedRows)
        {
            var block = new StackPanel { Margin = new Thickness(0, 6, 0, 12) };
            var head = new DockPanel();
            var actions = new WrapPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actions, Dock.Right);
            actions.Children.Add(PageAction("Новый код", () => CreateInviteFor(o), true, true));
            var close = PageAction("Закрыть доступ", () => CloseShareFor(o), false, true);
            close.Foreground = Brushes.LightSalmon; actions.Children.Add(close);
            head.Children.Add(actions);
            var titleStack = new StackPanel();
            var label = options.Private ? "Аккаунт" : o.Label;
            titleStack.Children.Add(Caption(label + (o.Plan.Length > 0 ? "  ·  " + o.Plan.ToUpperInvariant() : ""), 16, null, true));
            var details = options.Private || o.Email.Length == 0 ? "Общий доступ активен" : o.Email;
            titleStack.Children.Add(Caption(details + "   ·   " + (o.Lease != null && o.Lease.ExpiresAt > now.ToUnixTimeSeconds() ? "сейчас использует " + LeaseState(o.Lease, now) : "никто не использует"), 12.5, Subtle));
            head.Children.Add(titleStack);
            block.Children.Add(head);

            var code = o.Invites.Select(i => lastInviteCodes.GetValueOrDefault(i.Id)).FirstOrDefault(c => !string.IsNullOrEmpty(c));
            if (code != null)
            {
                var codeRow = new DockPanel { Margin = new Thickness(0, 9, 0, 2) };
                var copy = PageAction("Копировать", () => { try { Clipboard.SetText(code); Say("Код приглашения скопирован."); } catch (System.Runtime.InteropServices.COMException) { Say("Буфер обмена занят.", true); } }, false, true);
                DockPanel.SetDock(copy, Dock.Right); codeRow.Children.Add(copy);
                var codeLabel = Caption(code, 13, Accent, true); codeLabel.TextTrimming = TextTrimming.CharacterEllipsis; codeLabel.ToolTip = code;
                codeRow.Children.Add(codeLabel);
                block.Children.Add(codeRow);
            }
            else Note(block, "Коды приглашений показываются один раз при создании. Нажми «Новый код», чтобы получить новый.");

            foreach (var m in o.Members.Where(m => m.State == "active"))
            {
                var row = new DockPanel { Margin = new Thickness(0, 5, 0, 2) };
                var memberActions = new StackPanel { Orientation = Orientation.Horizontal };
                memberActions.Children.Add(PageAction("Переименовать", () => RenameMemberFor(o.Id, m), false, true));
                var revoke = PageAction("Отозвать", () => RevokeMemberFor(o.Id, m), false, true);
                revoke.Foreground = Brushes.LightSalmon;
                memberActions.Children.Add(revoke);
                DockPanel.SetDock(memberActions, Dock.Right); row.Children.Add(memberActions);
                string custom = (m.Label ?? "").Trim();
                string caption = custom.Length > 0
                    ? "Участник: " + custom + (m.Name.Length > 0 && !string.Equals(custom, m.Name, StringComparison.OrdinalIgnoreCase) ? "  ·  устройство: " + m.Name : "")
                    : "Участник: " + (m.Name.Length > 0 ? m.Name : m.DeviceId);
                row.Children.Add(Caption(caption + "   ·   с " + ShortTime(m.JoinedAt), 13.5));
                block.Children.Add(row);
            }
            var activeInvites = o.Invites.Where(i => i.State == "active").ToList();
            foreach (var inv in activeInvites)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 1) };
                var revoke = PageAction("Отозвать код", () => RevokeInviteFor(inv), false, true);
                DockPanel.SetDock(revoke, Dock.Right); row.Children.Add(revoke);
                row.Children.Add(Caption($"Приглашение: до {ShortTime(inv.ExpiresAt)} · использовано {inv.Uses}/{inv.MaxUses}", 12.5, Subtle));
                block.Children.Add(row);
            }
            if (activeInvites.Count == 0 && o.Members.All(m => m.State != "active") && code == null)
                Note(block, "Активных кодов и участников нет.");
            block.Children.Add(new Border { BorderBrush = VaultArt.Paint("2C2C2C"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 8, 0, 0) });
            ownedPanel.Children.Add(block);
        }

        var footer = Caption("Отзыв в Vault останавливает выдачу входа и удаляет общий профиль у участника при синхронизации. Уже выданный access-токен может работать до истечения срока; для полного отзыва владелец может выйти из всех устройств в ChatGPT.", 12.5, Subtle);
        footer.TextWrapping = TextWrapping.Wrap; footer.Margin = new Thickness(6, 0, 6, 20);
        Extra.Children.Add(footer);
    }
}
