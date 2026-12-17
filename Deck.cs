using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CodexAccounts;

internal sealed record DeckItem(int Id,bool Visible,bool Full=false,bool Pinned=false);

public sealed partial class MainWindow
{
    private static readonly string[] Widgets=["Расход лимитов","Ближайшие сбросы","Активный профиль","Остаток лимитов","Календарь подписок","Последние события","Стоимость подписок"];
    private bool deckWide;
    private List<DeckItem> DeckItems(){
        var entries=options.BoardLayout?.OfType<DeckItem>().Where(x=>x.Id>=0&&x.Id<Widgets.Length).DistinctBy(x=>x.Id).ToList()??[];
        for(int i=0;i<Widgets.Length;i++)if(!entries.Any(x=>x.Id==i))entries.Add(new(i,i<2));
        return entries;
    }
    private void ArrangeDeck(bool wide){
        deckWide=wide;
        var entries=DeckItems();
        foreach(var grid in new[]{Deck,PinnedDeck}){
            grid.Children.Clear();grid.ColumnDefinitions.Clear();grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            if(wide)grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        foreach(var grid in new[]{Deck,PinnedDeck}){
            int slot=0;
            foreach(var item in entries.Where(x=>x.Visible&&x.Pinned==(grid==PinnedDeck))){
                bool full=item.Full||!wide;
                if(full&&slot%2==1)slot++;
                FrameworkElement card=item.Id switch{0=>UsageCard,1=>ScheduleSection,_=>DataCard(item.Id)};
                if(slot%2==0)grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                Grid.SetRow(card,slot/2);Grid.SetColumn(card,slot%2);Grid.SetColumnSpan(card,wide&&full?2:1);
                card.Margin=new Thickness(slot%2==1?10:0,slot>1||item.Pinned?16:0,full||slot%2==1?0:10,0);
                grid.Children.Add(card);slot+=full?2:1;
            }
        }
    }
    private Border DataCard(int id){
        var box=new StackPanel();
        var header=new DockPanel{Margin=new Thickness(0,0,0,9)};
        var action=PageAction("Открыть ↗",()=>{
            if(id==5)OpenNotices(this,new());
            else if(id==4)OpenExtra(1);
            else {if(id==2 && activeId!=null)Refresh(activeId);SetView(false);}
        },false,true);
        DockPanel.SetDock(action,Dock.Right);header.Children.Add(action);
        header.Children.Add(Caption(T(Widgets[id]),17,null,true));box.Children.Add(header);
        void Row(Profile? p,string value){
            var row=new DockPanel{Margin=new Thickness(0,5,0,5)};
            if(p!=null)row.Children.Add(SmallAvatar(p,28));
            var number=Caption(value,14,Accent,true);
            if(p!=null){number.MaxWidth=180;DockPanel.SetDock(number,Dock.Right);}
            row.Children.Add(number);
            if(p!=null){
                var name=Caption(NameFor(p),14,null,true);BlurIdentity(name);row.Children.Add(name);
            }
            box.Children.Add(row);
        }
        var profiles=store.Data.Profiles;
        if(id==2){
            if(profiles.Find(x=>x.Identity.Id==activeId) is {} p)Row(p,p.Identity.Plan.ToUpperInvariant());
        }else if(id==3){
            var vals=profiles.Where(x=>!Old(x)).Select(x=>x.Quotas!.Windows).ToList();
            foreach(var shortTerm in new[]{true,false}){
                var mean=vals.Select(x=>(shortTerm?x.Short:x.Long)?.Remaining).Average();
                Row(null,T(shortTerm?"5 часов":"Неделя")+"    "+(mean is {} v?$"{v:0}%":"—"));
                box.Children.Add(new ProgressBar{Value=mean??0,Height=5,Foreground=QuotaTone.For(mean),Style=(Style)FindResource("MiniBar")});
            }
            Note(box,"Средний остаток по свежим замерам");
        }else if(id==4){
            foreach(var p in profiles.Where(p=>Deadline(p)>=DateOnly.FromDateTime(DateTime.Today)).OrderBy(Deadline).Take(5))
                Row(p,$"{Deadline(p):dd.MM.yyyy}");
        }else if(id==5){
            foreach(var entry in options.Notices.Take(4))Row(null,$"{entry.When.LocalDateTime:dd.MM  HH:mm}     "+(options.Private?"Уведомление":entry.Title));
        }else if(id==6){
            foreach(var p in profiles.Where(p=>!string.IsNullOrWhiteSpace(p.Info?.Cost)).Take(6))Row(p,options.Private?"•••":p.Info!.Cost);
        }
        if(box.Children.Count==1)Note(box,id==6?"Укажи стоимость в настройках профиля.":"Нет данных");
        var tile=Tile(box,new Thickness(19,15,19,17));tile.VerticalAlignment=VerticalAlignment.Top;return tile;
    }
    private void EditDeck(object sender,RoutedEventArgs args){
        if(locked||Overlay.IsVisible)return;
        var items=DeckItems();
        var panel=new DockPanel();
        var heading=Caption(T("Настроить обзор"),22,null,true);DockPanel.SetDock(heading,Dock.Top);panel.Children.Add(heading);
        var help=Caption(T("Перетаскивай строки за ручку. Закреплённые блоки будут над списком аккаунтов. Две колонки доступны в широком окне."),13,Subtle);
        help.Margin=new Thickness(0,8,0,14);help.TextWrapping=TextWrapping.Wrap;DockPanel.SetDock(help,Dock.Top);panel.Children.Add(help);
        var footer=new DockPanel{Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);
        var rows=new StackPanel();
        panel.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        void Commit(){
            options.BoardLayout=items.ToList();SaveOptions();ArrangeDeck(deckWide);Draw();
        }
        void Move(int from,int to){
            if(from==to || from<0 || from>=items.Count || to<0 || to>=items.Count)return;
            var old=items[from];items.RemoveAt(from);items.Insert(to,old);Commit();
        }
        void Draw(){
            rows.Children.Clear();
            foreach(var entry in items.ToArray()){
                int pos=items.IndexOf(entry);
                var row=new DockPanel{Background=(Brush)FindResource("Plate"),Margin=new Thickness(0,2,0,2),AllowDrop=true};
                var handle=Glyph("\uE700",16);handle.Cursor=Cursors.SizeAll;handle.Margin=new Thickness(11,14,14,14);
                handle.MouseMove+=(_,e)=>{if(e.LeftButton==MouseButtonState.Pressed)DragDrop.DoDragDrop(handle,new DataObject("VaultDeck",pos),DragDropEffects.Move);};
                row.DragOver+=(_,e)=>{e.Effects=e.Data.GetDataPresent("VaultDeck")?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;};
                row.DragEnter+=(_,_)=>row.Background=(Brush)FindResource("Hover");
                row.DragLeave+=(_,_)=>row.Background=(Brush)FindResource("Plate");
                row.Drop+=(_,e)=>{row.Background=(Brush)FindResource("Plate");if(e.Data.GetData("VaultDeck") is int src)Move(src,pos);};
                row.Children.Add(handle);
                void Control(string glyph,string label,bool active,Action handler){
                    var button=PageAction("",handler,false,true);var icon=Glyph(glyph,14);icon.Foreground=active?Accent:Subtle;button.Content=icon;
                    if(active){button.Background=(Brush)FindResource("Hover");button.BorderBrush=VaultArt.Paint("6973838C");}
                    button.Padding=new Thickness(8,0,8,0);button.ToolTip=T(label);
                    System.Windows.Automation.AutomationProperties.SetName(button,label);
                    button.Foreground=active?Accent:Subtle;button.Margin=new Thickness(0,0,5,0);
                    DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
                }
                Control(entry.Visible?"\uE890":"\uED1A",entry.Visible?"Скрыть":"Показать",entry.Visible,()=>{items[pos]=entry with{Visible=!entry.Visible};Commit();});
                Control("\uE718",entry.Pinned?"Открепить":"Закрепить",entry.Pinned,()=>{items[pos]=entry with{Pinned=!entry.Pinned,Visible=true};Commit();});
                Control("\uE740",entry.Full?"В одну колонку":"На всю ширину",entry.Full,()=>{items[pos]=entry with{Full=!entry.Full};Commit();});
                Control("\uE70D","Вниз",false,()=>Move(pos,pos+1));
                Control("\uE70E","Вверх",false,()=>Move(pos,pos-1));
                row.Children.Add(Caption(T(Widgets[entry.Id]),14,entry.Visible?Foreground:Subtle,true));
                var shell=new Border{Child=row,Background=(Brush)FindResource("Plate"),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,3,0,3)};
                row.Background=Brushes.Transparent;row.Margin=new Thickness(2);
                row.DragLeave+=(_,_)=>row.Background=Brushes.Transparent;
                rows.Children.Add(shell);
            }
        }
        Draw();
        var done=PageAction("Готово",CloseSurface,true);DockPanel.SetDock(done,Dock.Right);footer.Children.Add(done);
        var reset=PageAction("Сбросить",()=>{options.BoardLayout=null;items=DeckItems();Commit();});reset.HorizontalAlignment=HorizontalAlignment.Left;footer.Children.Add(reset);
        Surface(panel,false);done.Focus();
    }
}
