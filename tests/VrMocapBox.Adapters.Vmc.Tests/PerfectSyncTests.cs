using System.Text.Json;
using VrMocapBox.Adapters.Vmc;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmc.Tests;

public class PerfectSyncTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static FaceFrame Receive(params OscMessage[] messages)
    {
        var src = new VmcFaceInput("f", "f");
        src.Start();
        foreach (var m in messages) src.HandleMessage(m, 7);
        src.EndPacket(7);
        var f = (FaceFrame)src.Frames.Type.CreateFrame();
        src.Frames.Snapshot(f);
        return f;
    }

    private static IReadOnlyList<OscMessage> Send(FaceFrame face, string settings = "{}")
    {
        var sink = new CollectingOscSink();
        new VmcFaceOutput("o", "o", J(settings)).Encode(face, sink);
        return sink.Messages;
    }

    private static OscMessage Blend(string name, float v) => new(VmcAddresses.BlendVal, name, v);

    [Fact]
    public void Table_has_52_distinct_names()
    {
        Assert.Equal(52, PerfectSync.Count);
        Assert.Equal(52, PerfectSync.Names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Input_matches_both_spellings_and_ignores_other_names()
    {
        var f = Receive(Blend("JawOpen", 0.5f), Blend("eyeBlinkLeft", 0.8f), Blend("Blink", 1f), Blend("A", 1f));
        Assert.True(f.TryGet(FaceKey.JawOpen, out float jaw));
        Assert.Equal(0.5f, jaw);
        Assert.True(f.TryGet(FaceKey.EyeClosedLeft, out float bl));
        Assert.Equal(0.8f, bl);
        Assert.False(f.TryGet(FaceKey.EyeClosedRight, out _));
        Assert.Equal(2, f.Count);
    }

    [Fact]
    public void Input_ignores_other_addresses_and_counts_malformed()
    {
        var src = new VmcFaceInput("f", "f");
        src.Start();
        Assert.False(src.HandleMessage(new OscMessage(VmcAddresses.BonePos, "Head", 0f, 0f, 0f, 0f, 0f, 0f, 1f), 1));
        Assert.False(src.HandleMessage(new OscMessage(VmcAddresses.BlendApply), 1));
        Assert.True(src.HandleMessage(new OscMessage(VmcAddresses.BlendVal, "JawOpen"), 1));
        Assert.True(src.HandleMessage(Blend("JawOpen", float.NaN), 1));
        src.EndPacket(1);
        Assert.Equal(2, src.MalformedCount);
        Assert.Empty(src.Frames.Entries);
    }

    [Fact]
    public void Input_keeps_values_across_packets()
    {
        var src = new VmcFaceInput("f", "f");
        src.Start();
        src.HandleMessage(Blend("JawOpen", 0.5f), 1);
        src.EndPacket(1);
        src.HandleMessage(Blend("TongueOut", 0.25f), 2);
        src.EndPacket(2);
        var f = (FaceFrame)src.Frames.Type.CreateFrame();
        src.Frames.Snapshot(f);
        Assert.True(f.TryGet(FaceKey.JawOpen, out float jaw));
        Assert.Equal(0.5f, jaw);
        Assert.True(f.TryGet(FaceKey.TongueOut, out float t));
        Assert.Equal(0.25f, t);
    }

    [Fact]
    public void Gaze_follows_the_eye_directions()
    {
        // both eyes look right: left eye in, right eye out; both look up
        var f = Receive(Blend("EyeLookInLeft", 1f), Blend("EyeLookOutRight", 1f), Blend("EyeLookUpLeft", 0.5f), Blend("EyeLookUpRight", 0.5f));
        Assert.True(f.TryGet(FaceKey.EyeLeftX, out float lx));
        Assert.True(f.TryGet(FaceKey.EyeRightX, out float rx));
        Assert.True(f.TryGet(FaceKey.EyeLeftY, out float ly));
        Assert.Equal(MathF.Tan(30 * MathF.PI / 180), lx, 4);
        Assert.Equal(lx, rx, 5);
        Assert.Equal(MathF.Tan(15 * MathF.PI / 180), ly, 4);
    }

    [Fact]
    public void Output_uses_unity_names_by_default_and_apple_on_request()
    {
        var face = new FaceFrame();
        face.Set(FaceKey.EyeClosedLeft, 0.5f, 1);
        Assert.Equal("EyeBlinkLeft", (string)Send(face).Single().Arguments[0]);
        Assert.Equal("eyeBlinkLeft", (string)Send(face, """{"naming":"apple"}""").Single().Arguments[0]);
        Assert.All(Send(face), m => Assert.Equal(VmcAddresses.BlendVal, m.Address));
    }

    [Fact]
    public void Output_averages_ue_keys_and_skips_absent_shapes()
    {
        var face = new FaceFrame();
        face.Set(FaceKey.MouthCornerPullLeft, 0.2f, 1);
        face.Set(FaceKey.MouthCornerSlantLeft, 0.6f, 1);
        var sent = Send(face);
        var smile = Assert.Single(sent);
        Assert.Equal("MouthSmileLeft", smile.Arguments[0]);
        Assert.Equal(0.4f, (float)smile.Arguments[1], 5);
        Assert.Empty(Send(new FaceFrame()));
    }

    [Fact]
    public void Arkit_round_trip_is_lossless()
    {
        var rng = new Random(1);
        var sent = new Dictionary<string, float>();
        var messages = new List<OscMessage>();
        for (int i = 0; i < PerfectSync.Count; i++)
        {
            string name = PerfectSync.NameOf(i, PerfectSyncNaming.Unity);
            float v = (float)rng.NextDouble();
            sent[name] = v;
            messages.Add(Blend(name, v));
        }
        // keep each eye pair one-sided so the axis split can reproduce it
        foreach (var n in new[] { "EyeLookOutLeft", "EyeLookDownLeft", "EyeLookInRight", "EyeLookDownRight" })
        {
            sent[n] = 0;
            messages.RemoveAll(m => (string)m.Arguments[0] == n);
            messages.Add(Blend(n, 0));
        }

        var back = Send(Receive([.. messages]));
        Assert.Equal(52, back.Count);
        foreach (var m in back)
            Assert.Equal(sent[(string)m.Arguments[0]], (float)m.Arguments[1], 4);
    }

    [Fact]
    public void Settings_round_trip_and_bad_values_fall_back()
    {
        var o = new VmcFaceOutput("o", "o", J("""{"naming":"apple"}"""));
        Assert.Equal(PerfectSyncNaming.Apple, VmcFaceOutputSettings.FromJson(o.GetSettings()).Naming);
        Assert.Equal(PerfectSyncNaming.Unity, VmcFaceOutputSettings.FromJson(J("""{"naming":"vrm"}""")).Naming);
        Assert.Equal(PerfectSyncNaming.Unity, VmcFaceOutputSettings.FromJson(J("""{"naming":"5"}""")).Naming);
    }

    [Fact]
    public void Registered_with_a_naming_field_on_the_output()
    {
        var reg = new AdapterRegistry();
        VmcAdapters.Register(reg);
        Assert.Empty(reg.Find(VmcFaceInput.KindName, true)!.Fields);
        var field = Assert.Single(reg.Find(VmcFaceInput.KindName, false)!.Fields);
        Assert.Equal(EndpointFieldKind.Choice, field.Kind);
        Assert.Equal("unity", field.DefaultValue);
        Assert.Equal(FaceType.Instance, reg.Find(VmcFaceInput.KindName, false)!.DataType);
    }
}
