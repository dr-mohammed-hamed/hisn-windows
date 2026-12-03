using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hisn.UI.Services;

namespace Hisn.UI.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly LocalizationService _localizationService;

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    private bool _isServiceOnline;

    public MainViewModel(LocalizationService localizationService)
    {
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _title = _localizationService.GetString("AppTitle");
        _localizationService.LanguageChanged += (_, _) => Title = _localizationService.GetString("AppTitle");
    }

    [RelayCommand]
    private void SwitchLanguage(string languageCode)
    {
        var lang = string.Equals(languageCode, "en", StringComparison.OrdinalIgnoreCase)
            ? SupportedLanguage.English
            : SupportedLanguage.Arabic;

        _localizationService.ApplyLanguage(lang);
    }
}
