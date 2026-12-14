using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace CodexAccounts;

public sealed partial class MainWindow
{
    private void LookClick(object sender,RoutedEventArgs e)
    {
        if(locked || operation!=null)return;
        var dialog=StyleDialog();
        Present(dialog);
    }

    private Button SampleButton(Brush fill,string label,bool selected,Action select,double size=38)
    {
        var b=new Button{Width=size,Height=size,MinHeight=size,Padding=new Thickness(3),
            BorderBrush=selected?Brushes.White:Brushes.Transparent,BorderThickness=new Thickness(1),
            Background=Brushes.Transparent,ToolTip=label,Margin=new Thickness(0,0,5,0),
            Content=new Border{Width=size-10,Height=size-10,CornerRadius=new CornerRadius((size-10)/2),Background=fill}};
        AutomationProperties.SetName(b,label);
        b.Click+=(_,_)=>select();return b;
    }

    private void ChangeWallpaper(string? path)
    {
        // Decode before committing. A cancelled or broken file must leave the working photo intact.
        var photo=path==null?null:LoadWallpaper(path);
        if(photo!=null)EnsureVisiblePhoto();
        options.Wallpaper=path;
        if(!locked && !options.Private && SelectedStyle().background==null)
        {
            loadedPath=path;Backdrop.Source=photo;
        }
        ApplyTheme();SaveOptions();
    }

    private static string? SelectPicture(Window owner)
    {
        var picker=new OpenFileDialog{Title="Выбери изображение",Filter="PNG или JPEG|*.jpg;*.jpeg;*.png",AddToRecent=false};
        return picker.ShowDialog(owner)==true && owner.IsVisible?picker.FileName:null;
    }

    private Slider RangeRow(Panel page,string caption,int low,int high,int initial,string unit,Action<int> change)
    {
        var row=new DockPanel{Margin=new Thickness(0,5,0,5)};
        var name=Caption(caption,14);name.Width=166;row.Children.Add(name);
        var value=Caption("",13,Brushes.Gainsboro,true);value.Width=60;value.TextAlignment=TextAlignment.Right;
        DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);
        var slider=new Slider{Minimum=low,Maximum=high,Value=Math.Clamp(initial,low,high),TickFrequency=1,IsSnapToTickEnabled=true,
            IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center,Height=27,Style=(Style)FindResource("PhotoSlider")};
        value.Text=slider.Value+unit;
        AutomationProperties.SetName(slider,caption);
        slider.ValueChanged+=(_,_)=>{int v=(int)slider.Value;value.Text=v+unit;change(v);};
        row.Children.Add(slider);page.Children.Add(row);return slider;
    }

    private SectionDialog StyleDialog()
    {
        var dialog=new SectionDialog(this,"Оформление",670);
        var theme=dialog.AddPage("Тема и цвет","\uE790");
        var photoPage=dialog.AddPage("Фон окна","\uEB9F");
        var profilePage=dialog.AddPage("Профиль","\uE77B","Оформление профиля");
        AddEffects(dialog);
        var cards=new UniformGrid{Columns=3,Margin=new Thickness(-5,0,-5,18)};
        theme.Children.Add(cards);
        var accentBox=GroupPanel(theme,"Акцент интерфейса");
        var swatches=new WrapPanel{Margin=new Thickness(-3,1,0,4)};
        accentBox.Children.Add(swatches);
        string[] palette=["FAFAFA","ABBCD0","7BEBD4","9CC6FF","CEB6FF","FFB9BD","FFD296","BCED80"];
        void RefreshTheme()
        {
            cards.Children.Clear();swatches.Children.Clear();
            for(int i=0;i<ThemeNames.Length;i++)
            {
                int id=i;
                bool selected=(options.CustomPalette?options.Theme:0)==id;
                var skin=new[]{("15191D","20312E","65EBC7"),("221C30","443455","CEB2FF"),("13273F","204564","92D8FF")}[i];
                var art=new Grid{Height=86,Margin=new Thickness(0,0,0,9)};
                art.Children.Add(new Border{CornerRadius=new CornerRadius(8),Background=VaultArt.Paint(skin.Item1)});
                art.Children.Add(new Border{CornerRadius=new CornerRadius(7,0,0,7),HorizontalAlignment=HorizontalAlignment.Left,
                    Width=29,Background=VaultArt.Paint(skin.Item2)});
                var lines=new StackPanel{Margin=new Thickness(41,15,12,10)};
                foreach(var (w,c) in new[]{(39,skin.Item3),(61,skin.Item2),(48,skin.Item2)})
                    lines.Children.Add(new Border{Height=6,Width=w,Background=VaultArt.Paint(c),CornerRadius=new CornerRadius(3),
                        Margin=new Thickness(0,0,0,10),HorizontalAlignment=HorizontalAlignment.Left});
                art.Children.Add(lines);
                var content=new StackPanel();content.Children.Add(art);
                var title=new DockPanel();
                if(selected){var check=Glyph("\uE73E",14);DockPanel.SetDock(check,Dock.Right);title.Children.Add(check);}
                title.Children.Add(Caption(ThemeNames[i],14,null,true));content.Children.Add(title);
                var tile=new Button{Content=content,Padding=new Thickness(10),Margin=new Thickness(5,0,5,0),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    BorderBrush=selected?Brushes.White:VaultArt.Paint("353535"),Background=VaultArt.Paint("141414")};
                AutomationProperties.SetName(tile,ThemeNames[i]);
                tile.Click+=(_,_)=>{options.CustomPalette=true;options.Theme=id;options.AccentHex=null;CommitTheme();};
                cards.Children.Add(tile);
            }
            foreach(string hex in palette)
                swatches.Children.Add(SampleButton(VaultArt.Paint(hex),"#"+hex,options.CustomPalette && options.AccentHex==hex,()=>SetAccent(hex)));
            swatches.Children.Add(PageAction("Свой цвет",()=>{
                using var picker=new System.Windows.Forms.ColorDialog{FullOpen=true};
                if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK || !dialog.IsVisible || locked)return;
                var c=picker.Color;
                if(.299*c.R+.587*c.G+.114*c.B<145)
                {MessageBox.Show(dialog,"Выбери более светлый оттенок для тёмного фона.");return;}
                SetAccent($"{c.R:X2}{c.G:X2}{c.B:X2}");
            },false,true));
        }
        void CommitTheme(){ApplyTheme();SaveOptions();RefreshTheme();UpdateTools();}
        void SetAccent(string hex)
        {
            if(!options.CustomPalette)options.Theme=0;
            options.CustomPalette=true;options.AccentHex=hex;CommitTheme();
        }
        RefreshTheme();
        Note(accentBox,"Цвет шкал зависит от остатка лимитов.");
        var windowBox=GroupPanel(theme,"Окно");
        RangeRow(windowBox,"Непрозрачность",72,100,options.WindowOpacity," %",v=>{options.WindowOpacity=v;if(!locked)Opacity=v/100d;});
        var modes=new WrapPanel{Margin=new Thickness(-6,0,0,0)};
        modes.Children.Add(PageAction("Вернуть «Хром»",()=>{options.CustomPalette=false;CommitTheme();},false,true));
        modes.Children.Add(PageAction("Моя палитра",()=>{options.CustomPalette=true;CommitTheme();},false,true));
        theme.Children.Add(modes);
        var previewArea=new Grid{Height=156,ClipToBounds=true};
        previewArea.Children.Add(new Border{CornerRadius=new CornerRadius(12),Background=VaultArt.Paint("191919")});
        var backdrop=new Border{CornerRadius=new CornerRadius(12)};
        previewArea.Children.Add(backdrop);
        var caption=Caption("",14,Brushes.White,true);caption.HorizontalAlignment=HorizontalAlignment.Center;
        previewArea.Children.Add(caption);photoPage.Children.Add(previewArea);
        var actions=new DockPanel{Margin=new Thickness(0,12,0,16)};
        var filename=Caption("",13,Subtle);
        var change=new Button{Style=(Style)FindResource("Silver"),Margin=new Thickness(6,0,0,0),FontSize=13};
        var clear=new Button{Style=(Style)FindResource("BoardAction"),Content="Убрать",Margin=new Thickness(6,0,0,0),FontSize=13};
        foreach(var b in new[]{clear,change}){DockPanel.SetDock(b,Dock.Right);actions.Children.Add(b);}
        actions.Children.Add(filename);photoPage.Children.Add(actions);
        var controls=GroupPanel(photoPage);
        var gain=RangeRow(controls,"Яркость фона",1,75,options.PhotoOpacity>0?options.PhotoOpacity:40," %",v=>{
            options.PhotoOpacity=v;backdrop.Opacity=Backdrop.Opacity=v/100d;UpdateFrost();
        });
        var blur=RangeRow(controls,"Размытие",0,35,options.Blur,"",v=>{
            options.Blur=v;UpdateFrost();
            Backdrop.Effect=v>0 && Backdrop.Source!=null?new BlurEffect{Radius=v,RenderingBias=RenderingBias.Performance}:null;
            backdrop.Effect=v>0?new BlurEffect{Radius=v*.4}:null;
        });
        var hint=Note(photoPage,"");
        var profile=Selected;
        void RefreshPhoto()
        {
            bool hidden=locked;
            string? path=options.Wallpaper;
            ImageSource? source=null;
            if(!hidden && path!=null)
            {
                try{source=loadedPath==path && Backdrop.Source!=null?Backdrop.Source:LoadWallpaper(path);}
                catch(Exception ex) when(ex is not OutOfMemoryException){}
            }
            backdrop.Background=source==null?null:new ImageBrush(source){Stretch=Stretch.UniformToFill};
            gain.Value=options.PhotoOpacity>0?options.PhotoOpacity:40;
            backdrop.Opacity=gain.Value/100d;
            backdrop.Effect=blur.Value>0?new BlurEffect{Radius=blur.Value*.4}:null;
            caption.Text=hidden?"Фон скрыт до разблокировки":source!=null?"":path==null?"Фон не выбран":"Не удалось открыть изображение";
            filename.Text=hidden || options.Private?"":path==null?"PNG или JPEG":Path.GetFileName(path);
            change.Content=path==null?"Выбрать фон":"Заменить";
            clear.IsEnabled=!hidden && !options.Private && path!=null;
            change.IsEnabled=!hidden && !options.Private;controls.IsEnabled=!hidden;
            hint.Text=options.Private?"Фон остаётся видимым. Чтобы выбрать другой файл, отключи приватность.":SelectedStyle().background!=null?
                "У выбранного профиля свой фон. Чтобы показать общий, открой «Профиль» и нажми «Общий фон».":
                "До 20 МБ и 40 мегапикселей. Vault запоминает путь к файлу. Оставь изображение на этом компьютере.";
        }
        void Pick(bool personal)
        {
            if(locked || options.Private)return;
            var path=SelectPicture(dialog);
            if(path==null || locked)return;
            try
            {
                if(personal)
                {
                    _=LoadWallpaper(path);
                    SaveProfile(d=>d with{BackgroundPath=path});
                }
                else ChangeWallpaper(path);
                RefreshPhoto();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {MessageBox.Show(dialog,"Выбери локальный PNG или JPEG до 20 МБ и 40 мегапикселей.");}
        }
        change.Click+=(_,_)=>Pick(false);
        clear.Click+=(_,_)=>{ChangeWallpaper(null);RefreshPhoto();};
        RefreshPhoto();
        dialog.Closed+=(_,_)=>SaveOptions();
        if(profile==null || options.Private)
        {
            Note(profilePage,options.Private?"Выключи приватность, чтобы изменить профиль.":"Сначала выбери профиль на вкладке «Аккаунты».");
            return dialog;
        }
        void SaveProfile(Func<Details,Details> changeStyle)
        {
            if(profile==null || locked || options.Private || preview || operation!=null || !dialog.IsVisible)return;
            var current=store.Data.Profiles.Find(p=>p.Identity.Id==profile.Identity.Id);
            if(current==null)return;
            try
            {
                var info=changeStyle(current.Info??new Details());
                store.Rename(current,current.Label,current.ManualEnd,info);
                if(info.BackgroundPath!=null)EnsureVisiblePhoto();
                loadedPath=null;Backdrop.Source=null;
                Refresh(current.Identity.Id);ApplyTheme();ShowView();RefreshPhoto();RefreshProfile();RefreshTheme();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {MessageBox.Show(dialog,"Не удалось сохранить оформление профиля.");}
        }
        void RefreshProfile()
        {
            if(profile==null)return;
            var current=store.Data.Profiles.Find(p=>p.Identity.Id==profile.Identity.Id);
            if(current==null || locked || options.Private)return;
            var info=current.Info??new Details();
            profilePage.Children.Clear();
            var identity=new DockPanel{Margin=new Thickness(0,0,0,13)};
            identity.Children.Add(SmallAvatar(current,46));identity.Children.Add(Caption(NameFor(current),17,null,true));
            profilePage.Children.Add(identity);
            var portraits=GroupPanel(profilePage,"Аватар");
            var list=new WrapPanel();
            for(int i=0;i<8;i++)
            {
                int id=i;
                list.Children.Add(SampleButton(Portrait.Scene(id),"Пейзаж "+(id+1),info.Scene==id && info.Portrait==null,
                    ()=>SaveProfile(d=>d with{Scene=id,Portrait=null}),40));
            }
            list.Children.Add(PageAction("Загрузить",()=>{
                var path=SelectPicture(dialog);if(path==null || locked)return;
                try{var photo=Portrait.Load(path);SaveProfile(d=>d with{Portrait=photo,Scene=null});}
                catch(Exception ex) when(ex is not OutOfMemoryException){MessageBox.Show(dialog,"Выбери PNG или JPEG до 8 МБ и 24 мегапикселей.");}
            },false,true));
            portraits.Children.Add(list);
            var colorBox=GroupPanel(profilePage,"Цвет профиля");
            var row=new WrapPanel();
            foreach(string hex in palette)row.Children.Add(SampleButton(VaultArt.Paint(hex),"#"+hex,info.AccentHex==hex,
                ()=>SaveProfile(d=>d with{AccentHex=hex})));
            row.Children.Add(PageAction("Общий цвет",()=>SaveProfile(d=>d with{AccentHex=null}),false,true));
            colorBox.Children.Add(row);
            var wallpaper=GroupPanel(profilePage,"Фон профиля");
            var bottom=new DockPanel();
            var reset=PageAction("Общий фон",()=>SaveProfile(d=>d with{BackgroundPath=null}),false,true);
            reset.IsEnabled=info.BackgroundPath!=null;
            var upload=PageAction("Выбрать",()=>Pick(true),false,true);
            foreach(var b in new[]{reset,upload}){DockPanel.SetDock(b,Dock.Right);bottom.Children.Add(b);}
            bottom.Children.Add(Caption(info.BackgroundPath==null?"Как у приложения":Path.GetFileName(info.BackgroundPath),13,Subtle));
            wallpaper.Children.Add(bottom);
        }
        RefreshProfile();
        return dialog;
    }
}
