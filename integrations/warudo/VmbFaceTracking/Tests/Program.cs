using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Adapters.Vmb;
using VrMocapBox.Integrations;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

Check(InputMapping.Parameters.SetEquals(Enum.GetNames<FaceKey>().Where(k => !k.StartsWith("PupilDiameter"))),
    "mapping choices");
var raw = new Dictionary<string, float> { ["JawOpen"] = .35f };
var mapped = new Dictionary<string, float>(raw);
Check(InputMapping.Apply(raw, mapped, "JawOpen", .05f, 0, .65f, 0, 0, 1)
    && Math.Abs(mapped["JawOpen"] - .5f) < 1e-6 && raw["JawOpen"] == .35f, "linear mapping preserves raw");
Check(InputMapping.Apply(raw, mapped, "EyeLeftX", -1, 0, 1, -1, 0, 1)
    && !mapped.ContainsKey("EyeLeftX"), "mapping preserves missing input");
foreach (var (x, y) in new[] { (-2f, -1f), (-.6f, -1f), (-.3f, -.5f), (0f, 0f), (.4f, .5f), (.8f, 1f), (2f, 1f) })
{
    raw["EyeLeftX"] = x;
    Check(InputMapping.Apply(raw, mapped, "EyeLeftX", -.6f, 0, .8f, -1, 0, 1)
        && Math.Abs(mapped["EyeLeftX"] - y) < 1e-6, "signed mapping " + x);
}
raw["EyeLeftX"] = .15f;
Check(InputMapping.Apply(raw, mapped, "EyeLeftX", -2, .15f, 2, -1, 0, 1)
    && mapped["EyeLeftX"] == 0, "gaze center");
Check(!InputMapping.Apply(raw, mapped, "EyeLeftX", 0, 0, 1, -1, 0, 1), "invalid center");
VrcftTests.Run();
ProfileTests.Run();
var stream = new FaceStream();
var mirrorInput = Enum.GetNames<FaceKey>().Select((name, i) => (name, i))
    .ToDictionary(p => p.name, p => (p.i + 1) / 100f);
var reflected = new Dictionary<string, float>();
TrackingInputs.Mirror(mirrorInput, reflected);
Check(reflected.Count == mirrorInput.Count, "mirror preserves channel count");
foreach (var (name, value) in mirrorInput)
{
    var opposite = name.Contains("Right") ? name.Replace("Right", "Left") : name.Replace("Left", "Right");
    Check(reflected[opposite] == (name.EndsWith("X") ? -value : value), "mirror " + name);
}
var twice = new Dictionary<string, float>();
TrackingInputs.Mirror(reflected, twice);
Check(mirrorInput.All(p => twice[p.Key] == p.Value), "double mirror");
TrackingInputs.Mirror(new Dictionary<string, float> { ["EyeLeftX"] = -2, ["JawLeft"] = .8f }, reflected);
Check(reflected.Count == 2 && reflected["EyeRightX"] == 2 && reflected["JawRight"] == .8f, "sparse mirror");
var profile = JsonSerializer.Deserialize<FaceProfile>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "EggSalt.json")),
    new JsonSerializerOptions { IncludeFields = true });
profile.Validate();
using var output = new VmbFaceOutput("test", "test", default);
output.Start();
var frame = new FaceFrame();
foreach (var key in Enum.GetValues<FaceKey>()) frame.Set(key, 0, 1);
frame.Set(FaceKey.JawOpen, 0.6f, 1);
frame.Set(FaceKey.JawLeft, 0.4f, 1);
frame.Set(FaceKey.EyeLeftX, -0.5f, 1);
frame.Set(FaceKey.EyeWideLeft, 1, 1);
frame.Set(FaceKey.MouthCornerPullLeft, 0.75f, 1);
frame.Set(FaceKey.MouthCornerSlantLeft, 0.5f, 1);
frame.Set(FaceKey.MouthFrownRight, 0.8f, 1);

byte[][] Pack(params OscMessage[] messages)
{
    var builder = new OscBundleBuilder();
    foreach (var m in messages) builder.Add(m);
    return builder.Flush().Select(x => x.ToArray()).ToArray();
}
byte[][] Encode(FaceFrame f)
{
    var sink = new CollectingOscSink();
    output.Encode(f, sink);
    new VmbFramer().EndFrame(sink);
    return Pack(sink.Messages.ToArray());
}
void Read(byte[] packet, double time) => stream.Read(packet, packet.Length, time);
void Check(bool pass, string what)
{
    if (!pass) throw new Exception(what);
}
var packets = Encode(frame);
var keys = new HashSet<string> { "EyeClosedLeft", "EyeWideLeft", "JawOpen", "EyeLookOutLeft", "EyeConstrictRight" };
var lid = Expression.Compile("lid", "(3 - 3*EyeClosedLeft + EyeWideLeft)/4", keys);
Check(lid.Neutral() == .75f && lid.Evaluate(new Dictionary<string, float>{{ "EyeClosedLeft", 1 }}) == 0, "affine lid");
var gaze = Expression.Compile("gaze", "-EyeLookOutLeft + EyeConstrictRight*2", keys);
Check(gaze.Evaluate(new Dictionary<string, float>{{ "EyeLeftX", -2 }, { "PupilRight", -.25f }}) == -.5f, "signed inputs");
var values = new Dictionary<string, float> { ["JawOpen"] = .5f, ["EyeWideLeft"] = .25f };
var nonlinear = Expression.Compile("custom", "clamp(max(abs(-JawOpen), .1)*min(EyeWideLeft,1)/JawOpen,0,.3)", keys);
Check(nonlinear.Evaluate(values) == .25f && nonlinear.Neutral() == 0, "nested functions and zero divisor");
values["EyeWideLeft"] = .8f;
Check(nonlinear.Evaluate(values) == .3f, "clamp");
Check(Expression.Compile("constant", "-2", keys).Evaluate(values) == -1, "constant output limit");
foreach (var formula in new[]{ "Voice", "Viseme_aa", "Unknown", "JawOpen)", "max(JawOpen)", "JawOpen+",
    "clamp(1,2)", "abs(1,2)", "sin(1)", "10001", new string('-', 257) + "1" })
{
    try { Expression.Compile("bad", formula, keys); throw new Exception("Accepted " + formula); }
    catch (FormatException) { }
}
foreach (string[] invalid in new string[][] { ["+"], ["1","2"], ["input"], ["NaN"], ["call"], ["1","2","clamp"] })
{
    var malformed = new FaceRule { target = "invalid", program = invalid, terms = [] };
    try { new FaceProfile { version = 1, rules = [malformed] }.Validate(); throw new Exception("Accepted malformed program"); }
    catch (FormatException) { }
}
var combinedRule = new FaceRule { target = "x", combine = "Multiply", min = -.1f, max = .4f,
    terms = [Expression.Input("JawOpen", 2), Expression.Input("EyeClosedLeft", 1, true)] };
new FaceProfile { version = 1, rules = [combinedRule] }.Validate();
foreach (int unsupported in new[] { 0, 3 })
{
    try { new FaceProfile { version = unsupported, rules = [lid] }.Validate(); throw new Exception("Accepted unsupported version"); }
    catch (FormatException) { }
}
var inputs = new Dictionary<string, float> { ["JawOpen"] = .5f, ["EyeClosedLeft"] = .75f };
foreach (var k in Enum.GetNames<FaceKey>())
{
    var channel = new Dictionary<string, float> { [k] = 0 };
    bool eye = k.StartsWith("Eye");
    Check(TrackingInputs.Eyes(channel) == eye, "eye tracking " + k);
    Check(TrackingInputs.Face(channel) == (!eye && !k.StartsWith("Pupil")), "face tracking " + k);
}
Check(TrackingInputs.Eyes(inputs) && TrackingInputs.Face(inputs), "mixed input");
var inverted = new FaceRule { terms = [Expression.Input("JawOpen", 1, true)], min = 0, max = 1 };
Check(inverted.Neutral() == 1, "inverted rest");
Check(inverted.Evaluate(new Dictionary<string, float>{{ "JawOpen", 2 }}) == 0, "ordinary lower clamp");
var sum = new FaceRule { terms = [Expression.Input("JawOpen", .3f), Expression.Input("JawOpen", .7f)] };
Check(sum.Evaluate(inputs) == .5f, "legacy sum");
var parts = sum.terms.Select(t => new ShapeCompiler.Part { mapping = t }).ToList();
FaceRule Shape() => new ShapeCompiler().Compile("Open", "Body", parts);
Check(Shape().Evaluate(inputs) == .35f, "strongest contribution");
var weight = Expression.Compile("weight", "JawOpen", keys);
parts.Clear();
parts.Add(new ShapeCompiler.Part { mapping = Expression.Input("JawOpen", 2), weight = weight });
Check(Shape().Evaluate(inputs) == .5f, "dynamic weight and multiplier");
parts.Add(new ShapeCompiler.Part { source = Expression.Compile("direct", ".9", keys) });
parts.Add(new ShapeCompiler.Part { kind = ShapeCompiler.Kind.Upper, weight = weight,
    source = Expression.Compile("upper", ".2", keys) });
Check(Math.Abs(Shape().Evaluate(inputs) - .6f) < .00001f, "partial upper limit");
Check(Shape().Neutral() == .9f, "disabled upper limit");
parts.Clear();
parts.Add(new ShapeCompiler.Part { kind = ShapeCompiler.Kind.Lower, scale = .5f, source = inverted });
Check(Shape().Neutral() == .5f, "static weighted lower limit");
Check(combinedRule.Evaluate(inputs) == .25f, "invert and multiply");
combinedRule.combine = "Max";
Check(combinedRule.Evaluate(inputs) == .4f, "max and clamp");
combinedRule.combine = "Min";
Check(combinedRule.Evaluate(inputs) == .25f, "min");
if (args.Length >= 2 && args[0] == "--profile")
{
    var exported = JsonSerializer.Deserialize<FaceProfile>(File.ReadAllText(args[1]), new JsonSerializerOptions { IncludeFields = true });
    exported.Validate();
    foreach (var term in (exported.rules ?? []).SelectMany(r => r.terms))
        Check(Enum.TryParse<FaceKey>(term.key, out _), "Unknown VMB input " + term.key);
    Console.WriteLine($"Validated {exported.TargetCount} {exported.mode ?? "native"} targets");
    if (args.Length == 3)
    {
        var baseline = JsonSerializer.Deserialize<FaceProfile>(File.ReadAllText(args[2]), new JsonSerializerOptions { IncludeFields = true });
        baseline.Validate();
        Check(!exported.IsVrcft && !baseline.IsVrcft, "reference parity requires native profiles");
        Check(baseline.rules.Length == exported.rules.Length, "different target count");
        var random = new Random(42);
        // Compare valid UE frames. Only gaze and normalized pupils are signed.
        var samples = Enumerable.Range(0, 100).Select(_ => Enum.GetValues<FaceKey>()
            .ToDictionary(k => k.ToString(), k => k is FaceKey.EyeLeftX or FaceKey.EyeRightX or
                FaceKey.EyeLeftY or FaceKey.EyeRightY or FaceKey.PupilLeft or FaceKey.PupilRight
                ? random.NextSingle() * 2 - 1 : random.NextSingle())).ToArray();
        foreach (var rule in exported.rules)
        {
            var prior = baseline.rules.Single(r => r.mesh == rule.mesh && r.target == rule.target);
            Check(Math.Abs(rule.Neutral() - prior.Neutral()) < .00001f, rule.target + " neutral");
            foreach (var sample in samples)
                Check(Math.Abs(rule.Evaluate(sample) - prior.Evaluate(sample)) < .00001f, rule.target + " regression");
        }
        Console.WriteLine("PASS: reference parity on 100 frames and neutral");
    }
}
Check(packets.Length > 1, "expected multiple datagrams");
foreach (var packet in packets.SkipLast(1)) Read(packet, 0);
Check(!stream.Live, "partial frame");
Read(packets.Last(), .01);
Check(stream.Values.Count == FaceType.ScalarCount && stream.Values["EyeLeftX"] == -0.5f, "signed frame");
float[] expected = [0.6f, 1, 0.7f, -0.8f, 0.4f];
for (int i = 0; i < expected.Length; i++)
    Check(Math.Abs(profile.rules[i].Evaluate(stream.Values) - expected[i]) < .0001, profile.rules[i].target);
var axis = new FaceRule { terms = [new FaceTerm { key = "EyeLeftX", direction = -1 }] };
Check(axis.Evaluate(stream.Values) == .5f, "left out");
axis.terms[0].direction = 1;
Check(axis.Evaluate(stream.Values) == 0, "left in");
var eyes = new Dictionary<string, float> {
    ["EyeLeftX"] = -0.4f, ["EyeRightX"] = 0.7f, ["EyeLeftY"] = -0.25f, ["EyeRightY"] = 0.75f,
    ["EyeClosedRight"] = 1, ["EyeSquintRight"] = 0.5f, ["PupilRight"] = -0.8f
};
float Eye(string name) => profile.rules.Single(rule => rule.target == "FT/v2/" + name).Evaluate(eyes);
Check(Eye("EyeLidLeft") == .75f && Eye("EyeLidRight") == 0, "right blink only");
Check(Eye("EyeSquintLeft") == 0 && Eye("EyeSquintRight") == .5f, "right squint only");
Check(Eye("EyeLeftX") == -.4f && Eye("EyeRightX") == .7f && Eye("EyeY") == .25f, "gaze axes");
Check(Eye("PupilConstrict") == .4f, "pupil sign");
Check(profile.eyeBones.Yaw(1, true) == 33.6f && profile.eyeBones.Yaw(1, false) == 45f &&
    profile.eyeBones.Pitch(1) == -29.57f && profile.eyeBones.Pitch(-1) == 29.57f, "eye limits");
var sparse = new FaceFrame();
sparse.Set(FaceKey.JawOpen, 0, 1);
var lost = Encode(frame);
Read(lost[0], .02);
foreach (var packet in Encode(sparse)) Read(packet, .03);
Check(stream.Gaps == 1 && stream.Values.Count == 1 && stream.Values["JawOpen"] == 0, "lost end, explicit zero");
Check(profile.rules[1].Evaluate(stream.Values) == .75f, "missing eyelid");
var bad = Pack(new OscMessage("/VMB/Hello", "2"))[0];
var good = Pack(new OscMessage("/VMB/Hello", "1"))[0];
Read(bad, .04);
Read(Pack(new OscMessage("/VMB/Face/Val", "JawOpen", 1f), new OscMessage("/VMB/Face/End", 4))[0], .05);
Check(stream.Incompatible && !stream.Live, "version gate");
Read(good, .06);
foreach (var packet in Encode(frame)) Read(packet, .07);
Check(stream.Live && !stream.Incompatible, "version recovery");
stream.Tick(.6);
Check(!stream.Live, "timeout");
foreach (var packet in Encode(frame)) Read(packet, .61);
Check(stream.Live, "resume");
int committed = stream.Frames;
foreach (int seq in new[] { stream.Sequence, stream.Sequence - 1 })
    Read(Pack(new OscMessage("/VMB/Face/Val", "JawOpen", 0f), new OscMessage("/VMB/Face/End", seq))[0], .62);
Check(stream.Frames == committed && stream.Values["JawOpen"] == .6f, "duplicate or stale End");
Read(Pack(new OscMessage("/VMB/Face/Val", "JawOpen", 1f))[0], .63);
stream.Tick(.91);
Read(Pack(new OscMessage("/VMB/Face/End", stream.Sequence + 1))[0], .92);
Check(stream.Frames == committed && stream.Values["JawOpen"] == .6f, "expired partial frame");
Read(Pack(new OscMessage("/VMB/Face/Val", "JawOpen", float.NaN),
    new OscMessage("/VMB/Face/Head", 0f, 0f, 0f, 0f, 0f, 0f, 1f),
    new OscMessage("/VMB/Face/End", stream.Sequence + 1))[0], .93);
Check(stream.Frames == committed, "malformed float and head-only frame");
var duplicate = new FaceProfile { version = 1, rules = [profile.rules[0], profile.rules[0]] };
try { duplicate.Validate(); throw new Exception("Duplicate target accepted"); }
catch (FormatException) { }
foreach (var packet in packets)
    for (int n = 0; n < packet.Length; n++) new FaceStream().Read(packet, n, 0);
Console.WriteLine($"PASS: {packets.Length} bundles, {stream.Values.Count} entries, mapping, loss, version, timeout, recovery, truncation");

if (args.Length == 2 && args[0] == "--send")
{
    using var udp = new UdpClient();
    var endpoint = new IPEndPoint(IPAddress.Loopback, int.Parse(args[1]));
    void Send(byte[] packet) => udp.Send(packet, packet.Length, endpoint);
    void Run(FaceFrame f)
    {
        for (int i = 0; i < 50; i++)
        {
            foreach (var packet in Encode(f)) Send(packet);
            Thread.Sleep(20);
        }
    }
    Run(frame);
    Send(bad);
    Thread.Sleep(700);
    Send(good);
    Run(sparse);
    Thread.Sleep(900);
    Run(frame);
}
