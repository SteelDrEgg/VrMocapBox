using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.Vmt.Tests;

public sealed class VmbDriverUiLogicTests
{
    static VmbDriverUiLogicTests() => Loc.RegisterAssembly(typeof(VmbDriverUiLogic).Assembly); // expected texts are looked up before the code runs

    private const string Expected = @"C:\Users\me\AppData\Local\VrMocapBox\driver\vmb-abc";

    private static VmbDriverStatus Install(VmbDriverState state, bool running) =>
        new(state, running, "rt", "reg", "bundle", "abc", @"C:\Users\me\AppData\Local\VrMocapBox\driver", Expected, []);

    private static VmbDriverRuntimeStatus Rt(bool alive, string? path = null, double? since = null) =>
        new() { ListenerOk = true, DriverAlive = alive, DriverVersion = "1.0", InstallPath = path, SecondsSinceAlive = since };

    [Fact]
    public void InstallStateText_CoversAllStates()
    {
        foreach (var s in Enum.GetValues<VmbDriverState>())
            Assert.False(string.IsNullOrEmpty(VmbDriverUiLogic.InstallStateText(s)));
        Assert.Equal(Loc.T("vmt.driver.state.not_installed"), VmbDriverUiLogic.InstallStateText(VmbDriverState.NotInstalled));
    }

    [Fact]
    public void RuntimeText_Variants()
    {
        Assert.Equal(Loc.F("vmt.driver.runtime.running", "1.0"), VmbDriverUiLogic.RuntimeText(Rt(true)));
        Assert.Equal(Loc.T("vmt.driver.runtime.not_running"), VmbDriverUiLogic.RuntimeText(Rt(false)));
        Assert.Equal(Loc.F("vmt.driver.runtime.feedback_unavailable", "boom"), VmbDriverUiLogic.RuntimeText(new VmbDriverRuntimeStatus { ListenerOk = false, ListenerError = "boom" }));
    }

    [Fact]
    public void RoomMatrixText_Variants()
    {
        Assert.Equal(Loc.T("vmt.driver.matrix.openvr"), VmbDriverUiLogic.RoomMatrixText(Rt(true) with { MatrixSource = RoomMatrixSource.OpenVr }));
        Assert.Equal(Loc.T("vmt.driver.matrix.identity"), VmbDriverUiLogic.RoomMatrixText(Rt(true) with { MatrixSource = RoomMatrixSource.Identity }));
        Assert.Equal(Loc.T("vmt.driver.matrix.not_set"), VmbDriverUiLogic.RoomMatrixText(Rt(true) with { DriverRoomMatrix = DriverRoomMatrixState.NotSet }));
        Assert.Equal(Loc.T("vmt.driver.matrix.unknown"), VmbDriverUiLogic.RoomMatrixText(Rt(true)));
    }

    [Fact]
    public void SamePath_IgnoresCaseAndTrailingSeparator()
    {
        Assert.True(VmbDriverUiLogic.SamePath(Expected, Expected.ToUpperInvariant() + @"\"));
        Assert.False(VmbDriverUiLogic.SamePath(Expected, @"C:\other"));
        Assert.False(VmbDriverUiLogic.SamePath(null, Expected));
    }

    [Fact]
    public void Restart_WhenOperationPending()
        => Assert.NotNull(VmbDriverUiLogic.RestartReason(null, Rt(false), true));

    [Fact]
    public void Restart_NotWhenSteamVrNotRunning()
        => Assert.Null(VmbDriverUiLogic.RestartReason(Install(VmbDriverState.Installed, false), Rt(false), false));

    [Fact]
    public void Restart_WhenAliveDriverPathDiffers()
    {
        var inst = Install(VmbDriverState.Installed, true);
        Assert.NotNull(VmbDriverUiLogic.RestartReason(inst, Rt(true, @"C:\old\vmb"), false));
        Assert.Null(VmbDriverUiLogic.RestartReason(inst, Rt(true, Expected.ToLowerInvariant()), false));
        Assert.Null(VmbDriverUiLogic.RestartReason(inst, Rt(true, null), false));
    }

    [Fact]
    public void Restart_WhenInstalledRunningButNoAlive()
    {
        var inst = Install(VmbDriverState.Installed, true);
        Assert.NotNull(VmbDriverUiLogic.RestartReason(inst, Rt(false), false));
        Assert.NotNull(VmbDriverUiLogic.RestartReason(inst, Rt(false, null, 60), false));
        Assert.Null(VmbDriverUiLogic.RestartReason(inst, Rt(false, null, 2), false));
        Assert.Null(VmbDriverUiLogic.RestartReason(Install(VmbDriverState.NotInstalled, true), Rt(false), false));
    }
}
