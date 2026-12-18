using System.Windows;
using System.Windows.Controls;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    // Only application-owned strings are passed to T. Never translate editable data or profile names.
    private static readonly Dictionary<string,string> Translations=new(StringComparer.Ordinal){
        ["Планировщик"]="Planner",["Исчерпан"]="Exhausted",["Доступен"]="Available",["Свернуть группу"]="Collapse group",["Развернуть группу"]="Expand group",
        ["Меню свёрнуто по ширине окна"]="Sidebar collapsed to fit",["На всю ширину"]="Full width",["В одну колонку"]="One column",["Вверх"]="Move up",["Вниз"]="Move down",
        ["Пинг квоты (Warm-up): минимальный запрос запускает окно 5 часов"]="A warm-up request starts a 5-hour window",
        ["Сумма наблюдаемых снижений остатка в процентных пунктах. Учитываются замеры с интервалом до 35 минут. Прочерк — нет замеров."]="Sum of observed decreases in percentage points, using readings up to 35 minutes apart. A dash means no data.",
        ["Найти профиль"]="Find profile",["Показать или скрыть виджет"]="Toggle widget",["Компактный список"]="Compact list",["Развернуть список"]="Expand list",
        ["За этот период нет замеров времени"]="No time readings in this period",["Недоступен"]="Unavailable",["Проверка…"]="Checking…",["Сохранённый аккаунт"]="Saved account",["Нет активного входа"]="No active login",
        ["Время в окне и лимиты"]="Active time and limits",["Обновить недоступные"]="Refresh unavailable",["7 дней ▾"]="7 days ▾",["Проверка лимитов через API ChatGPT."]="Check limits via the ChatGPT API.",
        ["Закрепить профиль"]="Pin profile",["Изменить или убрать профиль"]="Edit or remove profile",["Поделиться аккаунтом"]="Share account",["Переключить"]="Switch",
        ["Сохрани работу. Vault закроет Codex и применит выбранный профиль."]="Save your work. Vault will close Codex and apply the selected profile.",
        ["Импортировать все аккаунты из файла .cswf"]="Import all accounts from a .cswf file",["Создать приглашение и отправить вход через сервер"]="Create an invitation and share access through the server",
        ["Средний остаток по свежим замерам"]="Average of recent readings",["Укажи стоимость в настройках профиля."]="Enter costs in profile settings.",
        ["Обзор"]="Overview",["Аккаунты"]="Accounts",["Активность"]="Activity",["Календарь"]="Calendar",["Диагностика"]="Diagnostics",
        ["Поделиться"]="Share",["Автопилот"]="Autopilot",["Оформление"]="Appearance",["Настройки"]="Settings",["Локальное хранилище"]="Local storage",
        ["Свернуть меню"]="Collapse menu",["Развернуть меню"]="Expand menu",["Боковое меню"]="Sidebar",["Команды"]="Commands",["Палитра команд"]="Command menu",
        ["Свернуть"]="Minimize",["Развернуть"]="Expand",["Восстановить"]="Restore",["Закрыть"]="Close",["Открыть Codex"]="Open Codex",["Уведомления"]="Notifications",
        ["Поиск профиля"]="Find profile",["Поиск"]="Search",["Обновить все лимиты"]="Refresh all limits",["Обновить"]="Refresh",["Скрыть имена и почту"]="Hide names and emails",
        ["Показать имена и почту"]="Show names and emails",["Скрыть"]="Hide",["Показать"]="Show",["Виджет над всеми окнами"]="Always on top widget",
        ["Виджет"]="Widget",["Мини-режим"]="Mini mode",["Свернуть в трей"]="Minimize to tray",["В трей"]="Tray",["Рабочее пространство"]="Workspace",
        ["Хранилище"]="Storage",["Поиск по имени или почте"]="Search by name or email",["Поиск по номеру профиля"]="Search by profile number",
        ["Все группы"]="All groups",["Без группы"]="Ungrouped",["Добавить аккаунт"]="Add account",["Добавить по email"]="Add by email",
        ["Войти через ChatGPT"]="Sign in with ChatGPT",["Сохранить текущий вход"]="Save current login",["Импорт из Codex Switcher"]="Import from Codex Switcher",
        ["Импортировать auth.json"]="Import auth.json",["Изменить профиль"]="Edit profile",["Закрепить"]="Pin",["Открепить"]="Unpin",
        ["Остаток лимитов"]="Remaining limits",["Лимиты"]="Limits",["Включить профиль"]="Activate profile",["Пинг квоты"]="Quota ping",["Пинг"]="Ping",
        ["Расход лимитов"]="Usage",["График  ↗"]="Chart  ↗",["К активности  ↗"]="Activity  ↗",["Сегодня"]="Today",["Завтра"]="Tomorrow",["За 7 дней"]="Last 7 days",["За 30 дней"]="Last 30 days",
        ["Время"]="Time",["Расход за 7 дней"]="Weekly usage",["График появится после двух замеров"]="The chart needs two readings",
        ["Переключение"]="Switching",["Открывать Codex после переключения"]="Open Codex after switching",["Вернуть прошлый вход"]="Restore previous login",
        ["РЕКОМЕНДАЦИЯ   VAULT"]="VAULT   PICK",["АКТИВНЫЙ   ПРОФИЛЬ"]="ACTIVE   PROFILE",["Настроить обзор"]="Customize overview",
        ["Сбросить поиск и группу"]="Clear search and group",["Сбросить"]="Reset",["К профилю ↗"]="Profile ↗",["Открыть выбранный профиль"]="Open selected profile",
        ["История переключений"]="Switch history",["Ближайшие сбросы"]="Upcoming resets",["Отменить"]="Undo",["Разблокировать через Windows Hello"]="Unlock with Windows Hello",
        ["Доступно"]="Available",["Недоступно"]="Unavailable",["Лимит исчерпан"]="Exhausted",["Исчерпано"]="Exhausted",["Ближайший сброс"]="Next reset",["Профиль"]="Profile",["Тариф"]="Plan",["5 часов"]="5 hours",["Неделя"]="Week",["Сброс 5 ч"]="5h reset",["Статус"]="Status",["Выбор Vault"]="Vault pick",["Активен"]="Active",
        ["Сначала активный"]="Active first",["Остаток за 5 часов ↓"]="5h left ↓",["Остаток за неделю ↓"]="Week left ↓",["По тарифу"]="By plan",["По имени"]="By name",["Свой порядок"]="Custom order",["Умный порядок"]="Smart order",
        ["Нет профилей"]="No profiles",["Нет рекомендации"]="No suggestion",["Нет данных"]="No data",["Нет замера"]="No reading",["Выбрать профиль"]="Select profile",["Открыть профиль"]="Open profile",
        ["Без групп"]="Ungroup",["По группам"]="Group",["Крупнее"]="Larger",["Компактно"]="Compact",["Обзор и профиль"]="Overview and profile",
        ["Активный профиль"]="Active profile",["Последние события"]="Recent events",["Календарь подписок"]="Subscriptions",["Стоимость подписок"]="Subscription costs",
        ["Готово"]="Done",["Открыть"]="Open",["Открыть ↗"]="Open ↗",["Тема и цвет"]="Theme and color",["Фон окна"]="Wallpaper",["Оформление профиля"]="Profile style",["Эффекты"]="Effects",["Материалы и движение"]="Glass and motion",
        ["Живой фон"]="Live wallpaper",["Изменения сохраняются автоматически"]="Changes are saved automatically",["Хром"]="Chrome",["Ирис"]="Iris",["Океан"]="Ocean",["Акцент интерфейса"]="Accent",["Окно"]="Window",["Свой цвет"]="Custom color",["Моя палитра"]="My palette",["Вернуть «Хром»"]="Use Chrome",["Экспорт"]="Export",["Импорт"]="Import",
        ["Непрозрачность"]="Opacity",["Параметры сцены"]="Scene settings",["Файл с компьютера"]="Local file",["Скорость"]="Speed",["Цвет сцены"]="Saturation",["Яркость"]="Brightness",["Убрать"]="Remove",["Размытие"]="Blur",["Яркость фона"]="Brightness",["Непрозрачность окна"]="Window opacity",["Выбрать фон"]="Choose wallpaper",["Заменить"]="Replace",
        ["Полупрозрачные панели"]="Glass panels",["Плотность панелей"]="Panel density",["Встроенный фон"]="Built-in wallpaper",["Движение фона"]="Background motion",["Отклик"]="Feedback",["Интенсивность"]="Intensity",["Плавные переходы"]="Smooth transitions",["Короткие уведомления"]="Show banners",
        ["Основные"]="General",["Защита и копии"]="Security & backups",["О программе"]="About",["Клавиши"]="Shortcuts",["Запуск и работа"]="Startup",["Интерфейс"]="Interface",["Масштаб"]="Scale",["Быстрые действия"]="Quick actions",["Язык / Language"]="Language",["Меню из любого окна"]="Global commands",
        ["Запускать в трее вместе с Windows"]="Start in the tray with Windows",["Учитывать время в активном окне"]="Track time in the active window",["Подтверждать переключение в мини-режиме"]="Confirm switching in mini mode",["Компактный список профилей"]="Compact profile list",["Разделять профили по группам в обзоре"]="Group profiles in overview",
        ["Поверх других окон"]="Always on top",["Размер"]="Size",["Стиль"]="Style",["Карточка"]="Card",["Положение Island"]="Island position",["Своё место"]="Custom",
        ["Перетащи Island за логотип, проценты или свободное место. Положение сохранится. Кнопки работают как обычно."]="Drag the logo, percentages, or empty space to move Island. Vault remembers its position. Buttons still work normally.",
        ["Сверху"]="Top",["Снизу"]="Bottom",["Справа"]="Right",["Слева"]="Left",["Маленький"]="Small",["Средний"]="Medium",["Большой"]="Large",
        ["Показывать виджет"]="Show widget",["Кольца вместо полос"]="Use rings",["Название профиля"]="Profile name",["Время до сброса"]="Time to reset",["График расхода за 7 дней"]="7-day chart",
        ["Лимиты и уведомления"]="Limits and notifications",["Обновление данных"]="Refresh",["Уведомления Windows"]="Windows notifications",["Тихие часы"]="Quiet hours",["Источники лимитов"]="Sources",["Блокировка"]="Lock",["Резервные копии"]="Backups",
        ["Список пуст. Проверь поиск и выбранную группу, чтобы увидеть профили."]="No profiles match. Check your search and group filter.",
        ["Обучение"]="Learning",["Назад"]="Back",
        ["Левое кольцо показывает остаток на 5 часов, правое — на неделю. Под процентами указано время сброса."]="The left ring shows your remaining 5-hour quota. The right ring shows your weekly quota. Reset times appear below the percentages.",
        ["Кнопка рядом с сортировкой открывает редактор блоков обзора."]="The button next to sorting opens the overview layout editor.",
        ["Выбери профиль слева, чтобы увидеть его лимиты и историю расхода."]="Choose a profile on the left to see its limits and usage history.",
        ["Кнопка «Скрыть» вверху прячет имена и адреса почты."]="Use Hide in the top bar to conceal names and email addresses.",
        ["Кнопка «Показать» вверху вернёт имена и адреса почты."]="Use Show in the top bar to reveal names and email addresses.",
        ["Нажми «Добавить аккаунт» и войди через браузер. Профиль появится в списке слева."]="Select Add account and sign in through your browser. The profile will appear in the list on the left.",
        ["Что нового"]="What's new",["Знакомство с Vault"]="Tour Vault",["Демо-снимок 16:9"]="Demo screenshot 16:9",["Сочетания внутри Vault"]="App shortcuts",["Команды и профили"]="Commands and profiles",["Введите команду или имя профиля…"]="Type a command or profile name…",["↑ ↓   Выбор        Enter   Открыть        Esc   Закрыть"]="↑ ↓   Select        Enter   Open        Esc   Close",
        ["Задача для Codex"]="Task for Codex",["Сохранить"]="Save",["Очистить"]="Clear",["Настроить"]="Configure",["Отмена"]="Cancel",["Далее"]="Next",["Посмотреть"]="Explore",["Попробовать"]="Try it",["Твой обзор"]="Your overview",["Профили"]="Profiles",
        ["Перетаскивай строки за ручку. Закреплённые блоки будут над списком аккаунтов. Две колонки доступны в широком окне."]="Drag a handle to move a row. Pinned cards appear above accounts. Wide windows support two columns.",
        ["Автопилот по умолчанию работает в фоне с текущего профиля. Выбери чат перед запуском. Для смены аккаунтов доступен режим «Через окно»."]="Autopilot defaults to Background with the current profile. Select a chat before starting. Use Desktop window for profile switching.",
        ["Сброс"]="Reset",["Пока нет свежих замеров"]="No recent readings",["Выбери профиль"]="Pick a profile",["Активен в Codex"]="Active in Codex",["Добавь аккаунт"]="Add an account",["Уже активен"]="Already active",["Лучший запас"]="Best balance",
        ["Новых событий нет"]="No recent events",["Уведомление"]="Notification",["Содержимое скрыто"]="Content hidden",["Нет активного профиля"]="No active profile",["Нет свежих данных"]="No fresh readings",["Лимиты профиля"]="Profile limits",["Сбросить фильтр"]="Clear filter",
        ["Проверить все через CLI"]="Check all via CLI",["Проверить хранилище"]="Check storage",["Журнал"]="Log",["Импорт замера"]="Import reading",["Запрос для Codex"]="Prompt for Codex",["Повторить"]="Retry",["Окончание периода подписки"]="Subscription end dates",["Изменить"]="Edit",["Переключения"]="Switches",["История по дням"]="Daily history",["12 месяцев"]="12 months",["Дата"]="Date",["В окне"]="Active time",["Группа"]="Group",["Начать"]="Start",["Остановить"]="Stop"
    };
    private string UiCountdown(DateTimeOffset when,DateTimeOffset now){
        if(!options.English)return Metrics.Countdown(when,now);
        if(when<=now)return "Awaiting reset";
        var d=TimeSpan.FromMinutes(Math.Ceiling((when-now).TotalMinutes));
        return d.Days>0?$"in {d.Days}d {d.Hours}h":d.Hours>0?$"in {d.Hours}h {d.Minutes}m":$"in {d.Minutes}m";
    }
    private string T(string s){
        if(!options.English)return s;
        int n=s.IndexOf(" · Ctrl+",StringComparison.Ordinal);
        if(n>0)return T(s[..n])+s[n..];
        if(Translations.TryGetValue(s,out var t))return t;
        return s=="Рабочее пространство     /     "?"Workspace     /     ":s;
    }
    private void LocalizeXaml(){
        foreach(var label in StaticLabels)Resources[label.Key]=T(label.Value);
        ApplyHints();
    }
    private void SetLanguage(bool english){
        options.English=english;LocalizeXaml();graphKey=profileGraphKey=lastActivity=null;
        if(IsLoaded){Refresh();UpdateTools();ShowView();UpdateWidget();}
    }
}