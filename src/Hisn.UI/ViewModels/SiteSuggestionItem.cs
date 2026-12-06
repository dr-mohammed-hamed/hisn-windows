using Hisn.Core.Models;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

/// <summary>
/// UI suggestion item displayed in the smart AutoSuggestBox dropdown for blocking platforms and sites.
/// </summary>
public sealed record SiteSuggestionItem(
    string Key,
    string Title,
    string Subtitle,
    SymbolRegular Icon,
    bool IsAlreadyBlocked,
    PopularSiteService? Service)
{
    public override string ToString() => Title;
}
