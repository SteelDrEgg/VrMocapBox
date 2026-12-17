using System.Text.Json;
using VrMocapBox.Integrations;

internal static class ProfileTests
{
    public static void Run()
    {
        FaceRule rule = new() { target = "Jaw", terms = [new FaceTerm { key = "JawOpen" }] };
        FaceParameter Input(string name, string type = "Bool", float value = 0) =>
            new() { name = name, type = type, defaultValue = value };
        FaceProfile Profile(params FaceParameter[] p) => new() { version = 2, mode = "vrcft", parameters = p };
        void Reject(FaceProfile profile)
        {
            try { profile.Validate(); }
            catch (FormatException) { return; }
            throw new Exception("Invalid profile accepted");
        }

        new FaceProfile { version = 1, rules = [rule] }.Validate();
        new FaceProfile { version = 2, mode = "native", rules = [rule] }.Validate();
        Reject(new FaceProfile { version = 1, mode = "vrcft", rules = [rule] });
        Reject(new FaceProfile { version = 2, rules = [rule] });
        Reject(new FaceProfile { version = 2, mode = "other", rules = [rule] });
        Reject(new FaceProfile { version = 2, mode = "native", rules = [rule], parameters = [] });
        Reject(new FaceProfile { version = 2, mode = "vrcft", rules = [rule] });
        Reject(Profile());
        Reject(Profile(Input("EyeTrackingActive")));
        Reject(Profile(Input("v2/JawX1"), Input("v2/JawX1")));
        Reject(Profile(Input("v2/JawX1"), Input("v2/JawX4")));
        Reject(Profile(Input("v2/JawX1"), Input("FT/v2/JawX2")));
        Reject(Profile(Input("v2/JawXNegative")));
        Reject(Profile(Input("v2/JawX1", "Float")));
        Reject(Profile(Input("v2/JawX", "Bool")));
        Reject(Profile(Input("v2/JawX", "Int")));
        Reject(Profile(Input("v2/JawX", "Float", float.PositiveInfinity)));
        Reject(Profile(Input("v2/JawX1", "Bool", .5f)));
        Reject(Profile(new FaceParameter { name = "v2/JawX", type = "Float" }));
        Reject(Profile(Input("Drive/FT/v2/JawX", "Float")));

        var mixed = Profile(Input("v2/JawX1"), Input("v2/JawX2"), Input("v2/JawXNegative"),
            Input("v2/JawX", "Float"), Input("EyeTrackingActive"), Input("FT/v2/JawX1"));
        var options = new JsonSerializerOptions { IncludeFields = true };
        mixed.Validate();
        var decoded = JsonSerializer.Deserialize<FaceProfile>(JsonSerializer.Serialize(mixed, options), options);
        decoded.Validate();
        var p = decoded.parameters;
        if (!decoded.IsVrcft || decoded.TargetCount != 6 || p[0].Group.Mask != 3 || !p[1].Group.Signed ||
            p[2].Bit != -1 || p[3].Group != null || p[5].Group.Mask != 1 || p[5].Group.Signed)
            throw new Exception("Profile did not preserve distinct Binary groups");
        Console.WriteLine("PASS: v1, v2 modes, mixed declarations and invalid profiles");
    }
}
