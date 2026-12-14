<p align="center"><img src="docs/orbit.svg" width="82" alt=""></p>
<h1 align="center">Codex Vault</h1>
<p align="center"><b>See your Codex profiles, remaining quotas and reset times in one Windows app.</b></p>
<p align="center"><a href="README.md">Русский</a> · English　 /　 <a href="https://paralichevsky.ru/codex-vault.html?lang=en">Download for Windows x64</a> · <a href="START-HERE.md#build">Build from source</a></p>

![Codex Vault overview with example profiles and five-hour and weekly quotas](docs/overview.png)

**2.7.0** · Windows x64 · C# / WPF · .NET 10 · The application interface is in Russian.

Check the overview before starting a long task. In the example above, Studio has 82% left for the five-hour window and 85% for the week. Reserve has 92% and 22%. Vault suggests Studio because it compares the smaller remaining percentage for each profile.

## First run

1. [Download the Windows ZIP](https://paralichevsky.ru/codex-vault.html?lang=en) and extract it. The .NET runtime is included. If an earlier version is running, quit it from the system tray.
2. Run `CodexAccounts.exe`. Choose **Аккаунты** (Accounts) → **Добавить аккаунт** (Add account) and follow the prompts for your own profile. Direct quota checks require Codex CLI.
3. Open **Обзор** (Overview). Click a row to inspect a profile or its arrow to preview both quotas. Switching requires a separate click on **Переключить** (Switch). Save your work in Codex first.

## Reading the dashboard

| Russian label | Meaning |
| --- | --- |
| 5 часов / Неделя | Quota **remaining** over five hours and one week. Green means plenty left, yellow is near half and red is low. |
| Сброс | The next reset for that window in local time. |
| Архив / ! | An older reading, excluded from recommendations. A dash means no reading is available. |
| Выбор Vault | The suggested profile within the current group and search. If only one window is known, Vault uses that window. Ties favor the active profile, then pinned profiles. |

If a check returns **403**, open **Диагностика** (Diagnostics) to see the source and time of the last reading. A failed request does not imply zero quota. If local events are enabled, readings can also update as you work in Codex.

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

[Build and test](START-HERE.md#build) · [Third-party notices](ThirdPartyNotices.txt) · [PARALICHEVSKY](https://paralichevsky.ru/)

Codex Vault is an independent project. OpenAI does not publish or support it.
