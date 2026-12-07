using VrMocapBox.Adapters.Vmt;

namespace VrMocapBox.Adapters.Vmt.Tests;

public sealed class VmbDriverDiagnosisTests
{
    private const string Expected = @"C:\Users\me\AppData\Local\VrMocapBox\driver\vmb-abc";

    private static VmbDriverStatus Install(VmbDriverState state, bool running) =>
        new(state, running, "rt", "reg", "bundle", "abc", @"C:\Users\me\AppData\Local\VrMocapBox\driver", Expected, []);

    private static VmbDriverRuntimeStatus Rt(bool alive, string? path = Expected, bool outdated = false) =>
        new() { ListenerOk = true, DriverAlive = alive, DriverVersion = "1.0", InstallPath = alive ? path : null, DriverOutdated = alive && outdated };

    [Fact]
    public void FeedbackListenerFailure_WinsOverEverything()
        => Assert.Equal(VmtProblem.FeedbackUnavailable,
            VmbDriverDiagnosis.Diagnose(Install(VmbDriverState.Installed, true), new VmbDriverRuntimeStatus { ListenerOk = false, ListenerError = "in use" }));

    [Fact]
    public void Alive_FromExpectedLocation_IsFine()
    {
        Assert.Equal(VmtProblem.None, VmbDriverDiagnosis.Diagnose(Install(VmbDriverState.Installed, true), Rt(true)));
        // Unknown install state or unknown path: nothing to compare against.
        Assert.Equal(VmtProblem.None, VmbDriverDiagnosis.Diagnose(null, Rt(true)));
        Assert.Equal(VmtProblem.None, VmbDriverDiagnosis.Diagnose(Install(VmbDriverState.Installed, true), Rt(true, path: null)));
    }

    [Fact]
    public void Alive_FromOtherLocation()
        => Assert.Equal(VmtProblem.OtherLocation, VmbDriverDiagnosis.Diagnose(Install(VmbDriverState.Installed, true), Rt(true, @"C:\elsewhere")));

    [Fact]
    public void Alive_OldDriver_IsOutdated()
        => Assert.Equal(VmtProblem.DriverOutdated, VmbDriverDiagnosis.Diagnose(Install(VmbDriverState.Installed, true), Rt(true, outdated: true)));

    [Fact]
    public void Alive_OtherLocationComesBeforeOutdated()
        => Assert.Equal(VmtProblem.OtherLocation, VmbDriverDiagnosis.Diagnose(Install(VmbDriverState.Installed, true), Rt(true, @"C:\elsewhere", outdated: true)));

    [Fact]
    public void NotAlive_WithoutInstallState_IsChecking()
        => Assert.Equal(VmtProblem.Checking, VmbDriverDiagnosis.Diagnose(null, Rt(false)));

    [Theory]
    [InlineData(VmbDriverState.SteamVrNotFound, VmtProblem.SteamVrNotInstalled)]
    [InlineData(VmbDriverState.BundleMissing, VmtProblem.BundleMissing)]
    [InlineData(VmbDriverState.NotInstalled, VmtProblem.DriverNotInstalled)]
    [InlineData(VmbDriverState.NeedsUpdate, VmtProblem.DriverNeedsUpdate)]
    public void NotAlive_InstallStates(VmbDriverState state, VmtProblem expected)
    {
        // Independent of whether SteamVR runs.
        Assert.Equal(expected, VmbDriverDiagnosis.Diagnose(Install(state, false), Rt(false)));
        Assert.Equal(expected, VmbDriverDiagnosis.Diagnose(Install(state, true), Rt(false), 100));
    }

    [Fact]
    public void Installed_SteamVrNotRunning()
        => Assert.Equal(VmtProblem.SteamVrNotRunning, VmbDriverDiagnosis.Diagnose(Install(VmbDriverState.Installed, false), Rt(false)));

    [Fact]
    public void Installed_Running_NoAlive_IsCheckingWithinGraceThenNoResponse()
    {
        var install = Install(VmbDriverState.Installed, true);
        Assert.Equal(VmtProblem.Checking, VmbDriverDiagnosis.Diagnose(install, Rt(false), 0));
        Assert.Equal(VmtProblem.Checking, VmbDriverDiagnosis.Diagnose(install, Rt(false), VmbDriverUiLogic.AliveGraceSeconds));
        Assert.Equal(VmtProblem.NoResponse, VmbDriverDiagnosis.Diagnose(install, Rt(false), VmbDriverUiLogic.AliveGraceSeconds + 1));
        Assert.Equal(VmtProblem.NoResponse, VmbDriverDiagnosis.Diagnose(install, Rt(false), null));
    }

    [Fact]
    public void Text_IsEmptyForNoneAndChecking_AndFilledForRealProblems()
    {
        var rt = new VmbDriverRuntimeStatus { ListenerOk = false, ListenerError = "in use", InstallPath = @"C:\elsewhere" };
        foreach (var p in Enum.GetValues<VmtProblem>())
        {
            string text = VmbDriverDiagnosis.Text(p, rt);
            if (p is VmtProblem.None or VmtProblem.Checking) Assert.Equal("", text);
            else
            {
                Assert.False(string.IsNullOrWhiteSpace(text), p.ToString());
                Assert.DoesNotContain("vmt.problem.", text); // a missing key would be echoed back
            }
        }
        Assert.Contains("in use", VmbDriverDiagnosis.Text(VmtProblem.FeedbackUnavailable, rt));
    }
}
