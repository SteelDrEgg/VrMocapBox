using System.Globalization;
using VrMocapBox.Core;

namespace VrMocapBox.Core.Tests;

/// <summary>Tests of <see cref="LocCatalog"/> (own instances, so they do not disturb the process-wide <see cref="Loc"/>).</summary>
public sealed class LocTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vmb-loc-" + Guid.NewGuid().ToString("N"));

    public LocTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Dir(string name)
    {
        string d = Path.Combine(_dir, name);
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Write(string dir, string lang, string json) => File.WriteAllText(Path.Combine(dir, lang + ".json"), json);

    private LocCatalog Make(params (string Lang, string Json)[] files)
    {
        string d = Dir(Guid.NewGuid().ToString("N"));
        foreach (var (lang, json) in files) Write(d, lang, json);
        var c = new LocCatalog();
        c.AddOverrideDirectory(d);
        return c;
    }

    [Fact]
    public void LookupChain_CurrentThenEnUsThenZhCnThenMarker()
    {
        var c = Make(
            ("fr", """{"a":"fr-a"}"""),
            ("en-US", """{"a":"en-a","b":"en-b"}"""),
            ("zh-CN", """{"a":"zh-a","b":"zh-b","c":"zh-c"}"""));
        c.Language = "fr";
        Assert.Equal("fr-a", c.T("a"));
        Assert.Equal("en-b", c.T("b"));
        Assert.Equal("zh-c", c.T("c"));
        Assert.Equal("⟦missing.key⟧", c.T("missing.key"));
        c.Language = "en-US";
        Assert.Equal("en-a", c.T("a"));
        Assert.Equal("zh-c", c.T("c"));
        c.Language = "zh-CN";
        Assert.Equal("zh-a", c.T("a"));
    }

    [Fact]
    public void UnknownLanguageFallsBackToEnglish()
    {
        var c = Make(("en-US", """{"a":"en-a"}"""), ("zh-CN", """{"a":"zh-a"}"""));
        c.Language = "xx-XX";
        Assert.Equal("en-a", c.T("a"));
    }

    [Fact]
    public void F_FormatsWithInvariantCulture()
    {
        var c = Make(("zh-CN", """{"num":"值 {0} / {1}"}"""));
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("值 1234.5 / x", c.F("num", 1234.5, "x"));
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void F_WithBadTemplateReturnsTemplate()
    {
        var c = Make(("zh-CN", """{"bad":"oops {"}"""));
        Assert.Equal("oops {", c.F("bad", 1));
    }

    [Fact]
    public void N_PicksOneOrOtherAndCountIsArgumentZero()
    {
        var c = Make(("en-US", """{"n.one":"{0} item of {1}","n.other":"{0} items of {1}","only":"{0} things"}"""));
        c.Language = "en-US";
        Assert.Equal("1 item of x", c.N("n", 1, "x"));
        Assert.Equal("0 items of x", c.N("n", 0, "x"));
        Assert.Equal("5 items of x", c.N("n", 5, "x"));
        Assert.Equal("7 things", c.N("only", 7)); // falls back to the plain key
        Assert.Equal("⟦nothing⟧", c.N("nothing", 2));
    }

    [Fact]
    public void OverrideDirectoryIsMergedOnTopOfBuiltInTexts()
    {
        var c = new LocCatalog();
        c.RegisterAssembly(typeof(Loc).Assembly);
        string english = Switch(c, "en-US").T("core.section.basic");
        Switch(c, "zh-CN");
        string d = Dir("over");
        Write(d, "zh-CN", """{"core.section.basic":"改过的","extra.key":"新增"}""");
        c.AddOverrideDirectory(d);
        Assert.Equal("改过的", c.T("core.section.basic"));
        Assert.Equal("新增", c.T("extra.key"));
        Assert.Equal(english, Switch(c, "en-US").T("core.section.basic")); // other languages untouched
        // an assembly registered later does not win over the override
        c.RegisterAssembly(typeof(LocTests).Assembly);
        Assert.Equal("改过的", Switch(c, "zh-CN").T("core.section.basic"));
    }

    [Fact]
    public void OverrideDirectoryCanAddANewLanguage_AndIgnoresBrokenFiles()
    {
        var c = new LocCatalog();
        c.RegisterAssembly(typeof(Loc).Assembly);
        string d = Dir("lang");
        Write(d, "de-DE", """{"_language":"Deutsch","core.section.basic":"Grundeinstellungen"}""");
        Write(d, "broken", "{ not json");
        c.AddOverrideDirectory(d);
        c.AddOverrideDirectory(Path.Combine(_dir, "does-not-exist")); // no-op
        c.Language = "de-DE";
        Assert.Equal("Grundeinstellungen", c.T("core.section.basic"));
        Assert.Contains(c.AvailableLanguages, l => l.Code == "de-DE" && l.NativeName == "Deutsch");
    }

    [Fact]
    public void AvailableLanguages_ListsCodeAndNativeName()
    {
        var c = new LocCatalog();
        c.RegisterAssembly(typeof(Loc).Assembly);
        var langs = c.AvailableLanguages;
        // (how NativeName is read from "_language" is covered by the de-DE override test)
        Assert.Contains(langs, l => l.Code == "zh-CN" && l.NativeName != l.Code);
        Assert.Contains(langs, l => l.Code == "en-US" && l.NativeName != l.Code);
    }

    [Fact]
    public void AvailableLanguages_NameFallsBackToCode()
    {
        var c = Make(("xx", """{"a":"b"}"""));
        Assert.Equal(new LanguageInfo("xx", "xx"), Assert.Single(c.AvailableLanguages));
    }

    [Fact]
    public void RegisterAssembly_IsIdempotent()
    {
        var c = new LocCatalog();
        c.RegisterAssembly(typeof(Loc).Assembly);
        int count = c.AvailableLanguages.Count;
        c.RegisterAssembly(typeof(Loc).Assembly);
        Assert.Equal(count, c.AvailableLanguages.Count);
        Assert.DoesNotContain("⟦", c.T("core.section.basic"));
    }

    [Fact]
    public void LanguageChanged_IsRaisedOnlyForRealChanges()
    {
        var c = new LocCatalog();
        int raised = 0;
        c.LanguageChanged += () => raised++;
        c.Language = "en-US";
        c.Language = "en-US";
        c.Language = "zh-CN";
        Assert.Equal(2, raised);
    }

    private static LocCatalog Switch(LocCatalog c, string lang) { c.Language = lang; return c; }
}

[CollectionDefinition("LocFacade", DisableParallelization = true)]
public sealed class LocFacadeCollection;

[Collection("LocFacade")]
public sealed class LocFacadeTests
{
    [Fact]
    public void Facade_ForwardsToTheCatalogAndRaisesLanguageChanged()
    {
        string original = Loc.Language;
        int raised = 0;
        void Handler() => raised++;
        Loc.LanguageChanged += Handler;
        try
        {
            var reference = new LocCatalog();
            reference.RegisterAssembly(typeof(Loc).Assembly);
            Loc.Language = "zh-CN";
            reference.Language = "zh-CN";
            Assert.Equal(reference.T("core.section.basic"), Loc.T("core.section.basic"));
            Loc.Language = "en-US";
            reference.Language = "en-US";
            string english = reference.T("core.section.basic");
            Assert.Equal(english, Loc.T("core.section.basic"));
            Assert.Equal(english, Loc.F("core.section.basic"));
            Assert.Equal(english, Loc.N("core.section.basic", 3));
            Assert.Contains(Loc.AvailableLanguages, l => l.Code == "en-US");
            Assert.True(raised >= 1);
        }
        finally
        {
            Loc.LanguageChanged -= Handler;
            Loc.Language = original;
        }
    }
}
