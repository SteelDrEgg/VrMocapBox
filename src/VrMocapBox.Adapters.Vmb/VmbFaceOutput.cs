using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// VMB face output: one <c>/VMB/Face/Val</c> per present scalar (Unified Expressions and eye values), <c>/VMB/Face/Head</c> when the
/// head pose is present, then <c>/VMB/Face/End</c>.
/// </summary>
public sealed class VmbFaceOutput : VmbOutputBase
{
    public const string KindName = "vmb-face";

    public VmbFaceOutput(string id, string name, JsonElement settings) : base(id, name, FaceType.Instance) { }

    public override string Kind => KindName;

    private protected override string EndAddress => VmbAddresses.FaceEnd;

    private protected override int EncodeEntries(Frame frame, IOscSink sink)
    {
        var f = Cast<FaceFrame>(frame);
        int count = 0;
        for (int i = 0; i < FaceType.ScalarCount; i++)
        {
            if (!f.TryGet((FaceKey)i, out float v)) continue;
            Args[0] = OscArg.String(FaceType.EntryNames[i]);
            Args[1] = OscArg.Float(v);
            sink.Add(VmbAddresses.FaceVal, Args.AsSpan(0, 2));
            count++;
        }
        if (f.TryGetHead(out var head))
        {
            SetTransform(0, head);
            sink.Add(VmbAddresses.FaceHead, Args.AsSpan(0, 7));
            count++;
        }
        return count;
    }
}
