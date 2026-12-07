using VrMocapBox.Core;

namespace VrMocapBox.Runtime.Tests;

/// <summary>Every <c>samples/*.json</c> is a valid profile of the current model: it builds without warnings and round-trips.</summary>
public class SamplesTests
{
    private static readonly string SamplesDir = Path.Combine(FindRepoRoot(), "samples");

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

    public static IEnumerable<object[]> Samples()
        => Directory.EnumerateFiles(SamplesDir, "*.json").OrderBy(f => f, StringComparer.Ordinal).Select(f => new object[] { Path.GetFileName(f) });

    [Fact]
    public void SamplesExist()
        => Assert.Equal(["merge.json", "passthrough.json", "steamvr-to-vmc.json", "vmb-bridge.json", "vmc-to-vmt.json"],
            Samples().Select(s => (string)s[0]));

    [Theory]
    [MemberData(nameof(Samples))]
    public void SampleLoadsWithoutWarnings(string file)
    {
        var config = ProfileSerializer.Deserialize(File.ReadAllText(Path.Combine(SamplesDir, file)));
        using var services = new RuntimeServices();
        using var host = new EngineHost(services);
        host.Load(config);
        Assert.Empty(host.LoadWarnings);
        Assert.NotEmpty(host.Engine.Sources);
        Assert.NotEmpty(host.Engine.Outputs);
        // every protocol endpoint is attached to a transceiver
        foreach (var s in host.Engine.Sources.Where(s => s.ProtocolId is not null)) Assert.NotNull(host.Engine.ReceiverOf(s.Id));
        foreach (var o in host.Engine.Outputs.Where(o => o.ProtocolId is not null)) Assert.NotNull(host.Engine.TransmitterOf(o.Id));
        // capturing the loaded engine gives the same profile content back
        var back = host.Capture();
        Assert.Equal(config.Receivers.Count, back.Receivers.Count);
        Assert.Equal(config.Transmitters.Count, back.Transmitters.Count);
        Assert.Equal(config.Sources.Select(e => e.Id), back.Sources.Select(e => e.Id));
        Assert.Equal(config.Routes.Count, back.Routes.Count);
    }
}
