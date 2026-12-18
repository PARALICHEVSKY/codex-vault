using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using Screen=System.Windows.Forms.Screen;
using PixelRect=System.Drawing.Rectangle;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private Window? island;
    private readonly DispatcherTimer islandTimer=new(DispatcherPriority.Background);
    private string? islandEvent,islandKey;
    private bool expanded, movingIsland, placingIsland;
    private void DismissToasts(){foreach(var win in toasts.ToArray())win.Close();}
    private void StackToasts(){
        double bottom=SystemParameters.WorkArea.Bottom;
        foreach(var toast in toasts.AsEnumerable().Reverse()){
            bottom-=toast.ActualHeight+12;toast.Top=bottom;
        }
    }
    private void CloseIsland(){
        islandTimer.Stop();var old=island;island=null;old?.Close();islandKey=islandEvent=null;expanded=false;
    }
    private void ExpandIsland(string? title=null){
        if(island==null || locked || movingIsland)return;
        expanded=true;islandEvent=title;islandTimer.Stop();
        if(title!=null){islandTimer.Interval=TimeSpan.FromSeconds(5);islandTimer.Start();}
        UpdateIsland();
    }
    private void CollapseIsland(object? sender,EventArgs e){
        islandTimer.Stop();if(movingIsland)return;islandEvent=null;expanded=island?.IsMouseOver==true;
        if(island!=null)UpdateIsland();
    }
    // DragMove and the monitor work area use desktop pixels. Store the fraction of
    // usable travel so expanding the pill doesn't push any edge off the monitor.
    [StructLayout(LayoutKind.Sequential)]
    private struct IslandBounds { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll",EntryPoint="GetWindowRect")]
    private static extern bool IslandRect(IntPtr window,out IslandBounds rect);
    [DllImport("user32.dll",EntryPoint="SetWindowPos")]
    private static extern bool PlaceIsland(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    private static double IslandFraction(int offset,int available)=>
        available<=0?.5:Math.Clamp((double)offset/available,0,1);
    private static int IslandPixel(int start,int available,double fraction)=>
        start+(int)Math.Round(Math.Max(0,available)*Math.Clamp(fraction,0,1));
    private void RememberIsland(PixelRect area,string monitor,IslandBounds bounds){
        options.IslandMonitor=monitor;
        options.IslandDock=4;
        options.IslandX=IslandFraction(bounds.Left-area.Left,area.Width-(bounds.Right-bounds.Left));
        options.IslandY=IslandFraction(bounds.Top-area.Top,area.Height-(bounds.Bottom-bounds.Top));
        SaveOptions();
    }
    private void DragIsland(object sender,MouseButtonEventArgs e){
        if(sender is not Window win || locked || movingIsland || e.LeftButton!=MouseButtonState.Pressed ||
           AncestorButton(e.OriginalSource as DependencyObject)!=null)return;
        var handle=new WindowInteropHelper(win).Handle;
        if(!IslandRect(handle,out var before))return;
        e.Handled=true;
        movingIsland=true;islandTimer.Stop();
        try{
            win.DragMove();
            if(win==island && !locked && IslandRect(handle,out var after) &&
               (before.Left!=after.Left || before.Top!=after.Top)){
                var screen=Screen.FromHandle(handle);
                RememberIsland(screen.WorkingArea,screen.DeviceName,after);
            }
        }
        finally{
            movingIsland=false;
            if(win==island&&!locked){
                UpdateIsland();
                if(!win.IsMouseOver){islandTimer.Interval=TimeSpan.FromMilliseconds(280);islandTimer.Start();}
            }
        }
    }
    private void DockIsland(){
        if(island==null||movingIsland||placingIsland)return;
        if(preview){island.Left=island.Top=-16000;return;}
        if(options.IslandDock==4){
            var handle=new WindowInteropHelper(island).Handle;
            if(handle==IntPtr.Zero){
                island.Left=SystemParameters.WorkArea.Left;island.Top=SystemParameters.WorkArea.Top;return;
            }
            var screen=Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==options.IslandMonitor)??Screen.PrimaryScreen;
            if(screen==null||!IslandRect(handle,out var bounds))return;
            var area=screen.WorkingArea;
            int x=IslandPixel(area.Left,area.Width-(bounds.Right-bounds.Left),options.IslandX);
            int y=IslandPixel(area.Top,area.Height-(bounds.Bottom-bounds.Top),options.IslandY);
            if(x==bounds.Left&&y==bounds.Top)return;
            placingIsland=true;
            try{PlaceIsland(handle,IntPtr.Zero,x,y,0,0,0x0015); /* keep size, Z order and focus */}
            finally{placingIsland=false;}
            return;
        }
        var desk=SystemParameters.WorkArea;
        island.Left=options.IslandDock switch{2=>desk.Right-island.Width-14,3=>desk.Left+14,_=>desk.Left+(desk.Width-island.Width)/2};
        island.Top=options.IslandDock switch{1=>desk.Bottom-island.Height-12,2 or 3=>desk.Top+(desk.Height-island.Height)/2,_=>desk.Top+12};
    }
    private bool IslandPlan=>sending.Count>0||timers?.Count>0||options.PlannerPaused||DateTimeOffset.Now-plannerSuccess<TimeSpan.FromSeconds(6);
    private string IslandClock(TimerEntry? item){
        if(options.PlannerPaused)return Local("Пауза","Paused");
        if(sending.Count>0)return Local($"В работе · {sending.Count}",$"Active · {sending.Count}");
        if(item==null)return timers?.Count>0?Local("Проверить","Review"):Local("Готово","Done");
        var minutes=(int)Math.Ceiling((item.Due-DateTimeOffset.Now).TotalMinutes);
        if(minutes<1)return Local("Ожидание","Waiting");
        if(minutes<60)return Local($"через {minutes} м",$"in {minutes}m");
        if(minutes>=1440)return item.Due.LocalDateTime.ToString("dd.MM");
        return Local($"{minutes/60} ч {minutes%60} м",$"{minutes/60}h {minutes%60}m");
    }
    private void UpdateIsland(){
        if(shuttingDown||locked||movingIsland||!options.Island||!options.ShowWidget)return;
        if(island==null){
            island=Floating(252);island.SizeToContent=SizeToContent.Manual;island.Height=48;
            island.Title="Vault Island";island.AllowsTransparency=true;island.Background=Brushes.Transparent;
            islandTimer.Tick-=CollapseIsland;islandTimer.Tick+=CollapseIsland;
            island.PreviewMouseLeftButtonDown+=DragIsland;
            island.MouseEnter+=(_,_)=>ExpandIsland();
            island.MouseLeave+=(_,_)=>{
                if(movingIsland||islandEvent!=null)return;
                islandTimer.Stop();islandTimer.Interval=TimeSpan.FromMilliseconds(280);islandTimer.Start();
            };
            island.SizeChanged+=(_,_)=>DockIsland();
            island.Closed+=(_,_)=>{
                bool userClose=island!=null;islandTimer.Stop();island=null;islandKey=null;
                if(userClose&&!shuttingDown&&!locked&&options.Island&&options.ShowWidget){options.ShowWidget=false;SaveOptions();}
            };
        }
        var p=store.Data.Profiles.Find(p=>p.Identity.Id==activeId);
        var key=$"{expanded}|{p?.Identity.Id}|{p?.Quotas}|{p?.Label}|{DateTime.Now:HHmm}|{options.WidgetName}|{options.WidgetReset}|{options.Private}|{Accent}|{islandEvent}|{options.English}|{options.PlannerPaused}|{IslandPlan}|{NextTimer()?.Key}|{NextTimer()?.Due.Ticks}|{NextTimer()?.Preview}|{NextTimer()?.Title}|{sending.Count}|{timers?.Count}|{plannerSuccess.Ticks}";
        island.Opacity=expanded?1:Math.Clamp(options.WidgetOpacity,55,100)/100d;
        if(key!=islandKey){
            islandKey=key;
            island.Content=IslandContent(p,expanded);
            double width=IslandPlan?(expanded?380:346):(expanded?348:252),height=expanded?(IslandPlan?260:206):48;
            void Size(DependencyProperty prop,double value){
                double from=(double)island.GetValue(prop);
                island.BeginAnimation(prop,null);island.SetValue(prop,value);
                if(Motion&&island.IsVisible&&from!=value)island.BeginAnimation(prop,Glide(from,value,205));
            }
            Size(WidthProperty,width);Size(HeightProperty,height);
        }
        DockIsland();
        if(!island.IsVisible){island.Show();DockIsland();}
    }
    private Border IslandContent(Profile? p,bool open){
        var box=new StackPanel();
        var header=new Grid{Height=30,Cursor=Cursors.SizeAll,Background=Brushes.Transparent,
            ToolTip=options.English?"Drag to move Vault Island":"Перетащи, чтобы переместить Vault Island"};
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(35)});
        header.ColumnDefinitions.Add(new ColumnDefinition());header.ColumnDefinitions.Add(new ColumnDefinition());
        header.Children.Add(new VaultArt{Width=25,Height=25,Mark=true});
        var levels=new StackPanel();
        for(int i=0;i<2;i++){
            var window=i==0?p?.Quotas?.Windows.Short:p?.Quotas?.Windows.Long;
            double? value=p==null||Old(p)?null:window?.Remaining;
            var pair=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
            pair.Children.Add(Caption(options.English?(i==0?"5h   ":"7d   "):(i==0?"5 ч   ":"7 д   "),12,Subtle));
            pair.Children.Add(Caption(value is {} v?$"{v:0}%":"—",16,QuotaTone.For(value),true));
            Grid.SetColumn(pair,i+1);header.Children.Add(pair);
            levels.Children.Add(new ProgressBar{Value=value??0,Style=(Style)FindResource("MiniBar"),Margin=new Thickness(0,4,0,4),Height=5,Foreground=QuotaTone.For(value)});
        }
        var next=NextTimer();
        if(IslandPlan){
            header.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(96)});
            var clock=Caption(IslandClock(next),13,options.PlannerPaused?Brushes.Wheat:Accent,true);
            clock.HorizontalAlignment=HorizontalAlignment.Center;Grid.SetColumn(clock,3);header.Children.Add(clock);
        }
        box.Children.Add(header);
        if(open){
            var name=Caption(islandEvent??(options.WidgetName&&p!=null?NameFor(p):"Codex Vault"),16,null,true);
            name.Margin=new Thickness(0,7,0,6);BlurIdentity(name,islandEvent==null&&options.WidgetName&&p!=null);box.Children.Add(name);box.Children.Add(levels);
            var text=p==null?"Нет активного профиля":Old(p)?"Нет свежих данных":options.WidgetReset&&NextWindow(p,DateTimeOffset.Now) is {} at?"Сброс "+at.ToLocalTime().ToString("dd.MM · HH:mm"):"Лимиты профиля";
            var reset=Caption(T(text),13,Subtle);reset.Margin=new Thickness(0,7,0,11);box.Children.Add(reset);
            if(IslandPlan){
                var current=sending.Values.Select(x=>x.Entry).FirstOrDefault()??next;
                if(DateTimeOffset.Now-plannerSuccess<TimeSpan.FromSeconds(6))current=null;
                var detail=new StackPanel();
                string status=DateTimeOffset.Now-plannerSuccess<TimeSpan.FromSeconds(6)?Local("✓  Сценарий завершён","✓  Sequence complete"):
                    options.PlannerPaused?Local("Очередь на паузе","Queue paused"):
                    sending.Count>0?Local("В работе","Running"):next==null?Local("Проверь очередь","Review the queue"):
                    Local("Далее  ·  ","Next  ·  ")+next.Due.LocalDateTime.ToString("dd.MM  HH:mm");
                if(current is {Total:>1})status+=Local($"     /     Шаг {current.Step} из {current.Total}",$"     /     Step {current.Step} of {current.Total}");
                detail.Children.Add(Caption(status,13,Accent,true));
                var textLine=Caption(options.Private?Local("Задача скрыта","Hidden task"):current==null?T("Планировщик"):
                    current.Title+"   ·   "+current.Preview,14);
                textLine.Margin=new Thickness(0,4,0,0);detail.Children.Add(textLine);
                var tile=new Border{Child=detail,Background=VaultArt.Paint("14A3E5DD"),CornerRadius=new CornerRadius(13),
                    Padding=new Thickness(12,9,12,10),Margin=new Thickness(0,0,0,11)};
                if(Motion&&DateTimeOffset.Now-plannerSuccess<TimeSpan.FromSeconds(6))
                    tile.BeginAnimation(OpacityProperty,Glide(.25,1,440));
                box.Children.Add(tile);
            }
            var actions=new StackPanel{Orientation=Orientation.Horizontal};
            if(IslandPlan){
                var show=PageAction(T("Планировщик"),()=>{if(!locked&&IsEnabled){ShowManager();OpenExtra(7);}},true,true);
                var pause=PageAction(PlannerToggleLabel(),TogglePlanner,false,true);
                var hide=PageAction("Скрыть",()=>WidgetClick(this,new()),false,true);
                var refresh=PageAction("↻",()=>{if(!locked&&operation==null&&IsEnabled)CheckAllLimits();},false,true);
                refresh.ToolTip=T("Обновить");
                foreach(var b in new[]{show,pause,refresh,hide}){b.Padding=new Thickness(9,0,9,0);actions.Children.Add(b);}
            }else{
            actions.Children.Add(PageAction("Открыть",ShowManager,true,true));
            actions.Children.Add(PageAction("Обновить",()=>{if(!locked&&operation==null&&IsEnabled)CheckAllLimits();},false,true));
            actions.Children.Add(PageAction("Скрыть",()=>WidgetClick(this,new()),false,true));}
            box.Children.Add(actions);
        }
        return new Border{Child=box,Padding=new Thickness(open?16:12,8,open?16:12,8),CornerRadius=new CornerRadius(24),
            Background=VaultArt.Blend(.5,"FA213438","F20D171D","F2171D26"),BorderBrush=VaultArt.Paint("596E9698"),BorderThickness=new Thickness(1),ClipToBounds=true};
    }
}