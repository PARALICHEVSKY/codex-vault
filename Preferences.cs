using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private readonly Options options;
    private static readonly string[] OrderTitles = ["Сначала активный","Остаток за 5 часов ↓","Остаток за неделю ↓","По тарифу","Ближайший сброс","По имени","Свой порядок","Умный порядок"];
    private string NameFor(Profile p) => options.Private ? $"Аккаунт {store.Data.Profiles.FindIndex(x=>x.Identity.Id==p.Identity.Id)+1:00}" : p.Label;
    private string TrayLine(Profile p)
    {
        string Format(QuotaWindow? q) => q==null ? "—" : $"{q.Remaining:0}%";
        bool stale = Old(p);
        return (stale?"~ ":"")+$"5 ч  {Format(p.Quotas?.Windows.Short)}   ·   7 дн  {Format(p.Quotas?.Windows.Long)}";
    }

    private void SaveOptions()
    {
        if(preview) return;
        try { options.Write(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        { Journal.Write(EventKind.Settings);Say("Настройки действуют до выхода. Проверь доступ к папке CodexAccounts.",true); }
    }

    private void SaveReopen(object sender, RoutedEventArgs e) { options.Reopen=Reopen.IsChecked==true; SaveOptions(); }

    private void ListResized(object sender, SizeChangedEventArgs e) => AdjustList();
    private void AdjustList()
    {
        if(ProfileList!=null) ProfileList.Tag=options.Compact && (store.Data.Profiles.Count>=12 || ProfileList.ActualHeight<498) ? "Tight" : "Normal";
    }

    private void UpdateTools()
    {
        AdjustList();
        SortTitle.Text=T(OrderTitles[(int)options.Sort]);
        PrivacyIcon.Text=options.Private?"\uED1A":"\uE7B3";
        PrivacyText.Text=T(options.Private?"Показать":"Скрыть");
        Privacy.Tag=options.Private?"On":null;
        Privacy.ToolTip=ShortcutLabel(T(options.Private?"Показать имена и почту":"Скрыть имена и почту")+" · Ctrl+P");
        System.Windows.Automation.AutomationProperties.SetName(Privacy,Privacy.ToolTip.ToString());
        Dense.ToolTip=options.Compact?"Развернуть список":"Компактный список";
        Privacy.Foreground=options.Private?Brushes.Aquamarine:Brushes.White;
        Dense.Foreground=options.Compact?Brushes.White:Subtle;
        SearchHint.Text=T(options.Private?"Поиск по номеру профиля":"Поиск по имени или почте");
        if(tray!=null && !locked)
        {
            var active=store.Data.Profiles.Find(p=>p.Identity.Id==activeId);
            UpdateTrayIcon(active);
            tray.Text=active==null?"Codex Vault":"Codex Vault\n"+TrayLine(active);
        }
    }

    private void TogglePrivacy(object sender, RoutedEventArgs e)
    {
        if(operation!=null) return;
        options.Private=!options.Private;
        DismissToasts();CloseIsland();
        Search.Clear();
        Status.Text="";
        Notice.Visibility=Visibility.Collapsed;
        ApplyTheme();SaveOptions(); Refresh();ShowView();UpdateWidget();if(mini)RenderMini();
    }

    private void ToggleCompact(object sender, RoutedEventArgs e)
    {
        options.Compact=!options.Compact;
        SaveOptions(); Refresh();
    }

    private async void PinClick(object sender, RoutedEventArgs e)
    {
        if(Selected is not {} p || operation!=null) return;
        await Run("Сохраняю…",_=>{
            store.Pin(p);
            Notice.Visibility=Visibility.Collapsed;
            Refresh(p.Identity.Id);
            var expected=!p.Pinned;
            Banner(expected?"Профиль закреплён":"Профиль откреплён",()=>{
                var current=store.Data.Profiles.Find(x=>x.Identity.Id==p.Identity.Id);
                if(current==null || current.Pinned!=expected)return;
                var undoTask=Run("Возвращаю закрепление…",ct=>{store.Pin(current);Notice.Visibility=Visibility.Collapsed;return Task.CompletedTask;});
            });
            return Task.CompletedTask;
        });
    }

    private void SortClick(object sender, RoutedEventArgs e)
    {
        var menu=new ContextMenu { Background=Background,Foreground=Foreground,BorderBrush=Brushes.DarkSlateGray,
            PlacementTarget=(Button)sender, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth=((Button)sender).ActualWidth };
        foreach(SortMode key in Enum.GetValues<SortMode>())
        {
            var option=new MenuItem {Header=T(OrderTitles[(int)key]), IsChecked=options.Sort==key, Padding=new Thickness(10,6,8,6)};
            option.Click+=(_,_)=>ApplySort(key);
            menu.Items.Add(option);
        }
        ShowPopup(menu);
    }

    private Window SettingsDialog(out Button copy, out Button restore)
    {
        var dialog=new SectionDialog(this,"Настройки");
        var general=dialog.AddPage("Основные","\uE713");
        var stack=GroupPanel(general,"Запуск и работа");
        void Description(string text)=>Note(stack,text);
        void AddToggle(string label,bool value,Action<bool> apply)
        {
            var line=new DockPanel {Margin=new Thickness(0,6,0,8)};
            var toggle=new CheckBox {IsChecked=value,Style=(Style)FindResource("Switch")};
            System.Windows.Automation.AutomationProperties.SetName(toggle,label);
            toggle.Click+=(_,_)=>{
                try { apply(toggle.IsChecked==true); SaveOptions(); }
                catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    toggle.IsChecked=!(toggle.IsChecked==true);
                    MessageBox.Show(dialog,"Не удалось изменить настройку Windows.");
                }
            };
            DockPanel.SetDock(toggle,Dock.Right);
            line.Children.Add(toggle);
            line.Children.Add(new TextBlock{Text=T(label),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap});
            stack.Children.Add(line);
        }

        void Choice(string label,string[] values,int index,Action<int> change)
        {
            values=values.Select(T).ToArray();label=T(label);
            var line=new DockPanel{Margin=new Thickness(0,5,0,7)};
            var choice=new Button{Style=(Style)FindResource("BoardAction"),Content=values[index]+"  ▾",MinHeight=30,MinWidth=106,Padding=new Thickness(9,3,9,3)};
            choice.Click+=(_,_)=>{
                var menu=new ContextMenu{Background=Background,Foreground=Foreground,PlacementTarget=choice,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
                foreach(var i in Enumerable.Range(0,values.Length))
                {
                    var opt=new MenuItem{Header=values[i],IsChecked=i==index};
                    opt.Click+=(_,_)=>{index=i;change(i);choice.Content=values[i]+"  ▾";SaveOptions();};
                    menu.Items.Add(opt);
                }
                ShowPopup(menu);
            };
            DockPanel.SetDock(choice,Dock.Right);line.Children.Add(choice);line.Children.Add(Caption(label));
            stack.Children.Add(line);
        }
        bool startup=false;
        try { startup=!preview && Options.Startup; } catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) {}
        AddToggle("Запускать в трее вместе с Windows",startup,v=>{if(!preview) Options.Startup=v;});
        AddToggle("Учитывать время в активном окне",options.TrackTime,v=>{options.TrackTime=v;previousProfile=null;FlushTime();});
        Description("Время учитывается при работе в окне Codex или ChatGPT. Простой больше двух минут исключён.");
        AddToggle("Подтверждать переключение в мини-режиме",options.ConfirmMini,v=>options.ConfirmMini=v);
        AddToggle("Компактный список профилей",options.Compact,v=>{options.Compact=v;Refresh();});
        AddToggle("Разделять профили по группам в обзоре",options.GroupRows,v=>{options.GroupRows=v;QueueRender();});
        stack=GroupPanel(general,"Интерфейс");
        Choice("Язык / Language",["Русский","English · Beta"],options.English?1:0,i=>{SetLanguage(i==1);dialog.Close();});
        RangeRow(stack,"Масштаб",75,150,options.UiScale," %",v=>{options.UiScale=v;FitScale();ResizeBoard();QueueRender();SaveOptions();});
        Note(stack,"Масштаб ограничен размером окна, чтобы все кнопки оставались доступны.");
        AddToggle("Меню из любого окна · Ctrl+Alt+K",options.GlobalCommands,v=>{
            if(!GlobalKey(v))throw new System.IO.IOException();
            options.GlobalCommands=v;
        });
        stack=GroupPanel(general,"Быстрые действия");
        foreach(var (action,keys) in new[]{("Палитра команд","Ctrl + K"),("Календарь","Ctrl + Shift + K"),("Поиск профиля","Ctrl + F"),("Скрыть имена и почту","Ctrl + P"),("Мини-режим","Ctrl + M"),("Виджет","Ctrl + W"),("Обзор и профиль","Ctrl + D")})
        {
            var row=new DockPanel{Margin=new Thickness(0,4,0,4)};
            var key=new Border{Child=Caption(ShortcutLabel(keys),12,Brushes.Gainsboro,true),Padding=new Thickness(9,3,9,3),
                CornerRadius=new CornerRadius(6),Background=VaultArt.Paint("292929")};
            DockPanel.SetDock(key,Dock.Right);row.Children.Add(key);row.Children.Add(Caption(T(action)));stack.Children.Add(row);
        }
        var widgetPage=dialog.AddPage("Виджет","\uE9D9");
        stack=GroupPanel(widgetPage,"Поверх других окон");
        options.WidgetSize=Math.Clamp(options.WidgetSize,0,2);
        Choice("Стиль",["Карточка","Vault Island"],options.Island?1:0,i=>{options.Island=i==1;UpdateWidget();});
        Choice("Положение Island",["Сверху","Снизу","Справа","Слева","Своё место"],Math.Clamp(options.IslandDock,0,4),i=>{options.IslandDock=i;UpdateWidget();});
        Note(stack,"Перетащи Island за логотип, проценты или свободное место. Положение сохранится. Кнопки работают как обычно.");
        Choice("Размер",["Маленький","Средний","Большой"],options.WidgetSize,i=>{options.WidgetSize=i;UpdateWidget();});
        AddToggle("Показывать виджет",options.ShowWidget,v=>{options.ShowWidget=v;UpdateWidget();});
        AddToggle("Кольца вместо полос",options.Rings,v=>{options.Rings=v;UpdateWidget();});
        AddToggle("Название профиля",options.WidgetName,v=>{options.WidgetName=v;UpdateWidget();});
        AddToggle("Время до сброса",options.WidgetReset,v=>{options.WidgetReset=v;UpdateWidget();});
        AddToggle("График расхода за 7 дней",options.WidgetHistory,v=>{options.WidgetHistory=v;UpdateWidget();});
        RangeRow(stack,"Непрозрачность",55,100,options.WidgetOpacity," %",v=>{options.WidgetOpacity=v;SaveOptions();UpdateWidget();});
        Note(stack,"При наведении видны оба времени сброса. Если лимит исчерпан, виджет показывает, когда ожидается его восстановление.");
        Note(stack,"Показать или скрыть виджет можно сочетанием Ctrl + W.");
        var checks=dialog.AddPage("Лимиты","\uE823","Лимиты и уведомления");
        stack=GroupPanel(checks,"Обновление данных");
        int[] intervals=[1,2,5,10,15,30];
        Choice("Проверка лимитов",intervals.Select(x=>x+" мин").ToArray(),Array.IndexOf(intervals,options.Minutes),
            i=>{options.Minutes=intervals[i];schedule.SetMinutes(options.Minutes);SetSyncLabel();});
        AddToggle("Уведомления Windows",options.Alerts,v=>options.Alerts=v);
        var levels=new[]{5,10,20};
        Choice("Предупреждать при остатке",["5%","10%","20%"],Array.IndexOf(levels,options.AlertThreshold),i=>options.AlertThreshold=levels[i]);
        var reminders=new[]{1,3,7};
        Choice("Окончание подписки",["За сутки","За 3 дня и сутки","За 7 дней и сутки"],Array.IndexOf(reminders,options.ReminderDays),i=>options.ReminderDays=reminders[i]);
        AddToggle("Тихие часы",options.Quiet,v=>options.Quiet=v);
        var hours=Enumerable.Range(0,24).Select(h=>$"{h:00}:00").ToArray();
        Choice("Начало тишины",hours,options.QuietFrom,i=>options.QuietFrom=i);
        Choice("Конец тишины",hours,options.QuietUntil,i=>options.QuietUntil=i);
        Description("В тихие часы события видны только под колокольчиком. Одинаковое время отключает тишину. Запоминаются 60 последних событий.");

        stack=GroupPanel(checks,"Источники лимитов");
        AddToggle("Получать лимиты из событий Codex",options.LocalUsage,v=>{
            options.LocalUsage=v;nextLocal=default;Refresh();
        });
        Description("Каждые 12 секунд Vault ищет свежие показания в локальных журналах Codex. Используются только события с однозначной привязкой к профилю. Тексты чатов не сохраняются.");
        AddToggle("Авто-пинг всех аккаунтов после сброса окна", options.AutoPingAll, v => { options.AutoPingAll = v; nextAutoPing = default; Refresh(); });
        Description("Пинг (Warm-up) отправляет минимальный запрос Codex и запускает новое 5-часовое окно квоты, как в Codex Switcher. После сброса окна Vault пингует каждый аккаунт один раз; если недельный лимит исчерпан — пропускает. Для отдельных профилей авто-пинг включается в редакторе профиля.");
        AddToggle("Пинги по расписанию", options.TimedPingEnabled, v => { options.TimedPingEnabled = v; nextAutoPing = default; });
        var timedRow = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
        TextBox pingTimesBox = null!;
        var saveTimes = PageAction("Сохранить", () =>
        {
            if (TryNormalizePingTimes(pingTimesBox.Text, out var normalized, out var error))
            {
                options.PingTimes = normalized; pingTimesBox.Text = normalized; SaveOptions();
                Say(normalized.Length == 0 ? "Расписание пингов очищено." : "Расписание пингов сохранено.");
            }
            else Say(error, true);
        }, false, true);
        DockPanel.SetDock(saveTimes, Dock.Right); timedRow.Children.Add(saveTimes);
        pingTimesBox = new TextBox { Text = options.PingTimes, Height = 34, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Например: 08:00, 13:00, 18:00" };
        System.Windows.Automation.AutomationProperties.SetName(pingTimesBox, "Время пингов по расписанию");
        timedRow.Children.Add(pingTimesBox);
        stack.Children.Add(timedRow);
        Description("Местное время через запятую: 08:00, 13:00, 18:00. В указанную минуту Vault пингует все аккаунты, где не исчерпан недельный лимит. Пропущенные из-за сна минуты не догоняются.");
        Description("Vault запрашивает лимиты напрямую через API ChatGPT, как Codex Switcher. При отказе 403 повтор через 30 минут для этого профиля. При 429 проверки приостанавливаются на 5 минут. Истёкший токен обновляется автоматически, если Codex и Switcher не используют этот вход одновременно.");
        stack=GroupPanel(checks,"Прокси для OpenAI и Codex");
        var proxyRow=new DockPanel{Margin=new Thickness(0,4,0,6)};
        TextBox proxyBox=null!;
        var proxyStatus=Caption(string.IsNullOrEmpty(options.OpenAiProxy)
            ? "Прокси не задан: запросы идут напрямую или через системный прокси."
            : "Прокси сохранён: "+options.OpenAiProxy,13,Subtle);
        proxyStatus.TextWrapping=TextWrapping.Wrap; proxyStatus.Margin=new Thickness(0,2,0,2);
        Button? checkProxy=null;
        checkProxy=ActionButton("Проверить", async ()=>{
            if(preview||checkProxy==null)return;
            checkProxy.IsEnabled=false; proxyStatus.Text="Проверяю подключение к ChatGPT…";
            try { var result=await OpenAiProxy.ProbeAsync(proxyBox.Text,CancellationToken.None); proxyStatus.Text="Соединение установлено: "+result; }
            catch(Exception ex) when(ex is not OutOfMemoryException){ proxyStatus.Text=ex.Message; }
            finally { if(checkProxy!=null)checkProxy.IsEnabled=true; }
        },false);
        checkProxy.Margin=new Thickness(0,0,8,0);
        var saveProxy=ActionButton("Сохранить", ()=>{
            try
            {
                var normalized=OpenAiProxy.Normalize(proxyBox.Text);
                options.OpenAiProxy=normalized; proxyBox.Text=normalized; ApplyOpenAiProxy(); SaveOptions();
                proxyStatus.Text=normalized.Length==0 ? "Прокси очищен: запросы идут напрямую или через системный прокси." : "Прокси сохранён: "+normalized;
                Say(normalized.Length==0 ? "Прокси очищен." : "Прокси сохранён.");
            }
            catch(InvalidOperationException ex) { proxyStatus.Text=ex.Message; Say(ex.Message,true); }
        },true);
        var proxyButtons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        proxyButtons.Children.Add(checkProxy); proxyButtons.Children.Add(saveProxy);
        DockPanel.SetDock(proxyButtons,Dock.Right); proxyRow.Children.Add(proxyButtons);
        proxyBox=new TextBox{Text=options.OpenAiProxy,Height=34,Margin=new Thickness(0,0,10,0),VerticalContentAlignment=VerticalAlignment.Center,ToolTip="Например: socks5://127.0.0.1:10808 или http://127.0.0.1:7890"};
        System.Windows.Automation.AutomationProperties.SetName(proxyBox,"Прокси для OpenAI и Codex");
        proxyRow.Children.Add(proxyBox);
        stack.Children.Add(proxyRow);
        stack.Children.Add(proxyStatus);
        Description("Прокси используется для лимитов, пингов и входа через Codex CLI. По умолчанию не задан (напрямую или системный прокси). Если VPN работает только в браузере и лимиты не обновляются, Vault предложит включить socks5://127.0.0.1:10808 (Happ) в один клик. «Проверить» показывает внешний IP и регион, которые видит ChatGPT.");
        var protection=dialog.AddPage("Защита и копии","\uE72E");
        stack=GroupPanel(protection,"Блокировка");
        var hello=new Button{Style=(Style)FindResource("BoardAction"),Margin=new Thickness(0,0,0,6),Content=options.Hello?"Отключить Windows Hello":"Включить Windows Hello",MinHeight=32,Padding=new Thickness(8,4,8,4)};
        hello.Click+=async (_,_)=>{
            if(preview || locked || !await VerifyUser(dialog) || !dialog.IsVisible)return;
            options.Hello=!options.Hello;
            try {options.Write();}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {options.Hello=!options.Hello;MessageBox.Show(dialog,"Настройки не сохранены.");return;}
            hello.Content=options.Hello?"Отключить Windows Hello":"Включить Windows Hello";
        };
        stack.Children.Add(hello);
        Description("Блокировка интерфейса при запуске, входе в трей, блокировке Windows и по Ctrl+L.");
        stack=GroupPanel(protection,"Резервные копии");
        AddToggle("Автокопия раз в день · 7 слотов",options.AutoCopy,v=>{options.AutoCopy=v;if(v) Maintenance();});
        Description("Зашифрованный файл с профилями и статистикой. Открывается под этой учётной записью Windows на этом компьютере. При восстановлении добавятся только отсутствующие профили.");
        var actions=new System.Windows.Controls.Primitives.UniformGrid { Columns=2 };
        copy=new Button {Style=(Style)FindResource("BoardAction"),Content="Сохранить копию",Margin=new Thickness(0,0,5,0)};
        restore=new Button {Style=(Style)FindResource("BoardAction"),Content="Восстановить",Margin=new Thickness(5,0,0,0)};
        actions.Children.Add(copy); actions.Children.Add(restore);
        stack.Children.Add(actions);
        var version=dialog.AddPage("О программе","\uE946","Codex Vault");
        stack=GroupPanel(version,"Версия "+LocalRelease.Current);
        AddUpdateActions(dialog,stack);
        stack.Children.Add(PageAction("Что нового",()=>{dialog.Close();Dispatcher.InvokeAsync(()=>Welcome(true));},false,true));
        stack.Children.Add(PageAction("Знакомство с Vault",()=>{dialog.Close();Dispatcher.InvokeAsync(()=>Tour(0));},false,true));
        stack.Children.Add(PageAction("Демо-снимок 16:9",DemoPicture,false,true));
        ShortcutControls(dialog);
        return dialog;
    }

    private async void Preferences(object sender, RoutedEventArgs e)
    {
        if(preview || operation!=null) return;
        var dialog=SettingsDialog(out var save, out var restore);
        if(sender==Bell && dialog is SectionDialog section)section.Select(2);
        bool exporting=false;
        save.Click+=(_,_)=>{exporting=true;dialog.DialogResult=true;};
        restore.Click+=(_,_)=>dialog.DialogResult=true;
        if(Present(dialog)!=true) return;
        const string filter="Копия Codex Vault (*.cabak)|*.cabak";
        if(exporting)
        {
            var target=new SaveFileDialog { Filter=filter,AddToRecent=false,FileName=$"CodexAccounts-{DateTime.Now:yyyyMMdd-HHmmss}.cabak" };
            if(target.ShowDialog(this)!=true) return;
            await Run("Сохраняю копию…",_=>{
                if (!store.ExportLocal(target.FileName))
                    Say("Нет локальных профилей для копии: входящие общие аккаунты в резервные копии не включаются.");
                else
                    Say("Зашифрованная копия сохранена.");
                return Task.CompletedTask;
            });
            return;
        }
        var file=new OpenFileDialog{Filter=filter,AddToRecent=false,InitialDirectory=Directory.Exists(BackupFolder)?BackupFolder:""};
        if(file.ShowDialog(this)!=true) return;
        await Run("Проверяю копию…",_=>{
            List<Profile> missing;
            try { missing=store.ReadBackup(file.FileName); }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            { throw new InvalidDataException("Проверь файл. Нужна копия из этого профиля Windows на этом ПК."); }
            if(missing.Count==0) Say("Все профили из копии уже есть в списке.");
            else if(MessageBox.Show(this,$"Добавить отсутствующие профили ({missing.Count})? Текущий вход сохранится.","Восстановление",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
            {
                store.Merge(new(missing,0,0,0));
                Search.Clear(); Say($"Восстановлено профилей — {missing.Count}.");
            }
            else Say("Восстановление отменено.");
            return Task.CompletedTask;
        });
    }
}
