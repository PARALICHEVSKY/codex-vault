using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;
namespace CodexAccounts;

public sealed partial class MainWindow
{
    private ContextMenu? shownPopup;
    private void ClosePopup(){if(shownPopup!=null)shownPopup.IsOpen=false;shownPopup=null;}
    private void ShowPopup(ContextMenu menu)
    {
        if(locked)return;
        ClosePopup();
        menu.Style=(Style)FindResource("Flyout");
        foreach(var entry in menu.Items.OfType<MenuItem>())entry.Style=(Style)FindResource("FlyoutItem");
        menu.Closed+=(_,_)=>{if(shownPopup==menu)shownPopup=null;};
        shownPopup=menu;
        if(preview){menu.Measure(new Size(400,500));menu.Arrange(new Rect(menu.DesiredSize));menu.UpdateLayout();return;}
        menu.IsOpen=true;
        if(Motion)Fade(menu);
    }
    private void RailMenu(object sender,MouseButtonEventArgs e)
    {
        if(Hit(e.GetPosition(ProfileList)) is not {} p)return;
        e.Handled=true;AccountMenu(p,ProfileList);
    }
    private void ChooseRow(string id,Action callback)
    {
        if(operation!=null || locked || !store.Data.Profiles.Any(p=>p.Identity.Id==id))return;
        if(!ProfileList.Items.OfType<ProfileRow>().Any(x=>x.Profile.Identity.Id==id)){group=null;Search.Clear();}
        Refresh(id);
        if(Selected?.Identity.Id==id)callback();
    }
    private void AccountMenu(Profile p,FrameworkElement anchor)
    {
        if(operation!=null||locked||Overlay.IsVisible)return;
        var id=p.Identity.Id;
        var menu=new ContextMenu{PlacementTarget=anchor,Placement=PlacementMode.MousePoint,MinWidth=222};
        void Item(string text,string glyph,Action action)
        {
            var item=new MenuItem{Header=text,Tag=glyph};
            item.Click+=(_,_)=>{if(!locked && operation==null)action();};
            menu.Items.Add(item);
        }
        Item("Быстрый просмотр","\uE7B3",()=>QuickView(id));
        Item("Открыть профиль","\uE8A7",()=>ChooseRow(id,()=>SetView(false)));
        Item(p.Pinned?"Открепить":"Закрепить","\uE718",()=>ChooseRow(id,()=>PinClick(this,new RoutedEventArgs())));
        Item("Активность","\uE9D9",()=>ChooseRow(id,()=>ActivityClick(this,new RoutedEventArgs())));
        Item("Обновить лимиты","\uE72C",()=>ChooseRow(id,()=>CheckLimits(this,new RoutedEventArgs())));
        if(!options.Private){
            Item("Изменить профиль","\uE70F",()=>ChooseRow(id,()=>EditProfile(this,new RoutedEventArgs())));
            Item("Оформление профиля","\uE790",()=>ChooseRow(id,()=>{
                var dialog=StyleDialog();dialog.Select(2);Present(dialog);
            }));
        }
        ShowPopup(menu);
    }

    private IInputElement? priorFocus;
    private void CloseSurface()
    {
        if(Overlay.Visibility!=Visibility.Visible)return;
        EndTourFocus();
        Overlay.Visibility=Visibility.Collapsed;Sheet.Child=null;Workspace.IsEnabled=true;
        var focus=priorFocus;priorFocus=null;
        if(!locked && IsVisible && focus is UIElement {IsVisible:true})Keyboard.Focus(focus);
    }
    private void ShadeDown(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource==Overlay){CloseSurface();e.Handled=true;}
    }
    private void Surface(UIElement content,bool drawer,bool tour=false)
    {
        ClosePopup();HideBanner();Light(null);
        priorFocus=Keyboard.FocusedElement;
        Sheet.Child=content;
        Sheet.Width=drawer?388:552;
        Sheet.HorizontalAlignment=drawer?HorizontalAlignment.Right:HorizontalAlignment.Center;
        Sheet.VerticalAlignment=drawer?VerticalAlignment.Stretch:VerticalAlignment.Center;
        Sheet.MaxHeight=drawer?double.PositiveInfinity:Math.Max(290,ActualHeight-88);
        Overlay.Visibility=Visibility.Visible;
        // The modal overlay captures input. Keep highlighted controls at full opacity.
        Workspace.IsEnabled=tour;
        if(tour)Workspace.IsHitTestVisible=false;
        var slide=new TranslateTransform();Sheet.RenderTransform=slide;
        if(Motion){
            slide.BeginAnimation(drawer?TranslateTransform.XProperty:TranslateTransform.YProperty,Glide((drawer?326:18)*Strength,0,drawer?270:190));
            Fade(Overlay);
        }
    }
    private void QuickView(string id)
    {
        var p=store.Data.Profiles.Find(x=>x.Identity.Id==id);
        if(p==null || locked || operation!=null||mini)return;
        var panel=new DockPanel{LastChildFill=true};
        var head=new DockPanel();
        var exit=PageAction("Закрыть",CloseSurface,false,true);
        DockPanel.SetDock(exit,Dock.Right);head.Children.Add(exit);
        head.Children.Add(Caption("Быстрый просмотр",18,null,true));
        DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
        var open=PageAction("Открыть профиль  →",()=>{CloseSurface();ChooseRow(id,()=>SetView(false));},true);
        DockPanel.SetDock(open,Dock.Bottom);panel.Children.Add(open);
        var body=new StackPanel{Margin=new Thickness(0,20,0,12)};
        var identity=new DockPanel{Margin=new Thickness(0,8,0,14)};
        identity.Children.Add(SmallAvatar(p,46));
        var title=Caption(NameFor(p),20,null,true);BlurIdentity(title);identity.Children.Add(title);
        body.Children.Add(identity);
        Note(body,(p.Identity.Plan??"")+(p.Identity.Id==activeId?"  ·  Активен":""));
        void Block(string name,QuotaWindow? q)
        {
            var group=GroupPanel(body);
            var pair=new DockPanel();
            var value=Caption(q==null?"—":$"{q.Remaining:0}%",19,QuotaTone.For(q?.Remaining,Old(p)),true);
            DockPanel.SetDock(value,Dock.Right);pair.Children.Add(value);pair.Children.Add(Caption(name,15,null,true));
            group.Children.Add(pair);
            group.Children.Add(new SegmentBar(q?.Remaining,Old(p)){Height=8,Margin=new Thickness(0,13,0,8)});
            Note(group,q?.Reset is {} r?$"Сброс {r.LocalDateTime:dd.MM · HH:mm}":"Сброс неизвестен");
        }
        Block("5 часов",p.Quotas?.Windows.Short);Block("Неделя",p.Quotas?.Windows.Long);
        Note(body,(Old(p)?"Недоступен  ·  ":"")+Diagnosis(p));
        panel.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Surface(panel,true);exit.Focus();
    }
    private void OpenCommands(object sender,RoutedEventArgs e)
    {
        if(locked||operation!=null||mini||Overlay.IsVisible)return;
        var panel=new DockPanel();
        var input=new TextBox{Height=44,FontSize=16,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(12,0,12,0)};
        AutomationProperties.SetName(input,"Поиск команды или профиля");
        var heading=Caption(T("Команды и профили"),20,null,true);
        heading.Margin=new Thickness(0,0,0,14);
        DockPanel.SetDock(heading,Dock.Top);panel.Children.Add(heading);
        var query=new Grid();
        query.Children.Add(input);
        var prompt=Caption(T("Введите команду или имя профиля…"),14,Subtle);
        prompt.Margin=new Thickness(14,0,0,0);prompt.IsHitTestVisible=false;query.Children.Add(prompt);
        DockPanel.SetDock(query,Dock.Top);panel.Children.Add(query);
        var help=Caption(T("↑ ↓   Выбор        Enter   Открыть        Esc   Закрыть"),13,Subtle);
        help.Margin=new Thickness(0,14,0,0);
        DockPanel.SetDock(help,Dock.Bottom);panel.Children.Add(help);
        var list=new ListBox{Background=Brushes.Transparent,Style=(Style)FindResource("RailList"),Foreground=Foreground,
            Margin=new Thickness(0,12,0,0),Height=287,BorderThickness=new Thickness(0)};
        panel.Children.Add(list);
        var commands=new List<(string name,string tip,Action run)>();
        void Add(string name,string hint,Action run)=>commands.Add((hint=="Профиль"?name:T(name),ShortcutLabel(T(hint)),run));
        Add("Настроить обзор","",()=>{SetView(true);EditDeck(this,new());});
        Add("Знакомство с Vault","",()=>Tour(0));
        Add("Демо-снимок 16:9","",DemoPicture);
        Add("Обзор","Ctrl+D",()=>SetView(true));
        Add("Аккаунты","",()=>SetView(false));
        Add("Поиск профиля","Ctrl+F",()=>FocusSearch(this,new RoutedEventArgs()));
        Add("Активность","Ctrl+A",()=>ActivityClick(this,new RoutedEventArgs()));
        Add("Планировщик","Сценарии, очередь и сообщения по таймеру",()=>OpenExtra(7));
        Add("Автопилот","Автосмена аккаунтов и «Продолжи»",()=>OpenExtra(5));
        Add("Календарь","Ctrl+Shift+K",()=>OpenExtra(1));
        Add("Диагностика","Ctrl+I",()=>OpenExtra(2));
        Add(options.Private?"Показать имена и почту":"Скрыть имена и почту","Ctrl+P",()=>TogglePrivacy(this,new RoutedEventArgs()));
        Add("Оформление","",()=>LookClick(this,new RoutedEventArgs()));
        Add("Эффекты и прозрачность","",()=>{var d=StyleDialog();d.Select(3);Present(d);});
        Add("Настройки","",()=>Preferences(this,new RoutedEventArgs()));
        Add("Мини-режим","Ctrl+M",()=>SetMini(true));
        Add("Виджет","Ctrl+W",()=>WidgetClick(this,new RoutedEventArgs()));
        if(Fold.IsEnabled)Add(options.SlimMenu?"Развернуть меню":"Свернуть меню","",()=>CollapseMenu(this,new RoutedEventArgs()));
        foreach(var p in Ordered(store.Data.Profiles,activeId))
            Add(NameFor(p),"Профиль",()=>QuickView(p.Identity.Id));
        void Fill()
        {
            prompt.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            list.Items.Clear();
            foreach(var cmd in commands.Where(c=>c.name.Contains(input.Text.Trim(),StringComparison.CurrentCultureIgnoreCase))){
                var row=new DockPanel{Height=23};
                var tip=Caption(cmd.tip,12,Subtle);DockPanel.SetDock(tip,Dock.Right);row.Children.Add(tip);
                row.Children.Add(Caption(cmd.name));
                var item=new ListBoxItem{Content=row,Tag=cmd.run};
                AutomationProperties.SetName(item,cmd.name);
                list.Items.Add(item);
            }
            if(list.Items.Count>0)list.SelectedIndex=0;
            else list.Items.Add(new ListBoxItem{Content="Ничего не найдено",IsEnabled=false});
            list.UpdateLayout();list.ScrollIntoView(list.Items[0]);
        }
        void Pick()
        {
            if(list.SelectedItem is not ListBoxItem {Tag:Action run})return;
            CloseSurface();if(!locked&&operation==null)run();
        }
        input.TextChanged+=(_,_)=>Fill();
        list.PreviewMouseLeftButtonUp+=(_,args)=>{
            if(args.OriginalSource is DependencyObject child && ItemsControl.ContainerFromElement(list,child) is ListBoxItem selected){
                args.Handled=true;list.SelectedItem=selected;Pick();
            }
        };
        panel.PreviewKeyDown+=(_,key)=>{
            if(key.Key==Key.Enter){key.Handled=true;Pick();}
            if(key.Key is Key.Up or Key.Down){
                key.Handled=true;list.SelectedIndex=Math.Clamp(list.SelectedIndex+(key.Key==Key.Down?1:-1),0,list.Items.Count-1);
                if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);
            }
        };
        Fill();Surface(panel,false);input.Focus();
    }
    private int dragTo=-1;
    private void DragPreview(Point pt)
    {
        int to=Hit(pt) is {} p?ProfileList.Items.IndexOf(ProfileList.Items.OfType<ProfileRow>().FirstOrDefault(r=>r.Profile.Identity.Id==p.Identity.Id)):-1;
        if(dragTo==to)return;
        dragTo=to;
        int from=ProfileList.Items.IndexOf(ProfileList.Items.OfType<ProfileRow>().FirstOrDefault(r=>r.Profile.Identity.Id==grabbed));
        foreach(var row in ProfileList.Items.OfType<ProfileRow>()){
            if(ProfileList.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem b)continue;
            int k=ProfileList.ItemContainerGenerator.IndexFromContainer(b);
            double off=to<0 || from<0 ? 0:k>from && k<=to?-7:k<from&&k>=to?7:0;
            if(b.RenderTransform is not TranslateTransform tr || tr.IsFrozen)b.RenderTransform=tr=new TranslateTransform();
            double start=tr.Y;tr.Y=off;
            if(Motion)tr.BeginAnimation(TranslateTransform.YProperty,Glide(start,off,130));
            b.Opacity=k==from && to>=0?.55:1;
        }
    }
    private void EndDrag()
    {
        grabbed=null;dragging=false;ProfileList.Cursor=null;
        if(dragTo!=-1)DragPreview(new Point(-100,-100));
        if(ProfileList.IsMouseCaptured)ProfileList.ReleaseMouseCapture();
    }
}
