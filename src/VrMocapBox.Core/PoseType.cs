using System.Globalization;
using System.Numerics;

namespace VrMocapBox.Core;

/// <summary>Unity HumanBodyBones (same names and order; VMC uses these names).</summary>
public enum HumanBone
{
    Hips, LeftUpperLeg, RightUpperLeg, LeftLowerLeg, RightLowerLeg, LeftFoot, RightFoot, Spine, Chest, Neck, Head,
    LeftShoulder, RightShoulder, LeftUpperArm, RightUpperArm, LeftLowerArm, RightLowerArm, LeftHand, RightHand,
    LeftToes, RightToes, LeftEye, RightEye, Jaw,
    LeftThumbProximal, LeftThumbIntermediate, LeftThumbDistal, LeftIndexProximal, LeftIndexIntermediate, LeftIndexDistal,
    LeftMiddleProximal, LeftMiddleIntermediate, LeftMiddleDistal, LeftRingProximal, LeftRingIntermediate, LeftRingDistal,
    LeftLittleProximal, LeftLittleIntermediate, LeftLittleDistal,
    RightThumbProximal, RightThumbIntermediate, RightThumbDistal, RightIndexProximal, RightIndexIntermediate, RightIndexDistal,
    RightMiddleProximal, RightMiddleIntermediate, RightMiddleDistal, RightRingProximal, RightRingIntermediate, RightRingDistal,
    RightLittleProximal, RightLittleIntermediate, RightLittleDistal,
    UpperChest,
}

/// <summary>
/// Humanoid pose of an avatar: the model root (absolute) plus the local rotation/position of each humanoid bone relative to its
/// parent. Fixed set: entry "Root" and the <see cref="HumanBone"/> names.
/// </summary>
public sealed class PoseType : DataType
{
    public const string RootName = "Root";
    public const int BoneCount = (int)HumanBone.UpperChest + 1;
    /// <summary>Entry index of the root (bones use their <see cref="HumanBone"/> value).</summary>
    public const int RootIndex = BoneCount;
    public const int EntryCount = BoneCount + 1;

    public static PoseType Instance { get; } = new();

    private static readonly string[] Names = BuildNames();
    private static readonly Dictionary<string, int> IndexByName = Names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);
    private static readonly IReadOnlyList<string>[] Groups = Names.Select(BodyGroup).ToArray();
    private static readonly int[] Rank = BuildRank();

    private PoseType() : base("pose", "core.type.pose") { }

    /// <summary>Entry names by index (bones, then "Root").</summary>
    public static IReadOnlyList<string> EntryNames => Names;

    /// <summary>Anatomical display order of the entries: Root, torso and head, then left/right arm, fingers and leg.</summary>
    public static IReadOnlyList<string> DisplayOrder { get; } = Names.OrderBy(n => Rank[IndexByName[n]]).ToArray();

    public static EntryKey Key(HumanBone bone) => new(Names[(int)bone], (int)bone);
    public static EntryKey RootKey { get; } = new(RootName, RootIndex);

    public override Frame CreateFrame() => new PoseFrame();

    public override bool TryGetKey(string name, out EntryKey key)
    {
        if (name is not null && IndexByName.TryGetValue(name, out int i)) { key = new EntryKey(Names[i], i); return true; }
        key = default;
        return false;
    }

    /// <summary>Parses a bone name exactly (no "Root"). Used by decoders.</summary>
    public static bool TryParseBone(string name, out HumanBone bone)
    {
        if (name is not null && IndexByName.TryGetValue(name, out int i) && i < BoneCount) { bone = (HumanBone)i; return true; }
        bone = default;
        return false;
    }

    public override IReadOnlyList<string> GroupPath(EntryKey key) => Index(key) is int i and >= 0 ? Groups[i] : [];

    public override int SortRank(EntryKey key) => Index(key) is int i and >= 0 ? Rank[i] : int.MaxValue;

    internal static int Index(EntryKey key)
    {
        if (key.Index >= 0 && key.Index < EntryCount) return key.Index;
        return key.Name is not null && IndexByName.TryGetValue(key.Name, out int i) ? i : -1;
    }

    private static string[] BuildNames()
    {
        var n = new string[EntryCount];
        for (int i = 0; i < BoneCount; i++) n[i] = ((HumanBone)i).ToString();
        n[RootIndex] = RootName;
        return n;
    }

    private static int[] BuildRank()
    {
        var order = new List<string> { RootName, "Hips", "Spine", "Chest", "UpperChest", "Neck", "Head", "LeftEye", "RightEye", "Jaw" };
        string[] fingers = ["Thumb", "Index", "Middle", "Ring", "Little"];
        foreach (var side in new[] { "Left", "Right" })
        {
            foreach (var b in new[] { "Shoulder", "UpperArm", "LowerArm", "Hand" }) order.Add(side + b);
            foreach (var f in fingers)
                foreach (var p in new[] { "Proximal", "Intermediate", "Distal" }) order.Add(side + f + p);
            foreach (var b in new[] { "UpperLeg", "LowerLeg", "Foot", "Toes" }) order.Add(side + b);
        }
        var rank = new int[EntryCount];
        for (int i = 0; i < EntryCount; i++) rank[i] = order.IndexOf(Names[i]);
        return rank;
    }

    private static IReadOnlyList<string> BodyGroup(string bone)
    {
        string? side = bone.StartsWith("Left", StringComparison.Ordinal) ? "Left"
            : bone.StartsWith("Right", StringComparison.Ordinal) ? "Right" : null;
        if (side is null) return [];
        string rest = bone[side.Length..];
        switch (rest)
        {
            case "Shoulder" or "UpperArm" or "LowerArm" or "Hand": return [side + "Arm"];
            case "UpperLeg" or "LowerLeg" or "Foot" or "Toes": return [side + "Leg"];
            case "Eye": return [];
        }
        foreach (var f in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
            if (rest.StartsWith(f, StringComparison.Ordinal)) return [side + "Arm", "Fingers", f];
        return [];
    }
}

/// <summary>Frame of <see cref="PoseType"/>: one <see cref="RigidTransform"/> + timestamp per entry (bones, root).</summary>
public sealed class PoseFrame : Frame<PoseFrame>
{
    private readonly RigidTransform[] _values = new RigidTransform[PoseType.EntryCount];
    private readonly long[] _ts = new long[PoseType.EntryCount];
    private int _present;

    public override DataType Type => PoseType.Instance;
    public override int Count => _present;

    public override IEnumerable<EntryKey> Entries
    {
        get
        {
            for (int i = 0; i < PoseType.EntryCount; i++)
                if (_ts[i] != 0) yield return new EntryKey(PoseType.EntryNames[i], i);
        }
    }

    public void SetBone(HumanBone bone, in RigidTransform value, long timestamp) => Set((int)bone, value, timestamp);
    public void SetRoot(in RigidTransform value, long timestamp) => Set(PoseType.RootIndex, value, timestamp);

    public bool TryGetBone(HumanBone bone, out RigidTransform value) => TryGet((int)bone, out value);
    public bool TryGetRoot(out RigidTransform value) => TryGet(PoseType.RootIndex, out value);

    public long BoneTimestamp(HumanBone bone) => _ts[(int)bone];
    public long RootTimestamp => _ts[PoseType.RootIndex];

    private void Set(int i, in RigidTransform value, long timestamp)
    {
        if (_ts[i] == 0 && timestamp != 0) { _present++; BumpStructure(); }
        else if (_ts[i] != 0 && timestamp == 0) { _present--; BumpStructure(); }
        _values[i] = value;
        _ts[i] = timestamp;
    }

    private bool TryGet(int i, out RigidTransform value)
    {
        value = _values[i];
        return _ts[i] != 0;
    }

    public override void Clear()
    {
        if (_present == 0) return;
        Array.Clear(_ts);
        _present = 0;
        BumpStructure();
    }

    public override long TimestampOf(EntryKey key) => PoseType.Index(key) is int i and >= 0 ? _ts[i] : 0;

    public override bool CopyEntry(PoseFrame from, EntryKey key, long minTimestamp)
    {
        int i = PoseType.Index(key);
        if (i < 0) return false;
        long ts = from._ts[i];
        if (ts == 0 || ts < minTimestamp) return false;
        Set(i, from._values[i], ts);
        return true;
    }

    protected override void CopyDataFrom(PoseFrame from)
    {
        Array.Copy(from._values, _values, _values.Length);
        Array.Copy(from._ts, _ts, _ts.Length);
        _present = from._present;
    }

    public override EntryValue GetValue(EntryKey key)
    {
        int i = PoseType.Index(key);
        if (i < 0 || _ts[i] == 0) return default;
        var v = _values[i];
        string text = i == PoseType.RootIndex
            ? string.Create(CultureInfo.InvariantCulture, $"{v.Position.X,7:F3} {v.Position.Y,7:F3} {v.Position.Z,7:F3}")
            : FormatEuler(v.Rotation);
        return new EntryValue(text, null, _ts[i]);
    }

    /// <summary>Unity-style (Z-X-Y order) euler angles in degrees, e.g. "   10.0°    0.0°   -5.0°".</summary>
    public static string FormatEuler(Quaternion q)
    {
        var e = ToEuler(q);
        return string.Create(CultureInfo.InvariantCulture, $"{e.X,7:F1}° {e.Y,7:F1}° {e.Z,7:F1}°");
    }

    /// <summary>Unity-style (Z-X-Y order) euler angles in degrees.</summary>
    public static Vector3 ToEuler(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float sinX = 2 * (q.W * q.X - q.Y * q.Z);
        float x = MathF.Abs(sinX) >= 1 ? MathF.CopySign(MathF.PI / 2, sinX) : MathF.Asin(sinX);
        float y = MathF.Atan2(2 * (q.W * q.Y + q.Z * q.X), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        float z = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        const float r = 180f / MathF.PI;
        return new Vector3(x * r, y * r, z * r);
    }
}
