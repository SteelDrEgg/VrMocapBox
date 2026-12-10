using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>Window layout the user chose (null = not set, use the built-in default).</summary>
public sealed record LayoutPreferences(double? DetailHeight = null, double? SourcesWidthRatio = null);

/// <summary>
/// Per-user application preferences (<c>settings.json</c>). <see cref="Language"/> null means "follow the system language";
/// <see cref="Theme"/> is <see cref="ThemeLight"/>, <see cref="ThemeDark"/> or null ("follow the system theme").
/// </summary>
public sealed record AppPreferences(string? Language = null, LayoutPreferences? Layout = null, string? Theme = null)
{
    public const string ThemeLight = "light";
    public const string ThemeDark = "dark";

    /// <summary><paramref name="theme"/> as <see cref="ThemeLight"/> / <see cref="ThemeDark"/>; anything else (null, unknown) is null = follow the system.</summary>
    public static string? NormalizeTheme(string? theme) => theme?.Trim().ToLowerInvariant() switch
    {
        ThemeLight => ThemeLight,
        ThemeDark => ThemeDark,
        _ => null,
    };

    public LayoutPreferences LayoutOrDefault => Layout ?? new LayoutPreferences();

    /// <summary>The language to use: <paramref name="preferred"/> when it is available, else zh-CN for Chinese system UI cultures, else en-US.</summary>
    public static string ResolveLanguage(string? preferred, CultureInfo uiCulture, IReadOnlyList<LanguageInfo> available)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var hit = available.FirstOrDefault(l => string.Equals(l.Code, preferred.Trim(), StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit.Code;
        }
        return uiCulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) || uiCulture.TwoLetterISOLanguageName == "zh" ? "zh-CN" : "en-US";
    }
}

/// <summary>Reads and writes <see cref="AppPreferences"/> in <see cref="RuntimePaths.Settings"/>. Neither operation throws.</summary>
public sealed class AppPreferencesStore(RuntimePaths paths)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string FilePath => paths.Settings;

    /// <summary>The stored preferences; defaults when the file is missing, unreadable or malformed.</summary>
    public AppPreferences Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppPreferences();
            var prefs = JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(FilePath), Options);
            if (prefs is null) return new AppPreferences();
            // Ignore non-finite or non-positive layout values that a hand edit could introduce.
            var l = prefs.LayoutOrDefault;
            static double? Ok(double? v) => v is { } d && double.IsFinite(d) && d > 0 ? d : null;
            return prefs with { Layout = new LayoutPreferences(Ok(l.DetailHeight), Ok(l.SourcesWidthRatio)), Theme = AppPreferences.NormalizeTheme(prefs.Theme) };
        }
        catch (Exception) { return new AppPreferences(); }
    }

    /// <summary>Writes the file atomically (temp file + replace). Returns false (with a message) on failure.</summary>
    public bool Save(AppPreferences prefs, out string? error)
    {
        error = null;
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(paths.DataDir);
            tmp = FilePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(prefs, Options));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try { if (tmp is not null && File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
            return false;
        }
    }
}
