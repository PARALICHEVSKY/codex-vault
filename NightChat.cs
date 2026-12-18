using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private string NightChatDisplayTitle()
    {
        var id=(options.NightChatId??"").Trim();
        if(!Guid.TryParse(id,out _))return "";
        var title=string.IsNullOrWhiteSpace(options.NightChatTitle)?"Выбранный чат":CodexState.CleanTitle(options.NightChatTitle);
        return options.Private?"Чат скрыт в режиме приватности":title;
    }

    private Border NightChatCard()
    {
        bool hidden=options.Private;
        bool chosen=Guid.TryParse((options.NightChatId??"").Trim(),out _);
        var bar=new DockPanel();
        if(!hidden&&!night.Running)
        {
            var pick=PageAction(chosen?"Изменить чат":"Выбрать чат",PickNightChat,false,true);
            pick.ToolTip="Выбрать чат Codex, в который Vault отправит продолжение";
            DockPanel.SetDock(pick,Dock.Right);bar.Children.Add(pick);
        }
        var body=new StackPanel{Margin=new Thickness(0,0,14,0)};
        var title=Caption("Чат для продолжения",16,null,true);
        var suffix=hidden?"":chosen?$"  {NightChatDisplayTitle()}":options.BackgroundPilot?"  ·  выбери чат":"  последний активный (открытый в Codex)";
        if(suffix.Length>0)
            title.Inlines.Add(new System.Windows.Documents.Run(suffix){FontSize=13,FontWeight=FontWeights.Normal,Foreground=Subtle});
        body.Children.Add(title);
        var summary=Caption(hidden?"Чат скрыт в режиме приватности":options.BackgroundPilot?(chosen?"«Начать» отправит продолжение в этот чат. Переключение между окнами не меняет адресата.":"Выбери конкретный чат для фоновой работы. Vault запомнит выбор."):chosen
            ?"«Начать» сразу отправит продолжение в этот чат; после каждого завершённого хода Codex и каждого переключения аккаунта Vault отправит продолжение снова."
            :"«Начать» откроет последний активный чат в Codex и сразу отправит в него продолжение; после каждого завершённого хода Codex и каждого переключения аккаунта Vault отправит продолжение снова. Можно выбрать конкретный чат.",13,Subtle);
        summary.Margin=new Thickness(0,3,0,0);body.Children.Add(summary);
        bar.Children.Add(body);
        var card=Tile(bar,new Thickness(17,12,16,12));card.Margin=new Thickness(0,6,0,0);return card;
    }

    private void PickNightChat()
    {
        if(locked || night.Running || operation!=null)return;
        var threads=pilotThreadsHook!=null?pilotThreadsHook():CodexState.ReadThreads(CodexClient.Home);
        CodexThread? picked=null;bool auto=false;
        var dialog=NightChatDialog(threads,(thread,isAuto)=>{picked=thread;auto=isAuto;},options.BackgroundPilot,options.NightChatId);
        if(Present(dialog)!=true || locked)return;
        if(auto){options.NightChatId="";options.NightChatTitle="";}
        else if(picked!=null){options.NightChatId=picked.Id;options.NightChatTitle=picked.Title;}
        else return;
        SaveOptions();
        if(page==5)RenderExtra();
    }

    private Window NightChatDialog(IReadOnlyList<CodexThread> threads,Action<CodexThread?,bool> choose,bool timed=false,string? scheduledId=null)
    {
        var win=new Window{Owner=this,Width=640,Height=640,MinWidth=460,MinHeight=420,Title=timed?"Автопилот · Чат для сообщения":"Автопилот · Чат для продолжения",
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground,
            FontFamily=FontFamily,FontSize=14,Resources=Resources,ShowInTaskbar=false};
        var dock=new DockPanel{Margin=new Thickness(22)};
        var head=new StackPanel{Margin=new Thickness(0,0,0,12)};
        head.Children.Add(Caption(timed?"Чат для сообщения":"Чат для продолжения",22,null,true));
        var hint=Caption(timed?"Выберите конкретный чат. Отправка не зависит от открытого окна Codex.":"Выберите чат, в который Vault отправит продолжение после смены аккаунта. «Последний активный» — тот, что открыт в Codex сейчас.",13,Subtle);
        hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new Thickness(0,6,0,0);head.Children.Add(hint);
        DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);
        var search=new TextBox{Height=36,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(10,0,10,0)};
        AutomationProperties.SetName(search,"Поиск чата");
        var searchGrid=new Grid{Margin=new Thickness(0,0,0,10)};
        var placeholder=Caption("Поиск по названию или папке",13,Subtle);
        placeholder.IsHitTestVisible=false;placeholder.Margin=new Thickness(12,0,0,0);
        void Mark()=>placeholder.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        searchGrid.Children.Add(search);searchGrid.Children.Add(placeholder);
        DockPanel.SetDock(searchGrid,Dock.Top);dock.Children.Add(searchGrid);
        var list=new StackPanel();
        var scroll=new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            CanContentScroll=false,Padding=new Thickness(0,0,6,0)};
        dock.Children.Add(scroll);
        Button Row(string title,string sub,bool current,Action pick)
        {
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(28)});
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var mark=Glyph("\uE73E",13);mark.Foreground=Accent;mark.HorizontalAlignment=HorizontalAlignment.Center;
            mark.Visibility=current?Visibility.Visible:Visibility.Collapsed;
            Grid.SetColumn(mark,0);grid.Children.Add(mark);
            var texts=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var t=Caption(title,14,Foreground,true);t.TextTrimming=TextTrimming.CharacterEllipsis;texts.Children.Add(t);
            if(sub.Length>0){var s=Caption(sub,12,Subtle);s.Margin=new Thickness(0,2,0,0);texts.Children.Add(s);}
            Grid.SetColumn(texts,1);grid.Children.Add(texts);
            var border=new Border{Child=grid,Padding=new Thickness(10,9,10,9),CornerRadius=new CornerRadius(10),
                Background=current?(Brush)FindResource("Hover"):Brushes.Transparent,BorderThickness=new Thickness(1),
                BorderBrush=current?Accent:Brushes.Transparent};
            var button=new Button{Style=(Style)FindResource("SummaryLink"),Content=border,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,0,0,4),ToolTip=title};
            AutomationProperties.SetName(button,title);
            button.Click+=(_,_)=>pick();
            return button;
        }
        void Finish(CodexThread? thread,bool isAuto)
        {
            choose(thread,isAuto);
            try{win.DialogResult=true;}catch(InvalidOperationException){}
        }
        void Fill()
        {
            list.Children.Clear();
            string query=search.Text.Trim();
            bool Matches(string title,string sub)=>query.Length==0 ||
                title.Contains(query,StringComparison.OrdinalIgnoreCase) || sub.Contains(query,StringComparison.OrdinalIgnoreCase);
            const string autoSub="Тот, что открыт в Codex сейчас";
            if(!timed && Matches("Последний активный чат",autoSub))
                list.Children.Add(Row("Последний активный чат",autoSub,string.IsNullOrWhiteSpace(options.NightChatId),
                    ()=>Finish(null,true)));
            foreach(var item in threads)
            {
                string folder=CodexState.FolderName(item.Cwd);
                string sub=(folder.Length>0?folder+" · ":"")+(item.UpdatedAt==DateTimeOffset.MinValue?"":FormatChatTime(item.UpdatedAt));
                if(!Matches(item.Title,sub))continue;
                var thread=item;
                list.Children.Add(Row(thread.Title,sub,string.Equals(timed?scheduledId:options.NightChatId,thread.Id,StringComparison.OrdinalIgnoreCase),
                    ()=>Finish(thread,false)));
            }
            if(threads.Count==0 && query.Length==0)
            {
                var empty=Caption(timed?"Откройте чат в Codex и повторите выбор.":"Список чатов Codex пока пуст или недоступен. Можно оставить «Последний активный чат».",13,Subtle);
                empty.TextWrapping=TextWrapping.Wrap;empty.Margin=new Thickness(6,8,6,0);list.Children.Add(empty);
            }
        }
        search.TextChanged+=(_,_)=>{Mark();Fill();};
        Mark();Fill();
        var footer=new DockPanel{Margin=new Thickness(0,12,0,0)};
        var cancel=PageAction("Отмена",()=>win.DialogResult=false);cancel.IsCancel=true;
        DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
        DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);
        win.Loaded+=(_,_)=>search.Focus();
        win.Content=new Border{Child=dock,Background=Background};
        return win;
    }

    private static string FormatChatTime(DateTimeOffset time)
    {
        var local=time.LocalDateTime;
        return local.Date==DateTime.Today?local.ToString("HH:mm"):
            local.Date==DateTime.Today.AddDays(-1)?$"вчера {local:HH:mm}":local.ToString("dd.MM HH:mm");
    }
}
