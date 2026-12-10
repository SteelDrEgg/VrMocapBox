using Avalonia;
using Avalonia.Styling;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

/// <summary>Maps the theme preference (<see cref="AppPreferences.Theme"/>) onto Avalonia's requested theme variant.</summary>
public static class ThemeSupport
{
    public static ThemeVariant ToVariant(string? theme) => AppPreferences.NormalizeTheme(theme) switch
    {
        AppPreferences.ThemeLight => ThemeVariant.Light,
        AppPreferences.ThemeDark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    /// <summary>Sets the application's requested theme variant (null = follow the system).</summary>
    public static void Apply(string? theme)
    {
        if (Application.Current is { } app) app.RequestedThemeVariant = ToVariant(theme);
    }
}
