using VrMocapBox.Core;
using static VrMocapBox.Core.FaceKey;

namespace VrMocapBox.Adapters.PaperTracker;

/// <summary>How a PaperTracker parameter turns into face entries.</summary>
internal enum PtParamKind
{
    /// <summary>Every key of <see cref="PtParam.Keys"/> gets the value (0..1).</summary>
    Same,
    /// <summary>Gaze component (±1), copied as is.</summary>
    Gaze,
    /// <summary>Openness (0..1, 1 = open): the keys (EyeClosed*) get 1 − v.</summary>
    Open,
}

/// <summary>One recognized parameter name and the face keys it writes.</summary>
internal sealed record PtParam(string Name, PtParamKind Kind, FaceKey[] Keys)
{
    public int Index { get; init; }
}

/// <summary>
/// PaperTracker's raw ("basic") output-extension parameters → Unified Expressions. Only the raw parameters are supported, not the
/// VRCFT v2 / legacy ones PaperTracker derives from them (those lose information: averages, signed differences, EyeLid = open × 0.75 +
/// wide × 0.25). PaperTracker sends one float per OSC address and picks the raw parameters for a parameter JSON whose addresses have no
/// <c>/v2/</c> (<c>vmb_papertracker.json</c>); a parameter is recognized by the last segment of its address only.
/// <para>Face: PaperTracker's ARKit-style names (<c>jawOpen</c>, <c>mouthSmileLeft</c>, …). Eyes and brows: Unified Expressions names,
/// with <c>EyeLid*</c> = openness. Sides are the user's own (not mirrored), checked on a device. Every key is written by exactly one
/// parameter. Recognized but not sent by PaperTracker 8.0: <c>mouthDimple*</c>, <c>mouthStretch*</c> and six tongue shapes. Not mapped:
/// <c>PupilDilation</c> (PaperTracker does not track pupils).</para>
/// </summary>
internal static class PtMapping
{
    public static readonly IReadOnlyList<PtParam> Params = Build();
    private static readonly Dictionary<string, PtParam> ByName = Params.ToDictionary(p => p.Name, StringComparer.Ordinal);

    public static bool TryGet(string name, out PtParam param) => ByName.TryGetValue(name, out param!);

    /// <summary>The parameter name of an OSC address: its last path segment.</summary>
    public static ReadOnlySpan<char> NameOf(string address)
    {
        var s = address.AsSpan();
        int i = s.LastIndexOf('/');
        return i < 0 ? s : s[(i + 1)..];
    }

    /// <summary>
    /// Writes the received parameter values into <paramref name="f"/>. <paramref name="values"/>/<paramref name="stamps"/> are
    /// indexed by <see cref="PtParam.Index"/>; a stamp of 0 = never received.
    /// </summary>
    public static void ToFace(ReadOnlySpan<float> values, ReadOnlySpan<long> stamps, FaceFrame f)
    {
        for (int i = 0; i < Params.Count; i++)
        {
            long ts = stamps[i];
            if (ts == 0) continue;
            var p = Params[i];
            float v = p.Kind switch
            {
                PtParamKind.Gaze => Math.Clamp(values[i], -1f, 1f),
                PtParamKind.Open => 1f - Math.Clamp(values[i], 0f, 1f),
                _ => Math.Clamp(values[i], 0f, 1f),
            };
            foreach (var k in p.Keys) f.Set(k, v, ts);
        }
    }

    private static List<PtParam> Build()
    {
        var list = new List<PtParam>();
        void Same(string name, params FaceKey[] keys) => list.Add(new(name, PtParamKind.Same, keys));
        void Direct(params FaceKey[] keys) { foreach (var k in keys) Same(k.ToString(), k); }
        void Lower(params FaceKey[] keys) { foreach (var k in keys) { var n = k.ToString(); Same(char.ToLowerInvariant(n[0]) + n[1..], k); } }

        // ---- face (ARKit-style names) ----
        Lower(CheekPuffLeft, CheekPuffRight, CheekSuckLeft, CheekSuckRight, JawOpen, JawForward, JawLeft, JawRight, NoseSneerLeft, NoseSneerRight);
        Same("mouthFunnel", LipFunnelUpperLeft, LipFunnelUpperRight, LipFunnelLowerLeft, LipFunnelLowerRight);
        Same("mouthPucker", LipPuckerUpperLeft, LipPuckerUpperRight, LipPuckerLowerLeft, LipPuckerLowerRight);
        Same("mouthLeft", MouthUpperLeft, MouthLowerLeft); Same("mouthRight", MouthUpperRight, MouthLowerRight);
        Same("mouthClose", MouthClosed);
        Same("mouthRollUpper", LipSuckUpperLeft, LipSuckUpperRight); Same("mouthRollLower", LipSuckLowerLeft, LipSuckLowerRight);
        Same("mouthShrugUpper", MouthRaiserUpper); Same("mouthShrugLower", MouthRaiserLower);
        Same("mouthSmileLeft", MouthCornerPullLeft, MouthCornerSlantLeft); Same("mouthSmileRight", MouthCornerPullRight, MouthCornerSlantRight);
        Lower(MouthFrownLeft, MouthFrownRight, MouthDimpleLeft, MouthDimpleRight, MouthUpperUpLeft, MouthUpperUpRight,
            MouthLowerDownLeft, MouthLowerDownRight, MouthPressLeft, MouthPressRight, MouthStretchLeft, MouthStretchRight);
        Lower(TongueOut, TongueUp, TongueDown, TongueLeft, TongueRight, TongueRoll,
            TongueBendDown, TongueCurlUp, TongueSquish, TongueFlat, TongueTwistLeft, TongueTwistRight);

        // ---- eyes and brows (Unified Expressions names) ----
        list.Add(new("EyeLidLeft", PtParamKind.Open, [EyeClosedLeft])); list.Add(new("EyeLidRight", PtParamKind.Open, [EyeClosedRight]));
        foreach (var k in new[] { EyeLeftX, EyeLeftY, EyeRightX, EyeRightY }) list.Add(new(k.ToString(), PtParamKind.Gaze, [k]));
        Direct(EyeWideLeft, EyeWideRight, EyeSquintLeft, EyeSquintRight,
            BrowLowererLeft, BrowLowererRight, BrowInnerUpLeft, BrowInnerUpRight, BrowOuterUpLeft, BrowOuterUpRight);

        return list.Select((p, i) => p with { Index = i }).ToList();
    }
}
