using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace CodexAccounts;

public sealed partial class MainWindow
{
    internal void VerifyVersionTwo(string output,Action<FrameworkElement,string> capture)
    {
        if(!preview) throw new InvalidOperationException();
        void Test(bool ok,string name){if(!ok)throw new InvalidOperationException(name);}
        directErrors.Clear();issues.Clear();
        var today=DateOnly.FromDateTime(DateTime.Today);
        var active=Selected!;
        var info=new Details("Рабочие","Пример",today.AddDays(-12),"20 USD");
        store.Rename(active,active.Label,today.AddDays(3),info);
        store.Save(active.Auth);
        var p=store.Data.Profiles.Single(x=>x.Identity.Id==activeId);
        Test(p.Info==info && ExpiryKey(p,today)!=null && ExpiryKey(p,today.AddDays(2))!=null && ExpiryKey(p,today.AddDays(1))==null,"expiry and notes");
        var first=store.Data.Profiles[0];
        var second=store.Data.Profiles[1];
        store.Move(first.Identity.Id,second.Identity.Id);
        Test(store.Data.Profiles[0].Pinned && store.Data.Profiles.IndexOf(second)<store.Data.Profiles.IndexOf(first),"saved order");
        store.Move(first.Identity.Id,second.Identity.Id);
        group="Рабочие";Refresh();
        Test(ProfileList.Items.Count==1,"group filter");
        group=null;Refresh();
        var cycle=new QuotaSchedule();
        cycle.Complete("one",DateTimeOffset.UnixEpoch,true);
        cycle.SetMinutes(15);
        Test(cycle.Retry("one")==DateTimeOffset.UnixEpoch.AddMinutes(15),"re-schedule");
        var temp=Path.Combine(output,"daily");
        DailyCopy(store,temp,today);
        DailyCopy(store,temp,today);
        var copy=Directory.GetFiles(temp,"*.cabak").Single();
        Test(Vault.Decode(File.ReadAllBytes(copy)).Profiles.Any(x=>x.Info==info),"encrypted copy");
        var snap=Selected!;
        var demo=new List<UsageDay>();
        for(int i=6;i>0;i--) demo.Add(new(today.AddDays(-i),new[]{0,48,28,63,38,19,43}[i],i*3));
        demo.Add(new(today,20,5));
        snap.History!.Clear();
        snap.History.AddRange(demo);
        Refresh(activeId);
        SetView(true);
        UpdateLayout();
        Test(AccountGrid.Children.OfType<Button>().Count(b=>b.Tag is string)==8 && ProfileRail.Visibility==Visibility.Collapsed && SuggestionButton.Tag!=null,"overview controls");
        Test(Counts.Children.Count==4 && ProfileList.Items.Count==8 && ResetSchedule.Children.Count==2 && ChartArea.Children.Count==7,"group identical resets for eight profiles");
        var groupHead=AccountGrid.Children.OfType<Button>().First(b=>Equals(b.ToolTip,"Свернуть группу"));
        groupHead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(AccountGrid.Children.OfType<Button>().Count(b=>b.Tag is string)<8,"fold group");
        AccountGrid.Children.OfType<Button>().First(b=>Equals(b.ToolTip,"Развернуть группу")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(AccountGrid.Children.OfType<Button>().Count(b=>b.Tag is string)==8,"expand group");
        Test(Suggested([active with{Quotas=new QuotaSnapshot(new(96,300,DateTimeOffset.Now.AddMinutes(40)),null,DateTimeOffset.Now)}])==null,"skip partial readings");
        Test(ResetSchedule.Children[0] is Border {Child:StackPanel resetBox} && resetBox.Children[0] is Button {Content:Grid {ToolTip:string names}} && names.Contains(active.Label),"schedule profile hint");
        ToggleUnit(this,new());
        Test(OverviewUnit.Content as string=="Лимиты" && ChartArea.Children.Count==7,"time chart");
        ToggleUnit(this,new());
        Test(OverviewUnit.Content as string=="Время","quota chart");
        RenderSchedule([],DateTimeOffset.Now);
        Test(ResetSchedule.Children[0] is TextBlock,"empty schedule");
        var sampleTime=DateTimeOffset.Now;
        var demoRows=store.Data.Profiles.Select((x,i)=>x with{Quotas=x.Quotas! with{
            First=x.Quotas!.First! with{Reset=sampleTime.AddMinutes(new[]{37,37,96,132,132,132,194,228}[i])}
        }}).ToList();
        RenderSchedule(demoRows,DateTimeOffset.Now);
        Test(ResetSchedule.Children.Count==5,"next five reset times");
        UpdateLayout();
        Test(!Old(Selected!) && NextWindow(Selected!,DateTimeOffset.Now)!=null && !NextReset.Text.Contains("неизвестен"),"fresh counts");
        void CheckActions()
        {
            foreach(var button in new[]{OpenAction,SuggestionButton,SortAction,AddAction,FilterReset})
            {
                if(!button.IsVisible)continue;
                var surface=(Border)button.Template.FindName("Surface",button);
                var content=(ContentPresenter)button.Template.FindName("ActionContent",button);
                Test(Math.Abs(button.ActualHeight-40)<1 && surface.CornerRadius==new CornerRadius(14),"action shape "+button.Name);
                Test(content.ActualWidth+button.Padding.Left+button.Padding.Right<=button.ActualWidth+1 &&
                     content.ActualHeight<=button.ActualHeight,"action label "+button.Name);
            }
            Test(BrandSuffix.TranslatePoint(new Point(BrandSuffix.ActualWidth,0),Workspace).X<NavWidth.ActualWidth,"brand fits");
            Test(AccountHeading.TranslatePoint(new Point(AccountHeading.ActualWidth,0),Board).X+5<=
                (FilterReset.IsVisible?FilterReset:SortAction).TranslatePoint(new Point(),Board).X,"account actions overlap");
        }
        options.Theme=1;options.AccentHex="BCED80";ApplyTheme();UpdateLayout();
        Test(((SolidColorBrush)Background).Color==Color.FromRgb(12,14,16) && ((SolidColorBrush)Accent).Color==Color.FromRgb(101,235,199),"Chrome ignores saved palette");
        options.CustomPalette=true;ApplyTheme();
        Test(((SolidColorBrush)Accent).Color==Color.FromRgb(188,237,128),"custom palette restored");
        options.CustomPalette=false;options.Theme=0;options.AccentHex=null;ApplyTheme();UpdateLayout();
        Test(QuotaTone.For(0).Color.R>QuotaTone.For(0).Color.G && QuotaTone.For(95).Color.G>QuotaTone.For(95).Color.R &&
            QuotaTone.For(10,true).Color!=QuotaTone.For(10).Color && QuotaTone.For(null).Color.R==QuotaTone.For(null).Color.G,"quota colors");
        CheckActions();
        Test(Equals(SuggestionButton.Tag,activeId)&&AccountGrid.Children.OfType<Button>().Single(b=>b.Tag is string&&b.BorderThickness.Left==1).Tag as string==activeId,"active row and hero");
        var oldGrouping=options.GroupRows;
        options.GroupRows=false;RenderOverview();UpdateLayout();
        capture((FrameworkElement)Content,Path.Combine(output,"overview.png"));
        options.GroupRows=oldGrouping;RenderOverview();UpdateLayout();
        var originalSize=(Width,Height);
        Width=MinWidth;Height=MinHeight;UpdateLayout();ResizeBoard();RenderOverview();UpdateLayout();
        CheckActions();
        capture((FrameworkElement)Content,Path.Combine(output,"small-overview.png"));
        var savedSort=options.Sort;
        group="Рабочие";Refresh();RenderOverview();
        foreach(var mode in Enum.GetValues<SortMode>())
        {
            options.Sort=mode;UpdateTools();UpdateLayout();
            Test(OrderLabel.Text==OrderTitles[(int)mode] && FilterReset.IsVisible,"filtered sort label");
            CheckActions();
            if(mode==SortMode.Smart)capture((FrameworkElement)Content,Path.Combine(output,"filter.png"));
        }
        options.Sort=savedSort;group=null;Refresh();
        Search.Text="no-match-for-overview-test";RenderOverview();UpdateLayout();
        Test(ProfileList.Items.Count==0 && Equals(SuggestionButton.Tag,activeId),"filter preserves active login");
        CheckActions();
        Search.Clear();RenderOverview();UpdateLayout();
        Width=originalSize.Width;Height=originalSize.Height;UpdateLayout();ResizeBoard();RenderOverview();UpdateLayout();
        RenderOverview();
        VerifyExperience(output,capture);
        VerifySizes(output,capture);
        VerifyInterface(output,capture);
        VerifyNight(output,capture);
        VerifyVault(output,capture);Verify22(output,capture);
        var now=DateTimeOffset.Now;
        var limits=new QuotaSnapshot(new(0,300,now.AddHours(1)),new(0,10080,now.AddDays(2)),now);
        Test(BlockingReset(limits)==now.AddDays(2) && BlockingReset(limits with{First=new(0,300,null)})==null,"both windows must recover");
        Test(IsQuiet(23,23,8) && IsQuiet(7,23,8) && !IsQuiet(8,23,8) && !IsQuiet(12,9,9),"quiet intervals");
        Test(TimeText(61)=="1 мин" && TimeText(3660)=="1 ч 1 мин","elapsed time");
        RememberNotice("Аккаунт 01","Осталось 9% за 5 часов");
        Test(Unread.Visibility==Visibility.Visible,"notice badge");
        OpenNotices(this,new());UpdateLayout();capture((FrameworkElement)Content,Path.Combine(output,"inbox.png"));
        Test(options.Notices.All(n=>n.Seen) && Unread.Visibility==Visibility.Collapsed,"read notices");
        CloseSurface();options.Notices.Clear();PaintBell();
        var prompt=MiniPrompt(p,out var check);
        prompt.WindowStartupLocation=WindowStartupLocation.Manual;prompt.Left=prompt.Top=-16000;
        prompt.Show();prompt.UpdateLayout();Test(check.IsChecked==false,"confirm switch by default");
        capture((FrameworkElement)prompt.Content,Path.Combine(output,"confirm-mini.png"));prompt.Close();
        duration=30;options.CustomPalette=true;options.Theme=1;ApplyTheme();RenderOverview();UpdateLayout();
        Test(ChartArea.Children.Count==30,"month view");
        capture((FrameworkElement)Content,Path.Combine(output,"iris.png"));
        duration=7;options.Private=true;Refresh();RenderOverview();
        Test(!ChartTitle.Text.Contains(active.Label),"private graph");
        var privateBox=(StackPanel)((Border)ResetSchedule.Children[0]).Child;
        var reveal=(Button)privateBox.Children[0];
        Test(reveal.Content is Grid {ToolTip:null},"private schedule tooltip");
        var masked=(WrapPanel)privateBox.Children[1];
        if(masked.Visibility!=Visibility.Visible)reveal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(masked.Visibility==Visibility.Visible && masked.Children.Count>1 && masked.Children.OfType<Border>().All(x=>
            x.Child is TextBlock t && t.Text.StartsWith("Аккаунт ") && !t.Text.Contains('@') &&
            t.Effect is System.Windows.Media.Effects.BlurEffect && !ToolTipService.GetIsEnabled(t)),"private schedule names");
        options.Hello=true;Lock();
        Test(ScreenLock.Visibility==Visibility.Visible && Workspace.Visibility==Visibility.Collapsed,"lock overlay");
        locked=false;ScreenLock.Visibility=Visibility.Collapsed;Workspace.Visibility=Visibility.Visible;
        options.Hello=false;options.Private=false;options.Theme=0;options.CustomPalette=false;ApplyTheme();SetView(false);Refresh();
    }

    private void VerifySizes(string output,Action<FrameworkElement,string> capture)
    {
        if(!preview)throw new InvalidOperationException();
        var original=(Width,Height);
        var selected=Selected!;
        var longName="design.studio+workspace@example.test";
        foreach(var (w,h) in new[]{(930,610),(1200,768),(1456,959),(1920,1080),(2560,1440)})
        {
            Width=w;Height=h;UpdateLayout();ResizeBoard();UpdateLayout();
            void Shot(string name)=>capture((FrameworkElement)Content,Path.Combine(output,$"{name}-{w}.png"));
            SetView(false);UpdateLayout();
            if(ActionStrip.Children.Count!=6 || CaptionKeys.TranslatePoint(new Point(CaptionKeys.ActualWidth,0),TopBar).X>TopBar.ActualWidth+1 || ActionStrip.TranslatePoint(new Point(),TopBar).X<Fold.ActualWidth || ActionStrip.ActualWidth+OpenAction.ActualWidth+12+Fold.ActualWidth+3+(Commands.IsVisible?Commands.ActualWidth+3:0)>TopBar.ActualWidth-TopBar.Padding.Left-TopBar.Padding.Right+1 ||
               ActionStrip.Children.OfType<Button>().Any(b=>b.Content is not StackPanel p || p.Children.Count!=2 ||
                  p.Children[1] is not TextBlock t || string.IsNullOrEmpty(t.Text) || !t.IsVisible || t.ActualWidth>b.ActualWidth))
                throw new InvalidOperationException($"Missing or clipped toolbar label at {w}");
            foreach(var (meter,card) in new[]{(FirstBar,FirstCard),(SecondBar,SecondCard)})
            {
                var bounds=meter.TransformToAncestor(card).TransformBounds(new Rect(meter.RenderSize));
                if(bounds.Top<0 || bounds.Bottom>card.ActualHeight+.5 || bounds.Left<0 || bounds.Right>card.ActualWidth+.5 ||
                   bounds.Height<70 || bounds.Height>159 || bounds.Width<65)
                    throw new InvalidOperationException($"Clipped meter {w} {meter.Name} {bounds} in {card.RenderSize}");
            }
            if(h>=1110 && (!UsagePreview.IsVisible || ProfileGraph.Children.Count!=7))
                throw new InvalidOperationException("large history");
            Shot("profiles");
            if(w==1456)
            {
                var demoRows=ProfileList.Items.Cast<ProfileRow>().ToList();
                var current=demoRows.Single(x=>x.Profile.Identity.Id==selected.Identity.Id);
                var time=DateTimeOffset.Now;
                for(int i=0;i<demoRows.Count;i++)
                {
                    var r=demoRows[i];
                    bool archive=r!=current;
                    var name=archive?r.Profile.Label:longName;
                    var sample=r.Profile with{Label=name,Quotas=new QuotaSnapshot(
                        new(archive?new[]{79,100,100,100,100,95,88,62}[i]:42,300,time.AddHours(2)),
                        new(archive?new[]{79,79,100,24,7,28,44,55}[i]:53,10080,time.AddDays(4)),
                        archive?time.AddHours(-2):time)};
                    r.Set(sample,false,archive);
                }
                ShowSyncLabel(demoRows.Select(x=>x.Profile).ToArray());
                UpdateDetail();UpdateLayout();Shot("mixed");
                if(!ReferenceEquals(FirstQuota.Foreground,QuotaTone.For(42)) ||
                    !ReferenceEquals(SecondBar.Accent,QuotaTone.For(53)) ||
                    !ReferenceEquals(current.ShortColor,FirstBar.Accent))
                    throw new InvalidOperationException("profile colors do not agree");
                SetView(true);UpdateLayout();Shot("mixed-overview");
                if(!Equals(SuggestionButton.Tag,selected.Identity.Id) || !SyncLabel.Text.Contains("1/8") ||
                   AccountGrid.Children.OfType<Button>().Count(b=>b.ToolTip?.ToString()?.StartsWith("Недоступен")==true)!=7)
                    throw new InvalidOperationException("archive must be labelled and excluded from recommendation");
                SelectStatus(2);UpdateLayout();
                if(VisibleTotal.Text!="7" || ReviewMissing.Visibility!=Visibility.Visible)throw new InvalidOperationException("availability filter");
                Shot("unavailable");SelectStatus(2);
                if(VisibleTotal.Text!="8")throw new InvalidOperationException("availability reset");
                Refresh(selected.Identity.Id);
            }
            SetView(true);UpdateLayout();
            if(w==2560)Shot("overview");
            Suggestion.Text=longName;FitSuggestion();UpdateLayout();
            if(w==1456)Shot("address");
            RenderOverview();UpdateLayout();
            if(w is 930 or 2560)
            {
                foreach(var (index,slug) in new[]{(1,"calendar"),(2,"diagnostics"),(3,"activity"),(4,"sharing"),(5,"night"),(7,"planner")})
                {
                    OpenExtra(index);UpdateLayout();
                    if(Extra.ActualWidth>ExtraView.ViewportWidth+1 || Extra.Children.Count==0)
                        throw new InvalidOperationException("viewport for "+slug);
                    Shot(slug);
                }
                SetView(true);UpdateLayout();
            }
        }
        Width=original.Width;Height=original.Height;UpdateLayout();ResizeBoard();Refresh(selected.Identity.Id);RenderOverview();UpdateLayout();
    }

    private void VerifyVault(string output,Action<FrameworkElement,string> capture)
    {
        void Test(bool ok,string name){if(!ok)throw new InvalidOperationException(name);}
        void Shot(string name){UpdateLayout();capture((FrameworkElement)Content,Path.Combine(output,name+".png"));}
        var p=Selected!;
        var widgetBody=WidgetContent(p);
        widgetBody.Measure(new Size(290,double.PositiveInfinity));
        widgetBody.Arrange(new Rect(0,0,290,widgetBody.DesiredSize.Height));
        widgetBody.UpdateLayout();
        capture(widgetBody,Path.Combine(output,"widget.png"));
        using(var stream=Application.GetResourceStream(new Uri("app.ico", UriKind.Relative))!.Stream)
        {
            var decoder=new System.Windows.Media.Imaging.IconBitmapDecoder(stream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            Test(decoder.Frames.Select(f=>f.PixelWidth).Order().SequenceEqual(new[]{16,20,24,32,40,48,64,96,128,256}) &&
                 decoder.Frames.All(f=>f.PixelWidth==f.PixelHeight),"Orbit icon frames");
        }
        var photo=Portrait.Load(Path.Combine(output,"widget.png"));
        var custom=p with{Info=p.Info! with{Portrait=photo}};
        Test(Portrait.For(custom,0,false) is ImageBrush && Portrait.For(custom,0,true) is DrawingBrush,"profile avatar privacy");
        var day=Deadline(p)!.Value;
        month=new DateOnly(day.Year,day.Month,1);
        var others=store.Data.Profiles.Where(x=>x.Identity.Id!=p.Identity.Id).ToArray();
        int[] dates=[1,5,11,11,23,27];
        for(int i=0;i<dates.Length;i++)store.Rename(others[i],others[i].Label,month.AddDays(dates[i]-1));
        Refresh(activeId);
        OpenExtra(1);Shot("calendar");
        IEnumerable<T> Desc<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T t)yield return t;
                foreach(var nested in Desc<T>(child))yield return nested;
            }
        }
        var buttons=Desc<Button>(Extra).Where(b=>b.Tag is DateOnly).ToArray();
        Test(buttons.Length is 28 or 35 or 42 && ((DateOnly)buttons[0].Tag).DayOfWeek==DayOfWeek.Monday,"calendar grid");
        buttons.Single(b=>Equals(b.Tag,day)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        Test(filterDay==day && Desc<TextBlock>(Extra).Any(t=>t.Text==p.Label),"select calendar day");
        Navigate(1);Test(filterDay==null && month.Month==day.AddMonths(1).Month,"month forward");
        Navigate(-1);Test(month.Month==day.Month,"month back");
        month=new DateOnly(2028,2,1);RenderExtra();UpdateLayout();
        Test(Desc<Button>(Extra).Any(b=>Equals(b.Tag,new DateOnly(2028,2,29))),"leap month");
        Navigate(0);
        options.Private=true;Refresh();RenderExtra();UpdateLayout();
        Test(!Desc<TextBlock>(Extra).Any(t=>t.Text.Contains('@') || t.Text==p.Label),"calendar privacy");
        options.Private=false;Refresh();
        foreach(var (message,code) in new[]{("403 Forbidden <html>401","403"),("401 Unauthorized","вход"),
            ("429 Too many requests","429"),("503","5xx"),("connection failed","сеть"),("timeout","Тайм-аут")})
        {
            var label=FailureLabel(CodexClient.QuotaError(message));
            Test(label.Contains(code) && Explain(label,true).Title!="Не удалось получить данные","diagnosis "+code);
        }
        Test(Old(p with {Quotas=new QuotaSnapshot(new(40,300,null),null,DateTimeOffset.UtcNow,"Switcher")}),"old Switcher values archived");
        directErrors[p.Identity.Id]="ChatGPT API · 403 HTML";
        directErrors[others[0].Identity.Id]="Проверь вход";
        foreach(var id in directErrors.Keys)schedule.Complete(id,DateTimeOffset.Now,false,id==p.Identity.Id);
        Refresh(activeId);CheckIntegrity();OpenExtra(2);Shot("diagnostics");
        Test(Desc<TextBlock>(Extra).Any(t=>t.Text.Contains("403")) && Old(p),"direct status");
        Test(Desc<Button>(Extra).Any(b=>Equals(b.Content,"Проверить все через API")),"direct batch button");
        foreach(var id in directErrors.Keys)schedule.Complete(id,DateTimeOffset.Now,true);
        directErrors.Clear();
        foreach(var original in others)store.Rename(original,original.Label,original.ManualEnd,original.Info);
        Refresh(activeId);SetView(true);
    }
}
