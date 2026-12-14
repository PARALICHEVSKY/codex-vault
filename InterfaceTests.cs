using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private void VerifyInterface(string output,Action<FrameworkElement,string> capture)
    {
        if(!preview)throw new InvalidOperationException();
        void Test(bool ok,string name){if(!ok)throw new InvalidOperationException(name);}
        void Shot(string name){UpdateLayout();capture((FrameworkElement)Content,Path.Combine(output,name+".png"));}
        void Inspect(Window dialog,string name)
        {
            dialog.ShowInTaskbar=false;dialog.WindowStartupLocation=WindowStartupLocation.Manual;
            dialog.Left=-16000;dialog.Top=-16000;
            dialog.Show();
            if(dialog is SectionDialog sections)
            {
                for(int i=0;i<sections.Count;i++)
                {
                    sections.Select(i);sections.UpdateLayout();
                    Test(sections.Done.IsVisible && sections.Done.ActualHeight>=36,"fixed footer");
                    capture((FrameworkElement)dialog.Content,Path.Combine(output,$"{name}-{i}.png"));
                }
            }
            else
            {
                dialog.UpdateLayout();capture((FrameworkElement)dialog.Content,Path.Combine(output,name+".png"));
            }
            dialog.Close();
        }
        var original=Selected!;
        SetView(false);UpdateLayout();
        BusyState(true);Dismiss.Visibility=Visibility.Collapsed;CancelOperation.Visibility=Visibility.Visible;
        Say("Обновление лимитов · 4 из 8");Shot("refreshing");
        Dismiss.Visibility=Visibility.Visible;CancelOperation.Visibility=Visibility.Collapsed;
        Test(!ProfileList.IsEnabled && ProfileList.Template.FindName("PART_ScrollViewer",ProfileList) is ScrollViewer,"explicit dark list template");
        var png=new PngBitmapDecoder(new Uri(Path.Combine(output,"refreshing.png")),BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        var pixel=new byte[4];
        var sample=ProfileList.TranslatePoint(new Point(5,ProfileList.ActualHeight-3),(FrameworkElement)Content);
        png.Frames[0].CopyPixels(new Int32Rect((int)sample.X,(int)sample.Y,1,1),pixel,4,0);
        Test(pixel[0]<90 && pixel[1]<90 && pixel[2]<90,"white disabled list");
        BusyState(false);Notice.Visibility=Visibility.Collapsed;Refresh(original.Identity.Id);
        TogglePrivacy(this,new RoutedEventArgs());Shot("blur");
        Test(DetailName.Effect is BlurEffect && ActiveEmail.Effect is BlurEffect &&
            !DetailName.Text.Contains(original.Label) && !ActiveEmail.Text.Contains('@') && !ToolTipService.GetIsEnabled(DetailName),"safe blur");
        SetView(true);Shot("blur-board");
        Test(Suggestion.Effect is BlurEffect && !Suggestion.Text.Contains('@'),"blurred suggestion");
        TogglePrivacy(this,new RoutedEventArgs());SetView(false);UpdateLayout();
        Test(DetailName.Effect==null && ActiveEmail.Effect==null,"restore after privacy");
        Inspect(ProfileEditor(Selected!,out _),"editor");
        QuickView(original.Identity.Id);Shot("profile-drawer");
        Test(Overlay.IsVisible && !Workspace.IsEnabled && Sheet.ActualWidth==388,"profile drawer");
        CloseSurface();OpenCommands(this,new RoutedEventArgs());Shot("commands");
        var commands=(DockPanel)Sheet.Child;
        var field=commands.Children.OfType<Grid>().Single().Children.OfType<TextBox>().Single();
        field.Text="Эффекты";
        Test(commands.Children.OfType<ListBox>().Single().Items.Count==1,"palette search");
        CloseSurface();Test(Workspace.IsEnabled,"workspace restored");
        CollapseMenu(this,new RoutedEventArgs());Shot("collapsed");
        Test(NavWidth.ActualWidth==72,"slim menu");
        UndoToast(this,new RoutedEventArgs());UpdateLayout();Test(!options.SlimMenu,"undo menu");
        AccountMenu(original,ProfileList);
        Test(shownPopup?.Items.Count==7,"account menu");
        if(shownPopup!.ActualWidth>0 && shownPopup.ActualHeight>0)capture(shownPopup,Path.Combine(output,"account-menu.png"));
        ClosePopup();
        options.Private=true;AccountMenu(original,ProfileList);Test(shownPopup?.Items.Count==5,"private menu");ClosePopup();options.Private=false;
        options.Frost=false;options.Ribbon=false;ApplyTheme();
        Test(((SolidColorBrush)FindResource("PanelFill")).Color.A==255 && !Silk.IsVisible,"solid mode");
        options.Frost=true;options.Ribbon=true;ApplyTheme();
        Test(((SolidColorBrush)FindResource("PanelFill")).Color.A<255 && Silk.IsVisible,"glass mode");
        exerciseMotion=true;options.Drift=true;ApplyTheme();OpenExtra(1);SetSpin(true);UpdateLayout();
        Test(!Motion || spinning,"orbit animation");
        Press(RefreshActionIcon);
        Test(!Motion || pressed==RefreshAction,"button feedback");
        ReleasePress();
        SetSpin(false);options.Motion=false;ApplyTheme();SetSpin(true);
        Test(!spinning && !FirstBar.Animate && !DialLong.Animate && Silk.CacheMode==null,"reduced motion");
        options.Motion=true;exerciseMotion=false;options.Drift=false;ApplyTheme();SetView(false);
        Banner("Профиль закреплён",()=>{});Shot("banner");HideBanner();
        Inspect(SettingsDialog(out _,out _),"settings");
        var fixture=new Border{Width=1100,Height=620,Background=Portrait.Scene(1)};
        fixture.Measure(new Size(1100,620));fixture.Arrange(new Rect(0,0,1100,620));fixture.UpdateLayout();
        var path=Path.Combine(output,"mountains.png");capture(fixture,path);
        var previous=(options.PhotoOpacity,options.Blur,options.Wallpaper);
        options.PhotoOpacity=0;options.Blur=0;
        ChangeWallpaper(path);Shot("wallpaper");
        Test(SoftImage!=null && !Silk.IsVisible && Backdrop.IsVisible && Backdrop.Opacity>=.39 && options.PhotoOpacity==40 && Backdrop.Source!=null,"zero opacity photo");
        var good=Backdrop.Source;
        try{ChangeWallpaper(Path.Combine(output,"sample.bin"));throw new InvalidOperationException("accepted bad picture");}
        catch(Exception ex) when(ex is IOException or NotSupportedException or FileFormatException or ArgumentException){}
        Test(ReferenceEquals(good,Backdrop.Source) && options.Wallpaper==path,"invalid photo replaces valid photo");
        Inspect(StyleDialog(),"appearance");
        var stamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        sharesSnapshot=new SharesDto{
            Owned=[new OwnedShareDto{Id="shr_demo",ProfileId=original.Identity.Id,Label="Рабочий аккаунт",Plan="plus",Email="owner@example.test",State="active",AuthVersion=3,CreatedAt=stamp-3600,
                Members=[new ShareMemberDto{DeviceId="dev_other",Name="Ноутбук-Студия",State="active",JoinedAt=stamp-1800}],
                Invites=[new ShareInviteDto{Id="inv_demo",CreatedAt=stamp-600,ExpiresAt=stamp+86400,MaxUses=1,Uses=0,State="active"}],
                Lease=new ShareLeaseDto{LeaseId="lease_demo",HolderDeviceId="dev_me",HolderName=ShareDevice,IsOwner=true,Mine=true,ExpiresAt=stamp+850}}],
            Shared=[new SharedAccessDto{ShareId="shr_from_friend",ProfileId="friend|acct",Label="Аккаунт друга",Plan="pro",OwnerName="Максим",OwnerDeviceId="dev_friend",State="active",JoinedAt=stamp-7200,AuthVersion=2,
                Lease=new ShareLeaseDto{LeaseId="lease_friend",HolderDeviceId="dev_friend",HolderName="Максим",IsOwner=true,Mine=false,ExpiresAt=stamp+700}}]};
        lastInviteCodes["inv_demo"]="cv1_demoInviteCodeForPreviewOnly1234567890";
        OpenExtra(4);UpdateLayout();
        Test(Extra.Children.OfType<DockPanel>().Any() && Extra.Children.Count>=4 && SharingTab.Tag as string=="On","sharing page controls");
        capture((FrameworkElement)Content,Path.Combine(output,"sharing.png"));
        sharingError="Сервер общих доступов не ответил вовремя.";
        RenderExtra();UpdateLayout();capture((FrameworkElement)Content,Path.Combine(output,"sharing-error.png"));
        sharingError="";sharesSnapshot=null;lastInviteCodes.Clear();
        var updateManifest=new UpdateManifest{Version="2.11.0",ParsedVersion=new Version(2,11,0),Url="https://48-102-142-158.sslip.io/updates/CodexAccounts-2.11.0.exe",Sha256=new string('a',64),Size=199000000,
            Notes="• Серверная проверка обновлений при запуске и по кнопке в настройках.\n• Галочка «Больше не предлагать это обновление».\n• Загрузка с проверкой SHA-256, резервная копия профилей и запуск новой версии."};
        var updatePrompt=BuildUpdatePrompt(this,updateManifest,out var skipUpdateToggle);
        updatePrompt.ShowInTaskbar=false;updatePrompt.WindowStartupLocation=WindowStartupLocation.Manual;updatePrompt.Left=-16000;updatePrompt.Top=-16000;
        updatePrompt.Show();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        updatePrompt.UpdateLayout();
        Test(skipUpdateToggle.IsChecked==false && updatePrompt.ActualWidth>=540 && updatePrompt.ActualHeight>300,"update prompt layout");
        capture((FrameworkElement)updatePrompt.Content,Path.Combine(output,"update-prompt.png"));
        updatePrompt.Close();
        OpenExtra(2);SetView(false);UpdateLayout();
        TogglePrivacy(this,new RoutedEventArgs());UpdateLayout();
        Test(Backdrop.IsVisible && ReferenceEquals(good,Backdrop.Source) && Backdrop.Opacity==.4 &&
             DetailName.Effect is BlurEffect && !ActiveEmail.Text.Contains('@'),"privacy keeps wallpaper and hides identity");
        Shot("private-wallpaper");
        TogglePrivacy(this,new RoutedEventArgs());UpdateLayout();
        Test(Backdrop.IsVisible && ReferenceEquals(good,Backdrop.Source),"wallpaper after privacy");
        ChangeWallpaper(null);
        Test(Backdrop.Source==null && options.Wallpaper==null,"wallpaper cleared");
        (options.PhotoOpacity,options.Blur,options.Wallpaper)=previous;
        ApplyTheme();Refresh(original.Identity.Id);SetView(true);UpdateLayout();
    }
}
