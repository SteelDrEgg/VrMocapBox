using System.Text;
using Valve.VR;

namespace VrMocapBox.Adapters.SteamVR;

/// <summary>
/// Real <see cref="IOpenVrRuntime"/> backed by the vendored Valve OpenVR API. All instances share one process-wide
/// ref-counted OpenVR connection (see <see cref="OpenVrSharedCore"/>); each instance holds at most one reference.
/// </summary>
public sealed class OpenVrRuntime : IOpenVrRuntime
{
    private readonly OpenVrSharedCore _core;
    private readonly TrackedDevicePose_t[] _poseBuffer = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    private readonly StringBuilder _sb = new(256);

    public OpenVrRuntime() : this(OpenVrSharedCore.Default) { }

    internal OpenVrRuntime(OpenVrSharedCore core) => _core = core;

    public int MaxDevices => (int)OpenVR.k_unMaxTrackedDeviceCount;
    public bool IsInitialized => _core.IsHeld(this);

    public bool IsRuntimeInstalled() => _core.IsRuntimeInstalled();

    public bool TryInit(out string error) => _core.Acquire(this, out error);

    public void Shutdown() => _core.Release(this);

    public int GetPoses(Span<RawDevicePose> poses) => _core.GetPoses(this, poses, _poseBuffer);

    public VrDeviceClass GetDeviceClass(int index) => _core.GetDeviceClass(this, index);

    public string GetDeviceString(int index, DeviceStringProperty property) => _core.GetDeviceString(this, index, property, _sb);

    public bool PollEvent(out RuntimeEvent ev) => _core.PollEvent(this, out ev);

    public void AcknowledgeQuit() => _core.AcknowledgeQuit(this);

    public bool TryGetStandingToRawMatrix(out Matrix34 standingToRaw) => _core.TryGetStandingToRawMatrix(this, out standingToRaw);

    public bool TryGetWorkingStandingToRawMatrix(out Matrix34 standingToRaw) => _core.TryGetWorkingStandingToRawMatrix(this, out standingToRaw);
}
