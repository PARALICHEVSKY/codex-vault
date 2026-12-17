using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private void SetNightDuration(int minutes)
    {
        if(locked || night.Running)return;
        night.Minutes=options.NightMinutes=minutes;
        SaveOptions();
        RenderExtra();
    }

    private void ChooseNightDuration()
    {
        var dialog=NightDurationDialog();
        if(Present(dialog)==true && dialog.Tag is int minutes)SetNightDuration(minutes);
    }

    private Window NightDurationDialog()
    {
        var win=new Window{Owner=this,Width=390,Title="Автопилот",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Background,Foreground=Foreground,FontFamily=FontFamily,FontSize=14,Resources=Resources,
            ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height,ShowInTaskbar=false};
        var stack=new StackPanel{Margin=new Thickness(22)};
        stack.Children.Add(Caption("Своё время",23,null,true));
        var inputs=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,16,-10,0)};
        TextBox Field(string title,int value,int length)
        {
            var col=new StackPanel{Margin=new Thickness(0,0,10,0)};
            col.Children.Add(Caption(title,13,Subtle));
            var field=new TextBox{MaxLength=length,Text=value.ToString(),Height=42,FontSize=18,
                VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,6,0,0)};
            AutomationProperties.SetName(field,title);
            field.GotKeyboardFocus+=(_,_)=>field.SelectAll();
            col.Children.Add(field);inputs.Children.Add(col);
            return field;
        }
        var hours=Field("Часы",night.Minutes/60,6);
        var minutes=Field("Минуты",night.Minutes%60,2);
        stack.Children.Add(inputs);
        var hint=Caption("",13);hint.Margin=new Thickness(0,10,0,18);hint.TextWrapping=TextWrapping.Wrap;
        stack.Children.Add(hint);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=PageAction("Отмена",()=>win.DialogResult=false);cancel.IsCancel=true;
        var apply=PageAction("Применить",()=>win.DialogResult=true,true);apply.IsDefault=true;
        void Validate()
        {
            var valid=NightWatch.TryMinutes(hours.Text,minutes.Text,out int total);
            apply.IsEnabled=valid;win.Tag=valid?total:null;
            hint.Text=valid?$"При запуске сейчас наблюдение завершится {DateTime.Now.AddMinutes(total):dd.MM.yyyy в HH:mm}.":
                "Укажите хотя бы одну минуту. Минуты от 0 до 59.";
            hint.Foreground=valid?Accent:System.Windows.Media.Brushes.PeachPuff;
        }
        hours.TextChanged+=(_,_)=>Validate();minutes.TextChanged+=(_,_)=>Validate();Validate();
        win.Loaded+=(_,_)=>hours.Focus();
        actions.Children.Add(cancel);actions.Children.Add(apply);stack.Children.Add(actions);
        win.Content=new Border{Child=stack,Background=Background};
        return win;
    }
}
