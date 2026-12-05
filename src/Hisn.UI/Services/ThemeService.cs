using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Hisn.UI.Services;

public enum AppThemePreference
{
    System,
    Dark,
    Light
}

public sealed class ThemeService
{
    public event EventHandler? ThemeChanged;

    public AppThemePreference CurrentTheme { get; private set; } = AppThemePreference.System;

    public void ApplyTheme(AppThemePreference preference)
    {
        var app = System.Windows.Application.Current;
        if (app is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => ApplyTheme(preference));
            return;
        }

        CurrentTheme = preference;
        switch (preference)
        {
            case AppThemePreference.Dark:
                ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, updateAccent: true);
                break;
            case AppThemePreference.Light:
                ApplicationThemeManager.Apply(ApplicationTheme.Light, WindowBackdropType.Mica, updateAccent: true);
                break;
            default:
                ApplicationThemeManager.ApplySystemTheme(updateAccent: true);
                break;
        }

        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }
}
