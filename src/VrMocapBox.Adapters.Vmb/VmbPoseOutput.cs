using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>VMB pose output: <c>/VMB/Pose/Root</c>, one <c>/VMB/Pose/Bone</c> per present bone, then <c>/VMB/Pose/End</c>.</summary>
public sealed class VmbPoseOutput : VmbOutputBase
{
    public const string KindName = "vmb-pose";

    public VmbPoseOutput(string id, string name, JsonElement settings) : base(id, name, PoseType.Instance) { }

    public override string Kind => KindName;

    private protected override string EndAddress => VmbAddresses.PoseEnd;

    private protected override int EncodeEntries(Frame frame, IOscSink sink)
    {
        var f = Cast<PoseFrame>(frame);
        int count = 0;
        if (f.TryGetRoot(out var root))
        {
            SetTransform(0, root);
            sink.Add(VmbAddresses.PoseRoot, Args.AsSpan(0, 7));
            count++;
        }
        for (int i = 0; i < PoseType.BoneCount; i++)
        {
            var bone = (HumanBone)i;
            if (!f.TryGetBone(bone, out var t)) continue;
            Args[0] = OscArg.String(PoseType.EntryNames[i]);
            SetTransform(1, t);
            sink.Add(VmbAddresses.PoseBone, Args.AsSpan(0, 8));
            count++;
        }
        return count;
    }
}
