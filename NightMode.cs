using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private readonly NightWatch night=new();
    private bool nightVisited;
    private Button? nightStart;
    private TextBlock? nightCount;
    private Action? nightPreviewOpen;
    private bool pilotSwitching,pilotNeedsContinue;
    private string? pilotPendingReason;
    private DateTimeOffset pilotWaitNext,pilotNextActiveCheck;

    // Preview-only hooks so verification can exercise auto-switching and continuation
    // without starting Codex or sending real keyboard input.
    internal Func<IReadOnlyList<string>,CancellationToken,Task>? pilotRefreshHook;
    internal Func<string,string,PilotChat?,CancellationToken,Task>? pilotSwitchHook;
    internal Func<PilotChat?>? pilotChatHook;

    private void NightClick(object sender,RoutedEventArgs e)=>OpenExtra(5);
    private IEnumerable<Profile> NightProfiles()=>store.Data.Profiles.Where(p=>p.Share?.Incoming!=true);
    private void NightNotice(string text)
    {
        if(preview)RememberNotice("Автопилот",text);
        else Notify("Автопилот",text);
    }
    private void RenderIfPilotPage(){if(page==5 && !locked)RenderExtra();}
    private void SetPilotTooltip()=>NightTab.ToolTip=night.Running
        ?night.Until==null?"Автопилот работает без ограничения времени":$"Автопилот работает до {night.Until:dd.MM HH:mm}"
        :"Автопилот";
    private void ResetPilotState()
    {
        pilotNeedsContinue=false;
        pilotPendingReason=null;
        pilotWaitNext=default;
        night.WaitingReset=false;
        night.WaitNote=null;
    }
    private string PilotText=>PilotTextFor(nightDraft);
    private string PilotLabel(Profile? profile)=>profile==null?"Текущий аккаунт":NameFor(profile);

    private static string PilotFailureText(Exception ex)=>ex is InvalidOperationException or InvalidDataException or IOException
        ?ex.Message:"не удалось переключить аккаунт или отправить продолжение.";

    // Called from Report after every fresh quota reading. While autopilot runs, ordinary
    // threshold and recovery notifications for the selected profiles are replaced by
    // the automatic switch (or by waiting for a reset).
    private bool NightReading(string id,QuotaSnapshot next)
    {
        if(!night.Running || !night.Selected.Contains(id))return false;
        if(!locked && id==store.ActiveIdentity()?.Id &&
           NightWatch.Exhausted(next,DateTimeOffset.Now,TimeSpan.FromMinutes(3),out var reason))
        {
            pilotPendingReason=reason;
            pilotNeedsContinue=true;
        }
        return true;
    }

    private void StopNight(DateTimeOffset now,string reason,bool notify=true)
    {
        if(!night.Stop(now,reason))return;
        if(pilotSwitching)operation?.Cancel();
        ResetPilotState();
        NightIcon.ClearValue(TextBlock.ForegroundProperty);
        NightTab.ToolTip="Автопилот";
        if(notify)NightNotice(reason);
        if(page==5 && !locked)RenderExtra();
    }

    private void NightTick(DateTimeOffset now)
    {
        if(!night.Running || locked)return;
        if(now>=night.Until){StopNight(now,"Время автопилота истекло.");return;}
        var profiles=NightProfiles().ToList();
        night.Retain(profiles.Select(p=>p.Identity.Id));
        if(night.Selected.Count==0){StopNight(now,"Выбранных профилей больше нет.");return;}
        if(now>=night.NextReview)
        {
            night.Reviewed(now);
            if(page==5 && IsVisible && !mini&&!preview)RenderExtra();
        }
        PilotTick(now);
    }

    private bool PilotAnyAvailable(DateTimeOffset now)
    {
        foreach(var p in NightProfiles())
            if(night.Selected.Contains(p.Identity.Id) && NightWatch.Available(p.Quotas,now))return true;
        return false;
    }

    private void PilotTick(DateTimeOffset now)
    {
        if(!night.Running || locked || preview)return;
        if(operation!=null || pendingCheck!=null || pilotSwitching)return;
        var active=store.ActiveIdentity()?.Id;
        var activeProfile=active==null?null:store.Data.Profiles.FirstOrDefault(p=>p.Identity.Id==active);

        if(active==null || activeProfile==null || !night.Selected.Contains(active))
        {
            // The starting account is not part of the selection: switch to the first
            // available selected account before monitoring begins.
            if(now<pilotWaitNext)return;
            if(!PilotAnyAvailable(now))return;
            BeginPilotStart();
            return;
        }

        bool exhausted=NightWatch.Exhausted(activeProfile.Quotas,now,TimeSpan.FromMinutes(3),out var reason);
        if(!exhausted && pilotPendingReason!=null)
        {
            pilotPendingReason=null;
            exhausted=NightWatch.Exhausted(activeProfile.Quotas,now,TimeSpan.FromMinutes(3),out reason);
        }
        if(exhausted)
        {
            pilotPendingReason=null;
            pilotNeedsContinue=true;
            if(now<pilotWaitNext)return;
            if(night.WaitingReset && !PilotAnyAvailable(now))return;
            BeginPilotSwitch(active,reason);
            return;
        }

        if(pilotNeedsContinue && night.WaitingReset)
        {
            if(now>=pilotWaitNext && PilotAnyAvailable(now))BeginPilotSwitch(active,"лимит сброшен");
            return;
        }

        if(pilotNeedsContinue)
        {
            // The switch has already changed the active login (or the window reset), but the
            // launch or continuation delivery did not finish yet: open Codex and send it now.
            if(NightWatch.Available(activeProfile.Quotas,now))
            {
                if(now>=pilotWaitNext)BeginPilotContinue();
                return;
            }
            // The quota check failed after exhaustion was flagged. Force a fresh active
            // check soon instead of waiting for the regular five-minute schedule.
            if(now>=pilotNextActiveCheck && schedule.PauseUntil<=DateTimeOffset.UtcNow)
            {
                pilotNextActiveCheck=now.AddSeconds(55);
                pendingCheck=BackgroundCheck(active);
            }
        }
    }

    private void BeginPilotContinue()
    {
        if(operation!=null || pendingCheck!=null || pilotSwitching || locked || !night.Running)return;
        var timeout=TimeSpan.FromSeconds(120);
        _ = Run("Автопилот: открываю Codex и отправляю продолжение…",async token=>
        {
            pilotSwitching=true;
            try
            {
                var active=store.ActiveIdentity()?.Id;
                var profile=NightProfiles().FirstOrDefault(p=>p.Identity.Id==active);
                if(profile==null || !night.Selected.Contains(profile.Identity.Id))
                {
                    pilotWaitNext=DateTimeOffset.Now.AddSeconds(15);
                    return;
                }
                PilotChat? chat=pilotChatHook!=null?pilotChatHook():CodexChat.LatestRollout(CodexClient.Home);
                if(chat!=null && !preview && !File.Exists(chat.RolloutPath))chat=null;
                night.Log(DateTimeOffset.Now,$"Продолжаю на {PilotLabel(profile)} · открываю чат и отправляю продолжение…");
                RenderIfPilotPage();
                if(preview)
                {
                    if(pilotSwitchHook!=null)await pilotSwitchHook(profile.Identity.Id,PilotText,chat,token);
                }
                else
                {
                    await PilotRestartAsync(profile,true,token);
                    Say("Автопилот: открываю чат и отправляю продолжение…");
                    if(!await SendPilotContinuationAsync(chat,PilotText,token))
                        throw new InvalidOperationException("Не удалось подтвердить отправку продолжения в Codex. Проверь чат и отправь вручную или перезапусти автопилот.");
                }
                pilotNeedsContinue=false;pilotWaitNext=default;pilotNextActiveCheck=DateTimeOffset.UtcNow;
                night.Log(DateTimeOffset.Now,$"{PilotLabel(profile)} · продолжение отправлено в Codex.");
                NightNotice($"{PilotLabel(profile)} · продолжаю задачу.");
                RenderIfPilotPage();
            }
            catch(OperationCanceledException)
            {
                if(night.Running)StopNight(DateTimeOffset.Now,"Автопилот остановлен: операция заняла слишком много времени.");
                throw;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                pilotWaitNext=DateTimeOffset.Now.AddSeconds(30);
                string why=PilotFailureText(ex);
                night.Log(DateTimeOffset.Now,"Автопилот: "+why);
                NightNotice("Автопилот: "+why);
                RenderIfPilotPage();
                throw new InvalidOperationException(why,ex);
            }
            finally{pilotSwitching=false;RenderIfPilotPage();}
        },timeout);
    }

    private void BeginPilotStart()
    {
        if(operation!=null || pendingCheck!=null || pilotSwitching || locked || !night.Running)return;
        var timeout=TimeSpan.FromSeconds(160+night.Selected.Count*25);
        _ = Run("Автопилот: выбираю аккаунт для старта…",async token=>
        {
            pilotSwitching=true;
            try{await PilotStartCoreAsync(token);}
            catch(OperationCanceledException)
            {
                if(night.Running)StopNight(DateTimeOffset.Now,"Автопилот остановлен: операция заняла слишком много времени.");
                throw;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                pilotWaitNext=DateTimeOffset.Now.AddSeconds(45);
                string why=PilotFailureText(ex);
                night.Log(DateTimeOffset.Now,"Автопилот: "+why);
                NightNotice("Автопилот: "+why);
                RenderIfPilotPage();
                throw new InvalidOperationException(why,ex);
            }
            finally{pilotSwitching=false;RenderIfPilotPage();}
        },timeout);
    }

    private async Task PilotStartCoreAsync(CancellationToken token)
    {
        var now=DateTimeOffset.Now;
        var active=store.ActiveIdentity()?.Id;
        var profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        if(profiles.Count==0){StopNight(now,"Выбранных профилей больше нет.");return;}
        await PilotRefreshQuotasAsync(profiles,active,token);
        profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        var order=profiles.Select(p=>(p.Identity.Id,(QuotaSnapshot?)p.Quotas)).ToList();
        // Like the quota rotation, start with the next available selected account after
        // the current one, so pressing «Начать» switches the account right away when
        // another selected profile is available.
        var nextId=NightWatch.NextAvailable(order,active,DateTimeOffset.Now);
        var target=nextId==null?null:profiles.First(p=>p.Identity.Id==nextId);
        if(preview)
        {
            if(target!=null && target.Identity.Id!=active && pilotSwitchHook!=null)
                await pilotSwitchHook(target.Identity.Id,"",null,token);
            return;
        }
        if(target==null)
        {
            string note="Нет доступных выбранных аккаунтов: все упёрлись в лимит.";
            if(NightWatch.NearestReset(order,DateTimeOffset.Now) is {} nearest)
            {
                var owner=profiles.FirstOrDefault(p=>p.Identity.Id==nearest.Id);
                note+=$" Ближайший сброс: {PilotLabel(owner)} в {nearest.At.LocalDateTime:HH:mm}.";
            }
            StopNight(now,note+" Запустите автопилот после сброса.");
            return;
        }
        bool sameAccount=target.Identity.Id==active;
        if(sameAccount)
        {
            night.Log(now,$"Старт · других доступных аккаунтов нет, остаюсь на {PilotLabel(target)}. Открываю Codex…");
            try{WindowsDesktop.Open();}
            catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {night.Log(now,"Не удалось открыть Codex. Запустите его вручную.");}
        }
        else
        {
            night.Log(now,$"Старт · переключаю вход на {PilotLabel(target)}…");
            await PilotRestartAsync(target,false,token);
        }
        night.WaitingReset=false;night.WaitNote=null;pilotNeedsContinue=false;
        night.Log(DateTimeOffset.Now,$"Активный аккаунт: {PilotLabel(target)}. Напишите задачу в Codex.");
        pilotNextActiveCheck=DateTimeOffset.UtcNow;
        RenderIfPilotPage();
    }

    private void BeginPilotSwitch(string activeId,string reason)
    {
        if(operation!=null || pendingCheck!=null || pilotSwitching || locked || !night.Running)return;
        var timeout=TimeSpan.FromSeconds(180+night.Selected.Count*25);
        _ = Run("Автопилот: проверяю лимиты выбранных аккаунтов…",async token=>
        {
            pilotSwitching=true;
            try{await PilotSwitchCoreAsync(activeId,reason,token);}
            catch(OperationCanceledException)
            {
                if(night.Running)StopNight(DateTimeOffset.Now,"Автопилот остановлен: операция заняла слишком много времени.");
                throw;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                pilotWaitNext=DateTimeOffset.Now.AddSeconds(45);
                string why=PilotFailureText(ex);
                night.Log(DateTimeOffset.Now,"Автопилот: "+why);
                NightNotice("Автопилот: "+why);
                RenderIfPilotPage();
                throw new InvalidOperationException(why,ex);
            }
            finally{pilotSwitching=false;RenderIfPilotPage();}
        },timeout);
    }

    private async Task PilotRefreshQuotasAsync(List<Profile> profiles,string? currentActive,CancellationToken token)
    {
        if(preview)
        {
            if(pilotRefreshHook!=null)await pilotRefreshHook(profiles.Select(p=>p.Identity.Id).ToList(),token);
            return;
        }
        foreach(var p in profiles.Where(p=>p.Identity.Id!=currentActive))
        {
            token.ThrowIfCancellationRequested();
            if(schedule.PauseUntil>DateTimeOffset.UtcNow)break;
            using var cts=CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(18));
            try{await CheckAccount(p.Identity.Id,cts.Token);}
            catch(Exception ex) when(ex is not OutOfMemoryException && !token.IsCancellationRequested){}
        }
        token.ThrowIfCancellationRequested();
    }

    internal async Task<bool> PilotSwitchCoreAsync(string? currentActiveId,string reason,CancellationToken token)
    {
        var now=DateTimeOffset.Now;
        var profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        if(profiles.Count==0){StopNight(now,"Выбранных профилей больше нет.");return false;}

        await PilotRefreshQuotasAsync(profiles,currentActiveId,token);

        profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        var order=profiles.Select(p=>(p.Identity.Id,(QuotaSnapshot?)p.Quotas)).ToList();
        var after=DateTimeOffset.Now;
        var nextId=NightWatch.NextAvailable(order,currentActiveId,after);
        if(nextId==null)
        {
            string note="Все выбранные аккаунты упёрлись в лимит.";
            if(NightWatch.NearestReset(order,after) is {} nearest)
            {
                var owner=profiles.FirstOrDefault(p=>p.Identity.Id==nearest.Id);
                note+=$" Ближайший сброс: {PilotLabel(owner)} в {nearest.At.LocalDateTime:HH:mm}.";
            }
            note+=" Жду сброс и проверяю снова.";
            bool first=!night.WaitingReset;
            night.WaitingReset=true;
            night.WaitNote=note;
            pilotWaitNext=after.AddSeconds(60);
            if(first)
            {
                night.Log(after,note);
                NightNotice(note);
            }
            RenderIfPilotPage();
            return false;
        }

        var target=profiles.First(p=>p.Identity.Id==nextId);
        var current=profiles.FirstOrDefault(p=>p.Identity.Id==currentActiveId);
        bool sameAccount=nextId==currentActiveId;
        night.WaitingReset=false;
        night.WaitNote=null;
        PilotChat? chat=pilotChatHook!=null?pilotChatHook():CodexChat.LatestRollout(CodexClient.Home);
        if(chat!=null && !preview && !File.Exists(chat.RolloutPath))chat=null;

        if(sameAccount)
            night.Log(after,$"Лимит сброшен · {PilotLabel(target)}. Открываю чат и отправляю продолжение…");
        else if(reason=="лимит сброшен")
            night.Log(after,$"Лимит сброшен · {PilotLabel(current)} → {PilotLabel(target)}. Переключаю и отправляю продолжение…");
        else
            night.Log(after,$"{PilotLabel(current)} · лимит исчерпан ({reason}). Переключаю на {PilotLabel(target)} и отправляю продолжение…");
        RenderIfPilotPage();

        if(preview)
        {
            if(pilotSwitchHook!=null)await pilotSwitchHook(nextId,PilotText,chat,token);
        }
        else
        {
            await PilotRestartAsync(target,sameAccount,token);
            Say("Автопилот: открываю чат и отправляю продолжение…");
            if(!await SendPilotContinuationAsync(chat,PilotText,token))
                throw new InvalidOperationException("Не удалось подтвердить отправку продолжения в Codex. Проверь чат и отправь вручную или перезапусти автопилот.");
        }

        pilotNeedsContinue=false;
        pilotWaitNext=default;
        pilotNextActiveCheck=DateTimeOffset.UtcNow;
        var done=DateTimeOffset.Now;
        night.Log(done,sameAccount
            ?$"{PilotLabel(target)} · лимит сброшен, продолжение отправлено в Codex."
            :$"{PilotLabel(target)} · вход переключён, продолжение отправлено в Codex.");
        NightNotice(sameAccount?$"{PilotLabel(target)} · лимит сброшен, продолжаю задачу.":$"{PilotLabel(target)} · аккаунт переключён, продолжаю задачу.");
        RenderIfPilotPage();
        return true;
    }

    private async Task PilotRestartAsync(Profile target,bool sameAccount,CancellationToken token)
    {
        var initial=WindowsDesktop.Read();
        string? applied=null;
        void Apply(){if(!sameAccount)store.Switch(target);applied=store.ActiveIdentity()?.Id;}
        try
        {
            initial=await DesktopRestart.Reveal(initial,WindowsDesktop.Read,WindowsDesktop.Open,token);
            var close=WindowsDesktop.Capture(initial.Roots,out var handles);
            try
            {
                await DesktopRestart.Run(initial,WindowsDesktop.Read,close,Apply,WindowsDesktop.Open,true,
                    msg=>Say("Автопилот: "+msg),token);
            }
            finally{foreach(var p in handles)p.Dispose();}
        }
        catch(Exception ex) when(ex is ArgumentException or System.ComponentModel.Win32Exception)
        {throw new InvalidOperationException("Не удалось закрыть окно Codex. Проверь открытые окна и повтори.");}
        nextLocal=default;
        if(applied!=target.Identity.Id || store.ActiveIdentity()?.Id!=target.Identity.Id)
            throw new InvalidOperationException("После перезапуска Codex активный профиль не совпал с выбранным.");
        schedule.Reset(target.Identity.Id);
        Refresh();
    }

    private static IntPtr PilotCodexWindow()
    {
        foreach(var id in WindowsDesktop.Read().Roots)
        {
            try
            {
                using var p=System.Diagnostics.Process.GetProcessById(id);
                if(p.MainWindowHandle!=IntPtr.Zero)return p.MainWindowHandle;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException){}
        }
        return IntPtr.Zero;
    }

    private async Task<bool> SendPilotContinuationAsync(PilotChat? chat,string text,CancellationToken token)
    {
        if(preview)return true;
        for(int attempt=0;attempt<4;attempt++)
        {
            token.ThrowIfCancellationRequested();
            var hwnd=PilotCodexWindow();
            if(hwnd==IntPtr.Zero){await Task.Delay(800,token);continue;}
            if(attempt==0)await Task.Delay(3200,token);
            CodexInput.Focus(hwnd);
            await Task.Delay(250,token);
            if(CodexInput.WindowRect(hwnd,out int left,out int top,out int right,out int bottom))
                CodexInput.Click(left+(right-left)/2,top+(int)((bottom-top)*0.935));
            await Task.Delay(320,token);
            if(!await CodexInput.SetClipboardTextAsync(text,token))continue;
            CodexInput.Chord(0x11,0x41); // Ctrl+A replaces any draft in the composer
            await Task.Delay(90,token);
            CodexInput.Chord(0x11,0x56); // Ctrl+V
            await Task.Delay(450,token);
            CodexInput.Tap(0x0D);        // Enter sends the message
            if(chat==null)return true;   // nothing to verify against; the input was delivered
            var deadline=DateTimeOffset.UtcNow.AddSeconds(7);
            while(DateTimeOffset.UtcNow<deadline)
            {
                await Task.Delay(350,token);
                if(CodexChat.HasUserMessageSince(chat.RolloutPath,chat.Offset))return true;
            }
        }
        return false;
    }

    private void StartNight()
    {
        if(locked || night.Running || operation!=null)return;
        night.Retain(NightProfiles().Select(p=>p.Identity.Id));
        if(night.Selected.Count==0){RenderExtra();return;}
        var now=DateTimeOffset.Now;
        if(!night.Begin(now))return;
        ResetPilotState();
        NightIcon.SetResourceReference(TextBlock.ForegroundProperty,"Mint");
        SetPilotTooltip();
        pilotNextActiveCheck=DateTimeOffset.UtcNow;
        if(preview){nightPreviewOpen?.Invoke();RenderExtra();return;}
        RenderExtra();
        BeginPilotStart();
    }

    private void NightSelection()
    {
        if(nightCount!=null)nightCount.Text=$"Выбрано  {night.Selected.Count} из {NightProfiles().Count()}";
        if(nightStart!=null)nightStart.IsEnabled=night.Selected.Count>0 && operation==null;
    }

    private void RenderNight()
    {
        var profiles=NightProfiles().ToList();
        bool running=night.Running;
        if(!running)night.Retain(profiles.Select(p=>p.Identity.Id));
        if(!nightVisited && profiles.Count>0)
        {
            nightVisited=true;
            if(activeId!=null && profiles.Any(p=>p.Identity.Id==activeId))night.Selected.Add(activeId);
        }

        bool narrow=ActualWidth<1140;
        var hero=new Grid();
        hero.Children.Add(new NightSky{IsHitTestVisible=false});
        var intro=new StackPanel{Margin=new Thickness(narrow?20:28,22,narrow?166:264,24)};
        var now=DateTimeOffset.Now;
        var until=running?night.Until:night.Minutes==0?(DateTimeOffset?)null:now.AddMinutes(night.Minutes);
        var ends=until is {} at?"До "+at.LocalDateTime.ToString(at.LocalDateTime.Date==DateTime.Today?"HH:mm":"dd.MM в HH:mm"):"До ручной остановки";
        intro.Children.Add(Caption(running?"●   АВТОПИЛОТ РАБОТАЕТ":"БЕЗ ОСТАНОВОК НА ЛИМИТАХ",12,Green,true));
        var title=Caption("Автопилот",narrow?29:34,Brushes.White,true);
        title.Margin=new Thickness(0,4,0,6);intro.Children.Add(title);
        void Explain(string value,Brush color,int gap)
        {
            var line=Caption(value,14.5,color);
            line.TextWrapping=TextWrapping.Wrap;line.LineHeight=21;line.MaxWidth=654;
            line.HorizontalAlignment=HorizontalAlignment.Left;line.Margin=new Thickness(0,gap,0,0);
            intro.Children.Add(line);
        }
        if(running)
        {
            Explain("Следит за лимитом активного аккаунта. Когда лимит закончится, Vault сам переключит вход, снова откроет тот же чат в Codex и отправит продолжение — задача не остановится.",Brushes.White,0);
            Explain("Ход работы виден в журнале ниже. Vault можно свернуть в трей; компьютер и Codex должны оставаться включёнными, Windows — разблокированной, а Vault — открытым.",VaultArt.Paint("C1D4D9"),7);
            if(night.WaitingReset)
                Explain(night.WaitNote??"Все выбранные аккаунты упёрлись в лимит. Жду сброс.",Brushes.Wheat,8);
        }
        else
        {
            Explain("Автопилот сам продолжает задачу в Codex, когда на активном аккаунте заканчивается лимит. Выберите аккаунты и время и нажмите «Начать» — Vault сразу переключится на следующий доступный выбранный аккаунт и откроет Codex, напишите задачу как обычно.",Brushes.White,0);
            Explain("Когда лимит закончится, Vault закроет Codex, войдёт в следующий выбранный аккаунт, снова откроет тот же чат и отправит в него продолжение (по умолчанию «Продолжи»). Когда аккаунты закончатся, автопилот дождётся ближайшего сброса лимита и продолжит. Если доступного следующего аккаунта нет, Vault останется на текущем.",VaultArt.Paint("C1D4D9"),7);
            Explain("Vault можно свернуть в трей. Компьютер и Codex должны оставаться включёнными, Windows — разблокированной (не блокируйте экран и отключите спящий режим). Не переключайте аккаунты вручную во время работы автопилота.",VaultArt.Paint("C1D4D9"),5);
        }
        var controls=new WrapPanel{Margin=new Thickness(0,18,0,0)};
        if(running)
        {
            nightStart=null;
            var stop=PageAction("Остановить",()=>StopNight(DateTimeOffset.Now,"Автопилот остановлен вручную.",false));
            stop.ToolTip="Завершить автопилот и оставить Codex открытым";stop.Margin=new Thickness(0,0,15,0);
            controls.Children.Add(stop);
            var clock=Caption(until is {} endAt?ends+"   ·   осталось "+NightWatch.Duration(Math.Max(1,(int)Math.Ceiling((endAt-now).TotalMinutes))):ends,14,Green,true);
            clock.Height=40;controls.Children.Add(clock);
        }
        else
        {
            void Pick(string label,int minutes,bool chosen)
            {
                var choice=PageAction(label,()=>{
                    if(minutes<0)ChooseNightDuration();
                    else SetNightDuration(minutes);
                },false,true);
                choice.Margin=new Thickness(0,0,6,6);
                if(chosen){choice.BorderBrush=Green;choice.Foreground=Green;choice.Background=VaultArt.Paint("183430");}
                AutomationProperties.SetName(choice,label+(chosen?", выбрано":""));
                controls.Children.Add(choice);
            }
            foreach(var minutes in new[]{240,480,720})Pick(NightWatch.Duration(minutes),minutes,night.Minutes==minutes);
            bool custom=night.Minutes is not (240 or 480 or 720 or 0);
            Pick(custom?NightWatch.Duration(night.Minutes)+"  ✎":"Своё время…",-1,custom);
            Pick("Без ограничения",0,night.Minutes==0);
            intro.Children.Add(controls);
            controls=new WrapPanel{Margin=new Thickness(0,8,0,0)};
            nightStart=PageAction("Начать  ↗",StartNight,true);
            nightStart.ToolTip="Переключиться на следующий выбранный аккаунт, открыть Codex и включить автопилот";
            controls.Children.Add(nightStart);
            nightStart.Margin=new Thickness(0);
            var end=Caption(ends,13,Brushes.LightGray);
            end.Margin=new Thickness(14,0,0,0);end.Height=40;controls.Children.Add(end);
        }
        intro.Children.Add(controls);
        hero.Children.Add(intro);
        Extra.Children.Add(hero);
        string timing=options.Minutes==1?"Лимит активного аккаунта проверяется раз в минуту":$"Лимит активного аккаунта проверяется раз в минуту · остальные профили — раз в {options.Minutes} мин";
        var info=Caption(timing+"  ·  Кнопка «Остановить» завершает автопилот и оставляет Codex открытым.",13,Subtle);
        info.TextWrapping=TextWrapping.Wrap;info.Margin=new Thickness(2,12,0,0);Extra.Children.Add(info);
        if(options.Quiet || !options.Alerts)
        {
            var quiet=Caption(!options.Alerts?"Всплывающие уведомления отключены. События доступны по колокольчику.":
                options.QuietFrom==options.QuietUntil?"Тихие часы не заданы.":$"С {options.QuietFrom:00}:00 до {options.QuietUntil:00}:00 события видны только в центре уведомлений.",13,Brushes.Wheat);
            quiet.TextWrapping=TextWrapping.Wrap;quiet.Margin=new Thickness(2,4,0,0);Extra.Children.Add(quiet);
        }

        Extra.Children.Add(NightDraftCard());
        var body=new Grid();
        bool split=ActualWidth>=1320 && night.Events.Count>0;
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(split?330:0)});
        var section=new StackPanel();
        var header=new DockPanel{Margin=new Thickness(1,21,0,12)};
        if(!running && profiles.Count>0)
        {
            void SelectAll(bool all)
            {
                night.Selected.Clear();
                if(all)night.Selected.UnionWith(profiles.Select(p=>p.Identity.Id));
                RenderExtra();
            }
            foreach(var button in new[]{PageAction("Снять выбор",()=>SelectAll(false),false,true),PageAction("Выбрать все",()=>SelectAll(true),false,true)})
            {DockPanel.SetDock(button,Dock.Right);header.Children.Add(button);}
        }
        header.Children.Add(Caption("Профили",21,null,true));
        nightCount=Caption("",13,Subtle);nightCount.Margin=new Thickness(14,0,0,0);
        header.Children.Add(nightCount);section.Children.Add(header);NightSelection();
        var list=new StackPanel();
        var displayed=profiles.Where(p=>!running || night.Selected.Contains(p.Identity.Id)).ToList();
        if(displayed.Count==0)Note(list,"Для автопилота добавьте свой профиль на вкладке «Аккаунты».");
        else
        {
            var head=NightGrid();
            void Label(int col,string text)
            {
                var label=Caption(text,12,Subtle);
                Grid.SetColumn(label,col);head.Children.Add(label);
            }
            Label(0,"Аккаунт");Label(1,"5 часов");Label(2,"Неделя");Label(3,"Состояние");
            head.Margin=new Thickness(12,2,12,8);list.Children.Add(head);
            foreach(var p in displayed)list.Children.Add(NightRow(p,running));
        }
        var card=Tile(list,new Thickness(9,12,9,10));card.Margin=new Thickness(0);section.Children.Add(card);
        body.Children.Add(section);Extra.Children.Add(body);

        if(night.Events.Count>0)
        {
            var log=new StackPanel{Margin=new Thickness(split?20:0,21,0,0)};
            var label=Caption("Журнал автопилота",20,null,true);label.Margin=new Thickness(2,3,0,16);log.Children.Add(label);
            var items=new StackPanel();
            foreach(var entry in night.Events)
            {
                items.Children.Add(Caption($"{entry.At:HH:mm}    ·    {entry.At:dd.MM}",12,Accent,true));
                var text=Caption(entry.Text,14);text.TextWrapping=TextWrapping.Wrap;
                text.Margin=new Thickness(0,3,0,14);items.Children.Add(text);
            }
            var logCard=Tile(items,new Thickness(16,16,16,2));logCard.Margin=new Thickness(0);log.Children.Add(logCard);
            if(split){Grid.SetColumn(log,1);body.Children.Add(log);}
            else Extra.Children.Add(log);
        }
    }

    private static Grid NightGrid()
    {
        var line=new Grid();
        foreach(var width in new[]{3.5,1.08,1.08,2.1})
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
        return line;
    }

    private FrameworkElement NightRow(Profile p,bool running)
    {
        var id=p.Identity.Id;
        var row=NightGrid();
        row.Height=56;
        var identity=new DockPanel{Margin=new Thickness(0,0,12,0)};
        var mark=Glyph("\uE73E",12);mark.HorizontalAlignment=HorizontalAlignment.Center;
        var check=new Border{Child=mark,CornerRadius=new CornerRadius(6),Width=20,Height=20,
            BorderThickness=new Thickness(1),Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
        if(!running)identity.Children.Add(check);
        identity.Children.Add(SmallAvatar(p,32));
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var name=Caption(NameFor(p),14,null,true);BlurIdentity(name);text.Children.Add(name);
        string number=$"Аккаунт {store.Data.Profiles.IndexOf(p)+1:00}";
        text.Children.Add(Caption(number+(id==activeId?"   ·   Активен":""),11,id==activeId?Accent:Subtle));
        identity.Children.Add(text);row.Children.Add(identity);
        bool stale=Old(p);
        var windows=p.Quotas?.Windows;
        void Cell(int col,UIElement cell){Grid.SetColumn(cell,col);row.Children.Add(cell);}
        void Value(int col,QuotaWindow? q)
        {
            var amount=stale?null:q?.Remaining;
            Cell(col,Caption(amount==null?"—":$"{amount:0}%",15,QuotaTone.For(amount),true));
        }
        Value(1,windows?.Short);Value(2,windows?.Long);
        int state=Category(p);
        var status=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        status.Children.Add(Caption(state==1?"Доступен":state==2?"Недоступен":"Лимит исчерпан",13,state==1?Green:state==2?Subtle:QuotaTone.For(0),true));
        var reset=state==3?BlockingReset(p.Quotas):null;
        var note=reset is {} t?$"Сброс {t.LocalDateTime:dd.MM HH:mm}":state==3?"Сброс неизвестен":stale?"Ждём замер":$"Замер {p.Quotas?.Checked.LocalDateTime:HH:mm}";
        status.Children.Add(Caption(note,12,Subtle));Cell(3,status);
        var tile=new Border{CornerRadius=new CornerRadius(12),Child=row,Padding=new Thickness(12,0,12,0),Margin=new Thickness(0,1,0,1)};
        if(running)return tile;
        var button=new Button{Style=(Style)FindResource("SummaryLink"),Content=tile};
        void Paint()
        {
            bool selected=night.Selected.Contains(id);
            mark.Visibility=selected?Visibility.Visible:Visibility.Collapsed;
            mark.Foreground=Brushes.Black;check.Background=selected?Accent:Brushes.Transparent;
            check.BorderBrush=selected?Accent:Subtle;
            tile.Background=selected?(Brush)FindResource("Hover"):Brushes.Transparent;
            AutomationProperties.SetName(button,(selected?"Снять выбор · ":"Выбрать · ")+(options.Private?number:p.Label));
        }
        button.Click+=(_,_)=>{
            if(locked || night.Running)return;
            if(!night.Selected.Add(id))night.Selected.Remove(id);
            Paint();NightSelection();
        };
        Paint();
        return button;
    }
}
