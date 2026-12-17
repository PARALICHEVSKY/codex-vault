using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Automation;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    private int boardFilter;
    private readonly HashSet<string> foldedGroups=new(StringComparer.CurrentCultureIgnoreCase);
    private readonly HashSet<(long,int)> openDates=[];
    private int Category(Profile p) => Old(p) ? 2 : SmartProfiles.Reserve(p)==0 ? 3 : SmartProfiles.Complete(p)?1:2;
    private void ToggleGroups(object sender,RoutedEventArgs e)
    {
        options.GroupRows=!options.GroupRows;
        SaveOptions();RenderOverview();
    }
    private void SelectStatus(int status)
    {
        if(locked)return;
        if(status==4){
            if(ScheduleSection.Parent==null){
                options.BoardLayout=DeckItems().Select(x=>x.Id==1?x with{Visible=true}:x).ToList();
                ArrangeDeck(deckWide);SaveOptions();UpdateLayout();
            }
            ScheduleSection.BringIntoView();return;
        }
        boardFilter=boardFilter==status?0:status;
        RenderOverview();
        if(Motion)Fade(AccountGrid);
    }
    private void SummaryCard(string title,string number,string glyph,string? detail=null)
    {
        int status=Counts.Children.Count+1;
        var card=StatCard(T(title),number,glyph,detail);
        var hint=status==4?"К расписанию сбросов":status==boardFilter?"Снять фильтр":$"Показать · {title}";
        card.ToolTip=detail!=null?hint+"\n"+detail:hint;
        if(status==boardFilter){card.BorderBrush=Accent;if(!options.CustomPalette||options.Theme!=6)card.Background=(Brush)FindResource("Hover");}
        var b=new Button{Style=(Style)FindResource("SummaryLink"),Content=card,ToolTip=card.ToolTip};
        AutomationProperties.SetName(b,title+" · "+number+" · "+hint);
        b.Click+=(_,_)=>SelectStatus(status);
        Counts.Children.Add(b);
    }
    private IEnumerable<Profile> GroupedRows(List<Profile> profiles)
    {
        var named=!options.Private && profiles.Any(p=>!string.IsNullOrWhiteSpace(p.Info?.Group));
        bool showGroups=named && group==null && Search.Text.Length==0;
        TableTools.Visibility=boardFilter==2 || showGroups || store.Data.Profiles.Count>=12?Visibility.Visible:Visibility.Collapsed;
        TableGroups.Visibility=showGroups?Visibility.Visible:Visibility.Collapsed;
        TableGroups.Content=T(options.GroupRows?"Без групп":"По группам");
        TableDensity.Content=T(options.Compact?"Крупнее":"Компактно");
        ReviewMissing.Visibility=boardFilter==2?Visibility.Visible:Visibility.Collapsed;
        ReviewMissing.IsEnabled=profiles.Count>0 && operation==null;
        if(!showGroups || !options.GroupRows)
        {
            foreach(var p in profiles)yield return p;
            yield break;
        }
        foreach(var items in profiles.GroupBy(p=>p.Info?.Group?.Trim()??"",StringComparer.CurrentCultureIgnoreCase))
        {
            var key=items.Key;
            bool collapsed=foldedGroups.Contains(key) && Search.Text.Length==0;
            var label=key.Length==0?T("Без группы"):key;
            var groupButton=PageAction((collapsed?"▸   ":"▾   ")+label+"    ·    "+items.Count(),()=>{
                if(collapsed)foldedGroups.Remove(key);else foldedGroups.Add(key);
                RenderOverview();
            },false,true);
            groupButton.HorizontalContentAlignment=HorizontalAlignment.Left;
            groupButton.Margin=new Thickness(0,7,0,3);
            groupButton.ToolTip=collapsed?"Развернуть группу":"Свернуть группу";
            AccountGrid.Children.Add(groupButton);
            if(!collapsed)foreach(var p in items)yield return p;
        }
    }
    private IEnumerable<(ListBoxItem item,string id)> VisibleRows()
    {
        for(int i=0;i<ProfileList.Items.Count;i++)
            if(ProfileList.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem {Content:ProfileRow row} item && item.IsVisible)
                yield return (item,row.Profile.Identity.Id);
    }
    private void ApplySort(SortMode key)
    {
        bool animate=Motion && ProfileList.IsVisible && key!=options.Sort;
        var prior=animate?VisibleRows().ToDictionary(x=>x.id,x=>x.item.TranslatePoint(new Point(),ProfileList).Y):null;
        options.Sort=key;SaveOptions();Refresh();
        if(ProfileList.SelectedItem is {} picked)ProfileList.ScrollIntoView(picked);
        if(prior==null)return;
        ProfileList.UpdateLayout();
        foreach(var (item,id) in VisibleRows())
            if(prior.TryGetValue(id,out var y))
                Slide(item,y-item.TranslatePoint(new Point(),ProfileList).Y);
    }
    private void AnimateRow(Button row, double y)
    {
        if(!Motion || !SummaryView.IsVisible)return;
        Slide(row,y);
    }
    private void Slide(FrameworkElement row,double y)
    {
        if(Math.Abs(y)<1)return;
        var move=new TranslateTransform();
        row.RenderTransform=move;
        move.BeginAnimation(TranslateTransform.YProperty,Glide(Math.Clamp(y,-440,440),0,290));
    }
    private FrameworkElement Skeleton()
    {
        var bar=new Border{Background=VaultArt.Paint("384446"),Height=9,MaxWidth=156,Opacity=.62,
            Margin=new Thickness(0,0,22,0),CornerRadius=new CornerRadius(5),VerticalAlignment=VerticalAlignment.Center};
        if(Motion)
        {
            var pulse=new DoubleAnimation(.35,.95,TimeSpan.FromMilliseconds(680)){AutoReverse=true,RepeatBehavior=new RepeatBehavior(TimeSpan.FromSeconds(24))};
            bar.BeginAnimation(OpacityProperty,pulse);
        }
        return bar;
    }
    private Border ResetRow(Grid line,List<string> names,(long,int) key)
    {
        var wrap=new StackPanel();
        var list=new WrapPanel{Margin=new Thickness(0,0,0,9)};
        if(names.Count>1)
        {
            var expanded=openDates.Contains(key);
            var button=new Button{Style=(Style)FindResource("SummaryLink"),Content=line,ToolTip="Показать или скрыть профили"};
            var title=(TextBlock)line.Children.Cast<UIElement>().First(x=>Grid.GetColumn(x)==2);
            var label=title.Text;
            void Reveal(bool open)
            {
                list.Visibility=open?Visibility.Visible:Visibility.Collapsed;
                title.Text=(open?"▾  ":"▸  ")+label;
                AutomationProperties.SetName(button,title.Text);
            }
            button.Click+=(_,_)=>{
                if(!openDates.Add(key))openDates.Remove(key);
                Reveal(openDates.Contains(key));if(list.IsVisible)Fade(list);
            };
            Reveal(expanded);
            wrap.Children.Add(button);
            foreach(var name in names)
            {
                var t=Caption(name,13);t.MaxWidth=285;BlurIdentity(t);
                list.Children.Add(new Border{Background=(Brush)FindResource("Hover"),Child=t,CornerRadius=new CornerRadius(9),
                    Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,6)});
            }
            wrap.Children.Add(list);
        }
        else wrap.Children.Add(line);
        return new Border{Child=wrap,BorderBrush=(Brush)FindResource("Line"),
            BorderThickness=new Thickness(0,ResetSchedule.Children.Count==0?0:1,0,0)};
    }
}
