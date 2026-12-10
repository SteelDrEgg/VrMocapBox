using System.Globalization;

namespace VrMocapBox.Core;

/// <summary>
/// Scalar entries of the face type. The first 88 members are the VRCFaceTracking Unified Expressions (UnifiedExpressions.cs,
/// Apache 2.0; same names and order), followed by the eye values. See docs/type-model-plan.md section 5.
/// </summary>
public enum FaceKey
{
    // ---- Unified Expressions (VRCFaceTracking UnifiedExpressions enum, same names and order; 0..1, 0 = neutral) ----
    EyeSquintRight, EyeSquintLeft, EyeWideRight, EyeWideLeft, BrowPinchRight, BrowPinchLeft, BrowLowererRight, BrowLowererLeft,
    BrowInnerUpRight, BrowInnerUpLeft, BrowOuterUpRight, BrowOuterUpLeft, NasalDilationRight, NasalDilationLeft,
    NasalConstrictRight, NasalConstrictLeft, CheekSquintRight, CheekSquintLeft, CheekPuffRight, CheekPuffLeft, CheekSuckRight,
    CheekSuckLeft, JawOpen, JawRight, JawLeft, JawForward, JawBackward, JawClench, JawMandibleRaise, MouthClosed,
    LipSuckUpperRight, LipSuckUpperLeft, LipSuckLowerRight, LipSuckLowerLeft, LipSuckCornerRight, LipSuckCornerLeft,
    LipFunnelUpperRight, LipFunnelUpperLeft, LipFunnelLowerRight, LipFunnelLowerLeft, LipPuckerUpperRight, LipPuckerUpperLeft,
    LipPuckerLowerRight, LipPuckerLowerLeft, MouthUpperUpRight, MouthUpperUpLeft, MouthUpperDeepenRight, MouthUpperDeepenLeft,
    NoseSneerRight, NoseSneerLeft, MouthLowerDownRight, MouthLowerDownLeft, MouthUpperRight, MouthUpperLeft, MouthLowerRight,
    MouthLowerLeft, MouthCornerPullRight, MouthCornerPullLeft, MouthCornerSlantRight, MouthCornerSlantLeft, MouthFrownRight,
    MouthFrownLeft, MouthStretchRight, MouthStretchLeft, MouthDimpleRight, MouthDimpleLeft, MouthRaiserUpper, MouthRaiserLower,
    MouthPressRight, MouthPressLeft, MouthTightenerRight, MouthTightenerLeft, TongueOut, TongueUp, TongueDown, TongueRight,
    TongueLeft, TongueRoll, TongueBendDown, TongueCurlUp, TongueSquish, TongueFlat, TongueTwistRight, TongueTwistLeft,
    SoftPalateClose, ThroatSwallow, NeckFlexRight, NeckFlexLeft,

    // ---- eyes ----
    /// <summary>Gaze direction as VRCFT Gaze: tangent of the angle (±1 = ±45°, not limited to ±1); X positive = right, Y positive = up.</summary>
    EyeLeftX, EyeLeftY, EyeRightX, EyeRightY,
    /// <summary>0..1, 0 = open (1 − VRCFT Openness).</summary>
    EyeClosedLeft, EyeClosedRight,
    /// <summary>Normalized pupil size, −1..1, 0 = normal, positive = dilated.</summary>
    PupilLeft, PupilRight,
    /// <summary>Pupil diameter in millimeters; absent when the source only has normalized values.</summary>
    PupilDiameterLeft, PupilDiameterRight,
}

/// <summary>
/// Face tracking in VRCFT Unified Expressions: the <see cref="FaceKey"/> scalars plus an optional "Head" pose (offset from the tracking
/// neutral position, Unity left-handed, meters). Fixed set. Sources declare only what they really have; absent is not zero.
/// </summary>
public sealed class FaceType : DataType
{
    public const string HeadName = "Head";
    public const int ScalarCount = (int)FaceKey.PupilDiameterRight + 1;
    /// <summary>Number of Unified Expressions members (the first <see cref="FaceKey"/> values).</summary>
    public const int UnifiedExpressionCount = (int)FaceKey.EyeLeftX;
    /// <summary>Entry index of the head pose (scalars use their <see cref="FaceKey"/> value).</summary>
    public const int HeadIndex = ScalarCount;
    public const int EntryCount = ScalarCount + 1;

    public static FaceType Instance { get; } = new();

    private static readonly string[] Names = BuildNames();
    private static readonly Dictionary<string, int> IndexByName = Names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);
    private static readonly IReadOnlyList<string>[] Groups = Names.Select(n => (IReadOnlyList<string>)[RegionOf(n)]).ToArray();

    private FaceType() : base("face", "core.type.face") { }

    /// <summary>Entry names by index (scalars, then "Head").</summary>
    public static IReadOnlyList<string> EntryNames => Names;

    public static EntryKey Key(FaceKey k) => new(Names[(int)k], (int)k);
    public static EntryKey HeadKey { get; } = new(HeadName, HeadIndex);

    public override Frame CreateFrame() => new FaceFrame();

    public override bool TryGetKey(string name, out EntryKey key)
    {
        if (name is not null && IndexByName.TryGetValue(name, out int i)) { key = new EntryKey(Names[i], i); return true; }
        key = default;
        return false;
    }

    public static bool TryParse(string name, out FaceKey k)
    {
        if (name is not null && IndexByName.TryGetValue(name, out int i) && i < ScalarCount) { k = (FaceKey)i; return true; }
        k = default;
        return false;
    }

    public override IReadOnlyList<string> GroupPath(EntryKey key) => Index(key) is int i and >= 0 ? Groups[i] : [];

    /// <summary>Unified Expressions order, then the eye values, then Head.</summary>
    public override int SortRank(EntryKey key) => Index(key) is int i and >= 0 ? i : int.MaxValue;

    internal static int Index(EntryKey key)
    {
        if (key.Index >= 0 && key.Index < EntryCount) return key.Index;
        return key.Name is not null && IndexByName.TryGetValue(key.Name, out int i) ? i : -1;
    }

    /// <summary>UI region of an entry: Eyes, Brows, Nose, Cheeks, Jaw, Mouth, Tongue, Throat, Neck or Head.</summary>
    public static string RegionOf(string name)
    {
        if (name == HeadName) return "Head";
        if (name.StartsWith("Eye", StringComparison.Ordinal) || name.StartsWith("Pupil", StringComparison.Ordinal)) return "Eyes";
        if (name.StartsWith("Brow", StringComparison.Ordinal)) return "Brows";
        if (name.StartsWith("Nasal", StringComparison.Ordinal) || name.StartsWith("NoseSneer", StringComparison.Ordinal)) return "Nose";
        if (name.StartsWith("Cheek", StringComparison.Ordinal)) return "Cheeks";
        if (name.StartsWith("Jaw", StringComparison.Ordinal)) return "Jaw";
        if (name.StartsWith("Lip", StringComparison.Ordinal) || name.StartsWith("Mouth", StringComparison.Ordinal)) return "Mouth";
        if (name.StartsWith("Tongue", StringComparison.Ordinal)) return "Tongue";
        if (name.StartsWith("SoftPalate", StringComparison.Ordinal) || name.StartsWith("Throat", StringComparison.Ordinal)) return "Throat";
        if (name.StartsWith("Neck", StringComparison.Ordinal)) return "Neck";
        return "Other";
    }

    private static string[] BuildNames()
    {
        var n = new string[EntryCount];
        for (int i = 0; i < ScalarCount; i++) n[i] = ((FaceKey)i).ToString();
        n[HeadIndex] = HeadName;
        return n;
    }
}

/// <summary>Frame of <see cref="FaceType"/>: a value + timestamp per <see cref="FaceKey"/>, and the head pose with its own timestamp.</summary>
public sealed class FaceFrame : Frame<FaceFrame>
{
    private readonly float[] _values = new float[FaceType.ScalarCount];
    private readonly long[] _ts = new long[FaceType.EntryCount];
    private RigidTransform _head;
    private int _present;

    public override DataType Type => FaceType.Instance;
    public override int Count => _present;

    public override IEnumerable<EntryKey> Entries
    {
        get
        {
            for (int i = 0; i < FaceType.EntryCount; i++)
                if (_ts[i] != 0) yield return new EntryKey(FaceType.EntryNames[i], i);
        }
    }

    public void Set(FaceKey key, float value, long timestamp)
    {
        Stamp((int)key, timestamp);
        _values[(int)key] = value;
    }

    public bool TryGet(FaceKey key, out float value)
    {
        value = _values[(int)key];
        return _ts[(int)key] != 0;
    }

    public long TimestampOf(FaceKey key) => _ts[(int)key];

    public void SetHead(in RigidTransform value, long timestamp)
    {
        Stamp(FaceType.HeadIndex, timestamp);
        _head = value;
    }

    public bool TryGetHead(out RigidTransform value)
    {
        value = _head;
        return _ts[FaceType.HeadIndex] != 0;
    }

    public long HeadTimestamp => _ts[FaceType.HeadIndex];

    private void Stamp(int i, long timestamp)
    {
        if (_ts[i] == 0 && timestamp != 0) { _present++; BumpStructure(); }
        else if (_ts[i] != 0 && timestamp == 0) { _present--; BumpStructure(); }
        _ts[i] = timestamp;
    }

    public override void Clear()
    {
        if (_present == 0) return;
        Array.Clear(_ts);
        _present = 0;
        BumpStructure();
    }

    public override long TimestampOf(EntryKey key) => FaceType.Index(key) is int i and >= 0 ? _ts[i] : 0;

    public override bool CopyEntry(FaceFrame from, EntryKey key, long minTimestamp)
    {
        int i = FaceType.Index(key);
        if (i < 0) return false;
        long ts = from._ts[i];
        if (ts == 0 || ts < minTimestamp) return false;
        if (_ts[i] == 0) { _present++; BumpStructure(); }
        if (i == FaceType.HeadIndex) _head = from._head;
        else _values[i] = from._values[i];
        _ts[i] = ts;
        return true;
    }

    protected override void CopyDataFrom(FaceFrame from)
    {
        Array.Copy(from._values, _values, _values.Length);
        Array.Copy(from._ts, _ts, _ts.Length);
        _head = from._head;
        _present = from._present;
    }

    public override EntryValue GetValue(EntryKey key)
    {
        int i = FaceType.Index(key);
        if (i < 0 || _ts[i] == 0) return default;
        if (i == FaceType.HeadIndex)
            return new EntryValue(string.Create(CultureInfo.InvariantCulture, $"{_head.Position.X,7:F3} {_head.Position.Y,7:F3} {_head.Position.Z,7:F3}") + " " + PoseFrame.FormatEuler(_head.Rotation), null, _ts[i]);
        float v = _values[i];
        double? fraction = (FaceKey)i switch
        {
            FaceKey.EyeLeftX or FaceKey.EyeLeftY or FaceKey.EyeRightX or FaceKey.EyeRightY or FaceKey.PupilLeft or FaceKey.PupilRight => (v + 1) / 2,
            FaceKey.PupilDiameterLeft or FaceKey.PupilDiameterRight => null,
            _ => v,
        };
        if (fraction is double f) fraction = double.IsFinite(f) ? Math.Clamp(f, 0, 1) : 0;
        return new EntryValue(string.Create(CultureInfo.InvariantCulture, $"{v,6:F3}"), fraction, _ts[i]);
    }
}
