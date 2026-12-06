namespace VrMocapBox.Core;

/// <summary>Unity HumanBodyBones names.</summary>
public static class HumanBones
{
    private static readonly string[] FingerNames = ["Thumb", "Index", "Middle", "Ring", "Little"];
    private static readonly string[] FingerParts = ["Proximal", "Intermediate", "Distal"];

    public static readonly IReadOnlyList<string> All = Build();

    private static List<string> Build()
    {
        var l = new List<string> { "Hips", "Spine", "Chest", "UpperChest", "Neck", "Head", "LeftEye", "RightEye", "Jaw" };
        foreach (var side in new[] { "Left", "Right" })
        {
            foreach (var n in new[] { "Shoulder", "UpperArm", "LowerArm", "Hand" }) l.Add(side + n);
            foreach (var f in FingerNames)
                foreach (var p in FingerParts) l.Add(side + f + p);
            foreach (var n in new[] { "UpperLeg", "LowerLeg", "Foot", "Toes" }) l.Add(side + n);
        }
        return l;
    }
}

/// <summary>Maps channel paths to UI group paths.</summary>
public static class ChannelGrouping
{
    private static readonly string[] Body = ["Body"];
    private static readonly string[] Devices = ["Devices"];
    private static readonly string[] Params = ["Params"];
    private static readonly string[] Other = ["Other"];
    private static readonly string[] FingerNames = ["Thumb", "Index", "Middle", "Ring", "Little"];

    /// <summary>Group hierarchy (without the channel itself), e.g. Body/LeftIndexProximal -> Body, LeftArm, Fingers, Index.</summary>
    public static IReadOnlyList<string> GetGroupPath(ChannelPath path)
    {
        string v = path.Value;
        if (v == "Root") return Body;
        if (path.IsDevice) return Devices;
        if (path.IsParam) return Params;
        if (path.IsFace) return FaceGroup(path.Leaf);
        if (path.IsBody) return BodyGroup(path.Leaf);
        return Other;
    }

    private static IReadOnlyList<string> BodyGroup(string bone)
    {
        string? side = bone.StartsWith("Left", StringComparison.Ordinal) ? "Left"
            : bone.StartsWith("Right", StringComparison.Ordinal) ? "Right" : null;
        if (side is null) return Body;
        string rest = bone[side.Length..];
        switch (rest)
        {
            case "Shoulder" or "UpperArm" or "LowerArm" or "Hand":
                return ["Body", side + "Arm"];
            case "UpperLeg" or "LowerLeg" or "Foot" or "Toes":
                return ["Body", side + "Leg"];
        }
        foreach (var f in FingerNames)
            if (rest.StartsWith(f, StringComparison.Ordinal))
                return ["Body", side + "Arm", "Fingers", f];
        return Body;
    }

    private static IReadOnlyList<string> FaceGroup(string name)
    {
        if (name.StartsWith("Eye", StringComparison.OrdinalIgnoreCase)) return ["Face", "Eyes"];
        if (name.StartsWith("Brow", StringComparison.OrdinalIgnoreCase)) return ["Face", "Brows"];
        if (name.StartsWith("Mouth", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Jaw", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Cheek", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Tongue", StringComparison.OrdinalIgnoreCase)) return ["Face", "Mouth"];
        return ["Face", "Other"];
    }
}
