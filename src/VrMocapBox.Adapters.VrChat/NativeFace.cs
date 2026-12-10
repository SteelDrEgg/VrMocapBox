using VrMocapBox.Core;

namespace VrMocapBox.Adapters.VrChat;

/// <summary>
/// VRChat's native face tracking blob (<c>/tracking/face/v1</c>, 102 bytes, value = byte / 255), as VRCFT writes it
/// (<c>UnifiedData.cs</c>, see docs/vrcft-input.md section 2):
/// <list type="bullet">
/// <item>0–3: right eye look out / in / up / down = clamp(x), clamp(−x), clamp(y), clamp(−y) of the right gaze;</item>
/// <item>4–7: left eye look out / in / up / down = clamp(−x), clamp(x), clamp(y), clamp(−y) of the left gaze;</item>
/// <item>8, 9: eye closed right, left (1 − openness);</item>
/// <item>10, 11 / 12, 13: dilation / constriction right, left = max(±w, 0) with w = pupil size mapped to ±1;</item>
/// <item>14–101: the 88 Unified Expressions, in <see cref="FaceKey"/> order.</item>
/// </list>
/// Left and right are the user's own. Gaze is VRCFT's Gaze (tangent of the angle), the same as the face type's.
/// </summary>
internal static class NativeFace
{
    public const string Address = "/tracking/face/v1";
    public const int BlobLength = EyeBytes + FaceType.UnifiedExpressionCount;
    private const int EyeBytes = 14;

    /// <summary>True for the Unified Expressions controlled by the eyes switch rather than the face switch (eye squint and wide).</summary>
    public static bool IsEyeExpression(FaceKey k) => k is FaceKey.EyeSquintRight or FaceKey.EyeSquintLeft or FaceKey.EyeWideRight or FaceKey.EyeWideLeft;

    /// <summary>
    /// Writes a blob of <see cref="BlobLength"/> bytes into <paramref name="f"/>: the expressions when <paramref name="face"/>, the eye
    /// entries (gaze, closed, pupil, eye squint/wide) when <paramref name="eyes"/>. Pupil diameter and head are not in the blob.
    /// </summary>
    public static void ToFace(ReadOnlySpan<byte> blob, bool face, bool eyes, long ts, FaceFrame f)
    {
        if (blob.Length != BlobLength) throw new ArgumentException($"Native face blob must be {BlobLength} bytes.", nameof(blob));
        static float V(byte b) => b / 255f;
        for (int i = 0; i < FaceType.UnifiedExpressionCount; i++)
        {
            var k = (FaceKey)i;
            if (IsEyeExpression(k) ? eyes : face) f.Set(k, V(blob[EyeBytes + i]), ts);
        }
        if (!eyes) return;
        f.Set(FaceKey.EyeRightX, V(blob[0]) - V(blob[1]), ts);
        f.Set(FaceKey.EyeRightY, V(blob[2]) - V(blob[3]), ts);
        f.Set(FaceKey.EyeLeftX, V(blob[5]) - V(blob[4]), ts);
        f.Set(FaceKey.EyeLeftY, V(blob[6]) - V(blob[7]), ts);
        f.Set(FaceKey.EyeClosedRight, V(blob[8]), ts);
        f.Set(FaceKey.EyeClosedLeft, V(blob[9]), ts);
        f.Set(FaceKey.PupilRight, V(blob[10]) - V(blob[12]), ts);
        f.Set(FaceKey.PupilLeft, V(blob[11]) - V(blob[13]), ts);
    }
}
