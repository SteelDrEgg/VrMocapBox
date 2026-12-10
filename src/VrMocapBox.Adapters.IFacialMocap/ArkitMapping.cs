using VrMocapBox.Core;
using static VrMocapBox.Core.FaceKey;

namespace VrMocapBox.Adapters.IFacialMocap;

/// <summary>
/// ARKit 52 ↔ Unified Expressions, following the correspondence VRCFaceTracking uses for ARKit sources (Apache 2.0).
/// Input: each ARKit shape sets all its UE keys. Output: each ARKit shape is the average of its UE keys that are present
/// (skipped when none is), so ARKit → UE → ARKit is lossless. Eye blink and gaze are handled separately (eye values).
/// </summary>
internal static class ArkitMapping
{
    public static readonly IReadOnlyList<(string Arkit, FaceKey[] Ue)> Shapes =
    [
        ("eyeSquint_L", [EyeSquintLeft]), ("eyeSquint_R", [EyeSquintRight]),
        ("eyeWide_L", [EyeWideLeft]), ("eyeWide_R", [EyeWideRight]),

        ("browDown_L", [BrowLowererLeft, BrowPinchLeft]), ("browDown_R", [BrowLowererRight, BrowPinchRight]),
        ("browInnerUp", [BrowInnerUpLeft, BrowInnerUpRight]),
        ("browOuterUp_L", [BrowOuterUpLeft]), ("browOuterUp_R", [BrowOuterUpRight]),

        ("noseSneer_L", [NoseSneerLeft]), ("noseSneer_R", [NoseSneerRight]),
        ("cheekPuff", [CheekPuffLeft, CheekPuffRight]),
        ("cheekSquint_L", [CheekSquintLeft]), ("cheekSquint_R", [CheekSquintRight]),

        ("jawOpen", [JawOpen]), ("jawForward", [JawForward]), ("jawLeft", [JawLeft]), ("jawRight", [JawRight]),
        ("mouthClose", [MouthClosed]),

        ("mouthFunnel", [LipFunnelUpperLeft, LipFunnelUpperRight, LipFunnelLowerLeft, LipFunnelLowerRight]),
        ("mouthPucker", [LipPuckerUpperLeft, LipPuckerUpperRight, LipPuckerLowerLeft, LipPuckerLowerRight]),
        ("mouthRollUpper", [LipSuckUpperLeft, LipSuckUpperRight]),
        ("mouthRollLower", [LipSuckLowerLeft, LipSuckLowerRight]),
        ("mouthShrugUpper", [MouthRaiserUpper]), ("mouthShrugLower", [MouthRaiserLower]),

        ("mouthLeft", [MouthUpperLeft, MouthLowerLeft]), ("mouthRight", [MouthUpperRight, MouthLowerRight]),
        ("mouthSmile_L", [MouthCornerPullLeft, MouthCornerSlantLeft]), ("mouthSmile_R", [MouthCornerPullRight, MouthCornerSlantRight]),
        ("mouthFrown_L", [MouthFrownLeft]), ("mouthFrown_R", [MouthFrownRight]),
        ("mouthDimple_L", [MouthDimpleLeft]), ("mouthDimple_R", [MouthDimpleRight]),
        ("mouthStretch_L", [MouthStretchLeft]), ("mouthStretch_R", [MouthStretchRight]),
        ("mouthPress_L", [MouthPressLeft]), ("mouthPress_R", [MouthPressRight]),
        ("mouthUpperUp_L", [MouthUpperUpLeft]), ("mouthUpperUp_R", [MouthUpperUpRight]),
        ("mouthLowerDown_L", [MouthLowerDownLeft]), ("mouthLowerDown_R", [MouthLowerDownRight]),

        ("tongueOut", [TongueOut]),
    ];

    /// <summary>Gaze angle (degrees) of a full <c>eyeLook*</c> weight (1.0).</summary>
    public const float EyeMaxDegrees = 30f;

    /// <summary>
    /// <c>eyeLook*</c> axis (−1..1, a weight difference) → face gaze (tangent of the angle, as VRCFT Gaze: ±1 = ±45°).
    /// </summary>
    internal static float GazeFromAxis(float axis) => (float)Math.Tan(axis * EyeMaxDegrees * Math.PI / 180);

    /// <summary>Face gaze (tangent) → angle in degrees.</summary>
    internal static float GazeDegrees(float gaze) => (float)(Math.Atan(gaze) * 180 / Math.PI);

    /// <summary>Face gaze (tangent) → <c>eyeLook*</c> axis, clamped to ±1 (angles past <see cref="EyeMaxDegrees"/> saturate).</summary>
    internal static float AxisFromGaze(float gaze) => Math.Clamp(GazeDegrees(gaze) / EyeMaxDegrees, -1f, 1f);

    /// <summary>Writes the face entries of <paramref name="p"/> into <paramref name="f"/> with timestamp <paramref name="ts"/>.</summary>
    public static void ToFace(IfmPacket p, FaceFrame f, long ts)
    {
        foreach (var (arkit, ue) in Shapes)
            if (p.TryGet(arkit, out float v))
                foreach (var k in ue) f.Set(k, v, ts);

        if (p.TryGet("eyeBlink_L", out float bl)) f.Set(EyeClosedLeft, bl, ts);
        if (p.TryGet("eyeBlink_R", out float br)) f.Set(EyeClosedRight, br, ts);

        // Positive X = looking to the right, positive Y = up. The left eye looks right when it looks in.
        if (Axis(p, "eyeLookIn_L", "eyeLookOut_L") is float lx) f.Set(EyeLeftX, GazeFromAxis(lx), ts);
        if (Axis(p, "eyeLookUp_L", "eyeLookDown_L") is float ly) f.Set(EyeLeftY, GazeFromAxis(ly), ts);
        if (Axis(p, "eyeLookOut_R", "eyeLookIn_R") is float rx) f.Set(EyeRightX, GazeFromAxis(rx), ts);
        if (Axis(p, "eyeLookUp_R", "eyeLookDown_R") is float ry) f.Set(EyeRightY, GazeFromAxis(ry), ts);

        if (p.HasHead) f.SetHead(IfmProtocol.HeadToUnity(p.HeadRotation, p.HeadPosition), ts);
    }

    private static float? Axis(IfmPacket p, string positive, string negative)
    {
        bool hp = p.TryGet(positive, out float a), hn = p.TryGet(negative, out float b);
        return hp || hn ? a - b : null;
    }

    /// <summary>Fills <paramref name="p"/> from the present entries of <paramref name="f"/> (cleared first). Returns the number of blendshapes written.</summary>
    public static int FromFace(FaceFrame f, IfmPacket p)
    {
        p.Clear();
        foreach (var (arkit, ue) in Shapes)
        {
            float sum = 0;
            int n = 0;
            foreach (var k in ue)
                if (f.TryGet(k, out float v)) { sum += v; n++; }
            if (n > 0) p.Set(arkit, sum / n);
        }

        if (f.TryGet(EyeClosedLeft, out float bl)) p.Set("eyeBlink_L", bl);
        if (f.TryGet(EyeClosedRight, out float br)) p.Set("eyeBlink_R", br);

        bool hlx = f.TryGet(EyeLeftX, out float lx), hly = f.TryGet(EyeLeftY, out float ly);
        bool hrx = f.TryGet(EyeRightX, out float rx), hry = f.TryGet(EyeRightY, out float ry);
        if (hlx) SplitAxis(p, AxisFromGaze(lx), "eyeLookIn_L", "eyeLookOut_L");
        if (hly) SplitAxis(p, AxisFromGaze(ly), "eyeLookUp_L", "eyeLookDown_L");
        if (hrx) SplitAxis(p, AxisFromGaze(rx), "eyeLookOut_R", "eyeLookIn_R");
        if (hry) SplitAxis(p, AxisFromGaze(ry), "eyeLookUp_R", "eyeLookDown_R");
        // Eye sections in degrees (checked on a device): X = pitch, positive = looking down; Y = yaw, positive = looking right.
        // "+ 0f" turns −0 into 0 so absent axes are written as plain zeros.
        p.LeftEye = new(-GazeDegrees(ly) + 0f, GazeDegrees(lx) + 0f, 0);
        p.RightEye = new(-GazeDegrees(ry) + 0f, GazeDegrees(rx) + 0f, 0);
        p.HasLeftEye = hlx || hly;
        p.HasRightEye = hrx || hry;

        if (f.TryGetHead(out var head))
        {
            (p.HeadRotation, p.HeadPosition) = IfmProtocol.HeadFromUnity(head);
            p.HasHead = true;
        }

        int count = 0;
        foreach (bool b in p.Present) if (b) count++;
        return count;
    }

    private static void SplitAxis(IfmPacket p, float v, string positive, string negative)
    {
        v = Math.Clamp(v, -1f, 1f);
        p.Set(positive, Math.Max(0, v));
        p.Set(negative, Math.Max(0, -v));
    }
}
