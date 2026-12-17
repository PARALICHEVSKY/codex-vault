using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CodexAccounts;

internal static class ActiveWindow
{
    [StructLayout(LayoutKind.Sequential)] private struct InputStamp{ public uint Size,Time; }
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);
    [DllImport("user32.dll")]private static extern bool GetLastInputInfo(ref InputStamp stamp);
    private static (uint pid,IntPtr handle,bool matches,long expires) cached;
    internal static bool IsCodex()
    {
        var stamp=new InputStamp{Size=(uint)Marshal.SizeOf<InputStamp>()};
        if(!GetLastInputInfo(ref stamp) || unchecked((uint)Environment.TickCount-stamp.Time)>120000)return false;
        var handle=GetForegroundWindow();
        GetWindowThreadProcessId(handle,out var pid);
        if(pid==0)return false;
        if(cached.pid==pid && cached.handle==handle && cached.expires>Environment.TickCount64)return cached.matches;
        try
        {
            using var proc=Process.GetProcessById((int)pid);
            bool matches=proc.ProcessName.ToLowerInvariant() is "chatgpt" or "codex" or "codex desktop";
            cached=(pid,handle,matches,Environment.TickCount64+60000);
            return matches;
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
}

public sealed partial class MainWindow
{
    private DateTimeOffset previousSample;
    private string? previousProfile;
    private readonly Dictionary<(string Id,DateOnly Day),int> elapsed=[];
    private int heatMetric;
    private bool explicitMetric;
    private void TrackTime(DateTimeOffset now,string? id)
    {
        var seconds=(int)Math.Round((now-previousSample).TotalSeconds);
        var day=DateOnly.FromDateTime(now.LocalDateTime);
        if(id!=null && previousProfile==id && seconds is >0 and <=12 &&
            day==DateOnly.FromDateTime(previousSample.LocalDateTime))
            elapsed[(id,day)]=elapsed.GetValueOrDefault((id,day))+seconds;
        previousProfile=id;previousSample=now;
    }
    private void SampleTime()
    {
        if(preview)return;
        var id=options.TrackTime && !locked && operation==null && activeId!=null &&
            store.Data.Profiles.Exists(p=>p.Identity.Id==activeId) && ActiveWindow.IsCodex()?activeId:null;
        TrackTime(DateTimeOffset.Now,id);
    }
    private void FlushTime()
    {
        if(operation!=null || elapsed.Count==0)return;
        try
        {
            foreach(var pair in elapsed.ToArray())
            {
                store.AddTime(pair.Key.Id,pair.Key.Day,pair.Value);
                elapsed.Remove(pair.Key);
                if(!shuttingDown)UpdateRow(pair.Key.Id,false);
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){Journal.Write(EventKind.TimeSave);}
    }
    private void ActivityClick(object sender,RoutedEventArgs e)
    {
        FlushTime();OpenExtra(3);
    }
    private static string TimeText(int seconds)=>seconds switch{
        <=0=>"—",<60=>"< 1 мин",<3600=>$"{seconds/60} мин",_=>$"{seconds/3600} ч {seconds%3600/60} мин"};
    private void RenderActivity(Profile? profile)
    {
        var today=DateOnly.FromDateTime(DateTime.Today);
        var start=today.AddYears(-1).AddDays(1);
        var data=(profile?.History??[]).Where(x=>x.Day>=start && x.Day<=today)
            .GroupBy(x=>x.Day).ToDictionary(x=>x.Key,x=>x.Last());
        var header=new DockPanel{Margin=new Thickness(0,0,0,14)};
        var history=PageAction("Переключения",()=>ShowHistory(this,new RoutedEventArgs()));
        DockPanel.SetDock(history,Dock.Right);header.Children.Add(history);
        Button choose=null!;
        choose=PageAction("Выбрать профиль",ChooseActivityProfile);
        void ChooseActivityProfile()
        {
            if(locked || operation!=null)return;
            var menu=new ContextMenu{PlacementTarget=choose,Placement=PlacementMode.Bottom,MinWidth=215};
            foreach(var item in ProfileList.Items.Cast<ProfileRow>())
            {
                var other=item.Profile;
                var entry=new MenuItem{Header=NameFor(other),IsChecked=other.Identity.Id==profile?.Identity.Id};
                entry.Click+=(_,_)=>{
                    if(locked || operation!=null)return;
                    Refresh(other.Identity.Id);RenderExtra();
                };
                menu.Items.Add(entry);
            }
            if(menu.Items.Count==0)SetView(false);
            else ShowPopup(menu);
        }
        DockPanel.SetDock(choose,Dock.Right);header.Children.Add(choose);
        var pageTitle=new StackPanel();
        pageTitle.Children.Add(Caption(T("Активность"),30,null,true));
        if(profile!=null)
        {
            var identity=Caption(NameFor(profile),14,Subtle);identity.ToolTip=identity.Text;BlurIdentity(identity);
            pageTitle.Children.Add(identity);
        }
        header.Children.Add(pageTitle);
        Extra.Children.Add(header);
        if(profile==null){Extra.Children.Add(Caption("Открой «Аккаунты» и выбери профиль для просмотра активности.",15,Subtle));return;}
        string PP(double? n)=>n==null?"—":$"{n:0.#}";
        if(!explicitMetric)heatMetric=data.Values.Any(d=>d.Seconds>0)?0:data.Values.Any(d=>d.Short!=null)?1:data.Values.Any(d=>d.Week!=null)?2:0;
        double? Value(UsageDay? d)=>heatMetric switch {1=>d?.Short,2=>d?.Week,_=>d?.Seconds>0?d.Seconds/60d:null};
        var overview=new UniformGrid{Columns=3,Margin=new Thickness(-6,4,-6,16)};
        foreach(var (period,title) in new[]{(1,"Сегодня"),(7,"За 7 дней"),(30,"За 30 дней")})
        {
            var amount=TimeText(data.Values.Where(d=>d.Day>today.AddDays(-period)).Sum(d=>d.Seconds));
            var totals=Metrics.Total(profile,period,today).Split("  /  ");
            var measured=amount!="—";
            var consumption=$"5 ч  {totals[0]}  ·  нед.  {totals[1]} п. п.";
            overview.Children.Add(StatCard(title,measured?amount:totals[heatMetric==2?1:0]=="—"?"—":totals[heatMetric==2?1:0]+" п. п.",period==1?"\uE823":period==7?"\uE8C0":"\uE787",
                "Время в окне и расход за 5 часов / неделю",measured?consumption:(heatMetric==2?"Неделя":"5 часов")+" · время не записано"));
        }
        Extra.Children.Add(overview);
        var map=new StackPanel();
        var tools=new DockPanel();
        string[] labels=["Время","5 часов","Неделя"];
        for(int i=labels.Length-1;i>=0;i--)
        {
            int m=i;
            var button=PageAction(labels[i],()=>{explicitMetric=true;heatMetric=m;RenderExtra();},i==heatMetric,true);
            DockPanel.SetDock(button,Dock.Right);tools.Children.Add(button);
        }
        tools.Children.Add(Caption("Последние 12 месяцев",19,null,true));map.Children.Add(tools);
        var monday=start.AddDays(-(((int)start.DayOfWeek+6)%7));
        int weeks=(today.DayNumber-monday.DayNumber)/7+1;
        var canvas=new Canvas{Width=weeks*15+30,Height=130};
        void Label(string s,double x,double y)
        {
            var text=Caption(s,11.5,Subtle);
            Canvas.SetLeft(text,x);Canvas.SetTop(text,y);canvas.Children.Add(text);
        }
        Label("Пн",0,21);Label("Ср",0,51);Label("Пт",0,81);Label("Вс",0,111);
        double max=Math.Max(1,data.Values.Select(x=>Value(x)??0).DefaultIfEmpty().Max());
        var shades=new Brush[6];
        shades[0]=VaultArt.Paint("292929");
        var color=((SolidColorBrush)(heatMetric==2?Purple:heatMetric==1?Accent:Green)).Color;
        for(int i=1;i<=5;i++)shades[i]=new SolidColorBrush(Color.FromArgb((byte)(35+44*i),color.R,color.G,color.B));
        int previous=-5;
        for(var day=start;day<=today;day=day.AddDays(1))
        {
            int offset=day.DayNumber-monday.DayNumber,col=offset/7,row=offset%7;
            if(day.Day==1 && col-previous>=3 && col<weeks-1)
            {Label(day.ToString("MMM",Russian).TrimEnd('.'),30+col*15,0);previous=col;}
            var d=data.GetValueOrDefault(day);
            var v=Value(d);
            int level=v==null?0:v==0?1:1+(int)Math.Ceiling(4*Math.Sqrt(v.Value/max));
            var rect=new Rectangle{Width=12.4,Height=12.4,RadiusX=2.7,RadiusY=2.7,Fill=shades[level],
                Stroke=day==today?Foreground:null,StrokeThickness=1,Tag=day,
                ToolTip=$"{day.ToString("dd MMMM yyyy",Russian)}\nВ окне  ·  {TimeText(d?.Seconds??0)}\n5 ч  ·  {PP(d?.Short)} п. п.\nНеделя  ·  {PP(d?.Week)} п. п."};
            Canvas.SetLeft(rect,30+col*15);Canvas.SetTop(rect,22+row*15);canvas.Children.Add(rect);
        }
        map.Children.Add(new Viewbox{Child=canvas,Margin=new Thickness(0,16,0,8),Stretch=Stretch.Uniform});
        var legend=new DockPanel();
        var scale=new StackPanel{Orientation=Orientation.Horizontal};
        scale.Children.Add(Caption("Меньше ",12,Subtle));
        foreach(var b in shades.Skip(1))scale.Children.Add(new Border{Width=12,Height=12,CornerRadius=new CornerRadius(2),Background=b,Margin=new Thickness(2)});
        scale.Children.Add(Caption(" Больше",12,Subtle));
        DockPanel.SetDock(scale,Dock.Right);legend.Children.Add(scale);
        legend.Children.Add(Caption($"Дней с данными · {data.Values.Count(d=>Value(d)!=null)}",13,Subtle));
        map.Children.Add(legend);
        var tile=Tile(map,new Thickness(17));tile.Margin=new Thickness(0,0,0,14);Extra.Children.Add(tile);
        var hint=Caption((options.TrackTime?"Время в активном окне Codex или ChatGPT. Простой больше 2 минут исключён.":"Учёт времени отключён в настройках.")+
            " Расход за 5 часов и неделю показан в процентных пунктах. Серый день означает отсутствие замеров.",13,Subtle);
        hint.TextWrapping=TextWrapping.Wrap;Extra.Children.Add(hint);
        var head=Caption(T("История по дням"),18,null,true);head.Margin=new Thickness(0,17,0,10);Extra.Children.Add(head);
        var log=new StackPanel();
        void Line(string date,string time,string shortUse,string longUse,bool title=false)
        {
            var row=new UniformGrid{Columns=4,Margin=new Thickness(0,6,0,6)};
            foreach(var s in new[]{date,time,shortUse,longUse})row.Children.Add(Caption(s,title?13:14,title?Subtle:Foreground,title));
            log.Children.Add(new Border{Child=row,BorderThickness=new Thickness(0,title?0:1,0,0),
                BorderBrush=VaultArt.Paint("292929"),Padding=new Thickness(4,4,4,4)});
        }
        Line("Дата","Время в окне","5 часов · п. п.","Неделя · п. п.",true);
        foreach(var d in data.Values.OrderByDescending(x=>x.Day).Take(30))
            Line(d.Day.ToString("dd.MM.yyyy"),TimeText(d.Seconds),PP(d.Short),PP(d.Week));
        if(data.Count==0)log.Children.Add(Caption("История появится после первых замеров.",14,Subtle));
        var sheet=Tile(log,new Thickness(15,9,15,9));sheet.Margin=new Thickness(0);Extra.Children.Add(sheet);
    }
}
