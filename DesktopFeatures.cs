using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using Windows.Security.Credentials.UI;
using Microsoft.Win32;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private bool locked, verifying, shuttingDown;
    private int lockVersion;
    private Window? widget;
    private readonly List<Window> toasts=[];
    private DateOnly? lastBackup;
    private DateTimeOffset checkAfter;
    private static string BackupFolder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccounts","Backups");
    private void ApplyTheme()
    {
        if(options.Theme<0 || options.Theme>=Skins.Length)options.Theme=0;
        var theme=Skins[options.CustomPalette?options.Theme:0];
        var keys="Base Side PanelFill Sea Deep Night Mint Hover Plate".Split();
        foreach(var (key,hex) in keys.Zip(theme.Split()))
        {
            var color=(Color)ColorConverter.ConvertFromString("#"+hex);
            if(key is "Sea" or "Deep" or "Night") Resources[key]=color;
            else Resources[key]=new SolidColorBrush(color);
        }
        Background=(Brush)FindResource("Base");
        graphKey=null;lastActivity=null;
        ApplyAppearance();
        if(IsLoaded && !locked) {if(page!=0)RenderExtra();else if(options.Overview) RenderOverview();}
        if(widget!=null)widget.Background=Background;
        if(IsLoaded)UpdateWidget();
    }

    private async Task<bool> VerifyUser(Window owner)
    {
        if(preview || verifying) return false;
        verifying=true;
        try
        {
            var status=await UserConsentVerifier.CheckAvailabilityAsync();
            if(status!=UserConsentVerifierAvailability.Available)
            {
                MessageBox.Show(owner,"Windows Hello недоступна. Проверь PIN-код и параметры входа Windows.","Codex Vault");
                return false;
            }
            if(!owner.IsVisible)return false;
            var result=await Windows.Security.Credentials.UI.UserConsentVerifierInterop.RequestVerificationForWindowAsync(
                new WindowInteropHelper(owner).Handle,"Подтверди доступ к Codex Vault");
            return result==UserConsentVerificationResult.Verified;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        { if(owner.IsVisible) MessageBox.Show(owner,"Windows не удалось подтвердить вход."); return false; }
        finally { verifying=false; }
    }

    private void Lock()
    {
        if(!options.Hello)return;
        if(options.BackgroundPilot&&night.Running)StopNight(DateTimeOffset.Now,"Vault заблокирован. Фоновая работа остановлена.",false);
        lockVersion++;locked=true;FitScale();CloseSurface();HideBanner();ClosePopup();EndDrag();SetSpin(false);RefreshSilk();UpdateFrost();operation?.Cancel();previousProfile=null;
        MiniView.Visibility=Backdrop.Visibility=Visibility.Collapsed;
        MiniView.Children.Clear();Opacity=1;
        ScreenLock.Visibility=Visibility.Visible; Workspace.Visibility=Visibility.Collapsed;
        LockHint.Text="Подтверди вход, чтобы открыть профили";
        widget?.Hide();CloseIsland();DismissToasts();
        if(tray!=null) {tray.Text="Codex Vault";tray.Icon=trayIcon;iconState=null;}
        trayMenu?.Close();
        foreach(Window child in OwnedWindows.Cast<Window>().ToArray())
            if(child.IsVisible)child.Close();
    }

    private async void UnlockClick(object sender,RoutedEventArgs e)
    {
        var version=lockVersion;
        if(!locked || !await VerifyUser(this) || shuttingDown || version!=lockVersion) return;
        locked=false;FitScale();ScreenLock.Visibility=Visibility.Collapsed;Workspace.Visibility=Visibility.Visible;
        Workspace.Visibility=mini?Visibility.Collapsed:Visibility.Visible;
        MiniView.Visibility=mini?Visibility.Visible:Visibility.Collapsed;
        ApplyTheme();Refresh();ShowView();UpdateWidget();Maintenance();CheckIntegrity();Welcome();
    }

    private void SessionChanged(object sender,SessionSwitchEventArgs e)
    {
        if(e.Reason==SessionSwitchReason.SessionLock) Dispatcher.BeginInvoke(new Action(Lock));
    }

    private void StartDesktopFeatures()
    {
        SystemEvents.SessionSwitch+=SessionChanged;

        if(options.Hello) Lock();
        else {UpdateWidget();Maintenance();}
    }

    private void StopDesktopFeatures()
    {
        shuttingDown=true;
        if(!preview) SystemEvents.SessionSwitch-=SessionChanged;
        CloseIsland();DismissToasts();widget?.Close();
    }

    private void WidgetClick(object sender,RoutedEventArgs e)
    {
        if(locked)return;
        options.ShowWidget=!options.ShowWidget;
        SaveOptions();UpdateWidget();
    }

    private Window Floating(int width)
    {
        var area=SystemParameters.WorkArea;
        return new Window {Width=width,SizeToContent=SizeToContent.Height,Title="Codex Vault",WindowStyle=WindowStyle.None,
            Background=Background,Foreground=Foreground,ShowInTaskbar=false,ShowActivated=false,
            ResizeMode=ResizeMode.NoResize,Topmost=true,FontFamily=FontFamily,FontSize=14,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=area.Right-width-18,Top=area.Top+20};
    }
    private string? widgetKey;
    private int WidgetWidth=>options.WidgetSize switch{0=>236,2=>360,_=>292};
    private void UpdateWidget()
    {
        if(preview || shuttingDown)return;
        WidgetButton.Tag=options.ShowWidget?"On":null;
        WidgetButton.Foreground=options.ShowWidget?Accent:Foreground;
        if(!options.ShowWidget || locked){widget?.Hide();CloseIsland();return;}
        if(options.Island){widget?.Hide();UpdateIsland();return;}
        CloseIsland();
        if(widget==null)
        {
            widgetKey=null;widget=Floating(WidgetWidth);
            widget.Title="Codex Vault · Лимиты";
            widget.MouseEnter+=(_,_)=>{if(widget!=null){widget.Opacity=1;UpdateWidget();}};
            widget.MouseLeave+=(_,_)=>UpdateWidget();
            widget.MouseLeftButtonDown+=(_,e)=>{
                if(e.ClickCount==2) ShowManager();
                else if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed) widget?.DragMove();
            };
            widget.Closed+=(_,_)=>{
                widget=null;
                if(!shuttingDown) {options.ShowWidget=false;WidgetButton.Tag=null;WidgetButton.Foreground=Foreground;SaveOptions();}
            };
        }
        var p=store.Data.Profiles.Find(p=>p.Identity.Id==activeId);
        widget.Opacity=widget.IsMouseOver?1:Math.Clamp(options.WidgetOpacity,55,100)/100d;
        var key=$"{widget.IsMouseOver}|{options.WidgetHistory}|{p?.History?.LastOrDefault()}|{p?.Identity.Id}|{(p==null?"":NameFor(p))}|{p?.Quotas}|{DateTime.Now:yyyyMMddHHmm}|{options.WidgetName}|{options.WidgetReset}|{options.WidgetSize}|{options.Rings}|{(p==null?"":Diagnosis(p))}";
        if(widgetKey!=key)
        {
            widgetKey=key;widget.Width=WidgetWidth;
            if(widget.Left+widget.Width>SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth)
                widget.Left=SystemParameters.WorkArea.Right-widget.Width-12;
            widget.Content=WidgetContent(p);
        }
        if(!widget.IsVisible)widget.Show();
    }
    private Border WidgetContent(Profile? p)
    {
        var content=new StackPanel();
        var top=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var close=new Button {Content="×",FontSize=17,MinHeight=23,Width=25,Padding=new Thickness(0),
            Style=(Style)FindResource(typeof(Button)),Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,ToolTip="Скрыть виджет"};
        close.Click+=WidgetClick;
        DockPanel.SetDock(close,Dock.Right);top.Children.Add(close);
        top.Children.Add(new VaultArt{Mark=true,Width=24,Height=24,Margin=new Thickness(0,0,9,0)});
        var heading=Caption(p==null || !options.WidgetName?"Codex Vault":NameFor(p),15,Foreground,true);
        BlurIdentity(heading,p!=null && options.WidgetName);top.Children.Add(heading);
        content.Children.Add(top);
        if(p!=null)
        {
            var windows=p.Quotas?.Windows;
            var pair=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(-7,0,-7,8)};
            foreach(var (w,text) in new[]{(windows?.Short,"5 часов"),(windows?.Long,"Неделя")})
            {
                var cell=new StackPanel{Margin=new Thickness(7,0,7,0)};
                var label=new DockPanel();
                var color=QuotaTone.For(w?.Remaining,Old(p));
                label.Children.Add(Caption(text,13,Subtle));
                if(options.Rings)
                {
                    int size=options.WidgetSize switch{0=>44,2=>80,_=>60};
                    var ring=new Grid{Width=size,Height=size};
                    var meter=new Meter{Accent=color,Animate=Motion && widget?.IsVisible!=true};meter.Update(w?.Remaining);ring.Children.Add(meter);
                    var center=Caption(w==null?"—":$"{w.Remaining:0}%",size<50?11:size>70?17:14,color,true);
                    center.HorizontalAlignment=HorizontalAlignment.Center;ring.Children.Add(center);cell.Children.Add(ring);
                    var title=Caption(text,13,Subtle);title.Margin=new Thickness(0,4,0,0);title.HorizontalAlignment=HorizontalAlignment.Center;
                    cell.Children.Add(title);pair.Children.Add(cell);continue;
                }
                var percent=Caption(w==null?"—":$"{w.Remaining:0}%",16,color,true);
                percent.HorizontalAlignment=HorizontalAlignment.Right;
                label.Children.Add(percent);cell.Children.Add(label);
                cell.Children.Add(new ProgressBar{Value=w?.Remaining??0,Foreground=color,Style=(Style)FindResource("MiniBar")});
                pair.Children.Add(cell);
            }
            content.Children.Add(pair);
            if(options.WidgetReset)
            {
                var hint=Caption(ResetHint(p,DateTimeOffset.Now),12,Subtle,true);
                hint.TextWrapping=TextWrapping.Wrap;content.Children.Add(hint);
                if(widget?.IsMouseOver==true && !Old(p))
                {
                    foreach(var (w,period) in new[]{(windows?.Short,"5 часов"),(windows?.Long,"Неделя")})
                        content.Children.Add(Caption(period+"  ·  "+(w?.Reset?.LocalDateTime.ToString("dd.MM  HH:mm")??"нет времени"),12,Subtle));
                }
            }
            if(options.WidgetHistory)content.Children.Add(WeekStrip(p));
        }
        else content.Children.Add(Caption("Сохрани активный вход",14,Subtle));
        return new Border{Child=content,Padding=new Thickness(15,10,12,12),BorderThickness=new Thickness(1),
            Background=Background,BorderBrush=Accent};
    }

    private void Notify(string title,string text)
    {
        if(preview || locked || shuttingDown || tray==null)return;
        RememberNotice(title,text);
        if(options.Private){title="Codex Vault";text="Новое уведомление";}
        if(!options.Alerts || (options.Quiet && IsQuiet(DateTime.Now.Hour,options.QuietFrom,options.QuietUntil)))return;
        if(island!=null){ExpandIsland(title);return;}
        if(!IsVisible || WindowState==WindowState.Minimized)
        {
            tray.ShowBalloonTip(7000,title,text,System.Windows.Forms.ToolTipIcon.Info);
            return;
        }
        if(toasts.Count>=3)toasts[0].Close();
        var win=Floating(340);toasts.Add(win);
        var content=new StackPanel();
        content.Children.Add(Caption(title,16,Accent,true));
        var body=Caption(text);body.Margin=new Thickness(0,6,0,0);body.TextWrapping=TextWrapping.Wrap;
        content.Children.Add(body);
        win.Content=new Border{Child=content,BorderBrush=Accent,BorderThickness=new Thickness(3,0,0,0),Padding=new Thickness(16)};
        var timeout=new DispatcherTimer{Interval=TimeSpan.FromSeconds(6)};
        timeout.Tick+=(_,_)=>win.Close();
        win.Closed+=(_,_)=>{timeout.Stop();toasts.Remove(win);StackToasts();};
        win.MouseLeftButtonDown+=(_,_)=>win.Close();
        win.Show();win.Top=SystemParameters.WorkArea.Bottom-win.ActualHeight-20;
        StackToasts();Fade(win);timeout.Start();
    }

    internal static string? ExpiryKey(Profile p, DateOnly today,int lead=3)
    {
        var date=p.ManualEnd??(p.Identity.SubscriptionUntil is {} until?DateOnly.FromDateTime(until.LocalDateTime):(DateOnly?)null);
        if(date==null)return null;
        int days=date.Value.DayNumber-today.DayNumber;
        return days==1 || days==lead?$"{date:yyyyMMdd}-{days}":null;
    }
    internal static void DailyCopy(AccountStore store,string directory,DateOnly date)
    {
        // Incoming shared profiles are never included in local backups, so a vault
        // with only borrowed accounts simply has nothing to copy.
        if(!store.Data.Profiles.Any(p=>p.Share?.Incoming!=true))return;
        Directory.CreateDirectory(directory);
        var path=Path.Combine(directory,$"Daily-{(int)date.DayOfWeek}.cabak");
        if(File.Exists(path) && DateOnly.FromDateTime(File.GetLastWriteTime(path))==date) return;
        store.ExportLocal(path);
    }

    private void Maintenance()
    {
        if(preview || locked || operation!=null || DateTimeOffset.Now<checkAfter || store.Data.Profiles.Count==0)return;
        var now=DateOnly.FromDateTime(DateTime.Today);
        try
        {
            if(options.AutoCopy && lastBackup!=now)
            {
                DailyCopy(store,BackupFolder,now); lastBackup=now;
            }

            var reminders=new Dictionary<string,string>();
            var lines=new List<string>();
            int i=0;
            foreach(var p in store.Data.Profiles)
            {
                i++;
                var key=ExpiryKey(p,now,options.ReminderDays);
                if(key==null || p.Reminder==key)continue;
                reminders[p.Identity.Id]=key;
                lines.Add($"Аккаунт {i:00} · "+(key.EndsWith("-1")?"завтра":key.EndsWith("-7")?"через 7 дней":"через 3 дня"));
            }
            if(lines.Count>0)
            {
                Notify("Окончание периода подписки",string.Join("\n",lines));
                store.Acknowledge(reminders);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
        {
            Journal.Write(EventKind.Backup);
            checkAfter=DateTimeOffset.Now.AddMinutes(15);
            Say("Не удалось сохранить копию или напоминания. Повтор через 15 минут.",true);
        }
    }

}
