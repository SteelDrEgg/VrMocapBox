using VrMocapBox.Core;
using static VrMocapBox.Core.FaceKey;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Spelling of the ARKit names on the wire.</summary>
public enum PerfectSyncNaming
{
    /// <summary>PascalCase (<c>EyeBlinkLeft</c>): the clip names of most Perfect Sync models (HANA_Tool) and VMC senders.</summary>
    Unity,
    /// <summary>lowerCamelCase (<c>eyeBlinkLeft</c>): Apple's ARKit names.</summary>
    Apple,
}

/// <summary>
/// Perfect Sync over VMC: the 52 ARKit blendshapes as <c>/VMC/Ext/Blend/Val</c> names ↔ Unified Expressions. The correspondence follows
/// the one VRCFaceTracking uses for ARKit sources (Apache 2.0). Input: each ARKit shape sets all its UE keys. Output: each ARKit shape is
/// the average of its UE keys that are present (skipped when none is), so ARKit → UE → ARKit is lossless. Blink and gaze are eye values.
/// </summary>
public static class PerfectSync
{
    /// <summary>ARKit shapes with plain UE keys, in Apple spelling.</summary>
    internal static readonly IReadOnlyList<(string Arkit, FaceKey[] Ue)> Shapes =
    [
        ("eyeSquintLeft", [EyeSquintLeft]), ("eyeSquintRight", [EyeSquintRight]),
        ("eyeWideLeft", [EyeWideLeft]), ("eyeWideRight", [EyeWideRight]),

        ("browDownLeft", [BrowLowererLeft, BrowPinchLeft]), ("browDownRight", [BrowLowererRight, BrowPinchRight]),
        ("browInnerUp", [BrowInnerUpLeft, BrowInnerUpRight]),
        ("browOuterUpLeft", [BrowOuterUpLeft]), ("browOuterUpRight", [BrowOuterUpRight]),

        ("noseSneerLeft", [NoseSneerLeft]), ("noseSneerRight", [NoseSneerRight]),
        ("cheekPuff", [CheekPuffLeft, CheekPuffRight]),
        ("cheekSquintLeft", [CheekSquintLeft]), ("cheekSquintRight", [CheekSquintRight]),

        ("jawOpen", [JawOpen]), ("jawForward", [JawForward]), ("jawLeft", [JawLeft]), ("jawRight", [JawRight]),
        ("mouthClose", [MouthClosed]),

        ("mouthFunnel", [LipFunnelUpperLeft, LipFunnelUpperRight, LipFunnelLowerLeft, LipFunnelLowerRight]),
        ("mouthPucker", [LipPuckerUpperLeft, LipPuckerUpperRight, LipPuckerLowerLeft, LipPuckerLowerRight]),
        ("mouthRollUpper", [LipSuckUpperLeft, LipSuckUpperRight]),
        ("mouthRollLower", [LipSuckLowerLeft, LipSuckLowerRight]),
        ("mouthShrugUpper", [MouthRaiserUpper]), ("mouthShrugLower", [MouthRaiserLower]),

        ("mouthLeft", [MouthUpperLeft, MouthLowerLeft]), ("mouthRight", [MouthUpperRight, MouthLowerRight]),
        ("mouthSmileLeft", [MouthCornerPullLeft, MouthCornerSlantLeft]), ("mouthSmileRight", [MouthCornerPullRight, MouthCornerSlantRight]),
        ("mouthFrownLeft", [MouthFrownLeft]), ("mouthFrownRight", [MouthFrownRight]),
        ("mouthDimpleLeft", [MouthDimpleLeft]), ("mouthDimpleRight", [MouthDimpleRight]),
        ("mouthStretchLeft", [MouthStretchLeft]), ("mouthStretchRight", [MouthStretchRight]),
        ("mouthPressLeft", [MouthPressLeft]), ("mouthPressRight", [MouthPressRight]),
        ("mouthUpperUpLeft", [MouthUpperUpLeft]), ("mouthUpperUpRight", [MouthUpperUpRight]),
        ("mouthLowerDownLeft", [MouthLowerDownLeft]), ("mouthLowerDownRight", [MouthLowerDownRight]),

        ("tongueOut", [TongueOut]),
    ];

    // Eye shapes: indexes after Shapes.
    private const string BlinkL = "eyeBlinkLeft", BlinkR = "eyeBlinkRight";
    private const string InL = "eyeLookInLeft", OutL = "eyeLookOutLeft", UpL = "eyeLookUpLeft", DownL = "eyeLookDownLeft";
    private const string InR = "eyeLookInRight", OutR = "eyeLookOutRight", UpR = "eyeLookUpRight", DownR = "eyeLookDownRight";

    /// <summary>All 52 ARKit names in Apple spelling; an index into this list is a shape index.</summary>
    public static IReadOnlyList<string> Names { get; } =
        [.. Shapes.Select(s => s.Arkit), BlinkL, BlinkR, InL, OutL, UpL, DownL, InR, OutR, UpR, DownR];

    public static int Count => Names.Count;

    private static readonly string[] UnityNames = Names.Select(n => char.ToUpperInvariant(n[0]) + n[1..]).ToArray();
    private static readonly Dictionary<string, int> Index = Names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.OrdinalIgnoreCase);
    private static readonly int IBlinkL = Index[BlinkL], IBlinkR = Index[BlinkR];
    private static readonly int IInL = Index[InL], IOutL = Index[OutL], IUpL = Index[UpL], IDownL = Index[DownL];
    private static readonly int IInR = Index[InR], IOutR = Index[OutR], IUpR = Index[UpR], IDownR = Index[DownR];

    /// <summary>Gaze angle (degrees) of a full <c>eyeLook*</c> weight (1.0). An assumption: the senders do not document it.</summary>
    public const float EyeMaxDegrees = 30f;

    /// <summary>The wire name of shape <paramref name="index"/>.</summary>
    public static string NameOf(int index, PerfectSyncNaming naming) => naming == PerfectSyncNaming.Unity ? UnityNames[index] : Names[index];

    /// <summary>Shape index of a received name; case is ignored, so both spellings match.</summary>
    public static bool TryIndex(string name, out int index) => Index.TryGetValue(name, out index);

    /// <summary>Writes the present shapes (<paramref name="present"/>[i] → <paramref name="values"/>[i]) into <paramref name="f"/>.</summary>
    public static void ToFace(ReadOnlySpan<float> values, ReadOnlySpan<bool> present, FaceFrame f, long ts)
    {
        for (int i = 0; i < Shapes.Count; i++)
            if (present[i])
                foreach (var k in Shapes[i].Ue) f.Set(k, values[i], ts);

        if (present[IBlinkL]) f.Set(EyeClosedLeft, values[IBlinkL], ts);
        if (present[IBlinkR]) f.Set(EyeClosedRight, values[IBlinkR], ts);

        // Positive X = looking to the right, positive Y = up. The left eye looks right when it looks in (toward the nose).
        if (Axis(values, present, IInL, IOutL) is float lx) f.Set(EyeLeftX, GazeFromAxis(lx), ts);
        if (Axis(values, present, IUpL, IDownL) is float ly) f.Set(EyeLeftY, GazeFromAxis(ly), ts);
        if (Axis(values, present, IOutR, IInR) is float rx) f.Set(EyeRightX, GazeFromAxis(rx), ts);
        if (Axis(values, present, IUpR, IDownR) is float ry) f.Set(EyeRightY, GazeFromAxis(ry), ts);
    }

    /// <summary>
    /// Fills <paramref name="values"/>/<paramref name="present"/> (cleared first, length <see cref="Count"/>) from the present entries of
    /// <paramref name="f"/>. Returns the number of shapes written.
    /// </summary>
    public static int FromFace(FaceFrame f, Span<float> values, Span<bool> present)
    {
        values.Clear();
        present.Clear();
        for (int i = 0; i < Shapes.Count; i++)
        {
            float sum = 0;
            int n = 0;
            foreach (var k in Shapes[i].Ue)
                if (f.TryGet(k, out float v)) { sum += v; n++; }
            if (n > 0) { values[i] = sum / n; present[i] = true; }
        }

        if (f.TryGet(EyeClosedLeft, out float bl)) { values[IBlinkL] = bl; present[IBlinkL] = true; }
        if (f.TryGet(EyeClosedRight, out float br)) { values[IBlinkR] = br; present[IBlinkR] = true; }

        if (f.TryGet(EyeLeftX, out float lx)) SplitAxis(values, present, AxisFromGaze(lx), IInL, IOutL);
        if (f.TryGet(EyeLeftY, out float ly)) SplitAxis(values, present, AxisFromGaze(ly), IUpL, IDownL);
        if (f.TryGet(EyeRightX, out float rx)) SplitAxis(values, present, AxisFromGaze(rx), IOutR, IInR);
        if (f.TryGet(EyeRightY, out float ry)) SplitAxis(values, present, AxisFromGaze(ry), IUpR, IDownR);

        int count = 0;
        foreach (bool b in present) if (b) count++;
        return count;
    }

    /// <summary><c>eyeLook*</c> axis (−1..1, a weight difference) → face gaze (tangent of the angle, as VRCFT Gaze).</summary>
    internal static float GazeFromAxis(float axis) => (float)Math.Tan(axis * EyeMaxDegrees * Math.PI / 180);

    /// <summary>Face gaze (tangent) → <c>eyeLook*</c> axis, clamped to ±1 (angles past <see cref="EyeMaxDegrees"/> saturate).</summary>
    internal static float AxisFromGaze(float gaze) => Math.Clamp((float)(Math.Atan(gaze) * 180 / Math.PI) / EyeMaxDegrees, -1f, 1f);

    private static float? Axis(ReadOnlySpan<float> values, ReadOnlySpan<bool> present, int positive, int negative)
    {
        bool hp = present[positive], hn = present[negative];
        return hp || hn ? (hp ? values[positive] : 0) - (hn ? values[negative] : 0) : null;
    }

    private static void SplitAxis(Span<float> values, Span<bool> present, float v, int positive, int negative)
    {
        values[positive] = Math.Max(0, v);
        values[negative] = Math.Max(0, -v);
        present[positive] = present[negative] = true;
    }
}
