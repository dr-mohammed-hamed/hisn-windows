using System.IO;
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
    private readonly string _settingsFilePath;

    public event EventHandler? ThemeChanged;

    public AppThemePreference CurrentTheme { get; private set; }

    public ThemeService(string? settingsFilePath = null)
    {
        _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Hisn",
                "ui-theme.txt")
            : settingsFilePath;

        CurrentTheme = LoadSavedPreference();
    }

    public void Initialize()
    {
        ApplyThemeCore(CurrentTheme, persist: false);
    }

    public void ApplyTheme(AppThemePreference preference)
    {
        ApplyThemeCore(preference, persist: true);
    }

    private void ApplyThemeCore(AppThemePreference preference, bool persist)
    {
        var app = System.Windows.Application.Current;
        if (app is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => ApplyThemeCore(preference, persist));
            return;
        }

        CurrentTheme = preference;
        if (persist)
        {
            SavePreference(preference);
        }

        if (app is not null)
        {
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
        }

        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private AppThemePreference LoadSavedPreference()
    {
        try
        {
            if (!File.Exists(_settingsFilePath))
            {
                return AppThemePreference.System;
            }

            var raw = File.ReadAllText(_settingsFilePath).Trim();
            return Enum.TryParse<AppThemePreference>(raw, ignoreCase: true, out var parsed) &&
                   Enum.IsDefined(parsed)
                ? parsed
                : AppThemePreference.System;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return AppThemePreference.System;
        }
    }

    private void SavePreference(AppThemePreference preference)
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(_settingsFilePath, preference.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort UI preference persistence
        }
    }
}
