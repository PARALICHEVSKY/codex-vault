using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private int page;
    private DateOnly month=new(DateTime.Today.Year,DateTime.Today.Month,1);
    private DateOnly? filterDay;
    private static readonly CultureInfo Russian=CultureInfo.GetCultureInfo("ru-RU");
    private static DateOnly? Deadline(Profile p) => p.ManualEnd ??
        (p.Identity.SubscriptionUntil is {} until ? DateOnly.FromDateTime(until.LocalDateTime) : null);

    private Button ActionButton(string caption,Action handler,bool highlighted=false)
    {
        var b=new Button{Content=caption,MinHeight=33,Padding=new Thickness(12,5,12,5),Margin=new Thickness(6,0,0,0),
            FontSize=13,Style=(Style)FindResource(highlighted?"Primary":(object)typeof(Button))};
        b.Click+=(_,_)=>handler();
        return b;
    }
    private void Navigate(int delta)
    {
        if(delta==0)month=new DateOnly(DateTime.Today.Year,DateTime.Today.Month,1);
        else if((delta>0 && month.Year<9999) || (delta<0 && month.Year>1))month=month.AddMonths(delta);
        filterDay=null; RenderExtra();
    }
    private string? lastActivity;
    private void RenderExtra()
    {
        if(locked || Extra==null)return;
        if(page==3)
        {
            var key=$"{Selected?.Identity.Id}|{(Selected==null?"":NameFor(Selected))}|{DateTime.Today.Ticks}|{options.TrackTime}|{options.Theme}|{options.AccentHex}|{heatMetric}|"+
                string.Join(',',Selected?.History?.Select(d=>$"{d.Day.DayNumber}:{d.Seconds}:{d.Short}:{d.Week}")??[]);
            if(lastActivity==key && Extra.Children.Count!=0)return;
            lastActivity=key;
        }
        else lastActivity=null;
        Extra.Children.Clear();
        var rows=ProfileList.Items.Cast<ProfileRow>().Select(x=>x.Profile).ToList();
        if(page==1)RenderDates(rows);
        else if(page==2)RenderHealth(rows);
        else if(page==3)RenderActivity(Selected);
        else if(page==4)RenderSharing();
    }
    private void RenderDates(List<Profile> rows)
    {
        var header=new DockPanel{Margin=new Thickness(0,0,0,16)};
        foreach(var b in new[]{PageAction("›",()=>Navigate(1)),PageAction("Сегодня",()=>Navigate(0),true),PageAction("‹",()=>Navigate(-1))})
        {
            if(b.Content is "›" or "‹")
            {
                b.Width=40;b.Padding=new Thickness(0);b.FontSize=22;
                b.ToolTip=Equals(b.Content,"›")?"Следующий месяц":"Предыдущий месяц";
                System.Windows.Automation.AutomationProperties.SetName(b,b.ToolTip.ToString());
            }
            DockPanel.SetDock(b,Dock.Right);header.Children.Add(b);
        }
        header.Children.Add(Caption(Russian.TextInfo.ToTitleCase(month.ToString("MMMM yyyy",Russian)),30,null,true));
        Extra.Children.Add(header);
        var today=DateOnly.FromDateTime(DateTime.Today);
        var dates=rows.Select(p=>(p,day:Deadline(p))).OrderBy(x=>x.day).ToList();
        bool split=ActualWidth>=1320;
        var body=new StackPanel();
        var weekdays=new UniformGrid{Columns=7,Margin=new Thickness(0,0,0,7)};
        foreach(var name in "Пн Вт Ср Чт Пт Сб Вс".Split())
        {
            var t=Caption(name,13,Subtle,true);t.HorizontalAlignment=HorizontalAlignment.Center;weekdays.Children.Add(t);
        }
        body.Children.Add(weekdays);
        var cells=new UniformGrid{Columns=7};
        int lead=((int)month.DayOfWeek+6)%7,total=DateTime.DaysInMonth(month.Year,month.Month);
        for(int i=0;i<((lead+total+6)/7)*7;i++)
        {
            if(month.DayNumber+i-lead>DateOnly.MaxValue.DayNumber){cells.Children.Add(new Border());continue;}
            DateOnly day=month.AddDays(i-lead);
            var events=dates.Where(e=>e.day==day).ToList();
            bool selected=filterDay==day;
            var inner=new Grid{Height=split?78:54};
            var label=Caption(day.Day.ToString(),16,selected?Brushes.Black:day.Month==month.Month?Foreground:Subtle,true);
            label.VerticalAlignment=VerticalAlignment.Top;label.Margin=new Thickness(0,3,0,0);
            inner.Children.Add(label);
            if(events.Count>0)
            {
                var badges=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,3)};
                var ink=selected?Brushes.Black:day<today?Subtle:day.DayNumber-today.DayNumber<4?QuotaTone.For(23):Green;
                badges.Children.Add(new Border{Background=ink,Width=7,Height=7,CornerRadius=new CornerRadius(3.5),Margin=new Thickness(0,0,6,0)});
                badges.Children.Add(Caption(events.Count.ToString(),13,ink,true));
                inner.Children.Add(new Viewbox{Child=badges,StretchDirection=StretchDirection.DownOnly,
                    Height=20,VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Left});
            }
            var b=new Button{Content=inner,Padding=new Thickness(8,3,8,3),Margin=new Thickness(3),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                BorderBrush=day==today||selected?Accent:(Brush)FindResource("Line"),
                Background=selected?Brushes.White:events.Count>0?(Brush)FindResource("Hover"):VaultArt.Paint("09101010"),
                Opacity=day.Month==month.Month?1:.42,ToolTip=events.Count==0?day.ToString("dd MMMM",Russian):string.Join("\n",events.Select(e=>NameFor(e.p)))};
            System.Windows.Automation.AutomationProperties.SetName(b,day.ToString("d MMMM yyyy",Russian)+$", подписок {events.Count}");
            b.Tag=day;
            b.Click+=(_,_)=>{filterDay=selected?null:day;month=new DateOnly(day.Year,day.Month,1);RenderExtra();};
            cells.Children.Add(b);
        }
        body.Children.Add(cells);
        var key=Caption("●   Число подписок, срок которых заканчивается в этот день",12,Subtle);
        key.Margin=new Thickness(5,12,5,4);body.Children.Add(key);
        var calendar=Tile(body,new Thickness(11,14,11,11));calendar.Margin=new Thickness(0);
        var layout=new Grid();
        layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=split?new GridLength(.83,GridUnitType.Star):new GridLength(0)});
        calendar.VerticalAlignment=VerticalAlignment.Top;
        layout.Children.Add(calendar);
        var agenda=new StackPanel{Margin=split?new Thickness(22,0,0,0):new Thickness(0,20,0,0)};
        Grid.SetRow(agenda,split?0:1);Grid.SetColumn(agenda,split?1:0);
        layout.Children.Add(agenda);Extra.Children.Add(layout);
        var title=new DockPanel{Margin=new Thickness(0,0,0,12)};
        if(filterDay!=null)
        {
            var clear=PageAction("Весь месяц",()=>{filterDay=null;RenderExtra();},false,true);
            DockPanel.SetDock(clear,Dock.Right);title.Children.Add(clear);
        }
        title.Children.Add(Caption(filterDay is {} d?$"Подписки · {d:dd.MM}":"Сроки подписок",19,null,true));
        agenda.Children.Add(title);
        var displayed=dates.Where(e=>filterDay.HasValue?e.day==filterDay:e.day?.Year==month.Year && e.day?.Month==month.Month)
            .OrderBy(e=>e.day<today).ThenBy(e=>e.day).ToList();
        if(displayed.Count==0)agenda.Children.Add(Caption("На выбранный период дат нет.",14,Subtle));
        void Row(Profile p,DateOnly? day)
        {
            var line=new DockPanel();
            var edit=PageAction(day==null?"Указать дату":"Изменить",()=>{
                if(operation!=null)return;
                Refresh(p.Identity.Id);
                if(Selected?.Identity.Id==p.Identity.Id) EditProfile(this,new RoutedEventArgs());
            },false,true);
            DockPanel.SetDock(edit,Dock.Right);line.Children.Add(edit);
            if(day is {} stamp)
            {
                int left=stamp.DayNumber-today.DayNumber;
                var date=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,0)};
                var stampLabel=Caption(stamp.ToString("dd MMM",Russian),14,null,true);stampLabel.HorizontalAlignment=HorizontalAlignment.Right;
                date.Children.Add(stampLabel);
                var state=Caption(left<0?"Дата прошла":left==0?"Сегодня":$"Через {left} дн.",12,left<0?Subtle:left<4?QuotaTone.For(23):Green);
                state.HorizontalAlignment=HorizontalAlignment.Right;date.Children.Add(state);
                DockPanel.SetDock(date,Dock.Right);line.Children.Add(date);
            }
            line.Children.Add(SmallAvatar(p));
            var details=new StackPanel();
            var name=Caption(NameFor(p),14,null,true);name.ToolTip=name.Text;BlurIdentity(name);details.Children.Add(name);
            details.Children.Add(Caption(p.Identity.Plan.ToUpperInvariant()+(day==null?"":"   ·   "+(p.ManualEnd==null?"Из профиля":"Вручную")),12,Subtle));
            line.Children.Add(details);
            var tile=Tile(line,new Thickness(14,13,14,13));tile.Margin=new Thickness(0,0,0,7);agenda.Children.Add(tile);
        }
        foreach(var (p,day) in displayed) Row(p,day);
        var unknown=dates.Where(e=>e.day==null && e.p.Identity.Plan!="free").ToList();
        if(unknown.Count>0 && filterDay==null)
        {
            var t=Caption("Без даты  ·  "+unknown.Count,16,Subtle,true);t.Margin=new Thickness(0,12,0,10);agenda.Children.Add(t);
            foreach(var (p,day) in unknown)Row(p,day);
        }
    }

    private static (string Title,string Help) Explain(string? error,bool stale)
    {
        if(error=="Нет показаний")return ("Нет показаний квоты","Последние значения сохранены. Повтори проверку позже.");
        if(error==null)return stale?("Нет свежих данных","Проверь соединение и запроси новый замер."):
            ("Лимиты получены","API ChatGPT ответил. Никаких действий не требуется.");
        if(error.Contains("403") && error.Contains("HTML"))return ("Сервис вернул страницу ошибки · 403",
            "Вместо лимитов пришла HTML-страница. Проверь доступность ChatGPT в своей сети. Это не подтверждает блокировку аккаунта.");
        if(error.Contains("403"))return ("Сервис отклонил запрос · 403","Проверь доступ к ChatGPT. Данные профиля сохранены.");
        if(error.Contains("429"))return ("Слишком много запросов · 429","Проверки приостановлены. Дождись автоматического повтора.");
        if(error.Contains("вход") || error.Contains("401") || error.Contains("отозван"))return ("Нужно проверить вход","Войди через официальный Codex. Если это активный профиль, выбери «Сохранить текущий вход», затем повтори проверку.");
        if(error.Contains("рабочее пространство"))return ("Рабочее пространство недоступно","Codex не смог подтвердить рабочее пространство. Проверь доступ к нему в приложении Codex.");
        if(error.StartsWith("Ошибка CLI · ",StringComparison.Ordinal))return (error,"Клиент завершил запрос с ошибкой. Показания сохранены с исходным временем.");
        if(error.Contains("5xx"))return ("Сервис временно недоступен","Подожди до следующего замера. Менять настройки профиля не нужно.");
        if(error.Contains("Тайм"))return ("Превышено время ожидания","Проверь подключение. Если скорость низкая, дождись следующей попытки.");
        if(error.Contains("сеть"))return ("Нет соединения","Проверь интернет и доступность ChatGPT. Программа повторит запрос автоматически.");
        if(error.Contains("Отменено"))return ("Проверка отменена","Нажми «Повторить», когда будешь готов.");
        return ("Не удалось получить данные","Проверь подключение и повтори запрос. Для входа в новый аккаунт по-прежнему нужен официальный Codex.");
    }

    private void RenderHealth(List<Profile> rows)
    {
        var heading=new DockPanel{Margin=new Thickness(0,0,0,12)};
        var all=PageAction("Проверить все через API",CheckAllLimits,true);
        all.IsEnabled=rows.Count>0 && operation==null && schedule.PauseUntil<=DateTimeOffset.UtcNow;
        DockPanel.SetDock(all,Dock.Right);heading.Children.Add(all);
        heading.Children.Add(Caption("Диагностика",30,null,true));Extra.Children.Add(heading);
        var now=DateTimeOffset.UtcNow;
        int native=rows.Count(p=>!Old(p) && p.Quotas?.Source is ChatGptUsageClient.Source or "Codex");
        int local=rows.Count(FreshLocal);
        int desktop=rows.Count(DesktopFresh);
        var summary=new UniformGrid{Columns=4,Margin=new Thickness(-6,6,-6,16)};
        summary.Children.Add(StatCard("ChatGPT API",native.ToString(),"\uE756"));
        summary.Children.Add(StatCard("События",local.ToString(),"\uE9D9"));
        summary.Children.Add(StatCard("Импорт",desktop.ToString(),"\uE8B5"));
        int stale=rows.Count-native-local-desktop;
        summary.Children.Add(StatCard("Устарело",stale.ToString(),"\uE823",color:stale>0?QuotaTone.For(27):Foreground));
        Extra.Children.Add(summary);
        HealthTools();
        if(rows.Count==0) Extra.Children.Add(Caption("Нет профилей для проверки.",14,Subtle));
        var reasons=rows.GroupBy(p=>checkingId==p.Identity.Id? (Title:"Обновление…",Help:"Ожидаем ответ API ChatGPT."):
            FreshLocal(p)?(Title:"Получено из Codex",Help:"Обновляется при работе в Codex. Время указано по последнему событию с лимитами. Прямая проверка выполняется отдельно."):
            DesktopFresh(p)?(Title:"Локальный замер Desktop",Help:"Получены показания для совпадающего профиля. Для следующего замера нужен новый экспорт из Codex."):
            Explain(directErrors.GetValueOrDefault(p.Identity.Id),Old(p)))
            .OrderBy(x=>x.Key.Title=="Лимиты получены");
        foreach(var section in reasons)
        {
            var content=new StackPanel();
            var title=new DockPanel();
            var badge=Caption(section.Count().ToString(),13,Subtle,true);
            var count=new Border{Child=badge,Background=VaultArt.Paint("242424"),Padding=new Thickness(9,3,9,3),CornerRadius=new CornerRadius(7)};
            DockPanel.SetDock(count,Dock.Right);title.Children.Add(count);
            var dot=new Border{Width=9,Height=9,CornerRadius=new CornerRadius(4.5),Margin=new Thickness(0,0,10,0),
                Background=section.Any(p=>checkingId==p.Identity.Id)?Subtle:section.Any(Old)?QuotaTone.For(20):Green};
            title.Children.Add(dot);
            title.Children.Add(Caption(section.Key.Title,18,null,true));content.Children.Add(title);
            var help=Caption(section.Key.Help,14,Subtle);help.TextWrapping=TextWrapping.Wrap;help.Margin=new Thickness(0,6,0,12);content.Children.Add(help);
            foreach(var p in section)
            {
                var id=p.Identity.Id;
                var line=new DockPanel{Margin=new Thickness(0,5,0,5)};
                var retry=PageAction(checkingId==id?"Проверка…":"Повторить",()=>{if(operation!=null)return;Refresh(id);CheckLimits(this,new RoutedEventArgs());},false,true);
                retry.IsEnabled=checkingId==null && schedule.PauseUntil<=now && operation==null;
                DockPanel.SetDock(retry,Dock.Right);line.Children.Add(retry);
                line.Children.Add(SmallAvatar(p));
                var info=new StackPanel();var label=Caption(NameFor(p),14,null,true);label.ToolTip=label.Text;BlurIdentity(label);info.Children.Add(label);
                if(LocalOrDesktop(p) && directErrors.TryGetValue(id,out var failure))
                    info.Children.Add(Caption("Прямая проверка · "+failure,12,Brushes.PeachPuff));
                var time=schedule.Retry(id);
                var last=p.Quotas is {} q?(Old(p)?"Архив · ":"")+$"{q.Source} · {q.Checked.LocalDateTime:dd.MM HH:mm}":"Ожидаем данные";
                info.Children.Add(Caption(last+(time>now?$"    /    Повтор в {time.LocalDateTime:HH:mm}":""),12,Subtle));
                line.Children.Add(info);
                content.Children.Add(new Border{Child=line,BorderBrush=VaultArt.Paint("2C2C2C"),BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,5,0,5)});
            }
            var groupPanel=Tile(content,new Thickness(17));groupPanel.Margin=new Thickness(0,0,0,13);Extra.Children.Add(groupPanel);
        }
    }
}
