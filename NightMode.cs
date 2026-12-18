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
    private readonly HashSet<string> pilotBroken=new(StringComparer.Ordinal);
    private PilotChatChoice? pilotActiveChat;
    private PilotChat? pilotWatchedChat;
    private bool pilotAwaitingCompletion,pilotAutoContinuePending,pilotLimitSwitchPending;
    private DateTimeOffset pilotAutoContinueNext,pilotAdoptNext;

    private sealed record PilotChatChoice(string? ThreadId,string? Title,PilotChat? Rollout,bool Explicit);
    private sealed class PilotLoginExpiredException(string message):InvalidOperationException(message);

    // Preview-only hooks so verification can exercise auto-switching, the chat picker
    // and continuation delivery without starting Codex or sending real keyboard input.
    internal Func<IReadOnlyList<string>,CancellationToken,Task>? pilotRefreshHook;
    internal Func<string,string,PilotChat?,CancellationToken,Task>? pilotSwitchHook;
    internal Func<PilotChat?>? pilotChatHook;
    internal Func<string?>? pilotAutoThreadHook;
    internal Func<IReadOnlyList<CodexThread>>? pilotThreadsHook;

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
        pilotActiveChat=null;
        pilotWatchedChat=null;
        pilotAwaitingCompletion=false;
        pilotAutoContinuePending=false;
        pilotLimitSwitchPending=false;
        pilotAutoContinueNext=default;
        pilotAdoptNext=default;
    }
    private string PilotText=>PilotTextFor(nightDraft);
    private string PilotLabel(Profile? profile)=>profile==null?"Текущий аккаунт":NameFor(profile);

    private static string PilotFailureText(Exception ex)=>ex is InvalidOperationException or InvalidDataException or IOException
        ?ex.Message:"не удалось переключить аккаунт или отправить продолжение.";

    private static bool PilotIsLoginExpired(Exception ex)=>ex is InvalidOperationException &&
        (ex.Message.Contains("истёк или отозван",StringComparison.Ordinal) ||
         ex.Message.StartsWith("Проверь вход",StringComparison.Ordinal));

    private string PilotChatLogLabel(PilotChatChoice chat)
    {
        if(options.Private)return chat.Explicit?"выбранный чат":"последний активный чат";
        if(!string.IsNullOrWhiteSpace(chat.Title))return $"«{CodexState.CleanTitle(chat.Title)}»";
        return chat.Explicit?"выбранный чат":"последний активный чат";
    }

    // Called from Report after every fresh quota reading. While autopilot runs, ordinary
    // threshold and recovery notifications for the selected profiles are replaced by
    // the automatic switch (or by waiting for a reset).
    private bool NightReading(string id,QuotaSnapshot next)
    {
        if(!night.Running || !night.Selected.Contains(id))return false;
        if(options.BackgroundPilot)return true;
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
        EndBackgroundPilot();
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
            if(page==5 && IsVisible && !mini && !preview)RenderExtra();
        }
        if(options.BackgroundPilot)BackgroundTick(now);else PilotTick(now);
    }

    private bool PilotAnyAvailable(DateTimeOffset now)
    {
        foreach(var p in NightProfiles())
            if(night.Selected.Contains(p.Identity.Id) && !pilotBroken.Contains(p.Identity.Id) && NightWatch.Available(p.Quotas,now))return true;
        return false;
    }

    private void PilotTick(DateTimeOffset now)
    {
        if(!night.Running || locked || preview)return;
        if(operation!=null || pendingCheck!=null || pilotSwitching)return;
        if(PilotCompletionTick(now))return;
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

    // Watches the rollout of the chat that received the continuation. When Codex ends
    // a turn normally, autopilot sends the continuation text again; when the turn ended
    // because of a usage limit, it switches the account (or waits for the reset).
    // Returns true when the tick handled a turn event and the regular quota logic should
    // be skipped for this tick.
    private bool PilotCompletionTick(DateTimeOffset now)
    {
        if(pilotLimitSwitchPending)
        {
            if(now<pilotWaitNext)return true;
            var active=store.ActiveIdentity()?.Id;
            if(active==null){pilotLimitSwitchPending=false;return false;}
            pilotLimitSwitchPending=false;
            BeginPilotSwitch(active,"лимит исчерпан",true);
            return true;
        }
        if(pilotAutoContinuePending)
        {
            if(now<pilotAutoContinueNext)return false;
            BeginPilotAutoContinue();
            return true;
        }
        if(pilotWatchedChat is {} watch && pilotAwaitingCompletion)
        {
            long offset=watch.Offset;
            var turn=CodexChat.ReadTurnEvent(watch.RolloutPath,ref offset);
            if(offset!=watch.Offset)pilotWatchedChat=watch with{Offset=offset};
            if(turn==PilotTurnEvent.LimitReached)
            {
                pilotAwaitingCompletion=false;
                pilotLimitSwitchPending=true;
                pilotNeedsContinue=true;
                pilotPendingReason="лимит";
                night.Log(now,"Codex сообщил, что лимит активного аккаунта исчерпан. Проверяю лимиты и переключаю аккаунт…");
                RenderIfPilotPage();
                return true;
            }
            if(turn==PilotTurnEvent.Completed)
            {
                pilotAwaitingCompletion=false;
                if(!pilotNeedsContinue && !night.WaitingReset)
                {
                    pilotAutoContinuePending=true;
                    pilotAutoContinueNext=now.AddSeconds(3);
                    night.Log(now,$"Codex завершил ход в чате {PilotChatLogLabel(pilotActiveChat)}. Отправляю продолжение…");
                    Say("Автопилот: Codex завершил ход, отправляю продолжение…");
                    RenderIfPilotPage();
                }
                return true;
            }
        }
        // No chat was resolved at Start (empty history) or its rollout was not found yet:
        // adopt the last active chat as soon as one exists and watch it for completion.
        if(!pilotAwaitingCompletion && !pilotAutoContinuePending && !pilotLimitSwitchPending && pilotWatchedChat==null)
        {
            if(now<pilotAdoptNext)return false;
            pilotAdoptNext=now.AddSeconds(5);
            var active=store.ActiveIdentity()?.Id;
            var chat=ResolvePilotChat(active);
            if(!string.IsNullOrEmpty(chat.ThreadId))
            {
                pilotActiveChat=chat;
                if(chat.Rollout!=null && !string.IsNullOrEmpty(chat.Rollout.RolloutPath))
                {
                    pilotWatchedChat=new PilotChat(chat.ThreadId,chat.Rollout.RolloutPath,chat.Rollout.Offset);
                    pilotAwaitingCompletion=true;
                    night.Log(now,$"Автопилот следит за чатом {PilotChatLogLabel(chat)}.");
                    RenderIfPilotPage();
                }
            }
        }
        return false;
    }

    private void PilotHandleOperationError(Exception ex,int backoffSeconds)
    {
        if(ex is PilotLoginExpiredException)
        {
            if(night.Running)StopNight(DateTimeOffset.Now,ex.Message+" Войдите через ChatGPT заново и запустите автопилот.");
            throw new InvalidOperationException(ex.Message,ex);
        }
        pilotWaitNext=DateTimeOffset.Now.AddSeconds(backoffSeconds);
        string why=PilotFailureText(ex);
        night.Log(DateTimeOffset.Now,"Автопилот: "+why);
        NightNotice("Автопилот: "+why);
        RenderIfPilotPage();
        throw new InvalidOperationException(why,ex);
    }

    private void BeginPilotContinue()
    {
        if(operation!=null || pendingCheck!=null || pilotSwitching || locked || !night.Running)return;
        var timeout=TimeSpan.FromSeconds(140);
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
                var chat=ResolvePilotChat(profile.Identity.Id);
                night.Log(DateTimeOffset.Now,$"Продолжаю на {PilotLabel(profile)} · открываю чат {PilotChatLogLabel(chat)} и отправляю продолжение…");
                RenderIfPilotPage();
                if(preview)
                {
                    if(pilotSwitchHook!=null)await pilotSwitchHook(profile.Identity.Id,PilotText,chat.Rollout,token);
                }
                else
                {
                    await PilotRestartAsync(profile,true,chat.ThreadId,token);
                    Say("Автопилот: отправляю продолжение в Codex…");
                    if(!await SendPilotContinuationAsync(chat.Rollout,PilotText,token))
                        throw new InvalidOperationException("Не удалось подтвердить отправку продолжения в Codex. Проверь чат и отправь вручную или перезапусти автопилот.");
                }
                pilotNeedsContinue=false;pilotWaitNext=default;pilotNextActiveCheck=DateTimeOffset.UtcNow;
                PilotWatchChat(chat,PilotWatchOffset(chat.Rollout));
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
                PilotHandleOperationError(ex,30);
            }
            finally{pilotSwitching=false;RenderIfPilotPage();}
        },timeout);
    }

    // Sends the continuation text again after Codex finished a turn normally in the
    // tracked chat, then keeps watching that chat for the next completion.
    private void BeginPilotAutoContinue()
    {
        if(operation!=null || pendingCheck!=null || pilotSwitching || locked || !night.Running)return;
        var timeout=TimeSpan.FromSeconds(120);
        _ = Run("Автопилот: Codex завершил ход, отправляю продолжение…",async token=>
        {
            pilotSwitching=true;
            try{await PilotAutoContinueCoreAsync(token);}
            catch(OperationCanceledException)
            {
                if(night.Running)StopNight(DateTimeOffset.Now,"Автопилот остановлен: операция заняла слишком много времени.");
                throw;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                pilotAutoContinuePending=true;
                pilotAutoContinueNext=DateTimeOffset.Now.AddSeconds(30);
                PilotHandleOperationError(ex,30);
            }
            finally{pilotSwitching=false;RenderIfPilotPage();}
        },timeout);
    }

    private async Task PilotAutoContinueCoreAsync(CancellationToken token)
    {
        var active=store.ActiveIdentity()?.Id;
        var profile=NightProfiles().FirstOrDefault(p=>p.Identity.Id==active);
        if(profile==null || !night.Selected.Contains(profile.Identity.Id) ||
           !NightWatch.Available(profile.Quotas,DateTimeOffset.Now))
        {
            // The active account is not part of the selection or ran out of quota:
            // the regular tick switches the account (or waits for the reset).
            pilotAutoContinuePending=false;
            if(profile!=null && night.Selected.Contains(profile.Identity.Id))pilotNeedsContinue=true;
            return;
        }
        var choice=pilotActiveChat;
        if(choice==null || string.IsNullOrEmpty(choice.ThreadId))
        {
            pilotAutoContinuePending=false;
            return;
        }
        var rollout=PilotCurrentRollout(choice);
        if(rollout==null || string.IsNullOrEmpty(rollout.RolloutPath))
        {
            // The rollout is not available to confirm delivery: let the regular
            // continue flow reopen the chat and send the text.
            pilotAutoContinuePending=false;
            pilotNeedsContinue=true;
            return;
        }
        RenderIfPilotPage();
        if(preview)
        {
            if(pilotSwitchHook!=null)await pilotSwitchHook(profile.Identity.Id,PilotText,rollout,token);
            PilotWatchChat(choice,rollout.Offset);
            return;
        }
        var hwnd=PilotCodexWindow();
        if(hwnd==IntPtr.Zero)
        {
            Say("Автопилот: открываю Codex в чате…");
            await LaunchCodexAtChatAsync(rollout.ThreadId,token);
        }
        else
        {
            CodexInput.MaximizeAndFocus(hwnd);
            await Task.Delay(400,token);
        }
        token.ThrowIfCancellationRequested();
        long before=CodexChat.CurrentLength(rollout.RolloutPath);
        Say("Автопилот: отправляю продолжение в Codex…");
        if(!await SendPilotContinuationAsync(new PilotChat(rollout.ThreadId,rollout.RolloutPath,before),PilotText,token,600))
            throw new InvalidOperationException("Не удалось подтвердить отправку продолжения в Codex. Проверь чат и отправь вручную или перезапусти автопилот.");
        long watchOffset=CodexChat.UserMessageOffsetSince(rollout.RolloutPath,before)??before;
        PilotWatchChat(choice with{Rollout=new PilotChat(rollout.ThreadId,rollout.RolloutPath,watchOffset)},watchOffset);
        pilotWaitNext=default;
        pilotNextActiveCheck=DateTimeOffset.UtcNow;
        night.Log(DateTimeOffset.Now,$"Продолжение отправлено в чат {PilotChatLogLabel(choice)}. Задача выполняется.");
        RenderIfPilotPage();
    }

    private PilotChat? PilotCurrentRollout(PilotChatChoice chat)
    {
        if(string.IsNullOrEmpty(chat.ThreadId))return null;
        if(preview)
        {
            var hookChat=pilotChatHook?.Invoke();
            return hookChat!=null && string.Equals(hookChat.ThreadId,chat.ThreadId,StringComparison.OrdinalIgnoreCase)
                ?hookChat:chat.Rollout;
        }
        var path=chat.Rollout?.RolloutPath;
        if(!string.IsNullOrEmpty(path) && File.Exists(path))
            return new PilotChat(chat.ThreadId,path,CodexChat.CurrentLength(path));
        var info=CodexState.FindThread(CodexClient.Home,chat.ThreadId);
        return CodexChat.FindRollout(CodexClient.Home,chat.ThreadId,info?.RolloutPath);
    }

    private static long PilotWatchOffset(PilotChat? rollout)
    {
        if(rollout==null || string.IsNullOrEmpty(rollout.RolloutPath))return 0;
        return CodexChat.UserMessageOffsetSince(rollout.RolloutPath,rollout.Offset)??rollout.Offset;
    }

    private void PilotWatchChat(PilotChatChoice chat,long offset)
    {
        pilotActiveChat=chat;
        pilotWatchedChat=chat.Rollout!=null && !string.IsNullOrEmpty(chat.ThreadId) && !string.IsNullOrEmpty(chat.Rollout.RolloutPath)
            ?new PilotChat(chat.ThreadId,chat.Rollout.RolloutPath,offset):null;
        pilotAwaitingCompletion=pilotWatchedChat!=null;
        pilotAutoContinuePending=false;
        pilotLimitSwitchPending=false;
        pilotAdoptNext=default;
    }

    private void BeginPilotStart()
    {
        if(operation!=null || pendingCheck!=null || pilotSwitching || locked || !night.Running)return;
        var timeout=TimeSpan.FromSeconds(150+night.Selected.Count*25);
        _ = Run("Автопилот: выбираю аккаунт и чат для старта…",async token=>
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
                PilotHandleOperationError(ex,45);
            }
            finally{pilotSwitching=false;RenderIfPilotPage();}
        },timeout);
    }

    private string PilotUnavailableMessage(List<Profile> profiles,IReadOnlyList<(string Id,QuotaSnapshot? Quota)> order)
    {
        var broken=profiles.Where(p=>pilotBroken.Contains(p.Identity.Id)).Select(PilotLabel).ToList();
        var usableIds=order.Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
        var exhausted=profiles.Where(p=>usableIds.Contains(p.Identity.Id)).ToList();
        string text="Нет доступных выбранных аккаунтов.";
        if(broken.Count>0 && exhausted.Count==0)text+=$" Нужен вход через ChatGPT: {string.Join(", ",broken)}.";
        else if(broken.Count>0)text+=$" Доступные аккаунты упёрлись в лимит, а этим нужен вход через ChatGPT: {string.Join(", ",broken)}.";
        else text+=" Все упёрлись в лимит.";
        if(NightWatch.NearestReset(order,DateTimeOffset.Now) is {} nearest)
        {
            var owner=profiles.FirstOrDefault(p=>p.Identity.Id==nearest.Id);
            text+=$" Ближайший сброс: {PilotLabel(owner)} в {nearest.At.LocalDateTime:HH:mm}.";
        }
        return text+" Запустите автопилот после сброса или войдите заново.";
    }

    private async Task PilotStartCoreAsync(CancellationToken token)
    {
        var now=DateTimeOffset.Now;
        var active=store.ActiveIdentity()?.Id;
        var profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        if(profiles.Count==0){StopNight(now,"Выбранных профилей больше нет.");return;}
        await PilotPrepareCandidatesAsync(profiles,active,token);
        profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        var usable=profiles.Where(p=>!pilotBroken.Contains(p.Identity.Id)).ToList();
        var order=usable.Select(p=>(p.Identity.Id,(QuotaSnapshot?)p.Quotas)).ToList();
        // Like the quota rotation, start with the next available selected account after
        // the current one, so pressing «Начать» switches the account right away when
        // another selected profile is available.
        var nextId=NightWatch.NextAvailable(order,active,DateTimeOffset.Now);
        var target=nextId==null?null:usable.First(p=>p.Identity.Id==nextId);
        var chat=ResolvePilotChat(active);
        // Both a concrete chat and the last active chat mean the user wants to resume
        // work in that chat: after «Начать» Vault immediately sends the continuation text.
        bool sendNow=!string.IsNullOrEmpty(chat.ThreadId);
        if(preview)
        {
            if(target!=null && (target.Identity.Id!=active || sendNow) && pilotSwitchHook!=null)
                await pilotSwitchHook(target.Identity.Id,sendNow?PilotText:"",chat.Rollout,token);
            return;
        }
        if(target==null)
        {
            StopNight(now,PilotUnavailableMessage(profiles,order));
            return;
        }
        bool sameAccount=target.Identity.Id==active;
        if(sameAccount)
        {
            night.Log(now,$"Старт · других доступных аккаунтов нет, остаюсь на {PilotLabel(target)}.");
            await LaunchCodexAtChatAsync(chat.ThreadId,token);
        }
        else
        {
            night.Log(now,$"Старт · переключаю вход на {PilotLabel(target)}…");
            await PilotRestartAsync(target,false,chat.ThreadId,token);
        }
        night.WaitingReset=false;night.WaitNote=null;pilotNeedsContinue=false;
        if(sendNow)
        {
            night.Log(DateTimeOffset.Now,$"Активный аккаунт: {PilotLabel(target)}. Чат: {PilotChatLogLabel(chat)}. Отправляю продолжение…");
            RenderIfPilotPage();
            Say("Автопилот: отправляю продолжение в Codex…");
            if(!await SendPilotContinuationAsync(chat.Rollout,PilotText,token))
                throw new InvalidOperationException("Не удалось подтвердить отправку продолжения в Codex. Проверь чат и отправь вручную или перезапусти автопилот.");
            night.Log(DateTimeOffset.Now,$"Продолжение отправлено в чат {PilotChatLogLabel(chat)}. Задача выполняется.");
            NightNotice($"{PilotLabel(target)} · продолжаю задачу в чате {PilotChatLogLabel(chat)}.");
            PilotWatchChat(chat,PilotWatchOffset(chat.Rollout));
        }
        else
        {
            night.Log(DateTimeOffset.Now,$"Активный аккаунт: {PilotLabel(target)}. Чат: {PilotChatLogLabel(chat)}. Напишите задачу в Codex.");
            PilotWatchChat(chat,0);
        }
        pilotPendingReason=null;
        pilotNextActiveCheck=DateTimeOffset.UtcNow;
        RenderIfPilotPage();
    }

    private void BeginPilotSwitch(string activeId,string reason,bool limitEvent=false)
    {
        if(operation!=null || pendingCheck!=null || pilotSwitching || locked || !night.Running)return;
        var timeout=TimeSpan.FromSeconds(180+night.Selected.Count*25);
        _ = Run("Автопилот: проверяю лимиты и вход выбранных аккаунтов…",async token=>
        {
            pilotSwitching=true;
            try{await PilotSwitchCoreAsync(activeId,reason,token,limitEvent);}
            catch(OperationCanceledException)
            {
                if(night.Running)StopNight(DateTimeOffset.Now,"Автопилот остановлен: операция заняла слишком много времени.");
                throw;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                PilotHandleOperationError(ex,45);
            }
            finally{pilotSwitching=false;RenderIfPilotPage();}
        },timeout);
    }

    // Refreshes quotas and validates the stored login of every selected account except
    // the active one. An account whose refresh token is revoked is skipped instead of
    // opening Codex on a sign-in screen.
    private async Task PilotPrepareCandidatesAsync(List<Profile> profiles,string? currentActive,CancellationToken token)
    {
        if(preview)
        {
            if(pilotRefreshHook!=null)await pilotRefreshHook(profiles.Select(p=>p.Identity.Id).ToList(),token);
            return;
        }
        foreach(var item in profiles.Where(p=>p.Identity.Id!=currentActive))
        {
            token.ThrowIfCancellationRequested();
            if(schedule.PauseUntil<=DateTimeOffset.UtcNow)
            {
                using var cts=CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(18));
                try{await CheckAccount(item.Identity.Id,cts.Token);}
                catch(Exception ex) when(ex is not OutOfMemoryException && !token.IsCancellationRequested){}
            }
            token.ThrowIfCancellationRequested();
            var fresh=store.Data.Profiles.FirstOrDefault(p=>p.Identity.Id==item.Identity.Id);
            if(fresh==null)continue;
            try
            {
                await usage.EnsureFreshLogin(fresh.Auth,async renewed=>
                {
                    if(Identity.Read(renewed).Id!=fresh.Identity.Id)
                        throw new InvalidOperationException("Сменился текущий вход. Повтори проверку.");
                    store.Save(renewed);
                    var updated=store.Data.Profiles.FirstOrDefault(p=>p.Identity.Id==fresh.Identity.Id);
                    if(updated?.Share is { LeaseId: not null })await PushIncomingAuthAsync(updated,CancellationToken.None);
                },token);
                if(pilotBroken.Remove(fresh.Identity.Id))
                    night.Log(DateTimeOffset.Now,$"{PilotLabel(fresh)} · вход снова активен.");
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                if(PilotIsLoginExpired(ex) && pilotBroken.Add(fresh.Identity.Id))
                {
                    night.Log(DateTimeOffset.Now,$"{PilotLabel(fresh)} · вход истёк или отозван — войдите через ChatGPT заново. Пропускаю.");
                    NightNotice($"{PilotLabel(fresh)} · вход истёк. Войдите через ChatGPT заново — аккаунт пропущен.");
                }
            }
        }
    }

    private async Task PilotEnsureActiveLoginAsync(byte[] live,string id,CancellationToken token)
    {
        byte[]? saved=null;
        try
        {
            await usage.EnsureFreshLogin(live,renewed=>
            {
                if(Identity.Read(renewed).Id!=id)throw new InvalidOperationException("Сменился текущий вход. Повтори проверку.");
                saved=renewed;return Task.CompletedTask;
            },token);
        }
        catch(Exception ex) when(PilotIsLoginExpired(ex))
        {
            throw new PilotLoginExpiredException(ex.Message);
        }
        if(saved!=null)
        {
            if(Identity.Read(saved).Id!=id)throw new InvalidOperationException("Сменился текущий вход. Повтори проверку.");
            AtomicFile.Write(store.AuthPath,saved);
            store.Save(saved);
        }
    }

    private CodexThread? PilotFindThread(string home,string id)
    {
        if(preview)return pilotThreadsHook?.Invoke().FirstOrDefault(t=>string.Equals(t.Id,id,StringComparison.OrdinalIgnoreCase));
        return CodexState.FindThread(home,id);
    }

    // Resolves the chat that receives the continuation: the chat explicitly selected by
    // the user or, by default, the chat that is open in Codex right now.
    private PilotChatChoice ResolvePilotChat(string? activeAccountId)
    {
        var home=preview?"":CodexClient.Home;
        var hookChat=preview?pilotChatHook?.Invoke():null;
        PilotChat RolloutFor(string id,string? path)
        {
            if(preview)return hookChat!=null && string.Equals(hookChat.ThreadId,id,StringComparison.OrdinalIgnoreCase)
                ?hookChat:new PilotChat(id,path??"",0);
            return CodexChat.FindRollout(home,id,path);
        }
        var chosen=(options.NightChatId??"").Trim();
        if(Guid.TryParse(chosen,out _))
        {
            var info=PilotFindThread(home,chosen);
            if(info!=null)return new PilotChatChoice(info.Id,info.Title,RolloutFor(info.Id,info.RolloutPath),true);
        }
        string? autoId=preview?pilotAutoThreadHook?.Invoke():CodexState.LastActiveThread(home,activeAccountId);
        if(string.IsNullOrEmpty(autoId) && hookChat!=null)autoId=hookChat.ThreadId;
        if(string.IsNullOrEmpty(autoId))
        {
            var latest=preview?hookChat:CodexChat.LatestRollout(home);
            if(latest!=null)
            {
                var info=preview?pilotThreadsHook?.Invoke().FirstOrDefault(t=>t.Id==latest.ThreadId):CodexState.FindThread(home,latest.ThreadId);
                return new PilotChatChoice(latest.ThreadId,info?.Title??"",latest,false);
            }
            return new PilotChatChoice(null,null,null,false);
        }
        var autoInfo=PilotFindThread(home,autoId);
        return new PilotChatChoice(autoId,autoInfo?.Title??"",RolloutFor(autoId,autoInfo?.RolloutPath),false);
    }

    internal async Task<bool> PilotSwitchCoreAsync(string? currentActiveId,string reason,CancellationToken token,bool limitEvent=false)
    {
        var now=DateTimeOffset.Now;
        var profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        if(profiles.Count==0){StopNight(now,"Выбранных профилей больше нет.");return false;}

        // Codex reported a usage-limit completion: refresh the active account's quota so
        // the reset time is known, then never pick it again for this switch.
        if(limitEvent && !preview && currentActiveId!=null && schedule.PauseUntil<=DateTimeOffset.UtcNow)
        {
            try
            {
                using var cts=CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(15));
                await CheckAccount(currentActiveId,cts.Token);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException && !token.IsCancellationRequested){}
        }
        await PilotPrepareCandidatesAsync(profiles,currentActiveId,token);

        profiles=NightProfiles().Where(p=>night.Selected.Contains(p.Identity.Id)).ToList();
        var usable=profiles.Where(p=>!pilotBroken.Contains(p.Identity.Id)).ToList();
        var order=usable.Select(p=>(p.Identity.Id,(QuotaSnapshot?)p.Quotas)).ToList();
        var after=DateTimeOffset.Now;
        var nextId=NightWatch.NextAvailable(order,currentActiveId,after);
        if(limitEvent && nextId==currentActiveId)nextId=null;
        if(nextId==null)
        {
            if(order.Count==0)
            {
                StopNight(after,PilotUnavailableMessage(profiles,order));
                return false;
            }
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

        var target=usable.First(p=>p.Identity.Id==nextId);
        var current=profiles.FirstOrDefault(p=>p.Identity.Id==currentActiveId);
        bool sameAccount=nextId==currentActiveId;
        night.WaitingReset=false;
        night.WaitNote=null;
        var chat=ResolvePilotChat(currentActiveId);

        if(sameAccount)
            night.Log(after,$"Лимит сброшен · {PilotLabel(target)}. Открываю чат {PilotChatLogLabel(chat)} и отправляю продолжение…");
        else if(reason=="лимит сброшен")
            night.Log(after,$"Лимит сброшен · {PilotLabel(current)} → {PilotLabel(target)}. Переключаю, открываю чат {PilotChatLogLabel(chat)} и отправляю продолжение…");
        else
            night.Log(after,$"{PilotLabel(current)} · лимит исчерпан ({reason}). Переключаю на {PilotLabel(target)} и отправляю продолжение в чат {PilotChatLogLabel(chat)}…");
        RenderIfPilotPage();

        if(preview)
        {
            if(pilotSwitchHook!=null)await pilotSwitchHook(nextId,PilotText,chat.Rollout,token);
        }
        else
        {
            await PilotRestartAsync(target,sameAccount,chat.ThreadId,token);
            Say("Автопилот: отправляю продолжение в Codex…");
            if(!await SendPilotContinuationAsync(chat.Rollout,PilotText,token))
                throw new InvalidOperationException("Не удалось подтвердить отправку продолжения в Codex. Проверь чат и отправь вручную или перезапусти автопилот.");
        }

        pilotNeedsContinue=false;
        pilotPendingReason=null;
        pilotWaitNext=default;
        pilotNextActiveCheck=DateTimeOffset.UtcNow;
        if(!preview)PilotWatchChat(chat,PilotWatchOffset(chat.Rollout));
        var done=DateTimeOffset.Now;
        night.Log(done,sameAccount
            ?$"{PilotLabel(target)} · лимит сброшен, продолжение отправлено в Codex."
            :$"{PilotLabel(target)} · вход переключён, продолжение отправлено в Codex.");
        NightNotice(sameAccount?$"{PilotLabel(target)} · лимит сброшен, продолжаю задачу.":$"{PilotLabel(target)} · аккаунт переключён, продолжаю задачу.");
        RenderIfPilotPage();
        return true;
    }

    private static void TryOpenCodex()
    {
        try{WindowsDesktop.Open();}
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException){}
    }

    private static async Task<bool> PilotWaitClosedAsync(CancellationToken token,int steps)
    {
        for(int i=0;i<steps;i++)
        {
            if(!WindowsDesktop.Read().Busy)return true;
            await Task.Delay(250,token);
        }
        return !WindowsDesktop.Read().Busy;
    }

    private async Task PilotCloseDesktopAsync(DesktopState initial,Action<bool> close,CancellationToken token)
    {
        if(initial.SeparateCli || (initial.Cli && !initial.Desktop))
            throw new InvalidOperationException("Открыт отдельный Codex CLI или недоступный процесс. Закрой его и повтори. Профиль не изменён.");
        if(!initial.Desktop)return;
        if(initial.Roots.Length==0)
            throw new InvalidOperationException("Codex работает в фоне. Открой его окно из трея и повтори.");
        token.ThrowIfCancellationRequested();
        Say("Автопилот: закрываю Codex…");
        close(false);
        if(await PilotWaitClosedAsync(token,40))return;
        token.ThrowIfCancellationRequested();
        var left=WindowsDesktop.Read();
        if(left.Desktop && !left.SeparateCli)
        {
            Say("Автопилот: Codex не закрылся штатно. Завершаю принудительно…");
            close(true);
            if(await PilotWaitClosedAsync(token,40))return;
        }
    }

    private async Task LaunchCodexAtChatAsync(string? threadId,CancellationToken token)
    {
        if(!string.IsNullOrWhiteSpace(threadId) && Guid.TryParse(threadId,out _))
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("codex://threads/"+threadId)
                {UseShellExecute=true});
            }
            catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {WindowsDesktop.Open();}
        }
        else WindowsDesktop.Open();
        IntPtr hwnd=IntPtr.Zero;
        for(int i=0;i<80;i++)
        {
            token.ThrowIfCancellationRequested();
            hwnd=PilotCodexWindow();
            if(hwnd!=IntPtr.Zero)break;
            await Task.Delay(500,token);
        }
        if(hwnd==IntPtr.Zero)throw new InvalidOperationException("Окно Codex пока не появилось.");
        await Task.Delay(1200,token);
        var current=PilotCodexWindow();
        if(current!=IntPtr.Zero)CodexInput.MaximizeAndFocus(current);
        await Task.Delay(1500,token);
        current=PilotCodexWindow();
        if(current!=IntPtr.Zero)CodexInput.MaximizeAndFocus(current);
        await Task.Delay(500,token);
    }

    // Closes Codex, switches the login (or refreshes the current login), reopens Codex
    // directly in the chosen chat through the codex:// link and maximizes its window.
    private async Task PilotRestartAsync(Profile target,bool sameAccount,string? threadId,CancellationToken token)
    {
        var initial=WindowsDesktop.Read();
        bool closed=false;
        try
        {
            initial=await DesktopRestart.Reveal(initial,WindowsDesktop.Read,WindowsDesktop.Open,token);
            var close=WindowsDesktop.Capture(initial.Roots,out var handles);
            try
            {
                closed=initial.Desktop;
                await PilotCloseDesktopAsync(initial,close,token);
            }
            finally{foreach(var p in handles)p.Dispose();}
            if(WindowsDesktop.Read().Busy)
                throw new InvalidOperationException("Codex или CLI ещё работает. Переключение отменено, профиль не изменён.");
            if(sameAccount)
            {
                var live=store.ReadActive()??throw new InvalidOperationException("Вход Codex не найден. Войдите через ChatGPT заново.");
                var id=Identity.Read(live).Id;
                if(id!=target.Identity.Id)throw new InvalidOperationException("Сменился текущий вход. Повтори переключение.");
                await PilotEnsureActiveLoginAsync(live,id,token);
            }
            else
            {
                var fresh=store.Data.Profiles.FirstOrDefault(p=>p.Identity.Id==target.Identity.Id)??target;
                store.Switch(fresh);
                if(store.ActiveIdentity()?.Id!=fresh.Identity.Id)
                    throw new InvalidOperationException("После переключения активный профиль не совпал с выбранным.");
                schedule.Reset(fresh.Identity.Id);
            }
            nextLocal=default;
            Refresh();
        }
        catch(OperationCanceledException)
        {
            if(closed && !WindowsDesktop.Read().Busy)TryOpenCodex();
            throw;
        }
        catch
        {
            if(closed && !WindowsDesktop.Read().Busy)TryOpenCodex();
            throw;
        }
        await LaunchCodexAtChatAsync(threadId,token);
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

    private async Task<bool> SendPilotContinuationAsync(PilotChat? chat,string text,CancellationToken token,int firstDelayMs=6000)
    {
        if(preview)return true;
        if(chat!=null && (string.IsNullOrEmpty(chat.RolloutPath) || !File.Exists(chat.RolloutPath)))chat=null;
        for(int attempt=0;attempt<4;attempt++)
        {
            token.ThrowIfCancellationRequested();
            var hwnd=PilotCodexWindow();
            if(hwnd==IntPtr.Zero){await Task.Delay(800,token);continue;}
            if(attempt==0 && firstDelayMs>0)await Task.Delay(firstDelayMs,token);
            CodexInput.MaximizeAndFocus(hwnd);
            await Task.Delay(350,token);
            hwnd=PilotCodexWindow();
            if(hwnd==IntPtr.Zero)continue;
            if(CodexInput.WindowRect(hwnd,out int left,out int top,out int right,out int bottom))
                CodexInput.Click(left+(right-left)/2,top+(int)((bottom-top)*0.88));
            await Task.Delay(350,token);
            if(!await CodexInput.SetClipboardTextAsync(text,token))continue;
            CodexInput.Chord(0x11,0x41); // Ctrl+A replaces any draft in the composer
            await Task.Delay(90,token);
            CodexInput.Chord(0x11,0x56); // Ctrl+V
            await Task.Delay(500,token);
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
        if(sending.Count>0){Say("Дождись завершения отправки по таймеру.");return;}
        if(locked || night.Running || operation!=null)return;
        if(options.BackgroundPilot){StartBackgroundPilot();return;}
        night.Retain(NightProfiles().Select(p=>p.Identity.Id));
        if(night.Selected.Count==0){RenderExtra();return;}
        var now=DateTimeOffset.Now;
        if(!night.Begin(now))return;
        ResetPilotState();
        pilotBroken.Clear();
        NightIcon.SetResourceReference(TextBlock.ForegroundProperty,"Mint");
        SetPilotTooltip();
        pilotNextActiveCheck=DateTimeOffset.UtcNow;
        if(preview){nightPreviewOpen?.Invoke();RenderExtra();return;}
        RenderExtra();
        BeginPilotStart();
    }

    private void NightSelection()
    {
        if(options.BackgroundPilot){
            if(nightCount!=null)nightCount.Text="";
            if(nightStart!=null)nightStart.IsEnabled=operation==null&&activeId!=null&&NightProfiles().Any(p=>p.Identity.Id==activeId)&&
                Guid.TryParse(options.NightChatId,out _)&&!options.Private&&backgroundRequest==null;
            return;
        }
        if(nightCount!=null)nightCount.Text=$"Выбрано  {night.Selected.Count} из {NightProfiles().Count()}";
        if(nightStart!=null)nightStart.IsEnabled=night.Selected.Count>0 && operation==null;
    }

    private void RenderNight()
    {
        var profiles=NightProfiles().ToList();
        bool background=options.BackgroundPilot;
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
        intro.Children.Add(Caption(running?"●   АВТОПИЛОТ РАБОТАЕТ":background?Local("ФОНОВЫЙ РЕЖИМ","BACKGROUND MODE"):"УПРАВЛЕНИЕ ОКНОМ",12,Green,true));
        var title=Caption("Автопилот",narrow?29:34,Brushes.White,true);
        title.Margin=new Thickness(0,4,0,6);intro.Children.Add(title);
        void Explain(string value,Brush color,int gap)
        {
            var line=Caption(value,14.5,color);
            line.TextWrapping=TextWrapping.Wrap;line.LineHeight=21;line.MaxWidth=654;
            line.HorizontalAlignment=HorizontalAlignment.Left;line.Margin=new Thickness(0,gap,0,0);
            intro.Children.Add(line);
        }
        if(!running){
            var modes=new WrapPanel{Margin=new Thickness(0,5,0,14)};
            foreach(bool bg in new[]{true,false}){
                var button=PageAction(bg?Local("В фоне","Background"):Local("Через окно","Desktop window"),()=>{
                    if(night.Running||locked)return;
                    options.BackgroundPilot=bg;SaveOptions();RenderExtra();
                },false,true);
                button.Margin=new Thickness(0,0,6,0);
                if(background==bg){button.BorderBrush=Green;button.Foreground=Green;button.Background=VaultArt.Paint("183430");}
                modes.Children.Add(button);
            }
            intro.Children.Add(modes);
        }
        if(background){
            Explain(Local("Vault отправляет продолжение в выбранный чат Codex с текущего профиля. Окно остаётся на месте, мышь, клавиатура и буфер обмена свободны.",
                "Vault uses your current profile to continue a selected Codex chat without moving windows or using the clipboard, mouse or keyboard."),Brushes.White,0);
            Explain(Local("После каждого ответа Vault снова отправляет твой текст. Это расходует лимит. При исчерпании лимита вход не меняется. Для автоматической смены аккаунтов выбери «Через окно».",
                "Vault repeats your text after each reply. This uses quota. Your login stays unchanged. For account switching choose Desktop window."),VaultArt.Paint("C1D4D9"),7);
            if(!running){
                var rights=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,14,0,0)};
                var toggle=new CheckBox{Style=(Style)FindResource("Switch"),IsChecked=options.BackgroundFullAccess};
                AutomationProperties.SetName(toggle,Local("Полный доступ","Full access"));
                var label=Caption(Local("Полный доступ","Full access"),14,Brushes.White,true);label.Margin=new Thickness(10,0,0,0);
                rights.Children.Add(toggle);rights.Children.Add(label);intro.Children.Add(rights);
                toggle.Click+=(_,_)=>{options.BackgroundFullAccess=toggle.IsChecked==true;SaveOptions();RenderExtra();};
            }
            Explain(options.BackgroundFullAccess?Local("Без подтверждения Codex может запускать команды, обращаться к сети и менять или удалять файлы вне проекта.",
                "Codex can run commands, access the network and change or delete files outside the project without confirmation."):
                Local("Только чтение. Codex может анализировать файлы без правок.","Read-only. Codex can inspect files without editing them."),options.BackgroundFullAccess?Brushes.Wheat:Brushes.LightGray,7);
            if(running)Explain(backgroundStatus,Green,10);
        }
        else if(running)
        {
            Explain("Следит за чатом и лимитом активного аккаунта. Когда Codex завершит ход, Vault снова отправит продолжение в тот же чат. Когда лимит закончится, Vault сам переключит вход, откроет выбранный чат в Codex и отправит продолжение — задача не остановится.",Brushes.White,0);
            Explain("Ход работы виден в журнале ниже. Vault можно свернуть в трей; компьютер и Codex должны оставаться включёнными, Windows — разблокированной, а Vault — открытым.",VaultArt.Paint("C1D4D9"),7);
            if(night.WaitingReset)
                Explain(night.WaitNote??"Все выбранные аккаунты упёрлись в лимит. Жду сброс.",Brushes.Wheat,8);
        }
        else
        {
            Explain("Автопилот сам продолжает задачу в Codex: когда Codex завершает ход, Vault снова отправляет «Продолжи» (или ваш текст), а когда на активном аккаунте заканчивается лимит — переключает аккаунт. Выберите аккаунты, чат и время и нажмите «Начать» — Vault сразу переключится на следующий доступный выбранный аккаунт, откроет Codex в выбранном чате (или в последнем активном) и сразу отправит туда продолжение.",Brushes.White,0);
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
            nightStart.ToolTip=background?Local("Отправить в выбранный чат без активации окна","Send without activating the window"):"Переключиться на следующий выбранный аккаунт, открыть чат и сразу отправить продолжение";
            controls.Children.Add(nightStart);
            nightStart.Margin=new Thickness(0);
            var end=Caption(ends,13,Brushes.LightGray);
            end.Margin=new Thickness(14,0,0,0);end.Height=40;controls.Children.Add(end);
        }
        intro.Children.Add(controls);
        hero.Children.Add(intro);
        Extra.Children.Add(hero);

        string timing=options.Minutes==1?"Лимит активного аккаунта проверяется раз в минуту":$"Лимит активного аккаунта проверяется раз в минуту · остальные профили — раз в {options.Minutes} мин";
        var info=Caption(background?Local(options.Private?"Для запуска отключи приватность.":"Выбери чат ниже и оставь Vault запущенным. Если ответ не виден в открытом чате, заново открой его из списка.",
            "Select a chat below and keep Vault running. If a reply is missing, reopen the chat from the list."):timing+"  ·  Кнопка «Остановить» завершает автопилот и оставляет Codex открытым.",13,Subtle);
        info.TextWrapping=TextWrapping.Wrap;info.Margin=new Thickness(2,12,0,0);Extra.Children.Add(info);
        if(options.Quiet || !options.Alerts)
        {
            var quiet=Caption(!options.Alerts?"Всплывающие уведомления отключены. События доступны по колокольчику.":
                options.QuietFrom==options.QuietUntil?"Тихие часы не заданы.":$"С {options.QuietFrom:00}:00 до {options.QuietUntil:00}:00 события видны только в центре уведомлений.",13,Brushes.Wheat);
            quiet.TextWrapping=TextWrapping.Wrap;quiet.Margin=new Thickness(2,4,0,0);Extra.Children.Add(quiet);
        }

        Extra.Children.Add(NightDraftCard());
        Extra.Children.Add(NightChatCard());
        var body=new Grid();
        bool split=ActualWidth>=1320 && night.Events.Count>0;
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(split?330:0)});
        var section=new StackPanel();
        var header=new DockPanel{Margin=new Thickness(1,21,0,12)};
        if(!background && !running && profiles.Count>0)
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
        header.Children.Add(Caption(background?Local("Текущий профиль","Current profile"):"Профили",21,null,true));
        nightCount=Caption("",13,Subtle);nightCount.Margin=new Thickness(14,0,0,0);
        header.Children.Add(nightCount);section.Children.Add(header);NightSelection();
        var list=new StackPanel();
        var displayed=profiles.Where(p=>background?p.Identity.Id==activeId:!running || night.Selected.Contains(p.Identity.Id)).ToList();
        if(displayed.Count==0)Note(list,background?"Войди в Codex и сохрани активный профиль в Vault.":"Для автопилота добавьте свой профиль на вкладке «Аккаунты».");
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
            foreach(var p in displayed)list.Children.Add(NightRow(p,running||background));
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
        bool broken=pilotBroken.Contains(id);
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
        status.Children.Add(Caption(broken?"Нужен вход":state==1?"Доступен":state==2?"Недоступен":"Лимит исчерпан",13,
            broken?Brushes.Orange:state==1?Green:state==2?Subtle:QuotaTone.For(0),true));
        var reset=state==3?BlockingReset(p.Quotas):null;
        var note=broken?"Войдите через ChatGPT заново":reset is {} t?$"Сброс {t.LocalDateTime:dd.MM HH:mm}":state==3?"Сброс неизвестен":stale?"Ждём замер":$"Замер {p.Quotas?.Checked.LocalDateTime:HH:mm}";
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
