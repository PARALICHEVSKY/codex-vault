using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace CodexAccounts;
public sealed partial class MainWindow
{
    private void VerifyExperience(string output,Action<FrameworkElement,string> capture)
    {
        if(!preview)throw new InvalidOperationException();
        void Test(bool ok,string name){if(!ok)throw new InvalidOperationException(name);}
        void Shot(string name){UpdateLayout();capture(Stage,Path.Combine(output,name+".png"));}
        var prior=Preset();
        var original=(Width,Height,options.CustomPalette,options.Private,options.BoardLayout,options.KeyMap,options.UiScale,options.English);
        options.Private=false;SetView(true);
        var json=JsonSerializer.Serialize(prior);
        Test(!json.Contains("File")&&!json.Contains("Wallpaper")&&!json.Contains('@'),"preset privacy");
        try{UsePreset(prior with{Skin=900});throw new Exception("invalid preset");}catch(InvalidDataException){}
        UsePreset(JsonSerializer.Deserialize<ThemePreset>(json)!);Test(Preset()==prior,"theme roundtrip");
        Width=1920;Height=1080;UpdateLayout();
        foreach(var (theme,scene) in new[]{(4,1),(7,3),(6,4),(8,2),(10,5)}){
            UsePreset(prior with{Skin=theme,Accent=null,Scene=scene,Ribbon=true});
            Shot("style-"+ThemeNames[theme]);
        }
        options.BoardLayout=[new(2,true,false,true),new(3,true,false,true),new(1,true,true),new(0,false),new(4,true),new(5,true),new(6,true)];
        UsePreset(prior with{Skin=5,Scene=1,Accent=null});
        RenderOverview();Shot("pinned");
        Test(PinnedDeck.Children.Count==2&&Deck.Children.Count==4&&UsageCard.Parent==null&&Grid.GetColumnSpan(ScheduleSection)==2,"deck visibility and span");
        EditDeck(this,new());Shot("customize");CloseSurface();
        options.Private=true;Refresh();RenderOverview();UpdateLayout();
        Test(!TextIn(PinnedDeck).Any(t=>t.Text.Contains('@') || store.Data.Profiles.Any(p=>p.Label==t.Text)),"deck privacy");
        IEnumerable<TextBlock> TextIn(DependencyObject parent){
            if(parent is TextBlock t)yield return t;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                foreach(var c in TextIn(VisualTreeHelper.GetChild(parent,i)))yield return c;
        }
        Test(new Options().Island&&JsonSerializer.Deserialize<Options>("{}")!.Island,"Island default for new and existing settings");
        Test(!JsonSerializer.Deserialize<Options>("""{"Island":false}""")!.Island,"keep explicit card choice");
        var area=new System.Drawing.Rectangle(-1920,40,1920,1040);
        RememberIsland(area,"left",new IslandBounds{Left=-1550,Top=560,Right=-1202,Bottom=766});
        var saved=JsonSerializer.Deserialize<Options>(JsonSerializer.Serialize(options))!;
        Test(saved.IslandDock==4&&saved.IslandMonitor=="left"&&
            IslandPixel(area.Left,area.Width-348,saved.IslandX)==-1550&&
            IslandPixel(area.Top,area.Height-206,saved.IslandY)==560,"restore position on second monitor");
        Test(IslandPixel(-1920,1920-348,IslandFraction(1700,1920-252))==-348&&
            IslandPixel(40,1040-206,IslandFraction(-3,1040-48))==40,"keep expanded island on screen");
        options.IslandDock=0;options.IslandMonitor=null;options.IslandX=options.IslandY=.5;
        options.ShowWidget=options.Island=true;
        UpdateIsland();Test(island is {IsVisible:true,Width:252,Height:48},"compact island");
        var handle=new System.Windows.Interop.WindowInteropHelper(island!).Handle;
        Test(PlaceIsland(handle,IntPtr.Zero,-15700,-15800,0,0,0x0015)&&IslandRect(handle,out var moved)&&
             moved.Left==-15700&&moved.Top==-15800,"move offscreen island window");
        movingIsland=true;DockIsland();
        Test(IslandRect(handle,out var still)&&still.Left==-15700&&still.Top==-15800,"no snapping while moving");
        movingIsland=false;
        ExpandIsland();Test(island is {Width:348,Height:206},"expanded island");
        var child=(Border)island!.Content;
        var stack=(StackPanel)child.Child;
        Test(AncestorButton(stack.Children[0])==null&&AncestorButton(((StackPanel)stack.Children[^1]).Children[0])!=null,"keep action buttons clickable");
        CollapseIsland(null,EventArgs.Empty);Test(island?.Height==48,"island collapse");
        CloseIsland();Test(island==null&&options.ShowWidget,"programmatic hide keeps preference");
        options.ShowWidget=false;
        var card=IslandContent(Selected,true);
        card.Measure(new Size(348,206));card.Arrange(new Rect(0,0,348,206));card.UpdateLayout();
        Test(!TextIn(card).Any(t=>t.Text.Contains('@') || t.Text==Selected?.Label),"island privacy");
        capture(card,Path.Combine(output,"island-private.png"));
        options.Private=false;Refresh();
        var examples=new StackPanel{Width=390,Background=VaultArt.Paint("111619")};
        foreach(bool open in new[]{false,true}){
            var body=IslandContent(Selected,open);body.Width=open?348:252;body.Height=open?206:48;body.Margin=new Thickness(10);
            examples.Children.Add(body);
        }
        examples.Measure(new Size(390,330));examples.Arrange(new Rect(0,0,390,300));examples.UpdateLayout();
        capture(examples,Path.Combine(output,"vault-island.png"));
        options.BoardLayout=null;
        foreach(int size in new[]{75,150}){
            options.UiScale=size;FitScale();ResizeBoard();RenderOverview();UpdateLayout();
            Test(Math.Abs(scaleFactor-size/100d)<.001 && CaptionKeys.TranslatePoint(new Point(CaptionKeys.ActualWidth,0),Stage).X<=Stage.ActualWidth+1,"scale "+size);
            Test(ActionStrip.TranslatePoint(new Point(0,0),TopBar).X>=Fold.ActualWidth,"toolbar "+size);
        }
        options.UiScale=100;FitScale();ResizeBoard();
        options.KeyMap="KDAFWPRILM";
        Test(MappedKey(Key.K)==Key.F&&MappedKey(Key.F)==Key.K&&ShortcutLabel("Ctrl+K")=="Ctrl+F","key remap");
        SetLanguage(true);Shot("english");Test(CurrentPage.Text=="Overview"&&PrivacyText.Text=="Hide","English");
        Test(StaticLabels.Values.All(v=>T(v)!=v),"English XAML labels: "+string.Join(",",StaticLabels.Values.Where(v=>T(v)==v)));
        SetLanguage(false);UpdateLayout();Test(CurrentPage.Text=="Обзор","restore language");
        var shade=Overlay.Background;
        void FollowTour(string label){
            var row=(StackPanel)((StackPanel)Sheet.Child!).Children[^1];
            var action=row.Children.OfType<Button>().Single(b=>Equals(b.Content,T(label)));
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
        }
        void CheckTour(int step){
            UpdateLayout();
            Test(!Workspace.IsHitTestVisible&&Overlay.IsVisible&&TourLayer.IsVisible&&tourBounds!=null&&tourStep==step,"tour step "+step);
            var card=new Rect(Sheet.TranslatePoint(new Point(),Overlay),Sheet.RenderSize);
            var targets=tourBounds!.Value;
            Test(!card.IntersectsWith(targets.Primary)&&!card.IntersectsWith(targets.Secondary),"tour overlap "+step);
            Test(new Rect(new Point(),Overlay.RenderSize).Contains(card),"tour outside window");
            Test(!TourShade.Data.FillContains(new Point(targets.Primary.Left+20,targets.Primary.Top+20)),"highlight covered");
        }
        Tour(0);CheckTour(0);Shot("tour-overview");
        FollowTour("Далее");CheckTour(1);Shot("tour-profiles");
        FollowTour("Назад");CheckTour(0);
        Width=930;Height=610;UpdateLayout();CheckTour(0);
        FollowTour("Далее");CheckTour(1);Shot("tour-small");
        FollowTour("Готово");
        Test(!Overlay.IsVisible&&Sheet.Child==null&&Workspace.IsEnabled&&Workspace.IsHitTestVisible&&Overlay.Background==shade&&!TourLayer.IsVisible,"tour ends without command palette");
        SetLanguage(true);Tour(0);CheckTour(0);FollowTour("Далее");CheckTour(1);FollowTour("Готово");SetLanguage(false);
        Test(!Overlay.IsVisible,"English tour ends without commands");
        var sampleProfiles=store.Data.Profiles.ToList();
        try{
            store.Data.Profiles.Clear();Refresh();Tour(0);CheckTour(0);
            FollowTour("Далее");CheckTour(1);
            Test(tourBounds!.Value.Primary.Contains(MoreActions.TranslatePoint(new Point(),Overlay)),"empty tour highlights add");
            Shot("tour-empty");CloseSurface();
        }finally{
            store.Data.Profiles.AddRange(sampleProfiles);Refresh();
        }
        Width=1920;Height=1080;UpdateLayout();
        foreach(var size in new[]{(1456,940),(930,610)}){
            Width=size.Item1;Height=size.Item2;UpdateLayout();ResizeBoard();OpenExtra(6);UpdateLayout();
            Shot("learning-"+size.Item1);
            Test(LearnTab.IsVisible&&LearnTab.TranslatePoint(new Point(),Stage).Y>NightTab.TranslatePoint(new Point(0,NightTab.ActualHeight),Stage).Y-1,"learning footer");
            foreach(var topic in Lessons()){
                StartLesson(topic,0);
                for(int i=0;i<topic.Steps.Length;i++){
                    try{CheckTour(2);}catch(Exception ex){throw new InvalidOperationException($"{topic.Title} {i} {size} {ex.Message} {tourBounds} at {Sheet.TranslatePoint(new Point(),Overlay)}",ex);}
                    if(i==1&&topic==currentLesson&&topic.Steps[i].Target()==LoginChoice)Shot("learn-add-"+size.Item1);
                    FollowTour(i==topic.Steps.Length-1?"Готово":"Далее");
                }
                Test(page==6&&!Overlay.IsVisible&&currentLesson==null,"lesson finish");
            }
        }
        Width=1456;Height=940;UpdateLayout();ResizeBoard();OpenExtra(5);Shot("autopilot-timer");
        VerifyTimer(output,capture);
        SetView(true);Shot("active-profile");
        Width=1920;Height=1080;UpdateLayout();
        string file=Path.Combine(output,"demo-16x9.png");
        RenderDemo(file,prior with{Skin=7,Scene=3},true);
        using(var stream=File.OpenRead(file)){
            var img=BitmapFrame.Create(stream);Test(img.PixelWidth==1920&&img.PixelHeight==1080,"demo aspect");
        }
        string gif=Path.Combine(output,"demo.gif");
        File.WriteAllBytes(gif,Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=="));
        options.MotionFile=gif;ApplyTheme();Test(AnimationFrame.Source!=null,"gif rendered");
        options.MotionFile=null;ApplyTheme();Test(AnimationFrame.Source==null&&movie==null,"gif released");
        (Width,Height,options.CustomPalette,options.Private,options.BoardLayout,options.KeyMap,options.UiScale,options.English)=original;
        bool custom=options.CustomPalette;UsePreset(prior);options.CustomPalette=custom;ApplyTheme();FitScale();ResizeBoard();Refresh();SetView(true);UpdateLayout();
        File.WriteAllText(Path.Combine(output,"experience.txt"),"PASS: Island default, explicit card preference, positioning, window movement, buttons, themes, deck, privacy, shortcuts, scale, localization, two-step tour, no auto-open commands, empty tour, synthetic 16:9 export, GIF");
    }
}