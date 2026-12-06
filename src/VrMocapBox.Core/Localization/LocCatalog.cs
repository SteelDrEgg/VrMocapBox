using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace VrMocapBox.Core;

/// <summary>A language that has at least one locale file loaded: its code (e.g. "zh-CN") and its own name (the <c>_language</c> key).</summary>
public sealed record LanguageInfo(string Code, string NativeName);

/// <summary>
/// A set of translations: flat <c>key -> text</c> dictionaries per language code. Built-in texts come from embedded
/// <c>Locales/&lt;lang&gt;.json</c> resources (<see cref="RegisterAssembly"/>); override directories
/// (<see cref="AddOverrideDirectory"/>) are merged on top of them. Reads are lock-free (copy-on-write dictionaries).
/// <see cref="Loc"/> holds the process-wide instance; tests can create their own.
/// </summary>
public sealed class LocCatalog
{
    /// <summary>Language used when a key is missing in the current language.</summary>
    public const string FallbackLanguage = "en-US";
    /// <summary>Language of last resort; also the default current language.</summary>
    public const string DefaultLanguage = "zh-CN";
    /// <summary>Key holding the native name of a language inside its locale file.</summary>
    public const string LanguageNameKey = "_language";

    private readonly object _lock = new();
    private readonly HashSet<Assembly> _assemblies = new();
    private volatile Dictionary<string, Dictionary<string, string>> _builtin = new(StringComparer.OrdinalIgnoreCase);
    private volatile Dictionary<string, Dictionary<string, string>> _overrides = new(StringComparer.OrdinalIgnoreCase);
    private volatile string _language = DefaultLanguage;

    /// <summary>Raised (on the calling thread) after <see cref="Language"/> changed to a different value.</summary>
    public event Action? LanguageChanged;

    /// <summary>Current language code, e.g. "zh-CN" or "en-US". Default "zh-CN".</summary>
    public string Language
    {
        get => _language;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (string.Equals(_language, value, StringComparison.Ordinal)) return;
            _language = value;
            LanguageChanged?.Invoke();
        }
    }

    /// <summary>Languages that have loaded texts, ordered by code.</summary>
    public IReadOnlyList<LanguageInfo> AvailableLanguages
    {
        get
        {
            var codes = new SortedSet<string>(_builtin.Keys.Concat(_overrides.Keys), StringComparer.OrdinalIgnoreCase);
            var list = new List<LanguageInfo>();
            foreach (var code in codes)
            {
                string name = TryGetIn(code, LanguageNameKey, out var n) && n.Length > 0 ? n : code;
                list.Add(new LanguageInfo(code, name));
            }
            return list;
        }
    }

    /// <summary>
    /// Loads all embedded resources named <c>Locales/&lt;lang&gt;.json</c> of <paramref name="assembly"/>. Calling it again for the
    /// same assembly does nothing. Later registrations win over earlier ones for the same key.
    /// </summary>
    public void RegisterAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        lock (_lock)
        {
            if (!_assemblies.Add(assembly)) return;
            var parsed = new List<(string Lang, Dictionary<string, string> Texts)>();
            foreach (var res in assembly.GetManifestResourceNames())
            {
                if (!res.StartsWith("Locales/", StringComparison.Ordinal) || !res.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                string lang = res["Locales/".Length..^".json".Length];
                if (lang.Length == 0) continue;
                using var stream = assembly.GetManifestResourceStream(res);
                if (stream is null) continue;
                parsed.Add((lang, ParseFlat(stream)));
            }
            _builtin = Merge(_builtin, parsed);
        }
    }

    /// <summary>
    /// Loads every <c>*.json</c> file of <paramref name="directory"/> (file name without extension = language code) and merges it
    /// on top of the built-in texts. A missing directory is ignored; unreadable or malformed files are skipped.
    /// </summary>
    public void AddOverrideDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory)) return;
        var parsed = new List<(string Lang, Dictionary<string, string> Texts)>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var stream = File.OpenRead(file);
                parsed.Add((Path.GetFileNameWithoutExtension(file), ParseFlat(stream)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        lock (_lock) _overrides = Merge(_overrides, parsed);
    }

    /// <summary>Text of <paramref name="key"/> in the current language (fallback chain: current, en-US, zh-CN, then <c>⟦key⟧</c>).</summary>
    public string T(string key) => TryGet(key, out var text) ? text : Missing(key);

    /// <summary>Like <see cref="T"/> but formats the text with <see cref="CultureInfo.InvariantCulture"/>. Placeholders are <c>{0}</c>, <c>{1}</c>…</summary>
    public string F(string key, params object?[] args) => Format(T(key), args);

    /// <summary>
    /// Plural form: looks up <c>key.one</c> when <paramref name="count"/> is 1, <c>key.other</c> otherwise, falling back to
    /// <c>key</c> itself. <paramref name="count"/> is always argument <c>{0}</c>; <paramref name="args"/> follow as <c>{1}</c>, <c>{2}</c>…
    /// </summary>
    public string N(string key, long count, params object?[] args)
    {
        string suffixed = key + (count == 1 ? ".one" : ".other");
        string text = TryGet(suffixed, out var t) ? t : TryGet(key, out t) ? t : Missing(key);
        var all = new object?[args.Length + 1];
        all[0] = count;
        Array.Copy(args, 0, all, 1, args.Length);
        return Format(text, all);
    }

    /// <summary>True when the key exists in the current language or one of the fallback languages.</summary>
    public bool TryGet(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? text)
    {
        string current = _language;
        if (TryGetIn(current, key, out text)) return true;
        if (!string.Equals(current, FallbackLanguage, StringComparison.OrdinalIgnoreCase) && TryGetIn(FallbackLanguage, key, out text)) return true;
        if (!string.Equals(current, DefaultLanguage, StringComparison.OrdinalIgnoreCase) && TryGetIn(DefaultLanguage, key, out text)) return true;
        text = null;
        return false;
    }

    private bool TryGetIn(string lang, string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? text)
    {
        if (_overrides.TryGetValue(lang, out var o) && o.TryGetValue(key, out text)) return true;
        if (_builtin.TryGetValue(lang, out var b) && b.TryGetValue(key, out text)) return true;
        text = null;
        return false;
    }

    private static string Missing(string key) => "⟦" + key + "⟧";

    private static string Format(string template, object?[] args)
    {
        try { return string.Format(CultureInfo.InvariantCulture, template, args); }
        catch (FormatException) { return template; }
    }

    /// <summary>Parses a flat JSON object; non-string values are ignored.</summary>
    private static Dictionary<string, string> ParseFlat(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return dict;
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String) dict[p.Name] = p.Value.GetString()!;
        return dict;
    }

    /// <summary>Returns a copy of <paramref name="current"/> with <paramref name="add"/> merged in (later entries win).</summary>
    private static Dictionary<string, Dictionary<string, string>> Merge(
        Dictionary<string, Dictionary<string, string>> current, List<(string Lang, Dictionary<string, string> Texts)> add)
    {
        var copy = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (lang, texts) in current) copy[lang] = texts;
        foreach (var (lang, texts) in add)
        {
            var merged = copy.TryGetValue(lang, out var existing) ? new Dictionary<string, string>(existing, StringComparer.Ordinal) : new(StringComparer.Ordinal);
            foreach (var (k, v) in texts) merged[k] = v;
            copy[lang] = merged;
        }
        return copy;
    }
}
