<p align="center"><img src="docs/orbit.svg" width="82" alt=""></p>
<h1 align="center">Codex Vault</h1>
<p align="center"><b>See your Codex profiles, remaining quotas and reset times in one Windows app.</b></p>
<p align="center"><a href="README.md">Русский</a> · English　 /　 <a href="https://paralichevsky.ru/codex-vault.html?lang=en">Download for Windows x64</a> · <a href="START-HERE.md#build">Build from source</a></p>

![Codex Vault overview with example profiles and five-hour and weekly quotas](docs/overview.png)

**2.15.3** · Windows x64 · C# / WPF · .NET 10 · Russian · English (beta)

## What’s new in 2.15.3

Sharing and update checks now use `https://vault.oreoai.online`. Vault migrates the previous default address and keeps the existing device credentials without registering again. Custom servers, profiles and history are unchanged.

## What’s new in 2.15.2

**The active profile's quotas now follow Codex almost immediately.** Vault reads `token_count` events from local Codex chat logs and updates the remaining quota without pressing Refresh.

- **Logs of legacy and resumed chats are now included.** Codex versions before the `account_scoped` flag did not bind chat logs to an account, and a resumed chat may belong to a profile that no longer exists in Vault. Such files used to be skipped completely, so Vault showed stale percentages until Refresh was pressed. Readings from them are now applied only when both reset windows match a recent fresh reading of the active profile (2 second tolerance) and the remaining quota did not increase. This confirms the chat is being written by the current login and never attributes another account's usage to a profile.
- **Local log checks run every 2 seconds instead of 12.** Only changed files are read, so the load stays low while Vault and Vault Island follow Codex with almost no delay.
- **Precision and safety preserved.** Explicitly unscoped (`account_scoped: false`) and malformed logs are still rejected; legacy logs always require reset-window confirmation, even when their creator matches the active account.

## What’s new in 2.15.1

**Background is the default for Autopilot.** Select a specific local chat with a completed Codex reply. Check the continuation text, permissions and duration, then start. Keep Vault running. No terminal window is required.

- Vault runs the bundled Codex component in a hidden process. It posts to the selected chat without focusing a window, typing or replacing your clipboard. Reopen the chat if necessary to see new replies.
- The next send begins three seconds after the reply is confirmed in history. Each request uses quota. With full access, Codex can execute commands and modify files outside the project without confirmation.
- Background uses only the current profile. A quota limit, login change, conflicting turn or unconfirmed reply stops the loop. Errors never cause a fallback to window automation.
- For automatic account switching select **Desktop window**. This mode can restart Codex, change focus and use the keyboard and clipboard. Vault remembers the selection.
- Planner continues to work in the background. Active Autopilot delays scheduled messages, which may be skipped after five minutes.

[Background Autopilot](docs/background.png)

## What’s new in 2.15.0

Open **Planner** in the sidebar. Existing timers keep their permissions. Use **+ Message** for a single request or **Sequence** for a series of steps in one chat.

1. Choose a chat and a local start time. Add up to 16 steps. Each step supports up to six PNG or JPEG files, with 12 MB of images per sequence.
2. Drag the dotted handle or use the arrows to reorder steps. Delays of 0 to 1440 minutes start when the previous reply finishes.
3. Check permissions for the entire sequence. **Full access is on for new tasks.** Codex can run commands, access the network and change or delete files even outside the project without confirmation. Turn it off for read-only analysis.
4. Confirm and keep Vault running under the same profile. You can minimize it to the tray. Requests use Codex quota.

**Queue.** Up to four chats can run in parallel. Messages in a single chat wait for the previous reply. Completion confirms the reply ended, without evaluating the result. A reported failure halts the sequence unless you explicitly select the option to continue. Unconfirmed requests are never automatically retried. Review the chat and edit the remaining steps to schedule a new start.

**Timeline.** Navigate in six-hour intervals. Drag a marker to change the start or double-click to edit. Blue markers represent the next scheduled step of a sequence. Subsequent steps appear as replies finish. Privacy mode hides chat titles and messages and disables dragging.

**Vault Island.** Hover for the current task or next send. Pause holds new requests while active replies and timer clocks continue. Single messages more than five minutes late are skipped and sequences are held. Waiting for an active turn in the same queue is handled separately. Autopilot can delay scheduled sends.

[Planner](docs/message-queue.png) · [Sequence](docs/scenario.png) · [Vault Island](docs/island-planner.png) · [Learning](docs/learning.png)

## Installing or upgrading to 2.15.3

- Run **Codex-Vault-Setup-2.15.3-win-x64.exe** on the same PC under the same Windows account. Setup adds a Start menu entry and offers a desktop shortcut. The .NET runtime is included.
- Coming from 2.10.0–2.12.1? Open Settings → About → Check for updates and confirm the update. Vault will launch setup. For manual installation, first exit Vault from the system tray.
- Profiles, history, settings and sharing data stay in `%LOCALAPPDATA%\CodexAccounts`. Setup copies existing data files to `Backups\BeforeSetup-*` and stops if the backup fails. If startup was enabled, it follows the installed app.
- Open **Codex Vault** from Start. Check your profiles before removing the old folder. Keep any files used by themes and wallpapers. Uninstalling through Windows Settings leaves local data intact.

## What's new in 2.12.1

Vault Island is the new default widget. Drag its logo or percentages to move it. Vault remembers the monitor and position across restarts. An existing Card preference is preserved.

- Reorder, resize, hide or pin overview cards.
- Choose from 11 palettes and 6 built-in backgrounds, use a local GIF or video, and import or export themes.
- Change the main window scale, customize shortcuts or enable the English interface (beta).
- Export a 1920×1080 demo screenshot with fictional profiles from Settings → About.

![Vault Island, compact and expanded](docs/vault-island.png)

## What's new in 2.11.6

- **Autopilot now sends “Продолжи” on its own when Codex finishes a turn.** Vault reads the selected chat's log (`CODEX_HOME\sessions\...jsonl`), detects the `task_complete` event and a few seconds later sends the continuation text (“Продолжи” or your custom text) into the same chat again, then keeps watching for the next completion. Previously the continuation was sent only on Start and after a quota-driven account switch, so the chat stopped after a normal Codex reply.
- **Usage-limit turn completion is detected immediately.** If `task_complete` carries a usage-limit error (`usage_limit_exceeded` / “usage limit”), Vault refreshes the account quota, switches to the next available selected account (or waits for a reset when all are exhausted) and sends the continuation there.
- **The first chat is adopted automatically.** If no chat existed yet when starting in “Последний активный чат” mode, Vault opens Codex for you to write the task and then starts watching the chat as soon as it appears.
- Stop and the timer end the loop; the tab description and the “Чат для продолжения” hint were updated.

## What's new in 2.11.5

- **“Начать” now sends “Продолжи” into the last active chat too.** Previously the automatic start continuation worked only for a concrete chosen chat; now in both modes Vault opens the target chat (chosen or last active/open) and immediately sends the continuation text, confirming delivery from the chat log. If there is no active chat yet, Vault opens Codex for you to write the task.
- The tab description, Start tooltip and the “Чат для продолжения” text were updated.

## What's new in 2.11.4

- **“Начать” now sends “Продолжи” right away into a concrete chosen chat.** When a specific chat is selected in **Чат для продолжения**, Vault switches the account, opens that chat via `codex://threads/<id>`, maximizes Codex, pastes the continuation text and presses Enter, confirming delivery from the chat log. Previously Start only opened the chat and waited for the user to type a message.
- With **Последний активный чат** selected, the previous flow is kept: Codex opens for you to write the task, and the continuation is sent after an account switch.
- Longer first input delay after a cold Codex start; the tab description and Start tooltip were updated.

## What's new in 2.11.3

- **Choose the continuation chat.** The Autopilot tab now has a **Чат для продолжения** card: pick a concrete Codex chat from the searchable list (by title or folder) or keep **Последний активный** — the chat currently open in Codex. The choice is remembered in settings.
- **The chosen chat opens after an account switch.** Vault launches Codex via the `codex://threads/<id>` link and maximizes its window, so the continuation lands in the selected chat instead of a small window or the home screen.
- **Login validation before switching.** Vault refreshes the selected accounts' sessions and skips accounts whose refresh token was revoked, marking them **Нужен вход** (Codex no longer opens on the “Войти в ChatGPT” screen).
- **More reliable “Продолжи” delivery.** The composer is clicked in the text area, the window is focused and maximized before every attempt, and delivery is confirmed from the selected chat's log.

## What's new in 2.11.2

- **“Начать” switches the account immediately.** The Start button in Autopilot now picks the next available selected account (after the current one in the list, respecting quotas), closes Codex, switches the login and reopens Codex. Previously, if the active account was already selected, Vault only opened Codex and did not change the login. If no other selected account is available, Vault stays on the current one; if every selected account is exhausted, it reports the nearest reset and stops. The tab description was updated.

## What's new in 2.11.1

- **Autopilot.** The **Автопилот** tab (formerly “Ночной режим”) keeps a Codex task going across accounts without stopping at quota limits: it checks the active account’s quota every minute, and when the 5-hour or weekly limit runs out it closes Codex, switches the login to the next selected account, reopens the same chat and sends “Продолжи” (or custom text from the “Продолжение для Codex” block), confirming delivery via the chat log. When every selected account is exhausted, autopilot waits for the nearest reset and resumes. Exhaustion/recovery notifications are replaced by the autopilot journal and switch notices.

## What's new in 2.11.0

- Select the unavailable count to review and refresh just those profiles. Vault now requires two recent readings and compares the lower remaining percentage.
- Collapse groups, switch to compact rows and follow animated sorting. Both views use matching quota rings and show placeholders while missing readings load in the overview.
- Click a local profile in mini mode to switch. You can skip the confirmation and turn it back on in settings. Save your work in Codex before switching.
- Toggle charts between active time and quota use. Expand a reset to see profiles. Ctrl+P hides names and identifying tooltips.
- Set 5%, 10% or 20% alerts, quiet hours and subscription reminders. The widget shows seven days of usage and when both limits recover.
- The renamed Share page has local nickname notes, independent of invitations.

## Earlier versions

- **2.10.8:** the proxy opt-in offer now also appears on sign-in failures (including `403 Country, region, or territory not supported` and `token_exchange_failed`) and on quota/ping failures (403, 5xx, timeout, network, no readings); on Yes Vault checks and saves the proxy, then retries quota checks. Server: fixed a SQLite connection leak that caused HTTP 500 `unable to open database file`.
- **2.10.7:** shared-access members can be renamed in **Общие → Мои доступы**; the label is stored on the server and shown in the member list and lease holder name. The proxy is no longer enabled by default: on a `403` quota failure Vault briefly explains why and offers to enable `socks5://127.0.0.1:10808`; on Yes it checks, saves and applies the proxy and retries quota checks automatically.
- **2.10.6:** switching profiles no longer asks for confirmation when Codex fails to exit within 10 seconds. Vault force-closes the Codex process tree (including child `codex.exe` processes) and continues switching; a separate Codex CLI is still left untouched.
- **2.10.5:** `socks5://127.0.0.1:10808` (Happ) is now the default proxy for new installs and settings without `OpenAiProxy`; the settings status immediately shows the saved proxy. Clear the field to go direct/system proxy.
- **Link sign-in and OpenAI/Codex proxy (2.10.2–2.10.4).** **Добавить аккаунт → Войти через ChatGPT** creates a sign-in link that can be copied or opened in the browser. If the VPN only works in the browser, set a local SOCKS/HTTP proxy of the VPN client in **Настройки → Лимиты → Прокси для OpenAI и Codex** (for example Happ: `socks5://127.0.0.1:10808`). The **Проверить** button shows the external IP and region seen by ChatGPT; the proxy is used for quotas, pings and Codex CLI sign-in.
- **2.10.4:** fixed “Не удалось завершить вход” after the successful “Signed in to Codex” page — Codex left read-only `.tmp/plugins/.git` files in the temporary sign-in folder, so cleanup aborted an already completed login.
- **Direct quota checks via the ChatGPT API.** Vault fetches remaining quotas and refreshes expired logins itself, following Codex Switcher 0.2.25 (MIT). Codex CLI is no longer launched for every check; it is still used to sign in and switch accounts. On `403` Vault keeps the refresh token and retries later.
- **Shared access through a self-hosted server.** **Поделиться** in a profile creates a `cv1_…` code; **Общие → Принять** on another PC adds the account without an OpenAI login. Includes a single-device lease, member/code revocation and full close; incoming shared profiles are excluded from backups. See [SHARING.md](SHARING.md) (Russian).
- **Quota pings (warm-up), like Codex Switcher.** The **Пинг** button starts a new 5-hour window; per-profile auto-ping after reset, global auto-ping and scheduled ping times are available in settings.
- **Server-side updates.** On startup Vault checks the update manifest and offers the new version with a **Больше не предлагать это обновление** switch. **Настройки → О программе → Проверить обновления** checks manually. The EXE is downloaded over HTTPS, verified by SHA-256, saved next to the current version and launched after a profile backup.
- **2.10.1:** fixed a restart crash after accepting a shared account on a clean Vault with no local profiles.

Full changelog and Russian user guide: [CHANGELOG.md](CHANGELOG.md).

| Shared access | Update prompt |
| --- | --- |
| ![Shared access](docs/sharing.png) | ![Update prompt](docs/update-prompt.png) |

## First run

1. [Download the Windows installer](https://paralichevsky.ru/codex-vault.html?lang=en) and follow the setup wizard.
2. Open Codex Vault from Start. If you have no profiles yet, choose **Аккаунты** (Accounts) → **Добавить аккаунт** (Add account) and follow the prompts for your own profile. Signing in and switching still use the installed Codex; quotas are checked directly via the ChatGPT API. If the VPN only works in the browser, configure the VPN client's proxy in **Настройки → Лимиты**.
3. Open **Обзор** (Overview). Click a row to inspect a profile or its arrow to preview both quotas. Switching requires a separate click on **Переключить** (Switch). Save your work in Codex first.

## Reading the dashboard

| Russian label | Meaning |
| --- | --- |
| 5 часов / Неделя | Quota **remaining** over five hours and one week. Green means plenty left, yellow is near half and red is low. |
| Сброс | The next reset for that window in local time. |
| Недоступен | A stale, incomplete or missing reading. A dash means no reading is available. |
| Активен | Current login in Codex. Highlighting is independent of the remaining quota. |

If a check returns **403** or `403 HTML`, open **Диагностика** (Diagnostics) to see the source and time of the last reading. This is often a Cloudflare block for the current IP/VPN: check whether `chatgpt.com` opens in your browser. A failed request does not imply zero quota. If local events are enabled, readings can also update as you work in Codex.

## Working in Vault

| Quick preview | Command palette |
| --- | --- |
| ![Profile drawer with both resets](docs/profile-drawer.png) | ![Profile and command search](docs/commands.png) |
| Select the arrow on an overview row. | Press **Ctrl + K**, type part of a name, then use the arrow keys and Enter. |

- **Активность** (Activity) shows daily usage in percentage points. **Календарь** (Calendar) tracks subscription end dates.
- **Оформление** (Appearance) controls profile colors, backgrounds, panel opacity and wave motion. Keep custom PNG or JPEG files in their original location.
- **Мини-режим** (Mini mode) shows all profiles in a compact list. **Виджет** (Widget) shows the current profile. Windows notifications are optional.

<details>
<summary>Mini mode, widget and appearance</summary>

![Mini mode](docs/mini.png)
![Widget](docs/widget.png)

![Appearance controls](docs/appearance-3.png)
</details>

## Shortcuts

| Action | Keys | Action | Keys |
| --- | --- | --- | --- |
| Overview | Ctrl + D | Commands | Ctrl + K |
| Find profile | Ctrl + F | Check quotas | Ctrl + R |
| Mini mode | Ctrl + M | Widget | Ctrl + W |
| Hide names and emails | Ctrl + P | Calendar | Ctrl + Shift + K |

## Privacy

Use only your own profiles. Before sharing your screen, press **Ctrl + P** and check your wallpaper. Custom backgrounds remain visible. Enable Windows Hello to lock the app with **Ctrl + L**.

Keep backups separate from the source tree. They are tied to the same Windows account and computer. When reporting an issue, share the version, steps and a redacted screenshot. Keep sign-in data, private logs and backups out of issue reports.

[Build and test](START-HERE.md) · [Changelog](CHANGELOG.md) · [Shared access and server](SHARING.md) (Russian) · [Third-party notices](ThirdPartyNotices.txt) · [PARALICHEVSKY](https://paralichevsky.ru/)

Codex Vault is an independent project. OpenAI does not publish or support it.
