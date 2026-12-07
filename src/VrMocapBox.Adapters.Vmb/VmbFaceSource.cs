using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// VMB face input: <c>/VMB/Face/Val</c> and <c>/VMB/Face/Head</c> are written into the working frame, which is published when
/// <c>/VMB/Face/End</c> arrives. Unknown entry names are dropped and counted.
/// </summary>
public sealed class VmbFaceSource : VmbSourceBase<FaceFrame>
{
    public const string KindName = "vmb-face";

    public VmbFaceSource(string id, string name, JsonElement settings) : base(id, name, FaceType.Instance) { }

    public override string Kind => KindName;

    protected override string DroppedMessageKey => "vmb.status.unknown_face_entries";

    protected override bool Handles(string address)
        => address is VmbAddresses.FaceVal or VmbAddresses.FaceHead or VmbAddresses.FaceEnd;

    protected override bool Decode(OscMessage m, long nowTicks)
    {
        switch (m.Address)
        {
            case VmbAddresses.FaceVal:
                if (m.Count != 2 || !m.TryGetString(0, out var name) || !m.TryGetFloat(1, out float v) || !float.IsFinite(v)) return false;
                if (!FaceType.TryParse(name, out var key)) { CountDropped(); return true; }
                Store.Working.Set(key, v, nowTicks);
                MarkDirty();
                return true;
            case VmbAddresses.FaceHead:
                if (m.Count != 7 || !TryTransform(m, 0, out var head)) return false;
                Store.Working.SetHead(head, nowTicks);
                MarkDirty();
                return true;
            default: // End
                if (m.Count != 1 || !m.TryGetInt(0, out _)) return false;
                PublishIfDirty();
                return true;
        }
    }
}
