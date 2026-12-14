# Codex Vault 2.7.0 — исходный проект

Открой папку целиком или файл `CodexAccounts.csproj`. Это настольное приложение для Windows x64 на C# и WPF. Внутреннее имя проекта и EXE — CodexAccounts.

## Как собрать и проверить

1. Для сборки нужен .NET 10 SDK x64. При необходимости `Build.ps1` может читать путь к SDK из `dotnet.local.txt`. На другом компьютере скрипт ищет `dotnet.exe` в PATH. Первое восстановление пакетов может потребовать доступа к NuGet.
2. Запусти `Build.cmd` или выполни в PowerShell команду `.\Build.ps1 -Verify`. Чтобы явно выбрать SDK, используй `.\Build.ps1 -Dotnet "C:\Program Files\dotnet\dotnet.exe" -Verify`.
3. Готовая сборка появится в `bin\VaultRelease\2.7.0`. Для новой версии папка получит номер из проекта. Отчёт и снимки интерфейса появятся в `bin\VaultRelease\verify-*`. Успешная проверка заканчивается строкой `PASS`. Режим проверки использует тестовые профили.
4. Чтобы собрать без проверки, запусти `.\Build.ps1`. При повторной сборке той же версии закрой ранее запущенный EXE из выходной папки.

## Где менять интерфейс

| Файлы | Назначение |
|---|---|
| `MainWindow.xaml`, `MainWindow.xaml.cs` | Разметка, стили, главное окно |
| `ChromeBoard.cs`, `Overview.cs`, `SmartProfiles.cs` | Обзор, таблица и шкалы |
| `Interaction.cs`, `FrostPane.cs`, `QuickActions.cs` | Анимации, полупрозрачные панели, меню и поиск команд |
| `Appearance.cs`, `StyleDialog.cs`, `SectionDialog.cs`, `Preferences.cs` | Фон, оформление и настройки |
| `VaultArt.cs`, `app.ico`, `Visuals.cs` | Логотип, иконка приложения, индикаторы |
| `App.xaml.cs`, `*Tests.cs`, `Synthetic.cswf` | Запуск проверок, тесты и встроенный синтетический образец |

Файл `UsageClient.cs` сохранён для полноты копии. В версии 2.7.0 он исключён из компиляции в файле проекта. В `README.md` находится руководство пользователя.

<a id="build"></a>

## Build and test

On Windows x64, install the .NET 10 SDK and open PowerShell in the folder containing `CodexAccounts.csproj`. The first run may need NuGet access.

```powershell
.\Build.ps1 -Verify
```

The self-contained executable goes to `bin\VaultRelease\2.7.0\CodexAccounts.exe`. Look for `PASS` and the test report in `bin\VaultRelease\verify-*`. To build without running the synthetic tests, omit `-Verify`. Use `-Dotnet` to specify the SDK executable and `-OutputRoot` to redirect build artifacts.

| Files | Purpose |
| --- | --- |
| `MainWindow.xaml`, `MainWindow.xaml.cs` | Window layout and controls |
| `ChromeBoard.cs`, `Overview.cs`, `SmartProfiles.cs` | Dashboard, meters and recommendations |
| `Interaction.cs`, `FrostPane.cs`, `QuickActions.cs` | Motion, panels and commands |
| `Appearance.cs`, `StyleDialog.cs`, `SectionDialog.cs`, `Preferences.cs` | Themes and preferences |
| `VaultArt.cs`, `app.ico`, `Visuals.cs` | Brand and indicators |
| `App.xaml.cs`, `*Tests.cs`, `Synthetic.cswf` | Verification and synthetic data |

The project excludes the legacy file `UsageClient.cs` from compilation. Keep local settings, private data and build outputs outside commits.
