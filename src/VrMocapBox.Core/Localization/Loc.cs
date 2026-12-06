using System.Reflection;

namespace VrMocapBox.Core;

/// <summary>
/// Static facade over the process-wide <see cref="LocCatalog"/>. Texts live in per-assembly <c>Locales/&lt;lang&gt;.json</c>
/// files (flat objects, keys like <c>vmt.row_state.draft</c>). Plural convention for <see cref="N"/>: <c>key.one</c> /
/// <c>key.other</c>, the count is <c>{0}</c>.
/// </summary>
public static class Loc
{
    private static LocCatalog s_catalog = CreateDefault();

    static Loc()
    {
        s_catalog.LanguageChanged += RaiseLanguageChanged;
    }

    private static LocCatalog CreateDefault()
    {
        var c = new LocCatalog();
        c.RegisterAssembly(typeof(Loc).Assembly); // Core's own texts (e.g. core.section.basic)
        return c;
    }

    /// <summary>The catalog behind the facade. Replace it only in tests (the replacement starts without any registered assembly unless it registers them itself).</summary>
    public static LocCatalog Catalog
    {
        get => s_catalog;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var old = s_catalog;
            if (ReferenceEquals(old, value)) return;
            old.LanguageChanged -= RaiseLanguageChanged;
            s_catalog = value;
            value.LanguageChanged += RaiseLanguageChanged;
            RaiseLanguageChanged();
        }
    }

    /// <summary>Raised after <see cref="Language"/> changed (or the catalog was replaced). May be raised on any thread.</summary>
    public static event Action? LanguageChanged;

    private static void RaiseLanguageChanged() => LanguageChanged?.Invoke();

    /// <summary>Current language code; default "zh-CN".</summary>
    public static string Language
    {
        get => s_catalog.Language;
        set => s_catalog.Language = value;
    }

    public static IReadOnlyList<LanguageInfo> AvailableLanguages => s_catalog.AvailableLanguages;

    public static void RegisterAssembly(Assembly assembly) => s_catalog.RegisterAssembly(assembly);

    public static void AddOverrideDirectory(string directory) => s_catalog.AddOverrideDirectory(directory);

    public static string T(string key) => s_catalog.T(key);

    public static string F(string key, params object?[] args) => s_catalog.F(key, args);

    public static string N(string key, long count, params object?[] args) => s_catalog.N(key, count, args);
}
