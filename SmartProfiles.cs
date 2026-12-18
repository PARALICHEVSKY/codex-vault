using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace CodexAccounts;

internal static class SmartProfiles
{
    // Quotas use separate denominators. Compare the tighter window, never add percentages.
    internal static double? Reserve(Profile p)
    {
        var q=p.Quotas?.Windows;
        if(q==null)return null;
        var a=q.Value.Short is {Minutes:300} s?s.Remaining:(double?)null;
        var b=q.Value.Long is {Minutes:10080} l?l.Remaining:(double?)null;
        return a is {} x && b is {} y ? Math.Min(x,y) : a??b;
    }

    internal static bool Complete(Profile p) =>
        p.Quotas?.Windows.Short?.Minutes==300 && p.Quotas?.Windows.Long?.Minutes==10080;

    internal static IEnumerable<Profile> Order(IEnumerable<Profile> rows,string? active,Func<Profile,bool> old) =>
        rows.Select(p=>(p,value:old(p)?null:Reserve(p)))
            .OrderBy(x=>x.value is >0?(Complete(x.p)?0:1):x.value==null?2:3)
            .ThenByDescending(x=>x.value)
            .ThenByDescending(x=>x.p.Identity.Id==active)
            .ThenByDescending(x=>x.p.Pinned)
            .ThenBy(x=>x.p.Label,StringComparer.CurrentCultureIgnoreCase)
            .Select(x=>x.p);
}

public sealed partial class MainWindow
{
    private IEnumerable<Profile> Ordered(IEnumerable<Profile> profiles,string? active) =>
        options.Sort==SortMode.Smart ? SmartProfiles.Order(profiles,active,Old) :
            Metrics.Sort(profiles,options.Sort,active,DateTimeOffset.Now);

    private Profile? Suggested(IEnumerable<Profile> profiles) =>
        SmartProfiles.Order(profiles,activeId,Old).FirstOrDefault(p=>!Old(p) && SmartProfiles.Complete(p) && SmartProfiles.Reserve(p)>0);

    private void ShowSuggestion(List<Profile> profiles)
    {
        // A higher reserve never changes the identity of the current login.
        var active=profiles.FirstOrDefault(p=>p.Identity.Id==activeId)
            ??store.Data.Profiles.FirstOrDefault(p=>p.Identity.Id==activeId);
        bool empty=store.Data.Profiles.Count==0;
        HeroLabel.Text=T("АКТИВНЫЙ   ПРОФИЛЬ");
        Suggestion.Text=active==null?T(empty?"Нет профилей":"Нет активного входа"):NameFor(active);
        FitSuggestion();
        Suggestion.ToolTip=Suggestion.Text;
        BlurIdentity(Suggestion,active!=null);
        var quota=active!=null&&!Old(active)?active.Quotas:null;
        static string Pct(double? value)=>value.HasValue?$"{value:0.#}%":"—";
        SuggestionNote.Text=active==null
            ?(options.English?"Add a profile or check the filters.":"Добавь профиль или проверь фильтры.")
            :quota==null?T("Нет свежих данных")
            :$"{T("5 часов")}  {Pct(quota.Windows.Short?.Remaining)}    ·    {T("Неделя")}  {Pct(quota.Windows.Long?.Remaining)}";
        SuggestionNote.ToolTip=null;
        DialShort.Update(quota?.Windows.Short,T("5 часов"));
        DialLong.Update(quota?.Windows.Long,T("Неделя"));
        SuggestionButton.IsEnabled=operation==null;
        SuggestionLabel.Text=T(empty?"Добавить аккаунт":active==null?"Аккаунты":"Открыть профиль");
        SuggestionSymbol.Text=empty?"\uE710":"\uE72A";
        SuggestionButton.Tag=active?.Identity.Id;
    }

    private void FitSuggestion(object? sender=null,SizeChangedEventArgs? e=null)
    {
        if(Suggestion==null || Suggestion.ActualWidth<1 || string.IsNullOrEmpty(Suggestion.Text))return;
        if(e!=null && !e.WidthChanged)return;
        double max=EffectiveWidth<1140?39:EffectiveHeight<750?43:58;
        var font=new Typeface(Suggestion.FontFamily,Suggestion.FontStyle,Suggestion.FontWeight,Suggestion.FontStretch);
        var text=new FormattedText(Suggestion.Text,Russian,FlowDirection.LeftToRight,font,max,Foreground,
            VisualTreeHelper.GetDpi(Suggestion).PixelsPerDip);
        Suggestion.FontSize=Math.Clamp(Math.Floor(max*(Suggestion.ActualWidth-5)/Math.Max(text.Width,1)),19,max);
    }

    private void SelectSuggested(object sender,RoutedEventArgs e)
    {
        if(locked || operation!=null)return;
        if(store.Data.Profiles.Count==0){AddFromBoard(sender,e);return;}
        if(SuggestionButton.Tag is string id && id==activeId){
            if(!ProfileList.Items.Cast<ProfileRow>().Any(r=>r.Profile.Identity.Id==id)){
                group=null;Search.Clear();
            }
            Refresh(id);
        }
        SetView(false);
    }

}
