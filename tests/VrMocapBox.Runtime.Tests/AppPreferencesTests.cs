using System.Globalization;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class AppPreferencesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vmb-prefs-" + Guid.NewGuid().ToString("N")[..8]);
    private AppPreferencesStore Store => new(new RuntimePaths(_dir));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static readonly LanguageInfo[] Available = [new("zh-CN", "简体中文"), new("en-US", "English")];

    [Fact]
    public void MissingFileGivesDefaults()
    {
        var p = Store.Load();
        Assert.Null(p.Language);
        Assert.Null(p.LayoutOrDefault.DetailHeight);
        Assert.Null(p.LayoutOrDefault.SourcesWidthRatio);
    }

    [Fact]
    public void SaveThenLoadRoundTripsAndCreatesTheDirectory()
    {
        var prefs = new AppPreferences("en-US", new LayoutPreferences(312.5, 0.4));
        Assert.True(Store.Save(prefs, out var err), err);
        Assert.True(File.Exists(Path.Combine(_dir, "settings.json")));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        var back = Store.Load();
        Assert.Equal("en-US", back.Language);
        Assert.Equal(312.5, back.LayoutOrDefault.DetailHeight);
        Assert.Equal(0.4, back.LayoutOrDefault.SourcesWidthRatio);
        // overwrite replaces the file
        Assert.True(Store.Save(new AppPreferences(null), out _));
        Assert.Null(Store.Load().Language);
    }

    [Fact]
    public void FileUsesTheDocumentedShape()
    {
        Store.Save(new AppPreferences("zh-CN", new LayoutPreferences(100, null)), out _);
        string json = File.ReadAllText(Path.Combine(_dir, "settings.json"));
        Assert.Contains("\"language\": \"zh-CN\"", json);
        Assert.Contains("\"layout\"", json);
        Assert.Contains("\"detailHeight\": 100", json);
        Assert.Contains("\"sourcesWidthRatio\": null", json);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"language\": 5}")]
    [InlineData("null")]
    public void CorruptFileGivesDefaultsWithoutThrowing(string content)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), content);
        var p = Store.Load();
        Assert.Null(p.Language);
    }

    [Fact]
    public void FirewallNoticeDismissalRoundTripsAndDefaultsToFalse()
    {
        Assert.False(Store.Load().FirewallNoticeDismissed);
        Assert.True(Store.Save(new AppPreferences("zh-CN", FirewallNoticeDismissed: true), out var err), err);
        Assert.Contains("\"firewallNoticeDismissed\": true", File.ReadAllText(Path.Combine(_dir, "settings.json")));
        Assert.True(Store.Load().FirewallNoticeDismissed);
        // older files without the key
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"language":"en-US"}""");
        Assert.False(Store.Load().FirewallNoticeDismissed);
    }

    [Fact]
    public void NonPositiveLayoutValuesAreDropped()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"language":null,"layout":{"detailHeight":-5,"sourcesWidthRatio":0.5}}""");
        var l = Store.Load().LayoutOrDefault;
        Assert.Null(l.DetailHeight);
        Assert.Equal(0.5, l.SourcesWidthRatio);
    }

    [Fact]
    public void SaveFailureIsReportedNotThrown()
    {
        Directory.CreateDirectory(_dir);
        // a directory where the file should be makes File.Replace/Move fail
        Directory.CreateDirectory(Path.Combine(_dir, "settings.json"));
        Assert.False(Store.Save(new AppPreferences("en-US"), out var err));
        Assert.False(string.IsNullOrEmpty(err));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Theory]
    [InlineData("en-US", "zh-CN", "en-US")]   // preferred and available wins over the system language
    [InlineData("zh-CN", "en-US", "zh-CN")]
    [InlineData(null, "zh-CN", "zh-CN")]
    [InlineData(null, "zh-TW", "zh-CN")]
    [InlineData(null, "en-GB", "en-US")]
    [InlineData(null, "de-DE", "en-US")]
    [InlineData("fr-FR", "zh-CN", "zh-CN")]   // preferred but not available
    [InlineData("fr-FR", "de-DE", "en-US")]
    [InlineData("EN-us", "zh-CN", "en-US")]
    public void ResolveLanguage(string? preferred, string culture, string expected)
        => Assert.Equal(expected, AppPreferences.ResolveLanguage(preferred, CultureInfo.GetCultureInfo(culture), Available));
}
