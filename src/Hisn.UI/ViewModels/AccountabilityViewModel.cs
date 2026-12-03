using CommunityToolkit.Mvvm.ComponentModel;
using Hisn.UI.Services;

namespace Hisn.UI.ViewModels;

public sealed partial class AccountabilityViewModel : ObservableObject
{
    private readonly LocalizationService _localizationService;

    [ObservableProperty]
    private string _pairingStatus;

    [ObservableProperty]
    private string _partnerName = "—";

    public AccountabilityViewModel(LocalizationService localizationService)
    {
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _pairingStatus = _localizationService.GetString("PartnerNotPaired");
        _localizationService.LanguageChanged += (_, _) => PairingStatus = _localizationService.GetString("PartnerNotPaired");
    }
}
