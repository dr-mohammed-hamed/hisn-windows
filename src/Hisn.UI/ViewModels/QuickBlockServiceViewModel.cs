using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Hisn.Core.Models;
using Hisn.UI.Services;
using Wpf.Ui.Controls;

namespace Hisn.UI.ViewModels;

/// <summary>
/// UI presentation model for a featured popular platform chip in the Quick-Block grid.
/// </summary>
public sealed partial class QuickBlockServiceViewModel : ObservableObject
{
    private readonly LocalizationService _localizationService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StatusTone))]
    private bool _isBlocked;

    [ObservableProperty]
    private bool _isBusy;

    public PopularSiteService Service { get; }

    public string Id => Service.Id;

    public string PrimaryDomain => Service.PrimaryDomain;

    public SymbolRegular SymbolIcon { get; }

    public string DisplayName => _localizationService.CurrentLanguage == SupportedLanguage.Arabic
        ? Service.ArabicName
        : Service.EnglishName;

    public string DomainCountText => string.Format(
        CultureInfo.CurrentCulture,
        _localizationService.GetString("QuickBlockDomainCountFormat"),
        Service.Domains.Count);

    public string StatusText => IsBlocked
        ? _localizationService.GetString("QuickBlockStatusBlocked")
        : _localizationService.GetString("QuickBlockStatusUnblocked");

    public string StatusTone => IsBlocked ? "Success" : "Neutral";

    public QuickBlockServiceViewModel(PopularSiteService service, LocalizationService localizationService)
    {
        Service = service ?? throw new ArgumentNullException(nameof(service));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        SymbolIcon = MapIconKey(service.IconKey);
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(DomainCountText));
        OnPropertyChanged(nameof(StatusText));
    }

    internal static SymbolRegular MapIconKey(string? iconKey)
    {
        if (!string.IsNullOrWhiteSpace(iconKey) &&
            Enum.TryParse<SymbolRegular>(iconKey, ignoreCase: false, out var parsed))
        {
            return parsed;
        }

        return SymbolRegular.Globe24;
    }
}
