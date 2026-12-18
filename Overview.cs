using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    private int duration=7;
    private string? group;
    private bool pendingRender;
    private static readonly Brush Purple=new SolidColorBrush(Color.FromRgb(120,184,255));
    private static readonly Brush Green=new SolidColorBrush(Color.FromRgb(102,235,201));
    private Brush Subtle => (Brush)FindResource("Muted");
    private Brush Accent => (Brush)FindResource("Mint");

    private TextBlock Caption(string value,double size=14,Brush? color=null,bool bold=false) =>
        new() {Text=value,FontSize=size,Foreground=color??Foreground,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    private Border Tile(UIElement content,Thickness padding) => new FrostPane() {Child=content,Style=(Style)FindResource("Panel"),
        Padding=padding,Margin=new Thickness(5,0,5,0)};
    private void Fade(FrameworkElement element)
    {
        if(!Motion)return;
        if(element is ScrollViewer or StackPanel)
        {
            var slide=new TranslateTransform();
            element.RenderTransform=slide;
            slide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(9*Strength,0,TimeSpan.FromMilliseconds(210)){
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
        }
        element.BeginAnimation(OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(190)){FillBehavior=FillBehavior.Stop});
    }

    private void OverviewClick(object sender,RoutedEventArgs e)=>SetView(!options.Overview);
    private void ChartClick(object sender,RoutedEventArgs e)=>SetView(true);
    private void SetView(bool overview)
    {
        page=0;
        options.Overview=overview;
        SaveOptions();
        ShowView();
        Fade(overview?SummaryView:DetailsView);
    }
    private void ShowView()
    {
        ResizeBoard();
        ExtraView.Visibility=page==0?Visibility.Collapsed:Visibility.Visible;
        SummaryView.Visibility=page==0 && options.Overview?Visibility.Visible:Visibility.Collapsed;
        DetailsView.Visibility=page==0 && !options.Overview?Visibility.Visible:Visibility.Collapsed;
        OverviewButton.Tag=page==0 && options.Overview?"On":null;
        ProfileTab.Tag=page==0 && !options.Overview?"On":null;
        ActivityTab.Tag=page==3?"On":null;
        CalendarTab.Tag=page==1?"On":null;
        HealthTab.Tag=page==2?"On":null;
        SharingTab.Tag=page==4?"On":null;
        NightTab.Tag=page==5?"On":null;
        PlannerTab.Tag=page==7?"On":null;
        LearnTab.Tag=page==6?"On":null;
        NavMarker.Visibility=page==6?Visibility.Hidden:Visibility.Visible;
        MoveMarker();
        if(page!=0) RenderExtra();
        else if(options.Overview)RenderOverview();
    }
    private void GoOverview(object sender,RoutedEventArgs e){SetView(true);SummaryView.ScrollToTop();}
    private void GoProfile(object sender,RoutedEventArgs e)=>SetView(false);
    private void OpenExtra(int n)
    {
        page=n;
        ShowView();
        ExtraView.ScrollToTop();
        Fade(ExtraView);
    }
    private void CalendarClick(object sender,RoutedEventArgs e)=>OpenExtra(1);
    private void DiagnosticsClick(object sender,RoutedEventArgs e)=>OpenExtra(2);
    private void SwitchDays(object sender,RoutedEventArgs e)
    {
        duration=duration==7?30:7; RenderOverview();
    }

    private static DateTimeOffset? NextWindow(Profile p,DateTimeOffset now) =>
        new[]{p.Quotas?.First?.Reset,p.Quotas?.Second?.Reset}.Where(x=>x>now).Min();
    private bool Old(Profile p) => p.Quotas==null || (p.Quotas.First==null && p.Quotas.Second==null)
        || p.Quotas.Source=="Switcher" || p.Quotas.Checked<DateTimeOffset.Now.AddMinutes(-Math.Max(options.Minutes+2,10))
        || p.Quotas.Source=="Codex · локально" || (p.Quotas.Source==LocalQuota.Source && !FreshLocal(p)) || (p.Quotas.Source=="Desktop" && !DesktopFresh(p)) || (schedule.Failed(p.Identity.Id) && !LocalOrDesktop(p))
        || p.Quotas.First?.Reset<=DateTimeOffset.Now || p.Quotas.Second?.Reset<=DateTimeOffset.Now || p.Quotas.Checked>DateTimeOffset.Now.AddSeconds(15);
    private string Diagnosis(Profile p)
    {
        var id=p.Identity.Id;
        if(checkingId==id) return "Обновление…";
        if(FreshLocal(p))return "Codex · локально · "+p.Quotas!.Checked.LocalDateTime.ToString("HH:mm:ss");
        if(DesktopFresh(p))return "Codex Desktop · "+p.Quotas!.Checked.LocalDateTime.ToString("HH:mm");
        if(directErrors.TryGetValue(id,out var reason)) return reason;
        if(p.Quotas==null) return "Ждём данные";
        return Old(p)?"Нужна проверка":p.Quotas.Source+" · "+p.Quotas.Checked.LocalDateTime.ToString("HH:mm");
    }
    private void QueueRender()
    {
        if(preview || pendingRender || shuttingDown) return;
        pendingRender=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            pendingRender=false;
            if(locked || !IsLoaded) return;
            if(!IsVisible || WindowState==WindowState.Minimized){UpdateWidget();return;}
            if(mini)RenderMini();
            else if(page!=0) RenderExtra();
            else if(options.Overview) RenderOverview();
            UpdateWidget();
        }));
    }

    private void RenderOverview()
    {
        var now=DateTimeOffset.Now;
        var list=ProfileList.Items.Cast<ProfileRow>().Select(x=>x.Profile).ToList();
        var known=list.Where(p=>!Old(p)).ToList();
        var zero=list.Count(p=>Category(p)==3);
        var ready=list.Count(p=>Category(p)==1);
        OverviewDate.Text="Сводка   /   "+now.ToString("d MMMM, dddd",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        Counts.Children.Clear();
        var soon=known.Select(p=>NextWindow(p,now)).Min();
        SummaryCard("Доступно",ready.ToString(),"\uE73E");
        SummaryCard("Недоступно",(list.Count-ready-zero).ToString(),"\uE823");
        SummaryCard(EffectiveWidth<1140?"Исчерпано":"Лимит исчерпан",zero.ToString(),"\uE9D2");
        SummaryCard("Ближайший сброс",soon?.LocalDateTime.ToString("HH:mm")??"—","\uE787",soon?.LocalDateTime.ToString("dd.MM.yyyy HH:mm"));
        NextReset.Text=known.Count==0?"Пока нет свежих замеров":
            $"Последний замер в {known.Max(x=>x.Quotas!.Checked).LocalDateTime:HH:mm}   ·   Всего профилей — {list.Count}";
        if(options.English){
            OverviewDate.Text=now.ToString("MMMM d, dddd",System.Globalization.CultureInfo.InvariantCulture);
            NextReset.Text=known.Count==0?"No recent readings":$"Last check at {known.Max(x=>x.Quotas!.Checked).LocalDateTime:HH:mm}   ·   Profiles — {list.Count}";
        }
        ShowSuggestion(list);
        BuildTable(boardFilter==0?list:list.Where(p=>Category(p)==boardFilter).ToList());
        OpenSelected.IsEnabled=Selected!=null;
        RenderGraph(Selected);
        RenderSchedule(known,now);
        ArrangeDeck(EffectiveWidth>=1640);
    }

    private void RenderSchedule(IEnumerable<Profile> profiles, DateTimeOffset now)
    {
        ResetSchedule.Children.Clear();
        var upcoming=profiles.SelectMany(p=>new[]{p.Quotas?.First,p.Quotas?.Second}
                .Where(w=>w?.Reset>now)
                .Select(w=>(Profile:p,Window:w!,Time:w!.Reset!.Value)))
            .OrderBy(x=>x.Time)
            .GroupBy(x=>(Minute:x.Time.ToUnixTimeSeconds()/60,x.Window.Minutes))
            .Take(5);
        foreach(var slot in upcoming)
        {
            var first=slot.First();
            var local=first.Time.LocalDateTime;
            var day=(local.Date-now.LocalDateTime.Date).Days switch {
                0=>"Сегодня",1=>"Завтра",_=>local.ToString("d MMM",options.English?System.Globalization.CultureInfo.InvariantCulture:Russian).TrimEnd('.')
            };
            var names=slot.DistinctBy(x=>x.Profile.Identity.Id).Select(x=>NameFor(x.Profile)).ToList();
            var line=new Grid{Height=57,Background=Brushes.Transparent,ToolTip=options.Private?null:string.Join("\n",names)};
            foreach(var width in new[]{.88,.97,1.45,1.12})
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
            void Cell(UIElement item,int col){Grid.SetColumn(item,col);line.Children.Add(item);}
            var stamp=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            stamp.Children.Add(Caption(local.ToString("HH:mm"),16,null,true));
            stamp.Children.Add(Caption(T(day),12,Subtle));
            Cell(stamp,0);
            var tone=first.Window.Minutes==10080?Purple:Green;
            Cell(Caption("●   "+T(first.Window.Name),14,tone,true),1);
            int count=names.Count;
            string word=count%100 is 11 or 12 or 13 or 14?"профилей":(count%10) switch {1=>"профиль",2 or 3 or 4=>"профиля",_=>"профилей"};
            if(options.English)word="profiles";
            var who=Caption(count==1?names[0]:$"{count} {word}",13,Subtle,true);
            if(count==1)BlurIdentity(who);
            Cell(who,2);
            var countdown=Caption(UiCountdown(first.Time,now),13,null,true);
            countdown.HorizontalAlignment=HorizontalAlignment.Right;
            Cell(countdown,3);
            ResetSchedule.Children.Add(ResetRow(line,names,slot.Key));
        }
        if(ResetSchedule.Children.Count==0)
        {
            var empty=Caption("Время следующего сброса пока неизвестно.",14,Subtle);
            empty.Margin=new Thickness(0,16,0,16);
            ResetSchedule.Children.Add(empty);
        }
    }

    private static string ActiveTime(Profile? p,int period,DateOnly today)=>
        TimeText(p?.History?.Where(d=>d.Day>today.AddDays(-period) && d.Day<=today).Sum(d=>d.Seconds)??0);
    private bool showTime;
    private void ToggleUnit(object sender,RoutedEventArgs e)
    {
        showTime=!showTime;
        graphKey=profileGraphKey=null;
        RenderGraph(Selected);RenderProfileGraph(Selected);
    }
    private void UnitLabel(Button button,TextBlock legend,bool profile)
    {
        button.Content=T(showTime?"Лимиты":"Время");
        button.ToolTip=T(showTime?"Показать расход в процентных пунктах":"Показать время в активном окне");
        legend.Inlines.Clear();
        if(profile)legend.Inlines.Add(options.English?"7 days    ":"7 дней    ");
        if(showTime)legend.Inlines.Add(options.English?"Active time":"Время в активном окне");
        else
        {
            legend.Inlines.Add(new System.Windows.Documents.Run(options.English?"●  5 hours    ":"●  5 часов    "){Foreground=Accent});
            legend.Inlines.Add(new System.Windows.Documents.Run(options.English?"●  Week    ":"●  Неделя    "){Foreground=Purple});
            legend.Inlines.Add(options.English?"pp":"п. п.");
        }
    }
    private string? graphKey;
    private void RenderGraph(Profile? p)
    {
        ChartTitle.Text=p==null?T("Расход лимитов"):(options.English?"Usage  ·  ":"Расход  ·  ")+NameFor(p);
        var timeText=ActiveTime(p,duration,DateOnly.FromDateTime(DateTime.Today));
        ChartTime.Text=options.English?"Active  "+timeText.Replace(" ч","h").Replace(" мин","m"):"В окне  "+timeText;
        ChartTitle.ToolTip=ChartTitle.Text;
        BlurIdentity(ChartTitle,p!=null);
        DaysButton.Content=duration+(options.English?" days ▾":" дней ▾");
        var today=DateOnly.FromDateTime(DateTime.Today);
        var key=$"{today.DayNumber}|{p?.Identity.Id}|{duration}|{options.Theme}|{profileStyle.accent??options.AccentHex}|"+string.Join(",",p?.History?.Where(x=>x.Day>today.AddDays(-duration)).Select(x=>$"{x.Day.DayNumber}:{x.Short}:{x.Week}:{x.Seconds}")??[]);
        if(graphKey==key)return;
        graphKey=key;
        UnitLabel(OverviewUnit,UnitLegend,false);
        DrawHistory(p,ChartArea,ChartEmpty,duration,today);
    }
    private string? profileGraphKey;
    private void RenderProfileGraph(Profile? p)
    {
        var today=DateOnly.FromDateTime(DateTime.Today);
        var key=$"{today.DayNumber}|{p?.Identity.Id}|{Accent}|"+string.Join(",",p?.History?.Where(x=>x.Day>today.AddDays(-7)).Select(x=>$"{x.Day.DayNumber}:{x.Short}:{x.Week}:{x.Seconds}")??[]);
        if(key==profileGraphKey)return;
        profileGraphKey=key;
        UnitLabel(ProfileUnit,ProfileLegend,true);
        DrawHistory(p,ProfileGraph,ProfileGraphEmpty,7,today);
    }
    private void DrawHistory(Profile? p,Panel area,TextBlock empty,int duration,DateOnly today)
    {
        area.Children.Clear();
        var data=Enumerable.Range(1-duration,duration).Select(i=>today.AddDays(i))
            .Select(day=>p?.History?.Find(x=>x.Day==day)??new UsageDay(day,null,null)).ToArray();
        empty.Text=T(showTime?"За этот период нет замеров времени":"График появится после двух замеров");
        empty.Visibility=data.All(x=>showTime?x.Seconds<=0:x.Short==null && x.Week==null)?Visibility.Visible:Visibility.Collapsed;
        double scale=Math.Max(1,data.Max(x=>showTime?x.Seconds:Math.Max(x.Short??0,x.Week??0)));
        string Value(double? v)=>v.HasValue?$"{v:0.#}":"—";
        for(int i=0;i<data.Length;i++)
        {
            var day=data[i];
            var col=new DockPanel{Background=Brushes.Transparent,ToolTip=DayHint(day)};
            var date=Caption(duration==7?day.Day.ToString("dd.MM"):i%5==0||i==29?day.Day.ToString("dd"):"",11,Subtle);
            date.HorizontalAlignment=HorizontalAlignment.Center;date.Height=20;
            DockPanel.SetDock(date,Dock.Bottom);col.Children.Add(date);
            if(duration==7)
            {
                var numbers=Caption(showTime?TimeText(day.Seconds):day.Short==null && day.Week==null?"—":Value(day.Short)+" / "+Value(day.Week),11,Subtle);
                numbers.HorizontalAlignment=HorizontalAlignment.Center;
                DockPanel.SetDock(numbers,Dock.Top);col.Children.Add(numbers);
            }
            var bars=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom};
            foreach(var (val,tone) in showTime ? new[]{((double?)day.Seconds,Accent)} : new[]{(day.Short,Accent),(day.Week,Purple)})
            {
                bars.Children.Add(new Border {Background=val.HasValue?new LinearGradientBrush(((SolidColorBrush)tone).Color,Color.FromArgb(95,((SolidColorBrush)tone).Color.R,((SolidColorBrush)tone).Color.G,((SolidColorBrush)tone).Color.B),90):(Brush)FindResource("Line"),
                    CornerRadius=new CornerRadius(duration==7?3:1),Height=val.HasValue?Math.Max(2,80*val.Value/scale):1,VerticalAlignment=VerticalAlignment.Bottom,
                    Width=duration==7?14:4,Margin=new Thickness(1,0,1,3)});
            }
            if(Motion && SummaryView.IsVisible)
            {
                bars.RenderTransformOrigin=new Point(.5,1);
                var scaleY=new ScaleTransform();
                bars.RenderTransform=scaleY;
                scaleY.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(.12,1,TimeSpan.FromMilliseconds(270)){
                    BeginTime=TimeSpan.FromMilliseconds(i*(duration==7?22:5)),
                    EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
            }
            col.Children.Add(bars);area.Children.Add(col);
        }
    }

    private void ReportWindow(string title,IEnumerable<string> rows)
    {
        var dialog=new Window {Owner=this,Title=title,Background=Background,Foreground=Foreground,FontFamily=FontFamily,
            Width=540,MaxHeight=Math.Min(620,SystemParameters.WorkArea.Height),SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Resources=Resources};
        var stack=new StackPanel{Margin=new Thickness(16)};
        stack.Children.Add(Caption(title,21,null,true));
        foreach(var row in rows.DefaultIfEmpty("Пока нет записей."))
        {
            var label=Caption(row,14);label.TextWrapping=TextWrapping.Wrap;
            var tile=Tile(label,new Thickness(12));tile.Margin=new Thickness(0,9,0,0);stack.Children.Add(tile);
        }
        dialog.Content=new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        dialog.ShowDialog();
    }
    private void ShowHistory(object sender,RoutedEventArgs e) => ReportWindow("Переключения в менеджере",
        store.Data.Profiles.SelectMany(p=>(p.Activations??[]).Select(date=>(p,date))).OrderByDescending(x=>x.date)
            .Take(100).Select(x=>$"{x.date.LocalDateTime:dd.MM.yyyy   HH:mm}     →     {NameFor(x.p)}"));
    private void GroupClick(object sender,RoutedEventArgs e)
    {
        if(options.Private)return;
        var menu=new ContextMenu{PlacementTarget=GroupButton,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        var names=store.Data.Profiles.Select(p=>p.Info?.Group??"").Where(g=>g.Length>0).Distinct().Order().ToList();
        foreach(var name in new string?[]{null,""}.Concat(names))
        {
            var entry=new MenuItem{Header=name==null?"Все группы":name==""?"Без группы":name,IsChecked=group==name};
            entry.Click+=(_,_)=>{group=name;Refresh();};
            menu.Items.Add(entry);
        }
        ShowPopup(menu);
    }

    private Point origin;
    private string? grabbed;
    private bool dragging;
    private Profile? Hit(Point point) => ProfileList.InputHitTest(point) is DependencyObject obj &&
        ItemsControl.ContainerFromElement(ProfileList,obj) is ListBoxItem {Content:ProfileRow row}?row.Profile:null;
    private void PickRow(object sender,MouseButtonEventArgs e)
    {
        origin=e.GetPosition(ProfileList);dragging=false;
        grabbed=Hit(origin)?.Identity.Id;
        if(e.ClickCount==2 && grabbed!=null && operation==null && !locked)
        {
            var id=grabbed;grabbed=null;e.Handled=true;
            Refresh(id);SetView(false);
        }
    }
    private void DragRow(object sender,MouseEventArgs e)
    {
        if(dragging){if(e.LeftButton!=MouseButtonState.Pressed || locked || operation!=null)EndDrag();else DragPreview(e.GetPosition(ProfileList));return;}
        if(grabbed==null || e.LeftButton!=MouseButtonState.Pressed || operation!=null || locked) return;
        if(Math.Abs(e.GetPosition(ProfileList).Y-origin.Y)<8) return;
        dragging=true;
        ProfileList.CaptureMouse(); ProfileList.Cursor=Cursors.SizeNS;
    }
    private async void DropRow(object sender,MouseButtonEventArgs e)
    {
        var id=grabbed; grabbed=null;
        if(!dragging)return;
        EndDrag();
        var target=Hit(e.GetPosition(ProfileList));
        if(id==null || target==null || id==target.Identity.Id || operation!=null)return;
        await Run("Сохраняю порядок…",_=>{
            store.Move(id,target.Identity.Id,options.Sort,activeId,options.Sort==SortMode.Smart?Old:null);
            options.Sort=SortMode.Manual;
            SaveOptions();
            Notice.Visibility=Visibility.Collapsed;
            return Task.CompletedTask;
        });
    }

    private void Shortcuts(object sender,KeyEventArgs e)
    {
        if(locked)return;
        var key=Keyboard.Modifiers==ModifierKeys.Control?MappedKey(e.Key):e.Key;
        if(Overlay.IsVisible)
        {
            if(key==Key.Escape || (key==Key.K && Keyboard.Modifiers==ModifierKeys.Control)){CloseSurface();e.Handled=true;}
            return;
        }
        if(operation!=null)return;
        if(!mini && key==Key.K && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)){OpenExtra(1);e.Handled=true;return;}
        if(key==Key.M && Keyboard.Modifiers==ModifierKeys.Control){SetMini(!mini);e.Handled=true;return;}
        if(mini && key==Key.Escape){SetMini(false);e.Handled=true;return;}
        if(mini && key is not (Key.L or Key.P or Key.W))return;
        if(key==Key.Enter && Keyboard.Modifiers==ModifierKeys.None && ProfileList.IsKeyboardFocusWithin && Selected!=null)
        {
            e.Handled=true;SetView(false);return;
        }
        if(Keyboard.Modifiers!=ModifierKeys.Control)return;
        switch(key)
        {
            case Key.F: FocusSearch(this,new RoutedEventArgs());break;
            case Key.D: SetView(page!=0 || !options.Overview);break;
            case Key.A when !Search.IsKeyboardFocusWithin: ActivityClick(this,e);break;
            case Key.K: OpenCommands(this,new RoutedEventArgs());break;
            case Key.I: OpenExtra(2);break;
            case Key.W: WidgetClick(this,e);break;
            case Key.P: TogglePrivacy(this,e);break;
            case Key.R: CheckLimits(this,e);break;
            case Key.L: if(options.Hello) Lock(); else Say("Сначала включи Windows Hello в настройках.");break;
            default:return;
        }
        e.Handled=true;
    }
}
