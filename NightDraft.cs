using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    // In-memory continuation text. It is sent to Codex after an account switch but is
    // never written to Options, a notification, a log, or a network request.
    private string nightDraft="";

    private static string PilotTextFor(string draft)=>NightWatch.Continuation(draft);

    private Border NightDraftCard()
    {
        bool hidden=options.Private;
        bool filled=!string.IsNullOrWhiteSpace(nightDraft);
        var bar=new DockPanel();
        if(!hidden)
        {
            var edit=PageAction(filled?"Изменить":"Задать текст",EditNightDraft,false,true);
            edit.ToolTip="Текст продолжения для выбранного чата";
            DockPanel.SetDock(edit,Dock.Right);bar.Children.Add(edit);
        }
        var body=new StackPanel{Margin=new Thickness(0,0,14,0)};
        var title=Caption("Продолжение для Codex",16,null,true);
        if(!hidden && !filled)
            title.Inlines.Add(new System.Windows.Documents.Run("  по умолчанию: «Продолжи»"){FontSize=13,FontWeight=FontWeights.Normal,Foreground=Subtle});
        body.Children.Add(title);
        var previewText=hidden?"Текст скрыт в режиме приватности":filled?
            nightDraft.ReplaceLineEndings("  ").Trim():options.BackgroundPilot?"Vault повторяет этот текст после завершения каждого ответа.":"Это сообщение Vault отправит в тот же чат Codex после каждого переключения аккаунта.";
        var summary=Caption(previewText,13,Subtle);
        summary.Margin=new Thickness(0,3,0,0);body.Children.Add(summary);
        bar.Children.Add(body);
        var card=Tile(bar,new Thickness(17,12,16,12));card.Margin=new Thickness(0,15,0,0);return card;
    }

    private void EditNightDraft()
    {
        if(locked || options.Private)return;
        var dialog=NightDraftDialog(out var field);
        if(Present(dialog)!=true || locked || options.Private)return;
        nightDraft=string.IsNullOrWhiteSpace(field.Text)?"":field.Text;
        if(page==5)RenderExtra();
    }

    private Window NightDraftDialog(out TextBox field)
    {
        var win=new Window{Owner=this,Width=570,Height=420,MinWidth=450,MinHeight=330,Title="Автопилот",
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background,Foreground=Foreground,
            FontFamily=FontFamily,FontSize=14,Resources=Resources,ShowInTaskbar=false};
        var dock=new DockPanel{Margin=new Thickness(22)};
        var head=new StackPanel{Margin=new Thickness(0,0,0,14)};
        head.Children.Add(Caption("Текст продолжения",22,null,true));
        var hint=Caption("Vault будет повторять это сообщение в выбранном чате после ответа Codex. Оставьте поле пустым, чтобы использовать «Продолжи».",13,Subtle);
        hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new Thickness(0,6,0,0);head.Children.Add(hint);
        DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);
        var input=field=new TextBox{Text=nightDraft,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
            Height=double.NaN,VerticalAlignment=VerticalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Top,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(13)};
        AutomationProperties.SetName(input,"Текст продолжения");
        var actions=new DockPanel{Margin=new Thickness(0,16,0,0)};
        var save=PageAction("Сохранить",()=>win.DialogResult=true,true);
        DockPanel.SetDock(save,Dock.Right);actions.Children.Add(save);
        var cancel=PageAction("Отмена",()=>win.DialogResult=false);cancel.IsCancel=true;
        DockPanel.SetDock(cancel,Dock.Right);actions.Children.Add(cancel);
        var clear=PageAction("Очистить",()=>{input.Clear();input.Focus();},false,true);
        clear.HorizontalAlignment=HorizontalAlignment.Left;clear.Margin=new Thickness(0);actions.Children.Add(clear);
        DockPanel.SetDock(actions,Dock.Bottom);dock.Children.Add(actions);
        var editor=new Grid();
        editor.Children.Add(input);
        var example=Caption("Например, «Продолжи»",14,Subtle);
        example.IsHitTestVisible=false;example.VerticalAlignment=VerticalAlignment.Top;
        example.Margin=new Thickness(14,14,0,0);
        void Watermark()=>example.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        input.TextChanged+=(_,_)=>Watermark();Watermark();
        editor.Children.Add(example);dock.Children.Add(editor);
        win.Loaded+=(_,_)=>{input.Focus();input.CaretIndex=input.Text.Length;};
        win.Content=new Border{Child=dock,Background=Background};
        return win;
    }
}
