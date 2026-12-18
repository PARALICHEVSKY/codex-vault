using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Input;

namespace CodexAccounts;

public sealed class ChromeDial : FrameworkElement
{
    internal bool Animate;
    private static readonly DependencyProperty LevelProperty=DependencyProperty.Register("Level",typeof(double),typeof(ChromeDial),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    private double? remaining;
    private string caption="",reset="";
    internal void Update(QuotaWindow? value,string name)
    {
        string when=value?.Reset is {} at?(name is "5 hours" or "Week"?"Reset ":"Сброс ")+at.LocalDateTime.ToString(at.LocalDateTime.Date==DateTime.Today?"HH:mm":"dd.MM · HH:mm"):"";
        if(value?.Remaining==remaining && caption==name && when==reset)return;
        var start=(double)GetValue(LevelProperty);
        bool tween=Animate && IsVisible && value!=null && value.Remaining!=remaining;
        remaining=value?.Remaining;caption=name;reset=when;
        BeginAnimation(LevelProperty,null);SetValue(LevelProperty,remaining??0d);
        if(tween)BeginAnimation(LevelProperty,MainWindow.Glide(start,remaining!.Value,295));
        string label=remaining.HasValue?$"{remaining:0.#}%":"Нет данных";
        AutomationProperties.SetName(this,$"{caption} · {label} {reset}");
        ToolTip=$"{caption} · {label} {reset}".TrimEnd();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double scale=Math.Min(1,Math.Min(ActualWidth/218,ActualHeight/201));
        if(scale<=0)return;
        var c=new Point(Math.Round(ActualWidth/2),Math.Round(ActualHeight/2));
        dc.PushTransform(new ScaleTransform(scale,scale,c.X,c.Y));
        Brush Grey(string hex)=>VaultArt.Paint(hex);
        var metal=QuotaTone.For(remaining);
        Meter.DrawRing(dc,c,200,metal,(double)GetValue(LevelProperty));
        dc.Pop();
        var dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Text(string s,double size,Brush ink,double y,bool bold=false)
        {
            var f=new FormattedText(s,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"),FontStyles.Normal,
                    bold?FontWeights.SemiBold:FontWeights.Normal,FontStretches.Normal),size,ink,dpi);
            dc.DrawText(f,new(Math.Round(c.X-f.Width/2),Math.Round(c.Y+y*scale-f.Height/2)));
        }
        Text(caption,Math.Max(12,14*scale),Grey("C2C2C2"),-29);
        Text(remaining.HasValue?$"{(double)GetValue(LevelProperty):0.#}%":"—",Math.Round(36*scale),metal,3,true);
        if(reset.Contains(" · "))
        {
            var parts=reset.Split(" · ");
            Text(parts[0],Math.Max(11,12*scale),Grey("BDBDBD"),35);
            Text(parts[1],Math.Max(11,13*scale),Grey("E0E0E0"),54,true);
        }
        else Text(reset,Math.Max(11,12*scale),Grey("BDBDBD"),42);
    }
}

public sealed class SegmentBar(double? amount,bool archive=false) : FrameworkElement
{
    private static readonly DependencyProperty PositionProperty=DependencyProperty.Register("Position",typeof(double),typeof(SegmentBar),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    private bool animated;
    internal void From(double? prior)
    {
        if(prior==null || amount==null || amount==prior)return;
        animated=true;SetValue(PositionProperty,amount.Value);
        BeginAnimation(PositionProperty,MainWindow.Glide(prior.Value,amount.Value,380));
    }
    protected override void OnRender(DrawingContext dc)
    {
        int n=(int)Math.Clamp(ActualWidth/6,1,44);
        var ink=QuotaTone.For(amount,archive);
        var dim=VaultArt.Paint("303030");
        for(int i=0;i<n;i++)
        {
            double w=ActualWidth/n;
            double x=Math.Round(i*w);
            var r=new Rect(x,0,Math.Max(1,Math.Round((i+1)*w)-x-2),8);
            dc.DrawRectangle(dim,null,r);
            double fill=Math.Clamp((animated?(double)GetValue(PositionProperty):amount??0)*n*.01-i,0,1);
            if(fill>0)dc.DrawRectangle(ink,null,new Rect(r.X,0,r.Width*fill,8));
        }
    }
}

public sealed partial class MainWindow
{
    private void ResizeBoard()
    {
        if(NavWidth==null || Board==null || mini)return;
        var width=EffectiveWidth;
        bool profile=page==0 && !options.Overview;
        bool autoSlim=profile && width<1170;
        bool thin=options.SlimMenu || autoSlim;
        Fold.IsEnabled=!autoSlim;
        Fold.ToolTip=T(autoSlim?"Меню свёрнуто по ширине окна":thin?"Развернуть меню":"Свернуть меню");
        Commands.Visibility=width-(thin?72:width<1110?182:212)<915?Visibility.Collapsed:Visibility.Visible;
        NavWidth.Width=new GridLength(thin?72:width<1110?182:212);
        BrandName.FontSize=BrandSuffix.FontSize=width<1110?18:22;
        BrandPanel.Margin=new Thickness(thin?6:9,0,0,0);
        StorageFooter.Visibility=EffectiveHeight<758?Visibility.Collapsed:Visibility.Visible;
        StorageTitle.Text=T(width<1110?"Хранилище":"Локальное хранилище");
        var narrow=width-NavWidth.Width.Value<870;
        var openPair=(StackPanel)OpenAction.Content;
        openPair.Children[0].Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
        ((TextBlock)openPair.Children[1]).Margin=new Thickness(narrow?0:12,0,0,0);
        OpenAction.ToolTip=narrow?"Открыть Codex":null;
        bool compactTools=width-NavWidth.Width.Value<1145;
        TopBar.Padding=new Thickness(compactTools?10:22,0,compactTools?10:22,0);
        PageTrail.Visibility=width-NavWidth.Width.Value<1250?Visibility.Collapsed:Visibility.Visible;
        Crumb.Visibility=width-NavWidth.Width.Value<1430?Visibility.Collapsed:Visibility.Visible;
        foreach(var b in ActionStrip.Children.OfType<Button>())
        {
            var pair=(StackPanel)b.Content;
            pair.Orientation=compactTools?Orientation.Vertical:Orientation.Horizontal;
            ((TextBlock)pair.Children[0]).Margin=compactTools?new Thickness(0,0,0,4):new Thickness(0,0,8,0);
            b.Width=compactTools?(width-NavWidth.Width.Value<800?72:width-NavWidth.Width.Value<930?76:83):double.NaN;
            b.Height=compactTools?54:40;
            b.FontSize=compactTools?12:13;
            b.Padding=new Thickness(compactTools?3:10,0,compactTools?3:10,0);
        }
        BrandName.Visibility=BrandSuffix.Visibility=StorageTitle.Visibility=thin?Visibility.Collapsed:Visibility.Visible;
        foreach(Button b in NavItems.Children.OfType<Button>().Concat(FooterItems.Children.OfType<Button>()))
        {
            b.Height=NavPitch-6;
            ((StackPanel)b.Content).Children[1].Visibility=thin?Visibility.Collapsed:Visibility.Visible;
        }
        NavMarker.Margin=new Thickness(1,(NavPitch-19)/2,0,0);
        MoveMarker();
        ProfileRail.Visibility=profile?Visibility.Visible:Visibility.Collapsed;
        bool wide=width>=1640;
        ListWidth.Width=new GridLength(profile?(width<1200?310:wide?Math.Min(450,Math.Round(width*.21)):340):0);
        bool tall=EffectiveHeight>=1110 && width>=1300;
        ProfileTop.Height=new GridLength(tall?214:EffectiveHeight<820?154:180);
        MeterHeight.Height=new GridLength(tall?210:EffectiveHeight<820?140:168);
        double room=width-NavWidth.Width.Value-ListWidth.Width.Value-80;
        FirstQuota.FontSize=SecondQuota.FontSize=room<585?20:room<720?24:tall?36:29;
        QuotaHeading.Text=T(room<720?"Лимиты":"Остаток лимитов");
        PingCaption.Visibility=ShareCaption.Visibility=room<660?Visibility.Collapsed:Visibility.Visible;
        PingButton.Padding=ShareButton.Padding=room<660?new Thickness(11,0,7,0):new Thickness(14,0,14,0);
        FitName();
        if(UsagePreview.IsVisible!=tall && profile && tall)RenderProfileGraph(Selected);
        UsagePreview.Visibility=tall?Visibility.Visible:Visibility.Collapsed;
        ProfileBody.Margin=new Thickness(wide?40:22,wide?34:22,wide?40:22,24);
        if(IsLoaded && deckWide!=wide && !locked)ArrangeDeck(wide);
        Extra.Margin=new Thickness(width<1100?20:36,wide?36:26,width<1100?20:36,26);
        Board.Margin=new Thickness(width<1100?20:36,0,width<1100?20:36,26);
        Spotlight.Height=EffectiveHeight<750?193:width<1150?211:242;
        FitSuggestion();
        CurrentPage.Text=T(page switch {1=>"Календарь",2=>"Диагностика",3=>"Активность",4=>"Поделиться",5=>"Автопилот",6=>"Обучение",7=>"Планировщик",_=>profile?"Аккаунты":"Обзор"});
    }

    private void RefreshAllClick(object sender,RoutedEventArgs e)=>CheckAllLimits();
    private void FocusSearch(object sender,RoutedEventArgs e)
    {
        if(locked || operation!=null)return;
        SetView(false);Search.Focus();Search.SelectAll();
    }
    private void ClearFilter(object sender,RoutedEventArgs e){boardFilter=0;group=null;Search.Clear();Refresh();}
    private void AddFromBoard(object sender,RoutedEventArgs e)
    {
        if(locked || operation!=null)return;
        SetView(false);MoreActions.IsChecked=true;
    }
    private static TextBlock Glyph(string glyph,double size=16)=>new(){Text=glyph,FontSize=size,FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.Silver};
    private Border StatCard(string title,string number,string glyph,string? detail=null,string? note=null,Brush? color=null)
    {
        bool ice=options.CustomPalette&&options.Theme==6;
        var line=new DockPanel();
        var symbol=Glyph(glyph,15);
        symbol.Foreground=glyph switch{"\uE73E"=>Accent,"\uE823"=>VaultArt.Paint("E8C87F"),"\uE9D2"=>VaultArt.Paint("FF8D92"),_=>VaultArt.Paint("A4C8FF")};
        DockPanel.SetDock(symbol,Dock.Right);line.Children.Add(symbol);
        if(ice)symbol.Foreground=VaultArt.Paint("24637F");
        line.Children.Add(Caption(T(title),13,ice?VaultArt.Paint("354F60"):Subtle));
        var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        stack.Children.Add(line);
        var num=Caption(number,28,ice?VaultArt.Paint("102E42"):color,true);num.Margin=new Thickness(0,6,0,0);stack.Children.Add(num);
        if(note!=null)
        {
            var sub=Caption(note,13,Subtle);sub.Margin=new Thickness(0,4,0,0);sub.ToolTip=note;stack.Children.Add(sub);
        }
        return new FrostPane{Background=ice?VaultArt.Blend(.45,"F4F6FCFF","E8C8DFEE","D4BBD8E8"):(Brush)FindResource("Glass"),BorderBrush=(Brush)FindResource("Glint"),
            BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(17),Child=stack,ToolTip=detail??title,
            Height=note!=null?120:EffectiveHeight<750?81:94,Padding=new Thickness(EffectiveWidth<1140?11:19,0,EffectiveWidth<1140?10:17,0),Margin=new Thickness(6,0,6,0)};
    }

    private Border SmallAvatar(Profile p,double size=34)
    {
        var icon=new Border{Width=size,Height=size,CornerRadius=new CornerRadius(size/2),
            Background=ChromeAvatar(p,store.Data.Profiles.IndexOf(p),options.Private),BorderThickness=new Thickness(1),
            BorderBrush=VaultArt.Paint("4EFFFFFF"),Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
        if(options.Private || (p.Info?.Portrait==null && p.Info?.Scene==null))
            icon.Child=new TextBlock{Text=options.Private?$"{store.Data.Profiles.IndexOf(p)+1:00}":InitialFor(NameFor(p)),FontSize=Math.Round(size*.41),FontWeight=FontWeights.SemiBold,
                Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        return icon;
    }

    private Button PageAction(string caption,Action handler,bool primary=false,bool compact=false)
    {
        var button=ActionButton(caption,handler);
        button.Style=(Style)FindResource(primary?"Silver":"BoardAction");
        button.Height=compact?34:40;
        button.FontSize=compact?13:14;
        button.Padding=new Thickness(compact?12:16,0,compact?12:16,0);
        button.VerticalAlignment=VerticalAlignment.Center;
        return button;
    }

    private Dictionary<(string,int),double?> previousBars=new();
    private void BuildTable(List<Profile> profiles)
    {
        var oldHeight=AccountGrid.ActualHeight;
        var prior=previousBars;
        previousBars=new();
        var oldY=AccountGrid.Children.OfType<Button>().Where(b=>b.Tag is string && b.IsArrangeValid)
            .ToDictionary(b=>(string)b.Tag,b=>b.TranslatePoint(new Point(),AccountGrid).Y);
        AccountGrid.Children.Clear();
        VisibleTotal.Text=profiles.Count.ToString();
        FilterReset.Visibility=boardFilter!=0 || group!=null || Search.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        bool narrow=EffectiveWidth<1140;
        Grid Line()
        {
            var grid=new Grid();
            foreach(double part in new[]{31d,11,21,21,12,4})grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(part,GridUnitType.Star)});
            return grid;
        }
        void Place(Grid grid,UIElement child,int n){Grid.SetColumn(child,n);grid.Children.Add(child);}
        var header=Line();header.Margin=new Thickness(12,0,12,10);
        bool hasArchive=profiles.Any(p=>Category(p)!=1);
        var names=new[]{"Профиль","Тариф","5 часов","Неделя",hasArchive?"Статус":"Сброс 5 ч"};
        for(var i=0;i<names.Length;i++)Place(header,Caption(T(names[i]),12,Subtle),i);
        AccountGrid.Children.Add(header);
        var sorted=GroupedRows(profiles);
        if(profiles.Count==0)
        {
            _=sorted.ToList();
            var hint=Caption(store.Data.Profiles.Count==0?"Добавь первый аккаунт, чтобы увидеть лимиты.":"По этому фильтру нет аккаунтов.",15,Subtle);
            hint.Margin=new Thickness(10,22,10,15);AccountGrid.Children.Add(hint);return;
        }
        foreach(var p in sorted)
        {
            bool old=Old(p),active=p.Identity.Id==activeId;
            var grid=Line();
            var identity=new DockPanel{Margin=new Thickness(0,0,10,0)};
            bool dense=options.Compact && store.Data.Profiles.Count>=12;
            identity.Children.Add(SmallAvatar(p,dense?26:34));
            if(active)
            {
                string word=T("Активен");
                var badge=new Border{Child=Caption(narrow?"●":word,11,Accent),VerticalAlignment=VerticalAlignment.Center,
                    CornerRadius=new CornerRadius(12),Padding=new Thickness(8,3,8,3),BorderThickness=new Thickness(1),
                    BorderBrush=VaultArt.Paint("454545"),Margin=new Thickness(6,0,0,0),ToolTip=word};
                DockPanel.SetDock(badge,Dock.Right);identity.Children.Add(badge);
            }
            var name=Caption((p.Pinned?"★  ":"")+NameFor(p),15,null,true);name.ToolTip=NameFor(p);BlurIdentity(name);
            identity.Children.Add(name);Place(grid,identity,0);
            var plan=p.Identity.Plan;
            Place(grid,Caption(string.IsNullOrEmpty(plan)?"—":char.ToUpperInvariant(plan[0])+plan[1..].ToLowerInvariant(),13,Brushes.LightGray),1);
            bool archived=old && (p.Quotas?.Windows.Short!=null || p.Quotas?.Windows.Long!=null);
            string hint=archived?$"Недоступен · {p.Quotas!.Checked.LocalDateTime:dd.MM.yyyy HH:mm} · {Diagnosis(p)}":Diagnosis(p);
            void Meter(int col,QuotaWindow? q)
            {
                if(checkingId==p.Identity.Id && (old || q==null)){Place(grid,Skeleton(),col);return;}
                var cell=new DockPanel{Margin=new Thickness(0,0,narrow?10:28,0),VerticalAlignment=VerticalAlignment.Center};
                var pct=Caption(q==null?"—":$"{q.Remaining:0}%",13,QuotaTone.For(q?.Remaining,archived),true);
                pct.Width=44;pct.Margin=new Thickness(10,0,0,0);
                DockPanel.SetDock(pct,Dock.Right);cell.Children.Add(pct);
                var bar=new SegmentBar(q?.Remaining,archived){VerticalAlignment=VerticalAlignment.Center,Height=8,Opacity=archived ? .62 : 1};
                var key=(p.Identity.Id,col);
                if(Motion && SummaryView.IsVisible)bar.From(prior.GetValueOrDefault(key));
                previousBars[key]=q?.Remaining;
                cell.Children.Add(bar);
                Place(grid,cell,col);
            }
            Meter(2,p.Quotas?.Windows.Short);Meter(3,p.Quotas?.Windows.Long);
            var stamp=Category(p)==3?BlockingReset(p.Quotas):p.Quotas?.Windows.Short?.Reset;
            if(archived)
            {
                var state=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                state.Children.Add(Caption(T(checkingId==p.Identity.Id?"Проверка…":"Недоступен"),12,Brushes.LightGray,true));
                var check=p.Quotas!.Checked.LocalDateTime;
                state.Children.Add(Caption(check.ToString(check.Date==DateTime.Today?"HH:mm":"dd.MM HH:mm"),11,Subtle));
                Place(grid,state,4);
            }
            else if(hasArchive && !old && checkingId!=p.Identity.Id)
            {
                var state=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                var flag=Category(p);
                state.Children.Add(Caption(T(flag==3?"Исчерпан":flag==2?"Недоступен":"Доступен"),12,flag==3?QuotaTone.For(0):Brushes.Gainsboro,true));
                if(flag==2)state.Children.Add(Caption(p.Quotas?.Windows.Short==null?"Нет 5 ч":"Нет недели",11,Subtle));
                else if(stamp.HasValue)state.Children.Add(Caption($"Сброс {stamp.Value.LocalDateTime:HH:mm}",11,Subtle));
                Place(grid,state,4);
            }
            else Place(grid,Caption(checkingId==p.Identity.Id?T("Проверка…"):old?T("Недоступен"):stamp?.LocalDateTime.ToString("HH:mm")??"—",12.5,old?Subtle:Brushes.LightGray),4);
            var arrow=Glyph("\uE76C",13);arrow.HorizontalAlignment=HorizontalAlignment.Right;Place(grid,arrow,5);
            var button=new Button{Style=(Style)FindResource("Bare"),Content=grid,Padding=new Thickness(11,0,11,0),Height=dense?40:options.Compact?56:68,
                BorderThickness=active?new Thickness(1):new Thickness(0,1,0,0),BorderBrush=active?Accent:VaultArt.Paint("202020"),
                ToolTip=hint+"\nСтрелка — быстрый просмотр · ПКМ — действия",IsEnabled=operation==null};
            if(active)button.Background=(Brush)FindResource("Glass");
            AutomationProperties.SetName(button,"Открыть профиль "+NameFor(p)+(archived?" · "+hint:""));
            button.Click+=(_,_)=>{if(locked||operation!=null)return;Refresh(p.Identity.Id);SetView(false);};
            button.PreviewMouseRightButtonUp+=(_,args)=>{args.Handled=true;AccountMenu(p,button);};
            arrow.ToolTip="Быстрый просмотр";
            arrow.Padding=new Thickness(10,12,2,12);
            button.PreviewMouseLeftButtonDown+=(_,args)=>{
                if(args.GetPosition(grid).X<grid.ActualWidth-34)return;
                args.Handled=true;QuickView(p.Identity.Id);
            };
            button.Tag=p.Identity.Id;
            if(oldY.TryGetValue(p.Identity.Id,out var priorY) && Motion)
                button.Loaded+=(_,_)=>{if(button.Parent==AccountGrid)AnimateRow(button,priorY-button.TranslatePoint(new Point(),AccountGrid).Y);};
            else if(Motion && SummaryView.IsVisible && oldY.Count!=0){
                button.ClipToBounds=true;
                button.BeginAnimation(HeightProperty,Glide(0,button.Height,190));
                Fade(button);
            }
            AccountGrid.Children.Add(button);
        }
        // Collapse the space left by removed rows without retaining their names or photo.
        AccountGrid.BeginAnimation(MinHeightProperty,null);
        if(Motion && SummaryView.IsVisible && oldY.Count>profiles.Count && oldHeight>0){
            AccountGrid.Measure(new Size(Math.Max(1,AccountGrid.ActualWidth),double.PositiveInfinity));
            if(oldHeight>AccountGrid.DesiredSize.Height)
                AccountGrid.BeginAnimation(MinHeightProperty,Glide(oldHeight,AccountGrid.DesiredSize.Height,260));
        }
    }

    private static string InitialFor(string s)=>string.IsNullOrWhiteSpace(s)?"?":StringInfo.GetNextTextElement(s.Trim()).ToUpperInvariant();
    internal static Brush ChromeAvatar(Profile p,int index,bool privacy)
    {
        if(!privacy && (p.Info?.Portrait!=null || p.Info?.Scene!=null))return Portrait.For(p,index,false);
        var i=privacy?0:p.Identity.Id.Aggregate(17,(n,c)=>unchecked(n*31+c))&int.MaxValue;
        string[] inks=["57E2CA","839EFA","B897F4","FF987C","78C3F7","EBA4CF","F3C470","7EDCA8"];
        var accent=privacy?"9AA4AB":p.Info?.AccentHex is {Length:6} key && key.All(Uri.IsHexDigit)?key:inks[i%inks.Length];
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open()){
            dc.DrawRectangle(VaultArt.Blend(1.2,accent,"24313C","10131A"),null,new Rect(0,0,44,44));
            dc.PushClip(new RectangleGeometry(new Rect(0,0,44,44)));
            for(int j=0;j<4;j++) {
                dc.PushTransform(new RotateTransform((i%73)-36,22,22));
                dc.DrawEllipse(VaultArt.Blend(1.5,"AD"+accent,"292B38","0F151D"),new Pen(VaultArt.Paint("58FFFFFF"),.6),
                    new Point(12+j*4,32+j*5),34,16);
                dc.Pop();
            }
            dc.Pop();
            dc.DrawEllipse(VaultArt.Paint("B311161B"),null,new Point(22,22),13,13);
        }
        var brush=new DrawingBrush(drawing);
        brush.Freeze();return brush;
    }
}
