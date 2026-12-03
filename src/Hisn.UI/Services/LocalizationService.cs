using System.Windows;

namespace Hisn.UI.Services;

public enum SupportedLanguage
{
    Arabic,
    English
}

public sealed class LocalizationService
{
    public event EventHandler? LanguageChanged;

    public SupportedLanguage CurrentLanguage { get; private set; } = SupportedLanguage.Arabic;

    public string GetString(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _ = CurrentLanguage;
        return Application.Current?.TryFindResource(key) as string ?? key;
    }

    public void ApplyLanguage(SupportedLanguage language)
    {
        var app = Application.Current;
        if (app is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => ApplyLanguage(language));
            return;
        }

        var resourcePath = language switch
        {
            SupportedLanguage.Arabic => "pack://application:,,,/Hisn.UI;component/Resources/Strings.ar.xaml",
            SupportedLanguage.English => "pack://application:,,,/Hisn.UI;component/Resources/Strings.en.xaml",
            _ => "pack://application:,,,/Hisn.UI;component/Resources/Strings.ar.xaml"
        };

        if (app is null)
        {
            CurrentLanguage = language;
            return;
        }

        // Find existing strings dictionary or add new
        var existingDict = app.Resources.MergedDictionaries
            .FirstOrDefault(d => d.Source != null && d.Source.OriginalString.Contains("Strings.", StringComparison.OrdinalIgnoreCase));

        var targetFlowDirection = language == SupportedLanguage.Arabic
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        if (CurrentLanguage == language &&
            existingDict?.Source is not null &&
            string.Equals(existingDict.Source.OriginalString, resourcePath, StringComparison.OrdinalIgnoreCase))
        {
            if (app.MainWindow is not null && app.MainWindow.FlowDirection != targetFlowDirection)
            {
                app.MainWindow.FlowDirection = targetFlowDirection;
            }

            return;
        }

        CurrentLanguage = language;
        var dictUri = new Uri(resourcePath, UriKind.Absolute);
        var newDict = new ResourceDictionary { Source = dictUri };

        if (existingDict is not null)
        {
            app.Resources.MergedDictionaries.Remove(existingDict);
        }

        app.Resources.MergedDictionaries.Add(newDict);

        if (app.MainWindow is not null && app.MainWindow.FlowDirection != targetFlowDirection)
        {
            app.MainWindow.FlowDirection = targetFlowDirection;
        }

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }
}
