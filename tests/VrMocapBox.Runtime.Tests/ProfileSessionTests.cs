using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Runtime.Tests;

public sealed class ProfileSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vmb-session-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IDisposable> _dispose = new();

    public ProfileSessionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var d in _dispose) d.Dispose();
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private (EngineHost Host, ProfileSession Session) Make(bool autosave = true, string? dataDir = null)
    {
        var host = new EngineHost(new RuntimeServices(), ownsServices: true);
        _dispose.Add(host);
        return (host, new ProfileSession(host, new RuntimePaths(dataDir ?? Path.Combine(_dir, "data")), autosave));
    }

    private static void AddEndpoints(EngineHost host)
    {
        var rx = host.AddReceiver("vmc", new ReceiverSettings("VMC :39540", 39540));
        var tx = host.AddTransmitter("vmc", new TransmitterSettings("Warudo", "127.0.0.1", 39539, 60));
        var src = host.AddSource("vmc-pose", "in", J("{}"), rx.Id);
        var o = host.AddOutput("vmc-pose", "out", J("{}"), tx.Id);
        host.Engine.Routes.Apply(o.Id, src.Id, [Fakes.Key("Hips")], ConflictResolution.ReplaceAll);
    }

    [Fact]
    public void LastProfilePathIsInsideTheDataDir()
    {
        var p = new RuntimePaths(@"C:\x");
        Assert.Equal(Path.Combine(@"C:\x", "last.json"), p.LastProfile);
        Assert.EndsWith("VrMocapBox", RuntimePaths.Default.DataDir);
    }

    [Fact]
    public void SaveAsThenOpenRoundTripsAndNamesTheFile()
    {
        var (host, s) = Make();
        AddEndpoints(host);
        Assert.Equal("VrMocapBox - 未命名 *", s.Title);
        Assert.False(s.Save().Ok); // no file yet
        var file = Path.Combine(_dir, "a.json");
        var r = s.SaveAs(file);
        Assert.True(r.Ok);
        Assert.Equal("已保存 " + file, r.Message);
        Assert.Equal(file, s.FilePath);
        Assert.Equal("a.json", s.SuggestedFileName);
        Assert.Equal("VrMocapBox - a.json", s.Title);

        var (host2, s2) = Make();
        var o = s2.Open(file);
        Assert.True(o.Ok);
        Assert.Equal("已打开 " + file, o.Message);
        Assert.Equal(file, s2.FilePath);
        Assert.Single(host2.Engine.Sources);
        Assert.Single(host2.Engine.Outputs);
        Assert.Single(host2.Engine.Routes.GetAllRoutes());
        Assert.Equal("VMC :39540", Assert.Single(host2.Engine.Receivers).Settings.Alias);
        Assert.Equal("Warudo", Assert.Single(host2.Engine.Transmitters).Settings.Alias);
        Assert.Equal("vmc-rx-1", host2.Engine.ReceiverOf("vmc-pose-in-1"));
        Assert.Equal("vmc-tx-1", host2.Engine.TransmitterOf("vmc-pose-out-1"));
        Assert.False(s2.IsDirty);
    }

    [Fact]
    public void FailedOpenKeepsStateAndReportsTheError()
    {
        var (host, s) = Make();
        AddEndpoints(host);
        var bad = Path.Combine(_dir, "bad.json");
        File.WriteAllText(bad, "{ not json");
        var r = s.Open(bad);
        Assert.False(r.Ok);
        Assert.NotEmpty(r.Message!);
        Assert.Null(s.FilePath);
        Assert.Single(host.Engine.Sources);
    }

    [Fact]
    public void FailedSaveReportsStatusTextAndStaysDirty()
    {
        var (host, s) = Make();
        AddEndpoints(host);
        var r = s.SaveAs(Path.Combine(_dir, "missing-dir", "x.json"));
        Assert.False(r.Ok);
        Assert.StartsWith("保存失败: ", r.Message);
        Assert.Null(s.FilePath);
        Assert.True(s.IsDirty);
    }

    [Fact]
    public void DiscardConfirmationOnlyForDirtyNamedFiles()
    {
        var (host, s) = Make();
        Assert.False(s.NeedsDiscardConfirmation);
        AddEndpoints(host);
        Assert.True(s.IsDirty);
        Assert.False(s.NeedsDiscardConfirmation); // unnamed: autosave covers it
        s.SaveAs(Path.Combine(_dir, "a.json"));
        Assert.False(s.NeedsDiscardConfirmation);
        host.AddSource("vmc-pose", "more", J("{}"));
        Assert.True(s.NeedsDiscardConfirmation);
        s.New();
        Assert.False(s.NeedsDiscardConfirmation);
        Assert.Null(s.FilePath);
        Assert.Empty(host.Engine.Sources);
        Assert.False(s.IsDirty);
    }

    [Fact]
    public void AutosaveIsDebouncedAndDrivenByTheTickClock()
    {
        var (host, s) = Make();
        Assert.False(s.Tick(long.MaxValue)); // clean: nothing to do
        AddEndpoints(host);
        long t0 = host.DirtySinceTicks;
        Assert.False(s.Tick(t0 + 100));
        Assert.False(s.Tick(t0 + ProfileSession.AutosaveDelayMs)); // not yet "more than" the delay
        Assert.False(File.Exists(s.Paths.LastProfile));
        Assert.True(s.Tick(t0 + ProfileSession.AutosaveDelayMs + 1));
        Assert.True(File.Exists(s.Paths.LastProfile));
        Assert.False(s.IsDirty); // unnamed working state is clean after autosave
        Assert.False(s.Tick(t0 + 10_000));
    }

    [Fact]
    public void NamedFilesStayDirtyAfterAutosave()
    {
        var (host, s) = Make();
        s.SaveAs(Path.Combine(_dir, "a.json"));
        AddEndpoints(host);
        Assert.True(s.Tick(host.DirtySinceTicks + 2000));
        Assert.True(File.Exists(s.Paths.LastProfile));
        Assert.True(s.IsDirty);
        Assert.EndsWith(" *", s.Title);
    }

    [Fact]
    public void DisabledAutosaveNeverWrites()
    {
        var (host, s) = Make(autosave: false);
        AddEndpoints(host);
        Assert.False(s.Tick(host.DirtySinceTicks + 100_000));
        s.Autosave();
        Assert.False(File.Exists(s.Paths.LastProfile));
        Assert.True(s.IsDirty);
    }

    [Fact]
    public void LastProfileIsLoadedOnStartup()
    {
        var data = Path.Combine(_dir, "data");
        var (host, s) = Make(dataDir: data);
        AddEndpoints(host);
        s.Autosave();
        Assert.False(File.Exists(s.Paths.LastProfile + ".tmp"));

        var (host2, s2) = Make(dataDir: data);
        Assert.Null(s2.Initialize());
        Assert.Single(host2.Engine.Sources);
        Assert.Single(host2.Engine.Routes.GetAllRoutes());
        Assert.True(host2.Engine.IsRunning);
        Assert.Null(s2.FilePath); // last.json is not a named file
    }

    [Fact]
    public void InitializeWithInitialProfileIgnoresLastJson()
    {
        var data = Path.Combine(_dir, "data");
        var (host, s) = Make(dataDir: data);
        AddEndpoints(host);
        s.Autosave();

        var (host2, s2) = Make(dataDir: data);
        Assert.Null(s2.Initialize(new ProfileConfig()));
        Assert.Empty(host2.Engine.Sources);
    }

    [Fact]
    public void BrokenLastJsonGivesAStatusTextAndStillStarts()
    {
        var data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "last.json"), "garbage");
        var (host, s) = Make(dataDir: data);
        var status = s.Initialize();
        Assert.StartsWith("加载上次的配置失败: ", status);
        Assert.True(host.Engine.IsRunning);
    }

    [Fact]
    public void NoLastJsonStartsEmpty()
    {
        var (host, s) = Make();
        Assert.Null(s.Initialize());
        Assert.Empty(host.Engine.Sources);
    }
}
