using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// VMB pose input: <c>/VMB/Pose/Root</c> and <c>/VMB/Pose/Bone</c> are written into the working frame, which is published when
/// <c>/VMB/Pose/End</c> arrives. Unknown bone names are dropped and counted.
/// </summary>
public sealed class VmbPoseSource : VmbSourceBase<PoseFrame>
{
    public const string KindName = "vmb-pose";

    public VmbPoseSource(string id, string name, JsonElement settings) : base(id, name, PoseType.Instance) { }

    public override string Kind => KindName;

    protected override string DroppedMessageKey => "vmb.status.unknown_bones";

    protected override bool Handles(string address)
        => address is VmbAddresses.PoseRoot or VmbAddresses.PoseBone or VmbAddresses.PoseEnd;

    protected override bool Decode(OscMessage m, long nowTicks)
    {
        switch (m.Address)
        {
            case VmbAddresses.PoseRoot:
                if (m.Count != 7 || !TryTransform(m, 0, out var root)) return false;
                Store.Working.SetRoot(root, nowTicks);
                MarkDirty();
                return true;
            case VmbAddresses.PoseBone:
                if (m.Count != 8 || !m.TryGetString(0, out var name) || !TryTransform(m, 1, out var bone)) return false;
                if (!PoseType.TryParseBone(name, out var humanBone)) { CountDropped(); return true; }
                Store.Working.SetBone(humanBone, bone, nowTicks);
                MarkDirty();
                return true;
            default: // End
                if (m.Count != 1 || !m.TryGetInt(0, out _)) return false;
                PublishIfDirty();
                return true;
        }
    }
}
