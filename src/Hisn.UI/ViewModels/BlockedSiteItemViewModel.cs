using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

/// <summary>
/// UI presentation model for a custom blocked or allowed website entry (or an active extended platform bundle).
/// </summary>
public sealed record BlockedSiteItemViewModel(
    string Domain,
    string DisplayTitle,
    string? SecondaryLabel,
    string BadgeGlyph,
    bool IsServiceBundle,
    string? ServiceId,
    SymbolRegular Icon = SymbolRegular.Globe24)
{
    public bool HasSecondaryLabel => !string.IsNullOrWhiteSpace(SecondaryLabel);

    public static string CreateBadgeGlyph(string? domainOrTitle)
    {
        if (string.IsNullOrWhiteSpace(domainOrTitle))
        {
            return "•";
        }

        foreach (var ch in domainOrTitle.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                return char.ToUpperInvariant(ch).ToString();
            }
        }

        return "•";
    }
}
