using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.VrChat.Tests;

public class VrcftTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static float Get(FaceFrame f, FaceKey k) { Assert.True(f.TryGet(k, out float v), k.ToString()); return v; }

    private static byte[] Blob(params (int Index, byte Value)[] bytes)
    {
        var b = new byte[NativeFace.BlobLength];
        foreach (var (i, v) in bytes) b[i] = v;
        return b;
    }

    private static byte[] BlobMsg(byte[] blob) => OscWriter.ToBytes(new OscMessage(NativeFace.Address, blob));

    /// <summary>Like VRCFT: every datagram is a bundle (time tag in Unix seconds) with the blob and the legacy eye messages.</summary>
    private static byte[] VrcftBundle(byte[] blob) => OscWriter.ToBytes(new OscBundle((ulong)1_765_000_000 << 32, [
        new OscMessage(NativeFace.Address, blob),
        new OscMessage("/tracking/eye/LeftRightPitchYaw", 1f, 2f, 3f, 4f),
        new OscMessage("/tracking/eye/EyesClosedAmount", 0.5f),
    ]));

    private static FaceFrame Snapshot(VrcftSource s)
    {
        var f = new FaceFrame();
        s.Frames.Snapshot(f);
        return f;
    }

    [Fact]
    public void BlobIs102BytesAndExpressionsFollowFaceKeyOrder()
    {
        Assert.Equal(102, NativeFace.BlobLength);
        var s = new VrcftSource("in", "in", J("{}"));
        // byte 14 = first UE (EyeSquintRight), 14 + JawOpen, last byte = last UE (NeckFlexLeft)
        Assert.Equal(1, s.HandleDatagram(BlobMsg(Blob((14, 255), (14 + (int)FaceKey.JawOpen, 51), (101, 102))), 5));
        var f = Snapshot(s);
        Assert.Equal(1f, Get(f, FaceKey.EyeSquintRight));
        Assert.Equal(0.2f, Get(f, FaceKey.JawOpen), 5);
        Assert.Equal(0.4f, Get(f, FaceKey.NeckFlexLeft), 5);
        Assert.Equal(0f, Get(f, FaceKey.TongueOut));
        Assert.Equal(5, f.TimestampOf(FaceKey.JawOpen));
        Assert.False(f.TryGet(FaceKey.PupilDiameterLeft, out _));
        Assert.False(f.TryGetHead(out _));
    }

    [Fact]
    public void EyeBytesDecodeAsVrcftEncodesThem()
    {
        // VRCFT: right out/in/up/down = x+, x-, y+, y-; left out/in = x-, x+ (UnifiedData.cs)
        var s = new VrcftSource("in", "in", J("{}"));
        s.HandleDatagram(BlobMsg(Blob((0, 51), (3, 102), (4, 153), (6, 255), (8, 204), (9, 51), (10, 102), (13, 51))), 1);
        var f = Snapshot(s);
        Assert.Equal(0.2f, Get(f, FaceKey.EyeRightX), 5);   // looking right
        Assert.Equal(-0.4f, Get(f, FaceKey.EyeRightY), 5);  // looking down
        Assert.Equal(-0.6f, Get(f, FaceKey.EyeLeftX), 5);   // left eye looking out = to the left
        Assert.Equal(1f, Get(f, FaceKey.EyeLeftY), 5);
        Assert.Equal(0.8f, Get(f, FaceKey.EyeClosedRight), 5);
        Assert.Equal(0.2f, Get(f, FaceKey.EyeClosedLeft), 5);
        Assert.Equal(0.4f, Get(f, FaceKey.PupilRight), 5);  // dilated
        Assert.Equal(-0.2f, Get(f, FaceKey.PupilLeft), 5);  // constricted
    }

    [Fact]
    public void SwitchesLeaveTheirEntriesAbsent()
    {
        var blob = Blob((0, 255), (14, 255), (14 + (int)FaceKey.JawOpen, 255));
        var noEyes = new VrcftSource("in", "in", J("""{"eyes":false}"""));
        noEyes.HandleDatagram(BlobMsg(blob), 1);
        var f = Snapshot(noEyes);
        Assert.Equal(1f, Get(f, FaceKey.JawOpen));
        foreach (var k in new[] { FaceKey.EyeSquintRight, FaceKey.EyeWideLeft, FaceKey.EyeRightX, FaceKey.EyeClosedLeft, FaceKey.PupilRight })
            Assert.False(f.TryGet(k, out _), k.ToString());

        var noFace = new VrcftSource("in", "in", J("""{"face":false}"""));
        noFace.HandleDatagram(BlobMsg(blob), 1);
        f = Snapshot(noFace);
        Assert.False(f.TryGet(FaceKey.JawOpen, out _));
        Assert.Equal(1f, Get(f, FaceKey.EyeSquintRight));
        Assert.Equal(1f, Get(f, FaceKey.EyeRightX));
        Assert.Equal(12, f.Count); // 4 eye expressions + 4 gaze + 2 closed + 2 pupil
    }

    [Fact]
    public void VrcftBundleDecodesAndOtherMessagesAreIgnored()
    {
        var s = new VrcftSource("in", "in", J("{}"));
        Assert.Equal(1, s.HandleDatagram(VrcftBundle(Blob((14 + (int)FaceKey.JawOpen, 255))), 1));
        Assert.Equal(1f, Get(Snapshot(s), FaceKey.JawOpen));
        Assert.Equal(0, s.HandleDatagram(OscWriter.ToBytes(new OscMessage(NativeFace.Address, new byte[101])), 2));
        Assert.Equal(0, s.HandleDatagram(OscWriter.ToBytes(new OscMessage(NativeFace.Address, 1f)), 3));
        Assert.Equal(0, s.HandleDatagram(OscWriter.ToBytes(new OscMessage("/avatar/parameters/FT/v2/JawOpen", 1f)), 4));
        Assert.Equal(0, s.HandleDatagram([1, 2, 3], 5));
        Assert.Equal(1, Snapshot(s).TimestampOf(FaceKey.JawOpen));
    }

    [Fact]
    public void StatusHintsWhenOnlyAnimatorParametersArrive()
    {
        var s = new VrcftSource("in", "in", J("{}"));
        long t = Stopwatch.Frequency;
        s.UpdateStatus(t);
        Assert.Equal(EndpointState.Starting, s.Status.State);
        string listening = s.Status.Message;

        s.HandleDatagram(OscWriter.ToBytes(new OscMessage("/avatar/parameters/FT/v2/JawOpen", 1f)), t);
        s.UpdateStatus(t);
        Assert.Equal(EndpointState.Starting, s.Status.State);
        Assert.NotEqual(listening, s.Status.Message);

        s.HandleDatagram(BlobMsg(Blob()), t + 1);
        s.UpdateStatus(t + 1);
        Assert.Equal(EndpointState.Running, s.Status.State);

        s.UpdateStatus(t + 1 + 3 * Stopwatch.Frequency); // blobs stopped, animator parameters too
        Assert.Equal(EndpointState.Starting, s.Status.State);
        Assert.Equal(listening, s.Status.Message);
    }

    [Fact]
    public void SettingsParseTolerantlyAndRoundTrip()
    {
        Assert.Equal(new VrcftSourceSettings(9000, true, true), VrcftSourceSettings.FromJson(J("{}")));
        Assert.Equal(9000, VrcftSourceSettings.FromJson(J("""{"port":70000}""")).Port);
        Assert.True(VrcftSourceSettings.FromJson(J("""{"face":"no"}""")).Face);
        var s = VrcftSourceSettings.FromJson(J("""{"port":9002,"face":false,"eyes":true}"""));
        Assert.Equal(new VrcftSourceSettings(9002, false, true), s);
        Assert.Equal(s, VrcftSourceSettings.FromJson(s.ToJson()));
    }

    [Fact]
    public void ReceivesOverUdp()
    {
        int port;
        using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        using var source = new VrcftSource("in", "in", J($$"""{"port":{{port}}}"""));
        source.Start();
        Assert.Equal(port, source.LocalPort);
        using var sender = new UdpClient();
        var to = new IPEndPoint(IPAddress.Loopback, port);
        var snap = new FaceFrame();
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            sender.Send(VrcftBundle(Blob((14 + (int)FaceKey.JawOpen, 102))), to);
            Thread.Sleep(20);
            source.Frames.Snapshot(snap);
            if (snap.TryGet(FaceKey.JawOpen, out _) && source.Status.State == EndpointState.Running) break;
        }
        Assert.Equal(0.4f, Get(snap, FaceKey.JawOpen), 5);
        Assert.Equal(EndpointState.Running, source.Status.State);
        source.Stop();
        Assert.Equal(EndpointState.Stopped, source.Status.State);
    }
}
