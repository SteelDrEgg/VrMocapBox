using System.Numerics;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// VMB trackers input: <c>/VMB/Tra/Pos</c> and <c>/VMB/Tra/Info</c> are written into the working frame, which is published when
/// <c>/VMB/Tra/End</c> arrives (so a frame split over several packets takes effect together).
/// </summary>
public sealed class VmbTrackerSource : VmbSourceBase<TrackerFrame>
{
    public const string KindName = "vmb-tracker";

    public VmbTrackerSource(string id, string name, JsonElement settings) : base(id, name, TrackerType.Instance) { }

    public override string Kind => KindName;

    protected override string DroppedMessageKey => "vmb.status.dropped_devices";

    protected override bool Handles(string address)
        => address is VmbAddresses.TrackerPos or VmbAddresses.TrackerInfo or VmbAddresses.TrackerEnd;

    protected override bool Decode(OscMessage m, long nowTicks)
    {
        switch (m.Address)
        {
            case VmbAddresses.TrackerPos: return DecodePos(m, nowTicks);
            case VmbAddresses.TrackerInfo: return DecodeInfo(m);
            default: // End
                if (m.Count != 1 || !m.TryGetInt(0, out _)) return false;
                PublishIfDirty();
                return true;
        }
    }

    private bool DecodePos(OscMessage m, long now)
    {
        if (m.Count is not (9 or 15)) return false;
        if (!m.TryGetString(0, out var serial) || serial.Length == 0) return false;
        if (!TryVector(m, 1, out var pos) || !TryQuaternion(m, 4, out var rot)) return false;
        if (!m.TryGetInt(8, out int stateValue) || !Enum.IsDefined((TrackingState)stateValue)) return false;
        Vector3? vel = null, angVel = null;
        if (m.Count == 15)
        {
            if (!TryVector(m, 9, out var v) || !TryVector(m, 12, out var a)) return false;
            vel = v;
            angVel = a;
        }
        var pose = new TrackedPose(pos, rot, vel, angVel, (TrackingState)stateValue);
        if (Store.Working.SetPose(serial, pose, now)) MarkDirty();
        else CountDropped();
        return true;
    }

    private bool DecodeInfo(OscMessage m)
    {
        if (m.Count != 3) return false;
        if (!m.TryGetString(0, out var serial) || serial.Length == 0) return false;
        if (!m.TryGetInt(1, out int cls) || !Enum.IsDefined((DeviceClass)cls)) return false;
        if (!m.TryGetString(2, out var displayName)) return false;
        if (Store.Working.SetInfo(serial, (DeviceClass)cls, displayName.Length == 0 ? null : displayName)) MarkDirty();
        else CountDropped();
        return true;
    }
}
