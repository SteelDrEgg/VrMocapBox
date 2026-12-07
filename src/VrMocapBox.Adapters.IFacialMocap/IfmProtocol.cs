using System.Globalization;
using System.Numerics;
using System.Text;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.IFacialMocap;

/// <summary>
/// The iFacialMocap UDP text protocol (https://www.ifacialmocap.com/for-developer/). One datagram is one frame:
/// <c>name-value|name-value|...|=head#rx,ry,rz,px,py,pz|rightEye#rx,ry,rz|leftEye#rx,ry,rz|</c>. Blendshape values are 0–100
/// (ARKit names); angles are degrees. The V2 format uses <c>&amp;</c> instead of <c>-</c> between name and value; both are parsed.
/// </summary>
public static class IfmProtocol
{
    /// <summary>Default UDP port: the phone listens for the start message on it, and sends data to it on the PC.</summary>
    public const int DefaultPort = 49983;

    /// <summary>Start message (V1 format) sent to the phone's port <see cref="DefaultPort"/>.</summary>
    public const string StartMessage = "iFacialMocap_sahuasouryya9218sauhuiayeta91555dy3719";

    /// <summary>The 52 ARKit blendshape names as the app spells them, in a fixed order (indexes of <see cref="IfmPacket.Values"/>).</summary>
    public static readonly IReadOnlyList<string> BlendshapeNames =
    [
        "eyeBlink_L", "eyeLookDown_L", "eyeLookIn_L", "eyeLookOut_L", "eyeLookUp_L", "eyeSquint_L", "eyeWide_L",
        "eyeBlink_R", "eyeLookDown_R", "eyeLookIn_R", "eyeLookOut_R", "eyeLookUp_R", "eyeSquint_R", "eyeWide_R",
        "jawForward", "jawLeft", "jawRight", "jawOpen",
        "mouthClose", "mouthFunnel", "mouthPucker", "mouthLeft", "mouthRight", "mouthSmile_L", "mouthSmile_R",
        "mouthFrown_L", "mouthFrown_R", "mouthDimple_L", "mouthDimple_R", "mouthStretch_L", "mouthStretch_R",
        "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper", "mouthPress_L", "mouthPress_R",
        "mouthLowerDown_L", "mouthLowerDown_R", "mouthUpperUp_L", "mouthUpperUp_R",
        "browDown_L", "browDown_R", "browInnerUp", "browOuterUp_L", "browOuterUp_R",
        "cheekPuff", "cheekSquint_L", "cheekSquint_R", "noseSneer_L", "noseSneer_R", "tongueOut",
    ];

    private static readonly Dictionary<string, int> IndexByName =
        BlendshapeNames.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);

    public static bool TryGetIndex(string name, out int index) => IndexByName.TryGetValue(name, out index);

    /// <summary>
    /// The app sends a mirror image: its "_L" shapes are the user's right side (checked on a device: closing the left eye raises
    /// eyeBlink_R, looking right raises eyeLookOut_L). Indexes of <see cref="IfmPacket"/> follow ARKit (the user's own sides);
    /// this maps between the two on the wire: _L ↔ _R, jawLeft ↔ jawRight, mouthLeft ↔ mouthRight. Its own inverse.
    /// </summary>
    private static readonly int[] WireMirror = BlendshapeNames.Select(n => IndexByName[MirrorName(n)]).ToArray();

    private static string MirrorName(string n) =>
        n.EndsWith("_L", StringComparison.Ordinal) ? n[..^2] + "_R"
        : n.EndsWith("_R", StringComparison.Ordinal) ? n[..^2] + "_L"
        : n.EndsWith("Left", StringComparison.Ordinal) ? n[..^4] + "Right"
        : n.EndsWith("Right", StringComparison.Ordinal) ? n[..^5] + "Left"
        : n;

    // ---- parsing ----

    /// <summary>Parses one datagram. Unknown blendshape names and malformed tokens are skipped; returns false when nothing was recognized.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, IfmPacket packet)
    {
        packet.Clear();
        bool any = false;
        int eq = text.IndexOf('=');
        var shapes = eq >= 0 ? text[..eq] : text;
        var sections = eq >= 0 ? text[(eq + 1)..] : [];

        foreach (var range in shapes.Split('|'))
        {
            var tok = shapes[range].Trim();
            if (tok.IsEmpty) continue;
            // Names never contain '-' or '&', so the first one separates name and value (a negative value keeps its sign).
            int sep = tok.IndexOfAny('&', '-');
            if (sep <= 0) continue;
            if (!IndexByName.TryGetValue(tok[..sep].ToString(), out int wire)) continue;
            int idx = WireMirror[wire];
            if (!float.TryParse(tok[(sep + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || !float.IsFinite(v)) continue;
            packet.Values[idx] = Math.Clamp(v / 100f, 0f, 1f);
            packet.Present[idx] = true;
            any = true;
        }

        Span<float> f = stackalloc float[6];
        foreach (var range in sections.Split('|'))
        {
            var tok = sections[range].Trim();
            int hash = tok.IndexOf('#');
            if (hash <= 0) continue;
            var name = tok[..hash];
            int n = ParseFloats(tok[(hash + 1)..], f);
            if (name.SequenceEqual("head") && n >= 3)
            {
                packet.HeadRotation = new Vector3(f[0], f[1], f[2]);
                packet.HeadPosition = n >= 6 ? new Vector3(f[3], f[4], f[5]) : Vector3.Zero;
                packet.HasHead = true;
                any = true;
            }
            else if (name.SequenceEqual("rightEye") && n >= 3) { packet.RightEye = new Vector3(f[0], f[1], f[2]); packet.HasRightEye = true; any = true; }
            else if (name.SequenceEqual("leftEye") && n >= 3) { packet.LeftEye = new Vector3(f[0], f[1], f[2]); packet.HasLeftEye = true; any = true; }
        }
        return any;
    }

    private static int ParseFloats(ReadOnlySpan<char> s, Span<float> into)
    {
        int n = 0;
        foreach (var r in s.Split(','))
        {
            if (n >= into.Length) break;
            if (!float.TryParse(s[r].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || !float.IsFinite(v)) return n;
            into[n++] = v;
        }
        return n;
    }

    // ---- writing ----

    /// <summary>Writes one V1 datagram: present blendshapes as integers 0–100, then the head and eye sections (always written).</summary>
    public static string Format(IfmPacket packet)
    {
        var sb = new StringBuilder(1024);
        for (int i = 0; i < BlendshapeNames.Count; i++)
        {
            if (!packet.Present[i]) continue;
            int v = (int)MathF.Round(Math.Clamp(packet.Values[i], 0f, 1f) * 100f);
            sb.Append(BlendshapeNames[WireMirror[i]]).Append('-').Append(v.ToString(CultureInfo.InvariantCulture)).Append('|');
        }
        sb.Append('=');
        AppendSection(sb, "head", packet.HeadRotation, packet.HeadPosition);
        AppendSection(sb, "rightEye", packet.RightEye, null);
        AppendSection(sb, "leftEye", packet.LeftEye, null);
        return sb.ToString();
    }

    private static void AppendSection(StringBuilder sb, string name, Vector3 a, Vector3? b)
    {
        sb.Append(name).Append('#');
        AppendVec(sb, a);
        if (b is Vector3 p) { sb.Append(','); AppendVec(sb, p); }
        sb.Append('|');
    }

    private static void AppendVec(StringBuilder sb, Vector3 v) =>
        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{v.X + 0f:0.######},{v.Y + 0f:0.######},{v.Z + 0f:0.######}"));

    // ---- head conversion ----
    // iFacialMocap angles behave like Unity's (degrees, Quaternion.Euler order Z, X, Y), checked on a device for the eyes
    // (X positive = down, Y positive = the user's right) and for head yaw (turning left = negative Y). Head pitch, roll and
    // the position axes are assumed to follow the same convention (not verified). Input and output are exact inverses.

    /// <summary>iFacialMocap head (degrees, position) → Unity left-handed pose.</summary>
    public static RigidTransform HeadToUnity(Vector3 eulerDeg, Vector3 position) =>
        new(position, UnityEuler(eulerDeg.X, eulerDeg.Y, eulerDeg.Z));

    /// <summary>Unity left-handed pose → iFacialMocap head (degrees, position). Inverse of <see cref="HeadToUnity"/>.</summary>
    public static (Vector3 EulerDeg, Vector3 Position) HeadFromUnity(in RigidTransform t)
    {
        var e = PoseFrame.ToEuler(t.Rotation);
        return (e, t.Position);
    }

    /// <summary>Unity <c>Quaternion.Euler(x, y, z)</c> (degrees): rotation about Z, then X, then Y.</summary>
    public static Quaternion UnityEuler(float x, float y, float z)
    {
        const float d = MathF.PI / 180f;
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, x * d);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, y * d);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, z * d);
        return qy * qx * qz;
    }
}

/// <summary>One decoded / to-be-encoded iFacialMocap frame. Reused between packets; <see cref="Clear"/> resets it.</summary>
public sealed class IfmPacket
{
    /// <summary>Blendshape weights 0..1, indexed like <see cref="IfmProtocol.BlendshapeNames"/>.</summary>
    public float[] Values { get; } = new float[52];
    public bool[] Present { get; } = new bool[52];
    public Vector3 HeadRotation, HeadPosition, RightEye, LeftEye;
    public bool HasHead, HasRightEye, HasLeftEye;

    public bool TryGet(string name, out float value)
    {
        if (IfmProtocol.TryGetIndex(name, out int i) && Present[i]) { value = Values[i]; return true; }
        value = 0;
        return false;
    }

    public void Set(string name, float value)
    {
        if (!IfmProtocol.TryGetIndex(name, out int i)) throw new ArgumentException("Unknown blendshape " + name, nameof(name));
        Values[i] = value;
        Present[i] = true;
    }

    public void Clear()
    {
        Array.Clear(Values);
        Array.Clear(Present);
        HeadRotation = HeadPosition = RightEye = LeftEye = default;
        HasHead = HasRightEye = HasLeftEye = false;
    }
}
