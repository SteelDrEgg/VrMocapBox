using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.Json;
using VrMocapBox.Adapters.IFacialMocap;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.IFacialMocap.Tests;

public class IfmTests
{
    private const string V1Sample =
        "mouthSmile_R-0|eyeLookOut_L-12|eyeLookIn_L-0|eyeBlink_L-100|browInnerUp-20|mouthShrugUpper--26|jawOpen-55|cheekPuff-40|" +
        "=head#-21.488958,-6.038993,-6.6019735,-0.030653415,-0.10287084,-0.6584072|rightEye#6.0297494,2.4403017,0.25649446|leftEye#6.8798017,2.8735924,-0.17682181|";

    private static int FreePort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static FaceFrame Decode(string text)
    {
        var p = new IfmPacket();
        Assert.True(IfmProtocol.TryParse(text, p));
        var f = new FaceFrame();
        ArkitMapping.ToFace(p, f, 1);
        return f;
    }

    private static float Get(FaceFrame f, FaceKey k) { Assert.True(f.TryGet(k, out float v), k.ToString()); return v; }

    [Fact]
    public void ParsesV1Packet()
    {
        var p = new IfmPacket();
        Assert.True(IfmProtocol.TryParse(V1Sample, p));
        Assert.True(p.TryGet("jawOpen", out float jaw));
        Assert.Equal(0.55f, jaw, 4);
        Assert.True(p.TryGet("mouthShrugUpper", out float shrug));
        Assert.Equal(0f, shrug); // negative clamped, but the token still parses
        Assert.False(p.TryGet("mouthPucker", out _));
        Assert.True(p.HasHead && p.HasLeftEye && p.HasRightEye);
        Assert.Equal(-21.488958f, p.HeadRotation.X, 4);
        Assert.Equal(-0.6584072f, p.HeadPosition.Z, 5);
        Assert.Equal(2.8735924f, p.LeftEye.Y, 5);
    }

    [Fact]
    public void ParsesV2Separator()
    {
        var p = new IfmPacket();
        Assert.True(IfmProtocol.TryParse("jawOpen&30|eyeBlink_R&100|=head#0,0,0,0,0,0|", p));
        Assert.True(p.TryGet("jawOpen", out float v));
        Assert.Equal(0.3f, v, 4);
    }

    [Fact]
    public void RejectsGarbageAndSkipsUnknownNames()
    {
        var p = new IfmPacket();
        Assert.False(IfmProtocol.TryParse("hello world", p));
        Assert.False(IfmProtocol.TryParse("", p));
        Assert.True(IfmProtocol.TryParse("hapihapi-3|jawOpen-x|tongueOut-10|", p));
        Assert.True(p.TryGet("tongueOut", out _));
        Assert.False(p.TryGet("jawOpen", out _));
    }

    [Fact]
    public void MapsArkitToUnifiedExpressions()
    {
        var f = Decode(V1Sample);
        Assert.Equal(0.55f, Get(f, FaceKey.JawOpen), 4);
        Assert.Equal(0.2f, Get(f, FaceKey.BrowInnerUpLeft), 4);
        Assert.Equal(0.2f, Get(f, FaceKey.BrowInnerUpRight), 4);
        Assert.Equal(0.4f, Get(f, FaceKey.CheekPuffLeft), 4);
        // The wire is mirrored: eyeBlink_L is the user's right eye, eyeLookOut_L the right eye looking out (= right).
        Assert.Equal(1f, Get(f, FaceKey.EyeClosedRight), 4);
        Assert.Equal(MathF.Tan(0.12f * 30f * MathF.PI / 180), Get(f, FaceKey.EyeRightX), 4);   // weight 0.12 → 3.6°, stored as tan
        Assert.False(f.TryGet(FaceKey.EyeRightY, out _));   // no up/down weights: absent, not zero
        Assert.False(f.TryGet(FaceKey.EyeClosedLeft, out _));
        Assert.False(f.TryGet(FaceKey.MouthClosed, out _));
        Assert.True(f.TryGetHead(out _));
    }

    [Fact]
    public void ArkitRoundTripsThroughTheFaceType()
    {
        var src = new IfmPacket();
        var rnd = new Random(7);
        foreach (var name in IfmProtocol.BlendshapeNames) src.Set(name, (float)Math.Round(rnd.NextDouble(), 2));
        // gaze: only one direction per axis can be non-zero for a lossless round trip
        src.Set("eyeLookIn_L", 0.3f); src.Set("eyeLookOut_L", 0);
        src.Set("eyeLookUp_L", 0); src.Set("eyeLookDown_L", 0.25f);
        src.Set("eyeLookIn_R", 0); src.Set("eyeLookOut_R", 0.6f);
        src.Set("eyeLookUp_R", 0.1f); src.Set("eyeLookDown_R", 0);
        src.HeadRotation = new Vector3(-12, 25, 7);
        src.HeadPosition = new Vector3(0.01f, -0.02f, -0.5f);
        src.HasHead = true;

        var face = new FaceFrame();
        ArkitMapping.ToFace(src, face, 1);
        var back = new IfmPacket();
        Assert.Equal(52, ArkitMapping.FromFace(face, back));
        foreach (var name in IfmProtocol.BlendshapeNames)
        {
            Assert.True(back.TryGet(name, out float b), name);
            src.TryGet(name, out float a);
            Assert.True(MathF.Abs(a - b) < 1e-5f, $"{name}: {a} vs {b}");
        }
        Assert.True(Vector3.Distance(src.HeadRotation, back.HeadRotation) < 1e-3f, back.HeadRotation.ToString());
        Assert.True(Vector3.Distance(src.HeadPosition, back.HeadPosition) < 1e-6f);
    }

    [Fact]
    public void GazeIsTheTangentOfTheAngleAndSaturatesOnOutput()
    {
        var face = new FaceFrame();
        face.Set(FaceKey.EyeRightX, 1f, 1);     // 45°: past EyeMaxDegrees, the weight saturates
        face.Set(FaceKey.EyeRightY, -MathF.Tan(10f * MathF.PI / 180), 1);   // 10° down
        var p = new IfmPacket();
        ArkitMapping.FromFace(face, p);
        Assert.True(p.TryGet("eyeLookOut_R", out float outR));
        Assert.Equal(1f, outR, 5);
        Assert.True(p.TryGet("eyeLookDown_R", out float down));
        Assert.Equal(10f / ArkitMapping.EyeMaxDegrees, down, 4);
        Assert.Equal(10f, p.RightEye.X, 3);   // eye section: X = pitch, positive = down
        Assert.Equal(45f, p.RightEye.Y, 3);   // Y = yaw, positive = right
    }

    [Fact]
    public void OutputSkipsAbsentEntries()
    {
        var face = new FaceFrame();
        face.Set(FaceKey.JawOpen, 0.5f, 1);
        face.Set(FaceKey.MouthCornerPullLeft, 0.2f, 1); // MouthCornerSlantLeft absent: average of the present ones
        var p = new IfmPacket();
        Assert.Equal(2, ArkitMapping.FromFace(face, p));
        string text = IfmProtocol.Format(p);
        Assert.StartsWith("jawOpen-50|mouthSmile_R-20|=head#0,0,0,0,0,0|rightEye#0,0,0|leftEye#0,0,0|", text);
    }

    [Fact]
    public void DeviceCaptureTurningLeftClosingLeftEyeLookingRight()
    {
        // Fragment of a real capture: head turned left, left eye closed, eyes looking right.
        var f = Decode("eyeBlink_R-84|eyeBlink_L-0|eyeLookOut_L-78|eyeLookIn_R-87|jawLeft-3|jawRight-0|" +
                       "=head#6.913882,-16.789532,1.5519278,-0.051900495,0.004331888,0.022671144|rightEye#5.767949,30.833189,3.432992|leftEye#6.1192,27.809898,3.2181187|");
        Assert.Equal(0.84f, Get(f, FaceKey.EyeClosedLeft), 4);
        Assert.Equal(0f, Get(f, FaceKey.EyeClosedRight), 4);
        Assert.True(Get(f, FaceKey.EyeLeftX) > 0.45f);   // looking right: weight 0.87 → 26°, tan ≈ 0.49
        Assert.True(Get(f, FaceKey.EyeRightX) > 0.4f);   // weight 0.78 → 23°, tan ≈ 0.43
        Assert.Equal(0.03f, Get(f, FaceKey.JawRight), 4);
        Assert.True(f.TryGetHead(out var head));
        Assert.True(PoseFrame.ToEuler(head.Rotation).Y < -10); // turned left = negative yaw in Unity
    }

    [Fact]
    public void FormatParsesBack()
    {
        var p = new IfmPacket();
        p.Set("jawOpen", 0.333f);
        p.HeadRotation = new Vector3(1.5f, -2, 3); p.HeadPosition = new Vector3(0.1f, 0.2f, -0.3f); p.HasHead = true;
        var q = new IfmPacket();
        Assert.True(IfmProtocol.TryParse(IfmProtocol.Format(p), q));
        Assert.True(q.TryGet("jawOpen", out float v));
        Assert.Equal(0.33f, v, 4);
        Assert.Equal(p.HeadRotation, q.HeadRotation);
        Assert.Equal(p.HeadPosition, q.HeadPosition);
    }

    [Fact]
    public void UnityEulerMatchesToEuler()
    {
        var q = IfmProtocol.UnityEuler(20, -35, 10);
        var e = PoseFrame.ToEuler(q);
        Assert.Equal(20, e.X, 3); Assert.Equal(-35, e.Y, 3); Assert.Equal(10, e.Z, 3);
    }

    [Fact]
    public void SettingsParseTolerantlyAndRoundTrip()
    {
        var s = IfmSourceSettings.FromJson(J("""{"phoneAddress":" 192.168.1.7 ","port":70000}"""));
        Assert.Equal("192.168.1.7", s.PhoneAddress);
        Assert.Equal(IfmProtocol.DefaultPort, s.Port);
        Assert.Equal(s, IfmSourceSettings.FromJson(s.ToJson()));
        Assert.Equal(new IfmSourceSettings(), IfmSourceSettings.FromJson(default));

        var o = IfmOutputSettings.FromJson(J("""{"address":"","port":"x","rateHz":-1}"""));
        Assert.Equal(new IfmOutputSettings(), o);
        var o2 = IfmOutputSettings.FromJson(J("""{"address":"10.0.0.2","port":50000,"rateHz":30}"""));
        Assert.Equal(o2, IfmOutputSettings.FromJson(o2.ToJson()));
    }

    [Fact]
    public void SourceHandlesPacketsIntoFrames()
    {
        using var s = new IfmSource("in", "in", J("{}"));
        Assert.False(s.HandlePacket("nonsense", 5));
        Assert.True(s.HandlePacket(V1Sample, 5));
        var snap = new FaceFrame();
        s.Frames.Snapshot(snap);
        Assert.Equal(0.55f, Get(snap, FaceKey.JawOpen), 4);
        Assert.Contains(s.Frames.Entries, e => e.Key.Name == "Head");
    }

    [Fact]
    public void LoopbackOutputToSourceWithHandshake()
    {
        int listenPort = FreePort();

        using var source = new IfmSource("in", "in", J($$"""{"phoneAddress":"","port":{{listenPort}}}"""));
        source.Start();
        try
        {
            Assert.Equal(listenPort, source.LocalPort);
            using var output = new IfmOutput("out", "out", J($$"""{"address":"127.0.0.1","port":{{listenPort}},"rateHz":60}"""));
            output.Start();
            var face = new FaceFrame();
            face.Set(FaceKey.JawOpen, 0.4f, 1);
            face.SetHead(new RigidTransform(new Vector3(0, 0, 0.5f), Quaternion.Identity), 1);

            var snap = new FaceFrame();
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(5))
            {
                output.Send(face, Stopwatch.GetTimestamp());
                Thread.Sleep(20);
                source.Frames.Snapshot(snap);
                if (snap.TryGet(FaceKey.JawOpen, out _)) break;
            }
            Assert.Equal(0.4f, Get(snap, FaceKey.JawOpen), 4);
            Assert.True(snap.TryGetHead(out var head));
            Assert.Equal(0.5f, head.Position.Z, 5);
            Assert.Equal(EndpointState.Running, source.Status.State);
            Assert.Equal(EndpointState.Running, output.Status.State);
        }
        finally { source.Stop(); }
        Assert.Equal(EndpointState.Stopped, source.Status.State);
    }

    [Fact]
    public void SourceSendsStartMessageToPhone()
    {
        using var phone = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        phone.Client.ReceiveTimeout = 5000;
        int phonePort = ((IPEndPoint)phone.Client.LocalEndPoint!).Port;
        using var source = new IfmSource("in", "in", J($$"""{"phoneAddress":"127.0.0.1","port":{{FreePort()}}}""")) { PhonePort = phonePort };
        source.Start();
        try
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            var data = phone.Receive(ref from);
            Assert.Equal(IfmProtocol.StartMessage, Encoding.ASCII.GetString(data));
        }
        finally { source.Stop(); }
    }
}
