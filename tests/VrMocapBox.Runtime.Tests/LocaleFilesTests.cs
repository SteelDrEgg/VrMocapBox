using System.Text.Json;
using System.Text.RegularExpressions;

namespace VrMocapBox.Runtime.Tests;

/// <summary>
/// Consistency of the locale files under <c>src/*/Locales</c>: zh-CN and en-US define the same keys, and every literal key
/// used in source (<c>L.T/F/N</c>, <c>Loc.T/F/N</c>, field descriptors, <c>{l:Tr key}</c> in XAML) exists.
/// </summary>
public class LocaleFilesTests
{
    private static readonly string[] Languages = ["zh-CN", "en-US"];
    private static readonly string SrcDir = Path.Combine(FindRepoRoot(), "src");

    private sealed record Project(string Name, string Dir, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Locales)
    {
        public bool HasLocales => Locales.Count > 0;
        public IReadOnlyDictionary<string, string> ZhCn => Locales["zh-CN"];
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VrMocapBox.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("VrMocapBox.slnx not found above " + AppContext.BaseDirectory);
    }

    private static IReadOnlyList<Project> LoadProjects()
    {
        var list = new List<Project>();
        foreach (var dir in Directory.EnumerateDirectories(SrcDir).OrderBy(d => d, StringComparer.Ordinal))
        {
            var locales = new Dictionary<string, IReadOnlyDictionary<string, string>>();
            string folder = Path.Combine(dir, "Locales");
            if (Directory.Exists(folder))
                foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
                    locales[Path.GetFileNameWithoutExtension(file)] = ReadFlat(file);
            list.Add(new Project(Path.GetFileName(dir), dir, locales));
        }
        return list;
    }

    private static Dictionary<string, string> ReadFlat(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            Assert.True(p.Value.ValueKind == JsonValueKind.String, $"{file}: value of '{p.Name}' is not a string");
            Assert.True(d.TryAdd(p.Name, p.Value.GetString()!), $"{file}: duplicate key '{p.Name}'");
        }
        return d;
    }

    private static IEnumerable<string> SourceFiles(Project p, string pattern)
        => Directory.EnumerateFiles(p.Dir, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj" or "OpenVR"));

    private static readonly IReadOnlyList<Project> Projects = LoadProjects();

    [Fact]
    public void EveryLocaleFolderHasBothLanguagesWithIdenticalKeys()
    {
        var problems = new List<string>();
        foreach (var p in Projects.Where(p => p.HasLocales))
        {
            foreach (var lang in Languages)
            {
                if (!p.Locales.TryGetValue(lang, out var texts)) { problems.Add($"{p.Name}: missing {lang}.json"); continue; }
                if (!texts.ContainsKey("_language")) problems.Add($"{p.Name}/{lang}: missing _language");
                foreach (var kv in texts.Where(kv => kv.Value.Length == 0)) problems.Add($"{p.Name}/{lang}: empty text for '{kv.Key}'");
            }
            if (problems.Count > 0 && !(p.Locales.ContainsKey("zh-CN") && p.Locales.ContainsKey("en-US"))) continue;
            var zh = p.Locales["zh-CN"].Keys.ToHashSet();
            var en = p.Locales["en-US"].Keys.ToHashSet();
            foreach (var k in zh.Except(en).OrderBy(k => k, StringComparer.Ordinal)) problems.Add($"{p.Name}: '{k}' is in zh-CN but not in en-US");
            foreach (var k in en.Except(zh).OrderBy(k => k, StringComparer.Ordinal)) problems.Add($"{p.Name}: '{k}' is in en-US but not in zh-CN");
        }
        AssertNone(problems);
    }

    [Fact]
    public void KeysFollowTheNamingConvention()
    {
        var rx = new Regex("^(_language|[a-z][a-z0-9_]*(\\.[a-z0-9_]+)+)$");
        AssertNone(Projects.Where(p => p.HasLocales).SelectMany(p => p.Locales.SelectMany(l =>
            l.Value.Keys.Where(k => !rx.IsMatch(k)).Select(k => $"{p.Name}/{l.Key}: bad key '{k}'"))).ToList());
    }

    [Fact]
    public void PlaceholdersMatchBetweenLanguages()
    {
        var problems = new List<string>();
        foreach (var p in Projects.Where(p => p.Locales.ContainsKey("zh-CN") && p.Locales.ContainsKey("en-US")))
            foreach (var (key, zh) in p.Locales["zh-CN"])
                if (p.Locales["en-US"].TryGetValue(key, out var en) && Placeholders(zh) != Placeholders(en))
                    problems.Add($"{p.Name}: '{key}' uses different placeholders in zh-CN ({Placeholders(zh)}) and en-US ({Placeholders(en)})");
        AssertNone(problems);
    }

    private static string Placeholders(string text)
        => string.Join(",", Regex.Matches(text, @"\{(\d+)(?:[:,][^}]*)?\}").Select(m => m.Groups[1].Value).Distinct().OrderBy(s => s, StringComparer.Ordinal));

    // L.T("key") / Loc.F("key", ...) / L.N("key", ...)
    private static readonly Regex CallRx = new(@"\b(?:L|Loc)\.(?<fn>T|F|N)\(\s*""(?<key>[^""]+)""", RegexOptions.Compiled);
    // Key-shaped literals in the descriptor/presentation files that hand keys around instead of calling L.T directly
    // (EndpointField label/section/hint keys, EndpointChoice label keys, VmtUiLogic.TypeOptionKey).
    private static readonly Regex DescriptorRx = new(@"""((?:core|vmc|vmb|osctransport|steamvr|vmt|runtime|cli|app)\.[a-z0-9_]+(?:\.[a-z0-9_]+)*)""", RegexOptions.Compiled);
    private static readonly Regex XamlRx = new(@"\{(?:\w+):Tr\s+(?:Key=)?(?<key>[a-z][a-z0-9_.]*)", RegexOptions.Compiled);

    [Fact]
    public void EveryLiteralKeyUsedInSourceExists()
    {
        var union = Projects.SelectMany(p => p.Locales.TryGetValue("zh-CN", out var zh) ? zh.Keys : []).ToHashSet(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var p in Projects)
        {
            string? ownPrefix = p.HasLocales && p.Locales.ContainsKey("zh-CN")
                ? p.ZhCn.Keys.Where(k => k != "_language").Select(k => k[..k.IndexOf('.')]).FirstOrDefault() : null;

            bool Exists(string key, bool plural)
            {
                bool Has(IEnumerable<string> keys) => keys.Contains(key) || plural && keys.Contains(key + ".one") && keys.Contains(key + ".other");
                if (p.HasLocales && p.Locales.ContainsKey("zh-CN") && Has(p.ZhCn.Keys)) return true;
                bool foreign = ownPrefix is null || !key.StartsWith(ownPrefix + ".", StringComparison.Ordinal);
                return foreign && Has(union);
            }

            foreach (var file in SourceFiles(p, "*.cs"))
            {
                string text = File.ReadAllText(file);
                string rel = Path.GetRelativePath(SrcDir, file);
                foreach (Match m in CallRx.Matches(text))
                {
                    bool plural = m.Groups["fn"].Value == "N";
                    string key = m.Groups["key"].Value;
                    if (!Exists(key, plural)) problems.Add($"{rel}: unknown key '{key}'");
                }
                string name = Path.GetFileName(file);
                if (name.EndsWith("AdapterFactory.cs", StringComparison.Ordinal) || name.EndsWith("UiLogic.cs", StringComparison.Ordinal))
                    foreach (Match m in DescriptorRx.Matches(text))
                        if (!Exists(m.Groups[1].Value, false)) problems.Add($"{rel}: unknown key '{m.Groups[1].Value}'");
            }
            foreach (var file in SourceFiles(p, "*.axaml"))
                foreach (Match m in XamlRx.Matches(File.ReadAllText(file)))
                    if (!union.Contains(m.Groups["key"].Value) && !(p.HasLocales && p.ZhCn.ContainsKey(m.Groups["key"].Value)))
                        problems.Add($"{Path.GetRelativePath(SrcDir, file)}: unknown key '{m.Groups["key"].Value}'");
        }
        AssertNone(problems);
    }

    [Fact]
    public void EveryProjectWithLocaleFilesEmbedsThemAndHasAnLClass()
    {
        var problems = new List<string>();
        foreach (var p in Projects.Where(p => p.HasLocales))
        {
            string csproj = File.ReadAllText(Directory.EnumerateFiles(p.Dir, "*.csproj").Single());
            if (!csproj.Contains("Locales/%(Filename)%(Extension)", StringComparison.Ordinal)) problems.Add($"{p.Name}: Locales not embedded with LogicalName");
            if (!File.Exists(Path.Combine(p.Dir, "L.cs")) && !File.Exists(Path.Combine(p.Dir, "Localization", "L.cs"))) problems.Add($"{p.Name}: no L.cs");
        }
        AssertNone(problems);
    }

    // Fake / sample data that is deliberately Chinese (screenshot data, the smoke profile and the smoke checks of the zh-CN texts).
    private static readonly string[] CjkAllowlist = [Path.Combine("Services", "ScreenshotMode.cs"), "App.axaml.cs"];

    private static readonly Regex CjkRx = new(@"[　-〿㐀-䶿一-鿿＀-￯]", RegexOptions.Compiled);

    [Fact]
    public void AppSourcesHaveNoChineseTextOutsideCommentsAndAllowlist()
    {
        string appDir = Path.Combine(SrcDir, "VrMocapBox.App");
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(appDir, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal))
                                 && !f.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj")))
        {
            string rel = Path.GetRelativePath(appDir, file);
            if (CjkAllowlist.Contains(rel)) continue;
            string text = File.ReadAllText(file);
            string code = rel.EndsWith(".cs", StringComparison.Ordinal) ? StripCSharpComments(text) : Regex.Replace(text, "<!--.*?-->", "", RegexOptions.Singleline);
            int line = 1;
            foreach (var l in code.Split('\n'))
            {
                if (CjkRx.IsMatch(l)) problems.Add($"{rel}:{line}: Chinese text outside a comment (use a locale key): {l.Trim()}");
                line++;
            }
        }
        AssertNone(problems);
    }

    /// <summary>Removes // and /* */ comments (line breaks are kept); string and char literals are respected.</summary>
    private static string StripCSharpComments(string src)
    {
        var sb = new System.Text.StringBuilder(src.Length);
        int i = 0;
        while (i < src.Length)
        {
            char c = src[i], n = i + 1 < src.Length ? src[i + 1] : '\0';
            if (c == '/' && n == '/') { while (i < src.Length && src[i] != '\n') i++; continue; }
            if (c == '/' && n == '*')
            {
                i += 2;
                while (i + 1 < src.Length && !(src[i] == '*' && src[i + 1] == '/')) { if (src[i] == '\n') sb.Append('\n'); i++; }
                i += 2;
                continue;
            }
            if (c == '"' && string.CompareOrdinal(src, i, "\"\"\"", 0, 3) == 0) // raw string literal
            {
                int end = src.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                end = end < 0 ? src.Length : end + 3;
                sb.Append(src, i, end - i);
                i = end;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                bool verbatim = c == '"' && i > 0 && (src[i - 1] == '@' || i > 1 && src[i - 1] == '$' && src[i - 2] == '@');
                sb.Append(c);
                i++;
                while (i < src.Length)
                {
                    char d = src[i];
                    if (!verbatim && d == '\\' && i + 1 < src.Length) { sb.Append(d).Append(src[i + 1]); i += 2; continue; }
                    if (verbatim && d == '"' && i + 1 < src.Length && src[i + 1] == '"') { sb.Append("\"\""); i += 2; continue; }
                    sb.Append(d);
                    i++;
                    if (d == c) break;
                }
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static void AssertNone(List<string> problems)
        => Assert.True(problems.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, problems));
}
