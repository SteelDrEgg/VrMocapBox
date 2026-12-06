using System.Text.Json.Nodes;
using VrMocapBox.Adapters.Vmt;

namespace VrMocapBox.Adapters.Vmt.Tests;

public sealed class VmbDriverInstallerTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "vmb-inst-" + Guid.NewGuid().ToString("N"));
    private string Local => Path.Combine(_tmp, "local");
    private string Root => Path.Combine(Local, "VrMocapBox", "driver");
    private string Bundle => Path.Combine(_tmp, "bundle");
    private string Runtime => Path.Combine(_tmp, "SteamVR");
    private string VrPath => Path.Combine(Local, "openvr", "openvrpaths.vrpath");

    public VmbDriverInstallerTests()
    {
        Directory.CreateDirectory(Path.Combine(Local, "openvr"));
        Directory.CreateDirectory(Path.Combine(Runtime, "bin", "win64"));
        File.WriteAllText(Path.Combine(Runtime, "bin", "win64", "vrpathreg.exe"), "");
        WriteBundle("dll-v1");
        WriteVrPaths();
    }

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private void WriteBundle(string dllContent)
    {
        Directory.CreateDirectory(Path.Combine(Bundle, "bin", "win64"));
        File.WriteAllText(Path.Combine(Bundle, "driver.vrdrivermanifest"), "{ // c\n \"alwaysActivate\": true, \"name\": \"vmb\", }");
        File.WriteAllText(Path.Combine(Bundle, "bin", "win64", "driver_vmb.dll"), dllContent);
    }

    private void WriteVrPaths(params string[] drivers)
    {
        var arr = new JsonArray(drivers.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray());
        var o = new JsonObject
        {
            ["config"] = new JsonArray(),
            ["external_drivers"] = arr,
            ["jsonid"] = "vrpathreg",
            ["runtime"] = new JsonArray(Runtime),
            ["version"] = 1,
        };
        File.WriteAllText(VrPath, o.ToJsonString());
    }

    private string MakeDriver(string dir, string name)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "driver.vrdrivermanifest"), $"{{\"name\":\"{name}\"}}");
        return dir;
    }

    private List<string> Registered() => OpenVrPaths.TryRead(VrPath)!.ExternalDrivers.ToList();

    private sealed class FakeReg(string file) : IVrPathReg
    {
        public int Failing; // exit code to return instead of editing
        public bool Lie;    // report success without editing
        public List<string> Calls { get; } = new();

        public VrPathRegResult AddDriver(string dir) => Edit("add", dir, l => { if (!l.Contains(dir)) l.Add(dir); });
        public VrPathRegResult RemoveDriver(string dir) => Edit("remove", dir, l => l.RemoveAll(x => x == dir));

        private VrPathRegResult Edit(string verb, string dir, Action<List<string>> change)
        {
            Calls.Add(verb + " " + dir);
            if (Failing != 0) return new VrPathRegResult(Failing, "boom");
            if (Lie) return new VrPathRegResult(0, "");
            var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            var list = (root["external_drivers"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList() ?? new List<string>();
            change(list);
            root["external_drivers"] = new JsonArray(list.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
            File.WriteAllText(file, root.ToJsonString());
            return new VrPathRegResult(0, "ok");
        }
    }

    private (VmbDriverInstaller inst, FakeReg reg) Make(bool running = false)
    {
        var reg = new FakeReg(VrPath);
        var inst = new VmbDriverInstaller(new VmbDriverInstallerOptions(Local, VrPath, Bundle, reg, () => running));
        return (inst, reg);
    }

    [Fact]
    public void FreshInstallCopiesAndRegisters()
    {
        var (inst, _) = Make();
        Assert.Equal(VmbDriverState.NotInstalled, inst.GetStatus().State);
        var res = inst.Install();
        Assert.True(res.Success, string.Join("|", res.Messages));
        Assert.False(res.RestartRequired);
        var st = inst.GetStatus();
        Assert.Equal(VmbDriverState.Installed, st.State);
        Assert.Equal(Path.Combine(Root, "vmb-" + st.BundleId), st.ExpectedInstallDir);
        Assert.Equal(12, st.BundleId!.Length);
        Assert.True(File.Exists(Path.Combine(st.ExpectedInstallDir!, "bin", "win64", "driver_vmb.dll")));
        Assert.Equal(new[] { st.ExpectedInstallDir! }, Registered());
    }

    [Fact]
    public void ReinstallRepairsHalfDeletedFolderWithLockedDll()
    {
        // Uninstall while Steam still has driver_vmb.dll loaded leaves only the DLL behind.
        var (inst, _) = Make();
        Assert.True(inst.Install().Success);
        string dir = inst.GetStatus().ExpectedInstallDir!;
        Assert.True(inst.Uninstall().Success);
        Directory.CreateDirectory(Path.Combine(dir, "bin", "win64"));
        string dll = Path.Combine(dir, "bin", "win64", "driver_vmb.dll");
        File.WriteAllText(dll, "dll-v1");
        File.WriteAllText(Path.Combine(dir, "stray.txt"), "x");

        using (new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read)) // blocks delete/overwrite
        {
            var res = inst.Install();
            Assert.True(res.Success, string.Join("|", res.Messages));
        }
        Assert.Equal(VmbDriverState.Installed, inst.GetStatus().State);
        Assert.True(File.Exists(Path.Combine(dir, "driver.vrdrivermanifest")));
        Assert.False(File.Exists(Path.Combine(dir, "stray.txt")));
        Assert.Equal(new[] { dir }, Registered());
    }

    [Fact]
    public void SecondInstallIsIdempotent()
    {
        var (inst, reg) = Make(running: true);
        Assert.True(inst.Install().RestartRequired);
        int calls = reg.Calls.Count;
        var res = inst.Install();
        Assert.True(res.Success);
        Assert.False(res.RestartRequired);
        Assert.Equal(calls, reg.Calls.Count);
        Assert.Single(Registered());
    }

    [Fact]
    public void ForeignVmbFolderIsUnregisteredButNotDeleted()
    {
        string dev = MakeDriver(Path.Combine(_tmp, "dev", "vmb"), "vmb");
        string other = MakeDriver(Path.Combine(_tmp, "other"), "someother");
        WriteVrPaths(dev, other);
        var (inst, _) = Make();
        Assert.Equal(VmbDriverState.NeedsUpdate, inst.GetStatus().State);
        var res = inst.Install();
        Assert.True(res.Success);
        Assert.True(Directory.Exists(dev));
        Assert.True(File.Exists(Path.Combine(dev, "driver.vrdrivermanifest")));
        var reg = Registered();
        Assert.DoesNotContain(dev, reg);
        Assert.Contains(other, reg);
        Assert.Equal(2, reg.Count);
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public void NewBundleGetsNewDirAndOldIsRemoved()
    {
        var (inst, _) = Make();
        inst.Install();
        string oldDir = inst.GetStatus().ExpectedInstallDir!;
        WriteBundle("dll-v2");
        Assert.Equal(VmbDriverState.NeedsUpdate, inst.GetStatus().State);
        var res = inst.Install();
        Assert.True(res.Success);
        string newDir = inst.GetStatus().ExpectedInstallDir!;
        Assert.NotEqual(oldDir, newDir);
        Assert.False(Directory.Exists(oldDir));
        Assert.True(Directory.Exists(newDir));
        Assert.Equal(new[] { newDir }, Registered());
        Assert.Equal(VmbDriverState.Installed, inst.GetStatus().State);
        Assert.Empty(res.Leftovers);
    }

    [Fact]
    public void MissingOwnFolderStillCountsAsVmbEntry()
    {
        string ghost = Path.Combine(Root, "vmb-deadbeef0000");
        string foreignGhost = Path.Combine(_tmp, "gone", "vmb");
        WriteVrPaths(ghost, foreignGhost);
        var (inst, _) = Make();
        var st = inst.GetStatus();
        Assert.Single(st.RegisteredVmb);
        Assert.False(st.RegisteredVmb[0].Exists);
        Assert.True(st.RegisteredVmb[0].UnderInstallRoot);
        Assert.True(inst.Install().Success);
        Assert.Contains(foreignGhost, Registered());
        Assert.DoesNotContain(ghost, Registered());
    }

    [Fact]
    public void UninstallUnregistersEverythingVmb()
    {
        string dev = MakeDriver(Path.Combine(_tmp, "dev", "vmb"), "vmb");
        string other = MakeDriver(Path.Combine(_tmp, "other"), "someother");
        WriteVrPaths(other, dev);
        var (inst, _) = Make(running: true);
        inst.Install();
        string dir = inst.GetStatus().ExpectedInstallDir!;
        var res = inst.Uninstall();
        Assert.True(res.Success);
        Assert.True(res.RestartRequired);
        Assert.Equal(new[] { other }, Registered());
        Assert.False(Directory.Exists(dir));
        Assert.True(Directory.Exists(dev));
        Assert.Equal(VmbDriverState.NotInstalled, inst.GetStatus().State);
        Assert.False(inst.Uninstall().RestartRequired);
    }

    [Fact]
    public void SteamVrNotFoundWhenOpenVrPathsMissing()
    {
        File.Delete(VrPath);
        var (inst, reg) = Make();
        Assert.Equal(VmbDriverState.SteamVrNotFound, inst.GetStatus().State);
        var res = inst.Install();
        Assert.False(res.Success);
        Assert.NotEmpty(res.Messages);
        Assert.False(inst.Uninstall().Success);
        Assert.Empty(reg.Calls);
    }

    [Fact]
    public void SteamVrNotFoundWhenNoRuntimeOrVrPathRegMissing()
    {
        File.WriteAllText(VrPath, "{\"external_drivers\":null,\"runtime\":[]}");
        var (inst, _) = Make();
        Assert.Equal(VmbDriverState.SteamVrNotFound, inst.GetStatus().State);
        WriteVrPaths();
        File.Delete(Path.Combine(Runtime, "bin", "win64", "vrpathreg.exe"));
        Assert.Equal(VmbDriverState.SteamVrNotFound, inst.GetStatus().State);
    }

    [Fact]
    public void NullExternalDriversIsNotInstalled()
    {
        File.WriteAllText(VrPath, $"{{\"external_drivers\":null,\"runtime\":[{System.Text.Json.JsonSerializer.Serialize(Runtime)}]}}");
        var (inst, _) = Make();
        Assert.Equal(VmbDriverState.NotInstalled, inst.GetStatus().State);
    }

    [Fact]
    public void BundleMissingIsReported()
    {
        File.Delete(Path.Combine(Bundle, "bin", "win64", "driver_vmb.dll"));
        var (inst, _) = Make();
        Assert.Equal(VmbDriverState.BundleMissing, inst.GetStatus().State);
        Assert.False(inst.Install().Success);
    }

    [Fact]
    public void VrPathRegFailureIsReportedWithOutput()
    {
        var (inst, reg) = Make();
        reg.Failing = 3;
        var res = inst.Install();
        Assert.False(res.Success);
        Assert.Contains(res.Messages, m => m.Contains("boom") && m.Contains('3'));
        Assert.Empty(Registered());
    }

    [Fact]
    public void VrPathRegSilentNoOpIsDetected()
    {
        var (inst, reg) = Make();
        reg.Lie = true;
        var res = inst.Install();
        Assert.False(res.Success);
        Assert.Empty(Registered());
    }

    [Fact]
    public void BundleIdDependsOnContentAndPaths()
    {
        string a = VmbDriverInstaller.ComputeBundleId(Bundle);
        Assert.Equal(a, VmbDriverInstaller.ComputeBundleId(Bundle));
        WriteBundle("other");
        Assert.NotEqual(a, VmbDriverInstaller.ComputeBundleId(Bundle));
    }
}
