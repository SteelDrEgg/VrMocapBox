using System.Text.Json.Nodes;
using VrMocapBox.Adapters.Vmt;

namespace VrMocapBox.Adapters.Vmt.Tests;

public sealed class SteamVrSettingsEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vmt-tests-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "config", "steamvr.vrsettings");

    public SteamVrSettingsEditorTests() => Directory.CreateDirectory(Path.Combine(_dir, "config"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private const string Sample = "{\n   \"steamvr\" : {\n      \"requireHmd\" : true,\n      \"other\" : 5,\n      \"activateMultipleDrivers\" : false\n   },\n   \"zzz\" : { \"keep\" : \"me\" },\n   \"aaa\" : [ 1, 2 ]\n}";

    private SteamVrSettingsEditor Ed(bool running = false) => new(File_, () => running);
    private JsonNode Read() => JsonNode.Parse(File.ReadAllText(File_))!;

    [Fact]
    public void ApplyNoHmdPreservesOtherKeysAndOrder()
    {
        File.WriteAllText(File_, Sample);
        Ed().ApplyNoHmd();
        var j = Read();
        Assert.False(j["steamvr"]!["requireHmd"]!.GetValue<bool>());
        Assert.True(j["steamvr"]!["activateMultipleDrivers"]!.GetValue<bool>());
        Assert.Equal(5, j["steamvr"]!["other"]!.GetValue<int>());
        Assert.Equal("me", j["zzz"]!["keep"]!.GetValue<string>());
        Assert.Equal(new[] { "steamvr", "zzz", "aaa" }, j.AsObject().Select(p => p.Key).ToArray());
        Assert.Contains("\n   \"steamvr\"", File.ReadAllText(File_)); // 3-space indentation
    }

    [Fact]
    public void BackupCreatedOnceAndRestoreIsKeyLevel()
    {
        File.WriteAllText(File_, Sample);
        var ed = Ed();
        ed.ApplyNoHmd();
        Assert.True(ed.HasBackup);
        Assert.Equal(Sample, File.ReadAllText(ed.BackupPath));
        ed.ApplyNullHmd();
        Assert.Equal(Sample, File.ReadAllText(ed.BackupPath)); // full snapshot not overwritten
        Assert.True(ed.Restore());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Sample), Read()));
        Assert.False(ed.HasBackup);
        Assert.False(File.Exists(ed.OriginalsPath));
        Assert.False(ed.Restore());
    }

    [Fact]
    public void RestoreKeepsUnrelatedChangesMadeAfterApply()
    {
        File.WriteAllText(File_, Sample);
        var ed = Ed();
        ed.ApplyNullHmd();
        // SteamVR (or the user) changes unrelated things later.
        var j = Read();
        j["steamvr"]!["other"] = 99;
        j["newSection"] = new JsonObject { ["x"] = 1 };
        j["driver_null"]!["serialNumber"] = "Changed";
        File.WriteAllText(File_, j.ToJsonString());
        Assert.True(ed.Restore());
        var r = Read();
        Assert.Equal(99, r["steamvr"]!["other"]!.GetValue<int>());
        Assert.Equal(1, r["newSection"]!["x"]!.GetValue<int>());
        Assert.True(r["steamvr"]!["requireHmd"]!.GetValue<bool>());
        Assert.False(r["steamvr"]!["activateMultipleDrivers"]!.GetValue<bool>());
        Assert.Null(r["steamvr"]!["forcedDriver"]);
        Assert.Null(r["driver_null"]); // section was absent originally and is empty again
    }

    [Fact]
    public void RestoreKeepsDriverNullSectionWhenItHasForeignKeys()
    {
        File.WriteAllText(File_, "{\"driver_null\":{\"serialNumber\":\"Mine\",\"enable\":false}}");
        var ed = Ed();
        ed.ApplyNullHmd();
        Assert.True(ed.Restore());
        var d = Read()["driver_null"]!;
        Assert.False(d["enable"]!.GetValue<bool>());
        Assert.Equal("Mine", d["serialNumber"]!.GetValue<string>());
        Assert.Null(d["modelNumber"]);
        Assert.Null(Read()["steamvr"]);
    }

    [Fact]
    public void SecondApplyDoesNotOverwriteRecordedOriginals()
    {
        File.WriteAllText(File_, Sample);
        var ed = Ed();
        ed.ApplyNoHmd();      // records requireHmd=true, activateMultipleDrivers=false
        ed.ApplyNullHmd();    // activateMultipleDrivers now true in file; must not be re-recorded as true
        Assert.True(ed.Restore());
        Assert.False(Read()["steamvr"]!["activateMultipleDrivers"]!.GetValue<bool>());
    }

    [Fact]
    public void ApplyNullHmdSetsKeysAndKeepsExistingDriverNullValues()
    {
        File.WriteAllText(File_, "{\"driver_null\":{\"serialNumber\":\"Mine\",\"enable\":false}}");
        var ed = Ed();
        ed.ApplyNullHmd();
        var j = Read();
        Assert.Equal("null", j["steamvr"]!["forcedDriver"]!.GetValue<string>());
        Assert.True(j["steamvr"]!["activateMultipleDrivers"]!.GetValue<bool>());
        var d = j["driver_null"]!;
        Assert.True(d["enable"]!.GetValue<bool>());
        Assert.Equal("Mine", d["serialNumber"]!.GetValue<string>());
        Assert.Equal("Null Model Number", d["modelNumber"]!.GetValue<string>());
        Assert.Equal(1280, d["windowWidth"]!.GetValue<int>());
        Assert.Equal(720, d["renderHeight"]!.GetValue<int>());
        Assert.Equal(0.1, d["secondsFromVsyncToPhotons"]!.GetValue<double>(), 6);
        Assert.Equal(60, d["displayFrequency"]!.GetValue<int>());
        var st = ed.ReadState();
        Assert.Equal("null", st.ForcedDriver);
        Assert.True(st.NullDriverEnabled);
        Assert.True(st.ActivateMultipleDrivers);
        Assert.Null(st.RequireHmd);
    }

    [Fact]
    public void MissingFileIsCreatedAndRestoreRemovesIt()
    {
        var ed = Ed();
        Assert.Equal(new SteamVrSettingsState(null, null, null, null), ed.ReadState());
        ed.ApplyNoHmd();
        Assert.False(ed.ReadState().RequireHmd);
        Assert.True(ed.Restore());
        Assert.False(File.Exists(File_));
        Assert.False(File.Exists(ed.BackupPath));
    }

    [Fact]
    public void RefusesWhenSteamVrRunning()
    {
        File.WriteAllText(File_, Sample);
        var ed = Ed(running: true);
        var ex = Assert.Throws<InvalidOperationException>(() => ed.ApplyNoHmd());
        Assert.Contains("SteamVR is running", ex.Message);
        Assert.Throws<InvalidOperationException>(() => ed.ApplyNullHmd());
        Assert.Throws<InvalidOperationException>(() => ed.Restore());
        Assert.Equal(Sample, File.ReadAllText(File_));
        Assert.False(ed.HasBackup);
        _ = ed.ReadState(); // reading is allowed
    }

    [Fact]
    public void FindSettingsFile() =>
        Assert.Equal(Path.Combine("S", "config", "steamvr.vrsettings"), SteamVrSettingsEditor.FindSettingsFile("S"));
}
