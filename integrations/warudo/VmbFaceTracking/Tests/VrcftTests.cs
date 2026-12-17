using VrMocapBox.Core;
using VrMocapBox.Integrations;

internal static class VrcftTests
{
    public static void Run()
    {
        Names();
        Expressions();
        Pupils();
        Binary();
        Console.WriteLine("PASS: VRCFT v2 names, UE expressions, mirrored axes, pupil range and binary boundaries");
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("VRCFT " + what);
    }

    private static void Parse(string name, string expected, int expectedBit = 0) =>
        Check(Vrcft.TryParse(name, out var key, out var bit) && key == expected && bit == expectedBit, name);

    private static void Names()
    {
        Parse("v2/JawOpen", "JawOpen");
        Parse("Group/FT/v2/SmileSadLeftNegative", "SmileSadLeft", -1);
        Parse("Nested/DriveX/FT/v2/EyeLidRight128", "EyeLidRight", 128);
        foreach (var key in new[] { "EyeTrackingActive", "ExpressionTrackingActive", "LipTrackingActive" })
        {
            Parse(key, key);
            Parse("FT/" + key, key);
            Check(Vrcft.IsSwitch(key), key);
        }
        foreach (var name in new[]
        {
            null, "", "JawOpen", "v1/JawOpen", "v2/", "FT/v2/jawOpen", "Group//v2/JawOpen", "v3/v2/JawOpen",
            "FT/v2/JawOpenNegative1", "v2/JawX0", "v2/JawX01", "v2/JawX3", "v2/JawX1073741824",
            "v2/JawX9999999999", "v2/JawX1Negative", "v2/EyeTrackingActive", "EyeTrackingActive1",
            "OSCm/Proxy/v2/JawOpen", "A/Generated/FT/v2/JawOpen", "Drive/FT/v2/EyeLid", "MSFT/P/v2/JawOpen",
            "IsLocal", "TrackingType", "Toggle/LipTracking", "MouthTrackingEnable", "v2/Unknown", "v2/HeadYaw"
        }) Check(!Vrcft.TryParse(name, out _, out _), "accepted " + name);
    }

    private static void Expect(IReadOnlyDictionary<string, float> frame, string name, float expected,
        Vrcft.PupilRange pupils = null)
    {
        Parse("FT/v2/" + name, name);
        float actual = Vrcft.Evaluate(name, frame, pupils);
        Check(Math.Abs(actual - expected) < .000001f, $"{name} expected {expected}, got {actual}");
    }

    // Reference values from VRCFaceTracking 4d8ca22 and 3d36379
    // (UnifiedExpressionsParameters and UnifiedSimpleExpressions).
    private static void Expressions()
    {
        var all = Enum.GetNames<FaceKey>().Take(FaceType.UnifiedExpressionCount)
            .Select((key, i) => (key, value: (i + 1) / 100f)).ToDictionary(p => p.key, p => p.value);
        foreach (var pair in all) Expect(all, pair.Key, pair.Value);

        var eyes = new Dictionary<string, float>
        {
            ["EyeLeftX"] = -.75f, ["EyeRightX"] = .5f, ["EyeLeftY"] = .25f, ["EyeRightY"] = -.75f,
            ["EyeClosedLeft"] = 1, ["EyeClosedRight"] = .25f, ["EyeWideRight"] = .5f,
            ["EyeSquintLeft"] = .25f, ["EyeSquintRight"] = .625f
        };
        Expect(eyes, "EyeX", -.125f);
        Expect(eyes, "EyeY", -.25f);
        Expect(eyes, "EyeOpen", .375f);
        Expect(eyes, "EyeClosed", .625f);
        Expect(eyes, "EyeLidLeft", 0);
        Expect(eyes, "EyeLidRight", .6875f);
        Expect(eyes, "EyeLid", .34375f);
        Expect(eyes, "EyeWide", .5f);
        Expect(eyes, "EyeSquint", .625f);
        Expect(eyes, "EyesSquint", .625f);
        Expect(eyes, "JawOpen", 0);
        var mirrored = new Dictionary<string, float>();
        TrackingInputs.Mirror(eyes, mirrored);
        Expect(mirrored, "EyeLeftX", -.5f);
        Expect(mirrored, "EyeRightY", .25f);
        Expect(mirrored, "EyeLidRight", 0);

        var face = new Dictionary<string, float>
        {
            ["BrowInnerUpLeft"] = .125f, ["BrowOuterUpLeft"] = .75f, ["BrowLowererLeft"] = .25f,
            ["BrowPinchLeft"] = .5f, ["BrowInnerUpRight"] = 1, ["BrowPinchRight"] = .5f,
            ["MouthCornerPullLeft"] = .25f, ["MouthCornerSlantLeft"] = .5f,
            ["MouthFrownLeft"] = .25f, ["MouthStretchLeft"] = .9f,
            ["MouthCornerPullRight"] = .75f, ["MouthCornerSlantRight"] = .5f,
            ["MouthFrownRight"] = .125f, ["MouthStretchRight"] = .25f,
            ["CheekPuffLeft"] = .25f, ["CheekSuckLeft"] = .5f, ["CheekPuffRight"] = .75f,
            ["JawLeft"] = .75f, ["JawRight"] = .25f, ["JawBackward"] = 1,
            ["MouthUpperLeft"] = .75f, ["MouthLowerRight"] = .25f,
            ["MouthUpperUpLeft"] = .75f, ["MouthLowerDownRight"] = .5f,
            ["LipSuckUpperRight"] = .5f, ["LipFunnelUpperLeft"] = .75f, ["LipFunnelLowerRight"] = .5f,
            ["LipPuckerUpperLeft"] = 1, ["LipPuckerLowerLeft"] = .5f,
            ["TongueUp"] = .5f, ["TongueDown"] = .75f, ["TongueRight"] = .75f,
            ["TongueBendDown"] = .25f, ["TongueFlat"] = .5f
        };
        Expect(face, "EyeLidLeft", .75f);
        Expect(face, "EyeOpenRight", 1);
        Expect(face, "BrowUpLeft", .5f);
        Expect(face, "BrowDownLeft", .3125f);
        Expect(face, "BrowExpressionLeft", .125f);
        Expect(face, "BrowExpressionRight", .375f);
        Expect(face, "BrowExpression", .25f);
        Expect(face, "SmileFrownLeft", .05f);
        Expect(face, "SmileSadLeft", -.6f);
        Expect(face, "SmileSadRight", .45f);
        Expect(face, "SmileSad", -.075f);
        Expect(face, "CheekPuffSuckLeft", -.25f);
        Expect(face, "CheekPuffSuck", .25f);
        Expect(face, "JawX", -.5f);
        Expect(face, "JawZ", -1);
        Expect(face, "MouthX", -.25f);
        Expect(face, "MouthOpen", .3125f);
        Expect(face, "LipSuckUpper", .25f);
        Expect(face, "LipSuckFunnelUpper", -.125f);
        Expect(face, "LipFunnel", .3125f);
        Expect(face, "LipPucker", .375f);
        Expect(face, "TongueX", .75f);
        Expect(face, "TongueY", -.25f);
        Expect(face, "TongueArchY", -.25f);
        Expect(face, "TongueShape", .5f);
        TrackingInputs.Mirror(face, mirrored);
        Expect(mirrored, "SmileSadRight", -.6f);
        Expect(mirrored, "JawX", .5f);
        Expect(mirrored, "JawZ", -1);
        Expect(mirrored, "TongueX", -.75f);
    }

    private static void Pupils()
    {
        var frame = new Dictionary<string, float>();
        var range = new Vrcft.PupilRange();
        Expect(frame, "PupilDilation", .5f, range);
        frame["PupilLeft"] = -.5f;
        frame["PupilRight"] = .5f;
        Expect(frame, "PupilDiameterLeft", .25f);
        Expect(frame, "PupilDiameterRight", .75f);
        Expect(frame, "PupilDilation", .5f, range);
        frame["PupilDiameterRight"] = 3.5f;
        Expect(frame, "PupilDiameter", .3f);
        Expect(frame, "PupilDilation", 0, range);
        frame["PupilDiameterLeft"] = 5.5f;
        Expect(frame, "PupilDilation", .75f, range);
        frame.Clear();
        Expect(frame, "PupilDilation", .5f, range);
        frame["PupilRight"] = frame["PupilLeft"] = -1;
        Expect(frame, "PupilDilation", 0, range);
        range.Reset();
        Expect(frame, "PupilDilation", .5f, range);
    }

    private static void Binary()
    {
        static void Bits(float value, int mask, bool signed, int expected)
        {
            for (int bit = 1; bit <= mask; bit <<= 1)
                Check(Vrcft.Encode(value, bit, mask, signed) == ((expected & bit) != 0 ? 1f : 0f),
                    $"binary {value} mask {mask} bit {bit}");
            if (signed) Check(Vrcft.Encode(value, -1, mask, true) == (value < 0 ? 1f : 0f), "negative sign");
        }

        // BinaryBaseParameter uses floor(value * 2^n), including half steps.
        Bits(-.6f, 15, true, 9);
        Bits(-.6f, 15, false, 0);
        Bits(-.01f, 7, true, 0);
        Bits(0, 7, true, 0);
        Bits(.12499f, 7, true, 0);
        Bits(.125f, 7, true, 1);
        Bits(.37499f, 7, true, 2);
        Bits(.375f, 7, true, 3);
        Bits(.5f, 7, false, 4);
        Bits(.75f, 127, false, 96);
        Bits(.999995f, (1 << 20) - 1, true, (1 << 20) - 1);
        Bits(1, 7, false, 7);
        Bits(-1, 7, false, 0);
        Bits(-1.5f, 7, true, 7);
    }
}
