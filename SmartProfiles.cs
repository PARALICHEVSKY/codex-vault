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
        var best=Suggested(profiles);
        bool current=best!=null && best.Identity.Id==activeId;
        HeroLabel.Text=T(best==null?"РЕКОМЕНДАЦИЯ   VAULT":current?"АКТИВНЫЙ   ПРОФИЛЬ":"РЕКОМЕНДАЦИЯ   VAULT");
        Suggestion.Text=best==null?(T(profiles.Count==0?"Нет профилей":"Нет рекомендации")):NameFor(best);
        FitSuggestion();
        Suggestion.ToolTip=Suggestion.Text;
        BlurIdentity(Suggestion,best!=null);
        SuggestionNote.Text=best==null
            ? (profiles.Count==0?"Добавь профиль или измени фильтр.":"Нет двух свежих лимитов с доступным остатком.")
            : $"{(current?"Уже активен":"Лучший запас")}  ·  5 ч {best.Quotas!.Windows.Short!.Remaining:0.#}%  ·  неделя {best.Quotas.Windows.Long!.Remaining:0.#}%";
        SuggestionNote.ToolTip="Сравниваем меньший остаток из двух свежих лимитов. При равенстве остаётся активный профиль.";
        if(options.English)SuggestionNote.Text=best==null?(profiles.Count==0?"Add a profile or change filters.":"No recent pair of available limits."):$"{(current?"Already active":"Best balance")}  ·  5h {best.Quotas!.Windows.Short!.Remaining:0.#}%  ·  week {best.Quotas.Windows.Long!.Remaining:0.#}%";
        DialShort.Update(best?.Quotas?.Windows.Short,T("5 часов"));
        DialLong.Update(best?.Quotas?.Windows.Long,T("Неделя"));
        SuggestionButton.IsEnabled=operation==null;
        bool add=best==null && profiles.Count==0;
        SuggestionLabel.Text=T(add?"Добавить аккаунт":best==null?"Диагностика":current?"Открыть профиль":"Выбрать профиль");
        SuggestionSymbol.Text=add?"\uE710":"\uE72A";
        SuggestionButton.Tag=best?.Identity.Id;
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
        var best=Suggested(ProfileList.Items.Cast<ProfileRow>().Select(r=>r.Profile));
        if(best==null && SuggestionButton.Tag==null)
        {
            if(ProfileList.Items.Count==0)AddFromBoard(sender,e);else OpenExtra(2);
            return;
        }
        if(best==null || !Equals(SuggestionButton.Tag,best.Identity.Id)){RenderOverview();return;}
        Refresh(best.Identity.Id);
        SetView(false);
    }

}
