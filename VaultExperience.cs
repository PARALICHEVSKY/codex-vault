using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace CodexAccounts;

internal sealed record VaultNotice(DateTimeOffset When,string Title,string Body,bool Seen=false);
public sealed partial class MainWindow
{
    private static DateTimeOffset? BlockingReset(QuotaSnapshot? q)
    {
        var blocked=new[]{q?.Windows.Short,q?.Windows.Long}.Where(w=>w?.Remaining==0).ToArray();
        return blocked.Length==0 || blocked.Any(w=>w!.Reset==null)?null:blocked.Max(w=>w!.Reset);
    }
    private string ResetHint(Profile p, DateTimeOffset now)
    {
        if(Old(p))return "Недоступен · нет свежих данных";
        var a=p.Quotas?.Windows.Short;var b=p.Quotas?.Windows.Long;
        if(a?.Remaining==0 || b?.Remaining==0)
        {
            var title=a?.Remaining==0?(b?.Remaining==0?"Оба лимита":"Лимит 5 ч"):"Неделя";
            var date=BlockingReset(p.Quotas);
            return title+" · "+(date is {} until?"сброс "+Metrics.Countdown(until,now):"сброс неизвестен");
        }
        if(a==null || b==null)return a==null?"Нет замера за 5 часов":"Нет замера за неделю";
        var soon=NextWindow(p,now);
        return soon is {} d?(a.Reset==d?"5 ч":"Неделя")+" · сброс "+Metrics.Countdown(d,now):"Время сброса неизвестно";
    }

    private FrameworkElement WeekStrip(Profile p)
    {
        var today=DateOnly.FromDateTime(DateTime.Today);
        var days=Enumerable.Range(-6,7).Select(n=>today.AddDays(n)).Select(date=>
            p.History?.LastOrDefault(d=>d.Day==date)??new UsageDay(date,null,null)).ToArray();
        var panel=new StackPanel{Margin=new Thickness(0,7,0,0)};
        panel.Children.Add(Caption("Расход за 7 дней · 5 ч / неделя",11,Subtle));
        var bars=new UniformGrid{Columns=7,Height=32,Margin=new Thickness(0,5,0,2)};
        var max=Math.Max(1,days.Max(d=>Math.Max(d.Short??0,d.Week??0)));
        foreach(var day in days)
        {
            var pair=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Bottom,ToolTip=DayHint(day)};
            foreach(var (value,color) in new[]{(day.Short,Accent),(day.Week,Purple)})
                pair.Children.Add(new Border{Width=7,Height=value>0?Math.Max(2,31*value.Value/max):2,
                    Margin=new Thickness(1,0,1,0),VerticalAlignment=VerticalAlignment.Bottom,
                    CornerRadius=new CornerRadius(3),Background=value>0?color:(Brush)FindResource("Line")});
            bars.Children.Add(pair);
        }
        panel.Children.Add(bars);
        var last=days.Last();
        string F(double? x)=>x is {} v?$"{v:0.#}":"—";
        panel.Children.Add(Caption($"Сегодня  {F(last.Short)} / {F(last.Week)} п. п.  ·  {TimeText(last.Seconds)}",11,Subtle));
        return panel;
    }
    private static string DayHint(UsageDay day) =>
        $"{day.Day:dd.MM} · В окне {TimeText(day.Seconds)}\n5 часов · {day.Short?.ToString("0.#")??"—"} п. п.\nНеделя · {day.Week?.ToString("0.#")??"—"} п. п.";

    private static bool IsQuiet(int hour,int start,int end) =>
        start==end?false:start<end?hour>=start && hour<end:hour>=start || hour<end;
    private void PaintBell()
    {
        var count=options.Notices.Count(n=>!n.Seen);
        Unread.Visibility=count==0?Visibility.Collapsed:Visibility.Visible;
        Bell.ToolTip=count==0?"Уведомления":$"Уведомления · новых {count}";
    }
    private void RememberNotice(string title,string body)
    {
        options.Notices.Insert(0,new(DateTimeOffset.Now,title,body));
        if(options.Notices.Count>60)options.Notices.RemoveRange(60,options.Notices.Count-60);
        PaintBell();SaveOptions();
    }
    private void OpenNotices(object sender,RoutedEventArgs e)
    {
        if(locked || mini)return;
        var panel=new DockPanel{Margin=new Thickness(20)};
        var head=new DockPanel{Margin=new Thickness(0,0,0,15)};
        var close=PageAction("Закрыть",CloseSurface,false,true);
        DockPanel.SetDock(close,Dock.Right);head.Children.Add(close);
        head.Children.Add(Caption(T("Уведомления"),21,null,true));
        DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
        var tools=new DockPanel{Margin=new Thickness(0,14,0,0)};
        var clear=PageAction("Очистить",()=>{
            options.Notices.Clear();SaveOptions();CloseSurface();OpenNotices(this,new());},false,true);
        clear.IsEnabled=options.Notices.Count>0;
        DockPanel.SetDock(clear,Dock.Right);tools.Children.Add(clear);
        var settings=PageAction("Настроить",()=>{CloseSurface();Preferences(Bell,new RoutedEventArgs());},false,true);
        DockPanel.SetDock(settings,Dock.Left);tools.Children.Add(settings);
        DockPanel.SetDock(tools,Dock.Bottom);panel.Children.Add(tools);
        var entries=new StackPanel();
        if(options.Notices.Count==0)
        {
            entries.Children.Add(Caption(T("Новых событий нет"),16,Accent,true));
            Note(entries,"Здесь появятся предупреждения о низком остатке, восстановлении лимитов и окончании подписки.");
        }
        foreach(var notice in options.Notices)
        {
            var box=new StackPanel();
            box.Children.Add(Caption($"{notice.When.LocalDateTime:dd.MM  HH:mm}    "+(notice.Seen?"":"●  Новое"),12,notice.Seen?Subtle:Accent));
            box.Children.Add(Caption(options.Private?"Уведомление":notice.Title,15,null,true));
            Note(box,options.Private?"Содержимое скрыто":notice.Body);
            var tile=Tile(box,new Thickness(13));tile.Margin=new Thickness(0,0,5,9);entries.Children.Add(tile);
        }
        panel.Children.Add(new ScrollViewer{Content=entries,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Surface(panel,true);
        if(options.Notices.Any(n=>!n.Seen))
        {
            options.Notices=options.Notices.Select(n=>n with{Seen=true}).ToList();
            PaintBell();SaveOptions();
        }
    }

    private void OpenContactNotes()
    {
        if(locked || options.Private)return;
        var panel=new DockPanel{Margin=new Thickness(20)};
        var head=new StackPanel();
        var title=new DockPanel();
        var close=PageAction("Закрыть",CloseSurface,false,true);
        DockPanel.SetDock(close,Dock.Right);title.Children.Add(close);
        title.Children.Add(Caption("Мои заметки",22,null,true));head.Children.Add(title);
        Note(head,"Ники видны только на этом компьютере. Запись в списке никому не выдаёт доступ.");
        head.Children.Add(Caption("Ник",13,Subtle));
        var form=new DockPanel{Margin=new Thickness(0,6,0,16)};
        var input=new TextBox{MaxLength=40,Height=36,VerticalContentAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(input,"Ник");
        var rows=new StackPanel();
        void Fill()
        {
            rows.Children.Clear();
            if(options.ContactLabels.Count==0)Note(rows,"Список пока пуст.");
            foreach(var label in options.ContactLabels)
            {
                var row=new DockPanel();
                var remove=PageAction("Удалить",()=>{options.ContactLabels.Remove(label);SaveOptions();Fill();},false,true);
                DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);
                var name=Caption(label,15,null,true);name.TextTrimming=TextTrimming.CharacterEllipsis;row.Children.Add(name);
                var tile=Tile(row,new Thickness(11));tile.Margin=new Thickness(0,0,4,8);rows.Children.Add(tile);
            }
        }
        void Add()
        {
            var label=input.Text.Trim();
            if(label.Length==0 || options.Private || locked)return;
            if(!options.ContactLabels.Contains(label,StringComparer.OrdinalIgnoreCase))
            {options.ContactLabels.Insert(0,label);SaveOptions();Fill();}
            input.Clear();input.Focus();
        }
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Add();}};
        var add=PageAction("Добавить",Add,true,true);DockPanel.SetDock(add,Dock.Right);
        form.Children.Add(add);form.Children.Add(input);head.Children.Add(form);
        DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
        panel.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Fill();Surface(panel,true);input.Focus();
    }

    private Window MiniPrompt(Profile p,out CheckBox remember)
    {
        var win=new Window{Owner=this,Width=382,Title="Codex Vault",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Background,Foreground=Foreground,FontFamily=FontFamily,FontSize=14,Resources=Resources,
            ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height,ShowInTaskbar=false};
        var stack=new StackPanel{Margin=new Thickness(22)};
        stack.Children.Add(Caption("Переключить аккаунт?",21,null,true));
        var target=Caption(NameFor(p),16,Accent,true);
        target.Margin=new Thickness(0,10,0,3);BlurIdentity(target);stack.Children.Add(target);
        Note(stack,"Сохрани работу. Открытый Codex будет закрыт. Если он не ответит за 10 секунд, Vault завершит его принудительно.");
        remember=new CheckBox{Content="Больше не спрашивать в мини-режиме",Foreground=Foreground,Margin=new Thickness(0,15,0,18)};
        stack.Children.Add(remember);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=PageAction("Отмена",()=>win.DialogResult=false);cancel.IsCancel=true;
        var apply=PageAction("Переключить",()=>win.DialogResult=true,true);
        actions.Children.Add(cancel);actions.Children.Add(apply);stack.Children.Add(actions);
        win.Content=new Border{Child=stack,Background=Background};return win;
    }
    private void MiniSelect(Profile p)
    {
        if(locked || operation!=null || !mini || p.Identity.Id==activeId)return;
        if(p.Share?.Incoming==true)
        {
            SetMini(false);group=null;Search.Clear();Refresh(p.Identity.Id);SetView(false);return;
        }
        if(options.ConfirmMini)
        {
            var prompt=MiniPrompt(p,out var remember);
            if(prompt.ShowDialog()!=true || locked || operation!=null)return;
            if(remember.IsChecked==true){options.ConfirmMini=false;SaveOptions();}
        }
        if(!store.Data.Profiles.Any(row=>row.Identity.Id==p.Identity.Id))return;
        group=null;Search.Clear();Refresh(p.Identity.Id);
        if(Selected?.Identity.Id==p.Identity.Id && SwitchButton.IsEnabled && Selected.Share?.Incoming!=true)
            SwitchProfile(SwitchButton,new RoutedEventArgs());
    }
}
