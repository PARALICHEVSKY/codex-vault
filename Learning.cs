using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private sealed record LessonStep(int View,Func<FrameworkElement> Target,string Heading,string Detail);
    private sealed record Lesson(string Icon,string Title,params LessonStep[] Steps);
    private Lesson? currentLesson;
    private int lessonIndex;
    private bool previousAddMenu;
    private FrameworkElement? timerAnchor;
    private string Local(string ru,string en)=>options.English?en:ru;
    private void LearnClick(object sender,RoutedEventArgs e)=>OpenExtra(6);

    private Lesson[] Lessons(){
        string L(string ru,string en)=>Local(ru,en);
        return [
            new("\uE8FA",L("Добавить аккаунт","Add an account"),
                new LessonStep(0,()=>AddAction,L("Открой добавление","Start here"),L("В «Обзоре» нажми «Добавить аккаунт». Откроется вкладка «Аккаунты» со способами входа.","Select Add account on Overview to see the sign-in options in Accounts.")),
                new LessonStep(-2,()=>LoginChoice,L("Войти через ChatGPT","Sign in with ChatGPT"),L("Выбери «Войти через ChatGPT», затем «Создать ссылку». Открой её в браузере на этом компьютере или скопируй в другой браузер на нём. Не передавай ссылку другим.","Choose Sign in with ChatGPT, then generate a link. Open it on this PC in the browser of your choice. Keep the link private.")),
                new LessonStep(-1,()=>ProfileList,L("Проверь список","Check the list"),L("Оставь Vault открытым до завершения входа. Профиль появится слева. Если вход не завершился, создай новую ссылку. Имя можно изменить позже.","Keep Vault open while signing in. The profile appears here. Generate a fresh link if sign-in fails. You can rename the profile later."))),
            new("\uE734",L("Сохранить текущий вход","Save a login"),
                new LessonStep(-1,()=>MoreActions,L("Уже вошёл в Codex?","Already signed in?"),L("Открой меню «Добавить аккаунт» внизу списка. Понадобится действующий вход в Codex на этом компьютере.","Open Add account below the list. You need an existing local Codex login.")),
                new LessonStep(-2,()=>CurrentChoice,L("Сохранить вход","Save the login"),L("Нажми «Сохранить текущий вход». Vault добавит текущий профиль в локальное хранилище. Сверь почту перед переключением.","Choose Save current login. Vault adds it to local storage. Check the email before switching."))),
            new("\uE8AB",L("Сменить профиль","Switch profiles"),
                new LessonStep(-1,()=>ProfileList,L("Выбери профиль","Choose a profile"),L("Строка слева открывает карточку. Сам просмотр не меняет вход в Codex. В мини-режиме нажатие на строку запускает переключение.","A row opens the profile without changing your login. In mini mode, clicking a row starts a switch.")),
                new LessonStep(-1,()=>SwitchButton.IsVisible?SwitchButton:ProfileTab,L("Переключение","Switching"),L("В карточке другого профиля нажми «Переключить». У активного профиля кнопка скрыта. Сохрани текущую работу заранее, так как Codex может перезапуститься.","Choose Switch on another profile. The button is hidden for the active one. Save your work first because Codex may restart.")),
                new LessonStep(0,()=>SuggestionButton,L("Кто сейчас активен","Current login"),L("Наверху и в выделенной строке показан текущий вход. Даже если его лимит исчерпан, сортировка по остатку не меняет подсветку.","The overview and outlined row reflect your current login, even when it runs out of quota or sort order changes."))),
            new("\uE9D2",L("Лимиты и сбросы","Quotas and resets"),
                new LessonStep(0,()=>TourDials,L("Остаток лимитов","Remaining limits"),L("Слева остаток на 5 часов, справа на неделю. Ниже указано время сброса. Красный означает малый остаток, прочерк — нет свежего замера.","The rings show remaining 5-hour and weekly limits and reset times. Red means low quota. A dash means no fresh reading.")),
                new LessonStep(0,()=>RefreshAction,L("Обновить замеры","Refresh readings"),L("«Обновить» проверяет лимиты профилей. Для одного аккаунта нажми «Обновить» в его карточке. Проверка не сбрасывает лимиты.","Refresh checks profiles. Use Refresh in a profile card to check only that account. Refreshing does not reset quotas.")),
                new LessonStep(0,()=>HealthTab,L("Если данных нет","Missing readings"),L("В «Диагностике» показаны источник и время замера, причина сбоя и повторная проверка. «Недоступно» не означает нулевой остаток.","Diagnostics shows source, time, errors and retry options. Unavailable does not mean zero quota."))),
            new("\uE721",L("Поиск и порядок","Search and sort"),
                new LessonStep(-1,()=>Search,L("Найти профиль","Find a profile"),L("Введи часть имени или почты. При пустом результате очисти поиск и проверь фильтр группы. В приватном режиме поиск по почте отключён.","Search by name or email. Clear the query and group filter if nothing matches. Email search is disabled in privacy mode.")),
                new LessonStep(0,()=>SortAction,L("Порядок строк","Sort rows"),L("Сортируй по активному входу, остатку или сбросу. Умный порядок сравнивает доступный запас. Меняется только порядок строк.","Sort by login, remaining quota or reset time. Smart order compares available balances. Sorting never switches accounts."))),
            new("\uE7B3",L("Скрыть личные данные","Privacy"),
                new LessonStep(0,()=>Privacy,L("Перед показом экрана","Before sharing your screen"),L("«Скрыть» маскирует имена и адреса. Личный фон сохраняется. Кнопка «Показать» возвращает подписи. Это визуальная защита, для блокировки используй Windows Hello в настройках.","Hide masks names and emails and keeps your wallpaper. Show restores them. Use Windows Hello in Settings to lock Vault."))),
            new("\uE9D9",L("Расход и активность","Usage and activity"),
                new LessonStep(-1,()=>ProfileList,L("Выбери аккаунт","Choose an account"),L("Сначала открой нужный профиль. Время в активном окне измеряется в минутах и часах. Уменьшение квоты учитывается отдельно.","Select a profile first. Active time is measured in minutes and hours. Quota usage is measured separately.")),
                new LessonStep(3,()=>ActivityTab,L("История по дням","Daily history"),L("Над картой переключай время, 5 часов или неделю. Расход лимитов указан в процентных пунктах. Серый день означает отсутствие замеров.","Choose time, 5 hours or week above the heatmap. Quota usage is in percentage points. Gray means no measurements."))),
            new("\uE787",L("Подписки и даты","Subscriptions"),
                new LessonStep(-1,()=>EditButton.IsVisible?EditButton:ProfileTab,L("Дата подписки","Subscription date"),L("Открой карандаш в карточке профиля. Укажи дату окончания вручную в формате ДД.ММ.ГГГГ или оставь поле пустым для даты из профиля.","Edit a profile with the pencil. Enter an end date as DD.MM.YYYY or leave it blank to use the profile date.")),
                new LessonStep(1,()=>CalendarTab,L("Календарь","Calendar"),L("Листай месяцы стрелками. Выбери дату, чтобы отфильтровать список подписок под календарём. Это сроки подписок, а время сброса квот указано в обзоре.","Use arrows to browse months and choose a date to filter subscriptions. Quota resets are shown in Overview."))),
            new("\uE72D",L("Поделиться доступом","Sharing access"),
                new LessonStep(-1,()=>ShareButton.IsVisible?ShareButton:SharingTab,L("Проверить профиль","Check the profile"),L("Проверь, какой профиль открыт. Кнопка «Поделиться» создаёт доступ к аккаунту. Передавай приглашение только человеку, которому доверяешь.","Check the selected profile before sharing. Only give an invitation to someone you trust with account access.")),
                new LessonStep(-1,()=>SharingTab,L("Управление доступом","Manage access"),L("На вкладке «Поделиться» проверь выданные доступы, участников и статус. Ненужный доступ можно отозвать. Обучение не создаёт приглашений.","Review grants, members and status in Share. Revoke access you no longer need. This guide creates no invitations."))),
            new("\uE823",L("Автопилот","Autopilot"),
                new LessonStep(5,()=>NightTab,L("До запуска","Before starting"),L("В фоне выбери конкретный чат и проверь права. Vault повторяет текст на текущем профиле без активации окна. Для смены аккаунтов выбери «Через окно».","Choose a specific chat and permissions. Background uses the current login without activating a window. Use Desktop window to switch profiles.")),
                new LessonStep(5,()=>NightTab,L("Когда остановить","Stopping"),L("Автопилот может повторять продолжение после ответа и смены профиля. Это расходует лимиты. «Остановить» завершает цикл и оставляет Codex открытым.","Autopilot can repeat the prompt after a reply or switch. This uses quota. Stop ends the loop and leaves Codex open."))),
            new("\uE916",L("Планировщик и сценарии","Planner and sequences"),
                new LessonStep(7,()=>timerAnchor??PlannerTab,L("Отдельная отправка","One-time delivery"),L("Нажми «+ Сообщение» для разовой задачи или «Сценарий» для цепочки в одном чате. Добавь шаги, задай паузы и выбери, что делать при ошибке.","Use + Message for a single task or Sequence to chain steps in one chat. Choose delays and error handling.")),
                new LessonStep(7,()=>timerAnchor??PlannerTab,L("Текст и картинки","Text and pictures"),L("Напиши сообщение, выбери до 6 PNG или JPG общим размером до 12 МБ. Чтобы убрать картинку, нажми на миниатюру. Проверь время и права. Полный доступ разрешает команды и изменение файлов вне проекта без подтверждения.","Type a message and attach up to 6 PNG or JPEG files totaling 12 MB. Click a thumbnail to remove it. Check time and permissions. Full access allows commands and changes outside the project without confirmation.")),
                new LessonStep(7,()=>timerAnchor??PlannerTab,L("До отправки","Until delivery"),L("Оставь Vault в трее с тем же профилем. Перетащи метку на шкале, чтобы изменить время. Двойной щелчок открывает редактор. При опоздании больше пяти минут отправка пропускается.","Keep Vault running with the same profile. Edit or cancel each message separately. Messages more than five minutes late are skipped."))),
            new("\uECAA",L("Виджет и оформление","Widget and appearance"),
                new LessonStep(0,()=>WidgetButton,L("Виджет","Widget"),L("Покажи виджет поверх окон и перетащи его в удобное место. Вид, размер и показ времени сброса меняются в настройках.","Show the widget and drag it into place. Change the style, size and reset details in Settings.")),
                new LessonStep(0,()=>LookTab,L("Оформление","Appearance"),L("Здесь меняются палитра, собственный фон, яркость, размытие и плавность переходов. Для отдельного профиля используй карандаш в карточке.","Change the palette, wallpaper, brightness, blur and transitions. Use the profile editor for individual styles.")),
                new LessonStep(0,()=>SettingsTab,L("Копии и обновления","Backups and updates"),L("В настройках можно сохранить резервную копию. Она привязана к этому пользователю Windows и компьютеру. Для обновлений открой «О программе».","Save a backup in Settings. It is bound to this Windows user and PC. Check for updates in About.")))
        ];
    }

    private void RenderLearning(){
        Extra.Children.Add(Caption(Local("Обучение","Learning"),30,null,true));
        var intro=Caption(Local("Выбери тему. Vault подсветит нужные кнопки. Гайд не отправляет сообщения и не меняет вход.","Choose a topic for a guided walkthrough. The guide never sends messages or switches profiles."),14,Subtle);
        intro.TextWrapping=TextWrapping.Wrap;intro.Margin=new Thickness(0,6,0,20);Extra.Children.Add(intro);
        var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=EffectiveWidth>=1450?3:2,Margin=new Thickness(-5,0,-5,0)};
        Extra.Children.Add(grid);
        foreach(var topic in Lessons()){
            var row=new DockPanel{Margin=new Thickness(2)};
            var icon=Glyph(topic.Icon,20);icon.Foreground=Accent;icon.Margin=new Thickness(0,0,16,0);row.Children.Add(icon);
            var arrow=Glyph("\uE76C",13);arrow.Foreground=Subtle;DockPanel.SetDock(arrow,Dock.Right);row.Children.Add(arrow);
            var desc=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            desc.Children.Add(Caption(topic.Title,16,null,true));
            var meta=Caption(Local("Шагов","Steps")+"  ·  "+topic.Steps.Length,12,Subtle);meta.Margin=new Thickness(0,5,0,0);desc.Children.Add(meta);
            row.Children.Add(desc);
            var button=PageAction(topic.Title,()=>StartLesson(topic,0));
            System.Windows.Automation.AutomationProperties.SetName(button,topic.Title);
            button.Content=row;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.Height=88;button.Margin=new Thickness(5);
            grid.Children.Add(button);
        }
    }

    private void StartLesson(Lesson lesson,int index){
        if(locked||mini||operation!=null||Overlay.IsVisible)return;
        currentLesson=lesson;lessonIndex=index;
        var item=lesson.Steps[index];
        previousAddMenu=MoreActions.IsChecked==true;
        MoreActions.IsChecked=item.View==-2;
        if(item.View>0)OpenExtra(item.View);
        else{SetView(item.View==0);SummaryView.ScrollToTop();DetailsView.ScrollToTop();}
        UpdateLayout();
        var target=item.Target();
        if(target.IsVisible)target.BringIntoView();
        UpdateLayout();
        bool last=index+1==lesson.Steps.Length;
        GuidePanel($"{T("Обучение")}    /    {index+1}  ·  {lesson.Steps.Length}",item.Heading,item.Detail,
            last?"Готово":"Далее",()=>{if(last)OpenExtra(6);else StartLesson(lesson,index+1);},2);
    }
}
