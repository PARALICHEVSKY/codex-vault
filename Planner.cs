using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private DateTime? plannerStart;
    private DateTimeOffset plannerSuccess;
    private bool draggingTime;
    private IEnumerable<TimerEntry> Waiting()=>timers?.Pending.Where(x=>!sending.ContainsKey(x.Key))??[];
    private TimerEntry? NextTimer()=>Waiting().FirstOrDefault(x=>!x.Held);
    private void PlannerClick(object sender,RoutedEventArgs e){plannerStart=null;OpenExtra(7);}
    private void PlannerChanged()
    {
        if(locked||shuttingDown)return;
        if(page==7&&!draggingTime)RenderExtra();
        UpdateIsland();
    }
    private void TogglePlanner()
    {
        if(locked||shuttingDown)return;
        options.PlannerPaused=!options.PlannerPaused;SaveOptions();PlannerChanged();
    }
    private string PlannerToggleLabel()=>options.PlannerPaused?Local("Продолжить","Resume"):Local("Пауза","Pause");
    private void RenderPlanner()
    {
        var next=NextTimer();
        var top=new DockPanel{Margin=new Thickness(0,0,0,14)};
        var pause=PageAction(PlannerToggleLabel(),TogglePlanner,options.PlannerPaused);
        pause.ToolTip=Local("Приостанавливает новые отправки. Текущий ответ и часы таймеров не останавливаются.",
                            "Pauses new sends. Active replies and timer clocks continue.");
        DockPanel.SetDock(pause,Dock.Right);top.Children.Add(pause);
        var title=new StackPanel();
        title.Children.Add(Caption(T("Планировщик"),30,null,true));
        var state=Caption(options.PlannerPaused?Local("Очередь на паузе. При опоздании более 5 минут отправка будет пропущена.","Paused. Messages over 5 minutes late will be skipped."):
            night.Running?Local("Автопилот работает. Отправки ждут до 5 минут.","Autopilot active. Messages wait up to 5 minutes."):
            next!=null?Local($"Следующая отправка   ·   {next.Due.LocalDateTime:dd.MM   HH:mm}     /     Время местное",$"Next send   ·   {next.Due.LocalDateTime:dd.MM   HH:mm}     /     Local time"):
            Local("Одна задача или несколько шагов в одном чате","Schedule one request or a sequence in one chat"),14,options.PlannerPaused?Brushes.Wheat:Subtle);
        state.TextWrapping=TextWrapping.Wrap;state.Margin=new Thickness(0,5,8,0);title.Children.Add(state);
        top.Children.Add(title);Extra.Children.Add(top);
        Extra.Children.Add(TimedMessageCard());
        Extra.Children.Add(BuildTimeline());
        var note=Caption(Local("Оставь Vault в трее с выбранным профилем. В разных чатах могут идти до четырёх запросов одновременно. Шаги сценария ждут ответа друг за другом.",
            "Keep Vault running with the same profile. Up to four different chats run in parallel. Each step waits for the previous reply."),13,Subtle);
        note.TextWrapping=TextWrapping.Wrap;note.Margin=new Thickness(2,14,2,0);Extra.Children.Add(note);
    }

    private static DateTime Hour(DateTime local)=>new(local.Year,local.Month,local.Day,local.Hour,0,0);
    private static int DragMinutes(double pixels,double width)=>(int)Math.Round(pixels*72/Math.Max(1,width))*5;
    private bool MoveTimer(TimerEntry item,DateTime local)
    {
        if(locked||options.Private||item.Held||timers?.Contains(item)!=true||editingTimer==item.Key)return false;
        if(!TimedMessage.ValidTime(local,out var due)||due<=DateTimeOffset.Now)return false;
        var job=timers.Read(item);
        timers.Put(job with {Due=due},item);return true;
    }

    private Border BuildTimeline()
    {
        var now=DateTime.Now;
        var start=plannerStart??Hour(NextTimer()?.Due.LocalDateTime??now);
        var end=start.AddHours(6);
        var items=Waiting().Where(x=>!x.Held&&x.Due.LocalDateTime>=start&&x.Due.LocalDateTime<end).ToArray();
        var panel=new StackPanel();
        var top=new DockPanel{Margin=new Thickness(0,0,0,12)};
        void Jump(DateTime? t){plannerStart=t;PlannerChanged();}
        void Nav(string label,Action action){
            var b=PageAction(label,action,false,true);DockPanel.SetDock(b,Dock.Right);top.Children.Add(b);
        }
        Nav("›",()=>Jump(start.AddHours(6)));
        Nav(Local("Сейчас","Now"),()=>Jump(Hour(now)));
        Nav("‹",()=>Jump(start.AddHours(-6)));
        Nav(Local("Ближайшее","Next"),()=>Jump(null));
        top.Children.Add(Caption(Local("Шкала времени","Timeline"),18,null,true));
        panel.Children.Add(top);
        var axes=new Grid();
        axes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        axes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
        var names=new StackPanel{Margin=new Thickness(0,0,12,0)};
        var dates=Caption(start.ToString("dd MMM",options.English?System.Globalization.CultureInfo.InvariantCulture:Russian)+
            (end.Date==start.Date?"":"  →  "+end.ToString("dd.MM")),13,Subtle,true);
        dates.Height=30;names.Children.Add(dates);axes.Children.Add(names);
        var tracks=new Grid{Margin=new Thickness(0,0,12,0)};Grid.SetColumn(tracks,1);axes.Children.Add(tracks);
        var grid=new Canvas{IsHitTestVisible=false};tracks.Children.Add(grid);
        var lanes=new StackPanel{Margin=new Thickness(0,30,0,0)};tracks.Children.Add(lanes);
        void DrawGrid(){
            grid.Children.Clear();var width=grid.ActualWidth;
            if(width<1)return;
            for(int i=0;i<=6;i++){
                double x=i*width/6;
                var tick=new Border{Width=1,Height=Math.Max(0,grid.ActualHeight-28),Background=(Brush)FindResource("Line")};
                Canvas.SetLeft(tick,x);Canvas.SetTop(tick,28);grid.Children.Add(tick);
                var t=Caption(start.AddHours(i).ToString("HH:mm"),12,Subtle);
                t.Width=42;t.TextAlignment=TextAlignment.Center;
                Canvas.SetLeft(t,Math.Clamp(x-21,-9,Math.Max(0,width-32)));Canvas.SetTop(t,5);grid.Children.Add(t);
            }
            if(now>=start&&now<end){
                var cursor=new Border{Width=2,Height=Math.Max(0,grid.ActualHeight-27),Background=Accent,Opacity=.8};
                Canvas.SetLeft(cursor,(now-start).TotalHours/6*width);Canvas.SetTop(cursor,27);grid.Children.Add(cursor);
            }
        }
        grid.SizeChanged+=(_,_)=>DrawGrid();
        foreach(var item in items){
            var name=Caption(options.Private?Local("Чат скрыт","Hidden chat"):item.Title,14,null,true);
            name.Height=50;names.Children.Add(name);
            var lane=new Canvas{Height=50,Background=Brushes.Transparent};lanes.Children.Add(lane);
            var original=item.Due.LocalDateTime;
            var stamp=Caption("",13,VaultArt.Paint("091519"),true);
            stamp.HorizontalAlignment=HorizontalAlignment.Center;
            var pill=new Border{Height=32,Width=item.Total>1?114:78,CornerRadius=new CornerRadius(10),
                Background=item.Total>1?VaultArt.Paint("9AC3FF"):VaultArt.Paint("63E6C2"),Child=stamp,
                Cursor=options.Private?Cursors.Arrow:Cursors.SizeWE};
            var pin=new Border{Background=pill.Background,Width=3,Height=42,CornerRadius=new CornerRadius(1.5)};
            Canvas.SetTop(pin,4);Canvas.SetTop(pill,9);lane.Children.Add(pin);lane.Children.Add(pill);
            void Locate(DateTime t){
                var w=lane.ActualWidth;
                var x=(t-start).TotalHours/6*w;
                Canvas.SetLeft(pin,x-1);Canvas.SetLeft(pill,Math.Clamp(x-pill.Width*.5,0,Math.Max(0,w-pill.Width)));
                stamp.Text=t.ToString("HH:mm")+(item.Total>1?$"   ·   {item.Step}/{item.Total}":"");
            }
            lane.SizeChanged+=(_,_)=>Locate(original);
            if(options.Private)continue;
            pill.ToolTip=Local("Перетащи для переноса или дважды нажми для изменения","Drag to reschedule or double-click to edit");
            double anchor=0;var candidate=original;
            pill.MouseLeftButtonDown+=(_,e)=>{
                e.Handled=true;
                if(e.ClickCount==2){ComposeTimedMessage(item);return;}
                anchor=e.GetPosition(lane).X;candidate=original;draggingTime=pill.CaptureMouse();
            };
            pill.MouseMove+=(_,e)=>{
                if(!pill.IsMouseCaptured)return;
                var delta=e.GetPosition(lane).X-anchor;
                var shift=DragMinutes(delta,lane.ActualWidth);
                var t=original.AddMinutes(shift);
                candidate=t<start?start:t>=end?end.AddMinutes(-1):t;
                Locate(candidate);pill.Opacity=candidate<=DateTime.Now?.5:1;
            };
            pill.LostMouseCapture+=(_,_)=>{draggingTime=false;Locate(original);pill.Opacity=1;};
            pill.MouseLeftButtonUp+=(_,e)=>{
                if(!pill.IsMouseCaptured)return;
                pill.ReleaseMouseCapture();
                if(original==candidate)return;
                try{
                    if(!MoveTimer(item,candidate))Say(Local("Выбери доступное время в будущем.","Choose a valid future time."),true);
                    else plannerStart=start;
                }catch(Exception ex) when(ex is not OutOfMemoryException){Say("Не удалось перенести отправку.",true);}
                PlannerChanged();
            };
        }
        if(items.Length==0)lanes.Height=44;
        panel.Children.Add(new ScrollViewer{Content=axes,MaxHeight=290,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var tip=Caption(items.Length==0?Local("На эти шесть часов отправок нет.","No messages scheduled in this six-hour window."):
            options.Private?Local("Для переноса отключи приватность.","Turn off privacy to reschedule."):
            Local("Перетащи метку с шагом в 5 минут. Двойной щелчок открывает редактор. Синим отмечены сценарии.",
                  "Drag in 5-minute steps. Double-click to edit. Blue marks sequences."),13,Subtle);
        tip.Margin=new Thickness(0,12,0,0);tip.TextWrapping=TextWrapping.Wrap;panel.Children.Add(tip);
        var box=Tile(panel,new Thickness(18,16,16,16));box.Margin=new Thickness(0,14,0,0);return box;
    }
}