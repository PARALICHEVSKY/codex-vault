using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private sealed class SectionDialog : Window
    {
        private readonly MainWindow host;
        private readonly StackPanel menu=new();
        private readonly TextBlock heading;
        private readonly ScrollViewer scroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        private readonly List<(Button Button,StackPanel Page,string Title)> pages=[];
        internal readonly StackPanel Actions=new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        internal readonly TextBlock Status;
        internal readonly Button Done;
        internal int Count=>pages.Count;

        internal SectionDialog(MainWindow window,string title,double height=670)
        {
            title=window.T(title);host=window;Owner=window;Title=title+" · Codex Vault";
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            FontFamily=window.FontFamily;FontSize=14;Resources=window.Resources;
            Background=window.Background;Foreground=window.Foreground;
            UseLayoutRounding=true;WindowStyle=WindowStyle.SingleBorderWindow;
            var area=SystemParameters.WorkArea;
            Width=Math.Min(852,area.Width);Height=Math.Min(height,area.Height);
            MinWidth=Math.Min(768,Width);MinHeight=Math.Min(470,Height);
            var layout=new Grid{Background=window.Background};
            layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(212)});
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            var side=new DockPanel();
            var brand=host.Caption(title,23,null,true);
            brand.Margin=new Thickness(10,8,0,26);DockPanel.SetDock(brand,Dock.Top);side.Children.Add(brand);
            var version=host.Caption("Codex Vault   /   "+LocalRelease.Current,12,host.Subtle);
            version.Margin=new Thickness(11,14,0,4);DockPanel.SetDock(version,Dock.Bottom);side.Children.Add(version);
            side.Children.Add(new ScrollViewer{Content=menu,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            layout.Children.Add(new Border{Background=VaultArt.Paint("111111"),BorderBrush=VaultArt.Paint("303030"),
                BorderThickness=new Thickness(0,0,1,0),Padding=new Thickness(12,18,12,18),Child=side});
            var main=new DockPanel();
            heading=host.Caption("",25,null,true);heading.Margin=new Thickness(28,24,28,18);
            DockPanel.SetDock(heading,Dock.Top);main.Children.Add(heading);
            var row=new DockPanel();
            DockPanel.SetDock(Actions,Dock.Right);row.Children.Add(Actions);
            Status=host.Caption(host.T("Изменения сохраняются автоматически"),13,host.Subtle);
            Status.TextWrapping=TextWrapping.Wrap;Status.Margin=new Thickness(0,0,10,0);row.Children.Add(Status);
            Done=host.PageAction("Готово",Close,true);
            Done.MinWidth=106;Done.IsCancel=true;Actions.Children.Add(Done);
            var footer=new Border{Child=row,Padding=new Thickness(28,14,28,14),BorderBrush=VaultArt.Paint("303030"),BorderThickness=new Thickness(0,1,0,0)};
            DockPanel.SetDock(footer,Dock.Bottom);main.Children.Add(footer);
            main.Children.Add(scroll);
            Grid.SetColumn(main,1);layout.Children.Add(main);Content=layout;
        }

        internal StackPanel AddPage(string text,string glyph,string? title=null)
        {
            text=host.T(text);if(title!=null)title=host.T(title);
            int index=pages.Count;
            var column=new StackPanel{Margin=new Thickness(28,2,28,20)};
            var line=new StackPanel{Orientation=Orientation.Horizontal};
            var icon=Glyph(glyph,16);icon.Margin=new Thickness(0,0,12,0);line.Children.Add(icon);
            line.Children.Add(new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center});
            var b=new Button{Content=line,Style=(Style)FindResource("Nav")};
            AutomationProperties.SetName(b,text);
            b.Click+=(_,_)=>Select(index);
            menu.Children.Add(b);pages.Add((b,column,title??text));
            if(index==0)Select(0);
            return column;
        }
        internal void Select(int index)
        {
            foreach(var item in pages)item.Button.Tag=null;
            var current=pages[index];
            current.Button.Tag="On";heading.Text=current.Title;
            scroll.Content=current.Page;scroll.ScrollToTop();if(IsLoaded)host.Fade(current.Page);
        }
    }

    private StackPanel GroupPanel(Panel parent,string? title=null)
    {
        var stack=new StackPanel();
        var tile=Tile(stack,new Thickness(17,12,17,12));
        tile.Margin=new Thickness(0,0,0,14);parent.Children.Add(tile);
        if(title!=null)
        {
            var label=Caption(T(title),16,null,true);label.Margin=new Thickness(0,1,0,9);
            stack.Children.Add(label);
        }
        return stack;
    }

    private TextBlock Note(Panel parent,string text)
    {
        var label=Caption(T(text),13,Subtle);
        label.TextWrapping=TextWrapping.Wrap;label.Margin=new Thickness(0,3,0,6);label.LineHeight=19;
        parent.Children.Add(label);return label;
    }
}
