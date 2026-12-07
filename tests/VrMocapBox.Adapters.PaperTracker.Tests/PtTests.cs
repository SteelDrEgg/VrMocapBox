using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VrMocapBox.Adapters.PaperTracker;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.PaperTracker.Tests;

public class PtTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static byte[] Msg(string address, float v) => OscWriter.ToBytes(new OscMessage(address, v));

    private static float Get(FaceFrame f, FaceKey k) { Assert.True(f.TryGet(k, out float v), k.ToString()); return v; }

    /// <summary>Feeds (address, value) pairs as separate datagrams, like PaperTracker's plain mode, and returns the published frame.</summary>
    private static FaceFrame Feed(params (string Address, float Value)[] msgs)
    {
        var s = new PtSource("in", "in", J("{}"));
        long ts = 1;
        foreach (var (a, v) in msgs) s.HandleDatagram(Msg(a, v), ts++);
        s.PublishIfDirty(ts);
        var f = new FaceFrame();
        s.Frames.Snapshot(f);
        return f;
    }

    [Fact]
    public void ParameterNamesAreUniqueAndEveryKeyHasOneSource()
    {
        Assert.Equal(PtMapping.Params.Count, PtMapping.Params.Select(p => p.Name).Distinct().Count());
        Assert.All(PtMapping.Params, p => Assert.Same(p, PtMapping.Params[p.Index]));
        var keys = PtMapping.Params.SelectMany(p => p.Keys).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void ShippedParameterJsonUsesRecognizedRawNames()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "vmb_papertracker.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var names = new List<string>();
        foreach (var p in doc.RootElement.GetProperty("parameters").EnumerateArray())
        {
            var address = p.GetProperty("input").GetProperty("address").GetString()!;
            Assert.Equal(address, p.GetProperty("output").GetProperty("address").GetString());
            Assert.Equal("Float", p.GetProperty("input").GetProperty("type").GetString());
            Assert.DoesNotContain("/v2/", address); // PaperTracker would pick its derived VRCFT v2 parameters
            names.Add(PtMapping.NameOf(address).ToString());
        }
        Assert.Equal(51, names.Count); // everything PaperTracker 8.0 sends: 35 face + 16 eye
        Assert.All(names, n => Assert.True(PtMapping.TryGet(n, out _), n));
        var notSent = PtMapping.Params.Select(p => p.Name).Except(names).Order(StringComparer.Ordinal);
        Assert.Equal(["mouthDimpleLeft", "mouthDimpleRight", "mouthStretchLeft", "mouthStretchRight", "tongueBendDown", "tongueCurlUp",
            "tongueFlat", "tongueSquish", "tongueTwistLeft", "tongueTwistRight"], notSent);
    }

    [Fact]
    public void CapturedPlainDatagramDecodes()
    {
        // Same layout as captured from PaperTracker 8.0.0 (plain mode, one message per datagram).
        byte[] captured = "/avatar/parameters/PT/jawOpen\0\0\0,f\0\0"u8.ToArray().Concat(BitConverter.GetBytes(0.5f).Reverse()).ToArray();
        var s = new PtSource("in", "in", J("{}"));
        Assert.Equal(1, s.HandleDatagram(captured, 7));
        s.PublishIfDirty(8);
        var f = new FaceFrame();
        s.Frames.Snapshot(f);
        Assert.Equal(0.5f, Get(f, FaceKey.JawOpen));
        Assert.Equal(7, f.TimestampOf(FaceKey.JawOpen));
    }

    [Fact]
    public void NameIsTheLastAddressSegmentWhateverThePrefix()
    {
        var f = Feed(("/papertracker/x/jawOpen", 0.3f), ("/mouthClose", 0.2f), ("/avatar/parameters/PT/noseSneerLeft", 0.1f));
        Assert.Equal(0.3f, Get(f, FaceKey.JawOpen));
        Assert.Equal(0.2f, Get(f, FaceKey.MouthClosed));
        Assert.Equal(0.1f, Get(f, FaceKey.NoseSneerLeft));
    }

    [Fact]
    public void FaceNamesMapToUnifiedExpressions()
    {
        var f = Feed(("/PT/mouthSmileLeft", 0.5f), ("/PT/mouthRollUpper", 0.2f), ("/PT/mouthFunnel", 0.3f), ("/PT/mouthLeft", 0.6f),
            ("/PT/mouthShrugLower", 0.4f), ("/PT/jawLeft", 0.7f), ("/PT/cheekSuckRight", 0.8f), ("/PT/tongueUp", 1f), ("/PT/tongueRoll", 0.9f),
            ("/PT/tongueOut", 2f));
        Assert.Equal(0.5f, Get(f, FaceKey.MouthCornerPullLeft));
        Assert.Equal(0.5f, Get(f, FaceKey.MouthCornerSlantLeft));
        Assert.Equal(0.2f, Get(f, FaceKey.LipSuckUpperLeft));
        Assert.Equal(0.2f, Get(f, FaceKey.LipSuckUpperRight));
        Assert.Equal(0.3f, Get(f, FaceKey.LipFunnelLowerRight));
        Assert.Equal(0.6f, Get(f, FaceKey.MouthUpperLeft));
        Assert.Equal(0.6f, Get(f, FaceKey.MouthLowerLeft));
        Assert.Equal(0.4f, Get(f, FaceKey.MouthRaiserLower));
        Assert.Equal(0.7f, Get(f, FaceKey.JawLeft)); // the user's left, not mirrored
        Assert.Equal(0.8f, Get(f, FaceKey.CheekSuckRight));
        Assert.Equal(1f, Get(f, FaceKey.TongueUp));
        Assert.Equal(0.9f, Get(f, FaceKey.TongueRoll));
        Assert.Equal(1f, Get(f, FaceKey.TongueOut)); // clamped
        Assert.False(f.TryGet(FaceKey.JawRight, out _)); // not received = absent
    }

    [Fact]
    public void EyesAndBrows()
    {
        var f = Feed(("/PT/EyeLidLeft", 0f), ("/PT/EyeLidRight", 0.8f), ("/PT/EyeWideRight", 1f), ("/PT/EyeSquintLeft", 0.18f),
            ("/PT/EyeLeftX", 0.2f), ("/PT/EyeRightY", -1.5f), ("/PT/BrowLowererLeft", 0.6f), ("/PT/BrowOuterUpRight", 0.5f));
        Assert.Equal(1f, Get(f, FaceKey.EyeClosedLeft)); // EyeLid is openness
        Assert.Equal(0.2f, Get(f, FaceKey.EyeClosedRight), 5);
        Assert.Equal(1f, Get(f, FaceKey.EyeWideRight));
        Assert.Equal(0.18f, Get(f, FaceKey.EyeSquintLeft));
        Assert.Equal(0.2f, Get(f, FaceKey.EyeLeftX));
        Assert.Equal(-1f, Get(f, FaceKey.EyeRightY));
        Assert.Equal(0.6f, Get(f, FaceKey.BrowLowererLeft));
        Assert.Equal(0.5f, Get(f, FaceKey.BrowOuterUpRight));
    }

    [Fact]
    public void UnknownAndNonFloatMessagesAreIgnored()
    {
        var s = new PtSource("in", "in", J("{}"));
        Assert.Equal(0, s.HandleDatagram(Msg("/avatar/parameters/PT/PupilDilation", 0.5f), 1));
        Assert.Equal(0, s.HandleDatagram(Msg("/avatar/parameters/FT/v2/JawX", 0.5f), 1)); // derived VRCFT v2 parameters are not supported
        Assert.Equal(0, s.HandleDatagram(OscWriter.ToBytes(new OscMessage("/avatar/parameters/LipTrackingActive", true)), 1));
        Assert.Equal(0, s.HandleDatagram("garbage"u8, 1));
        Assert.Equal(0, s.HandleDatagram(Msg("/x/jawOpen", float.NaN), 1));
        Assert.Equal(["JawX", "PupilDilation"], s.UnknownNames);
        s.PublishIfDirty(2);
        Assert.Empty(s.Frames.Entries);
    }

    [Fact]
    public void BundlesAreFlattened()
    {
        var b = new OscBundleBuilder();
        b.Add(new OscMessage("/papertracker/jawOpen", 0.25f));
        b.Add(new OscMessage("/papertracker/jawRight", 0.5f));
        var datagrams = b.Flush();
        Assert.Single(datagrams);
        var s = new PtSource("in", "in", J("{}"));
        Assert.Equal(2, s.HandleDatagram(datagrams[0].Span, 1));
    }

    /// <summary>
    /// Second (last) chunk of a face frame captured from PaperTracker 8.0.0 in sync mode: meta + 4 parameters. It was captured with
    /// VRCFT v2 parameters selected, which are not supported, so its parameters count as unknown; the meta message is what matters.
    /// </summary>
    private const string CapturedSyncChunk1Hex =
        "2362756e646c650000000000000000010000004c2f70742f6d6574612f666163652f73796e6300002c686868686868000000000000007a7100000000000000" +
        "0100000000000000020006620cc47892eb00000000000037f70000000000000000000000302f6176617461722f706172616d65746572732f46542f76322f4d" +
        "6f75746850726573734c656674002c66000032c211c1000000342f6176617461722f706172616d65746572732f46542f76322f4d6f75746850726573735269" +
        "676874000000002c66000030e6bbb0000000302f6176617461722f706172616d65746572732f46542f76322f4e6f7365536e6565724c65667400002c660000" +
        "00000000000000302f6176617461722f706172616d65746572732f46542f76322f4e6f7365536e6565725269676874002c66000000000000";

    private static byte[] SyncChunk(long index, long count, params (string Address, float Value)[] msgs)
    {
        var elements = new List<object> { new OscMessage("/pt/meta/face/sync", 31345L, index, count, 1796656791628336L, 12830L, 0L) };
        elements.AddRange(msgs.Select(m => (object)new OscMessage(m.Address, m.Value)));
        var bundle = new OscBundle(elements);
        var buf = new byte[OscWriter.GetSize(bundle)];
        OscWriter.Write(bundle, buf);
        return buf;
    }

    [Fact]
    public void SyncModeWaitsForTheLastChunk()
    {
        var s = new PtSource("in", "in", J("{}"));
        Assert.Equal(1, s.HandleDatagram(SyncChunk(0, 2, ("/avatar/parameters/PT/jawOpen", 0.3f)), 1));
        s.PublishIfDirty(2);
        Assert.Empty(s.Frames.Entries); // chunk 1 of 2 still missing

        Assert.Equal(0, s.HandleDatagram(Convert.FromHexString(CapturedSyncChunk1Hex), 3));
        s.PublishIfDirty(4);
        var f = new FaceFrame();
        s.Frames.Snapshot(f);
        Assert.Equal(0.3f, Get(f, FaceKey.JawOpen));
        Assert.DoesNotContain(s.UnknownNames, n => n.Contains("sync")); // the meta message is not a parameter

        s = new PtSource("in", "in", J("{}"));
        s.HandleDatagram(SyncChunk(0, 2, ("/PT/jawOpen", 0.3f)), 1);
        s.HandleDatagram(SyncChunk(1, 2, ("/PT/mouthPressLeft", 0.2f), ("/PT/noseSneerRight", 0f)), 2);
        s.PublishIfDirty(3);
        s.Frames.Snapshot(f);
        Assert.Equal(0.3f, Get(f, FaceKey.JawOpen));
        Assert.Equal(0.2f, Get(f, FaceKey.MouthPressLeft));
        Assert.Equal(0f, Get(f, FaceKey.NoseSneerRight));
        Assert.Empty(s.UnknownNames);
    }

    [Fact]
    public void SyncModePublishesAfterAMissingChunkTimesOut()
    {
        var s = new PtSource("in", "in", J("{}"));
        s.HandleDatagram(SyncChunk(0, 2, ("/x/jawOpen", 0.3f)), 100);
        s.PublishIfDirty(101);
        Assert.Empty(s.Frames.Entries);
        s.PublishIfDirty(100 + Stopwatch.Frequency);
        Assert.NotEmpty(s.Frames.Entries);

        // A single-chunk frame (the eye stream) publishes at once.
        s = new PtSource("in", "in", J("{}"));
        s.HandleDatagram(SyncChunk(0, 1, ("/x/EyeLidLeft", 1f)), 1);
        s.PublishIfDirty(2);
        Assert.NotEmpty(s.Frames.Entries);
    }

    [Fact]
    public void SettingsParseTolerantlyAndRoundTrip()
    {
        Assert.Equal(9100, PtSourceSettings.FromJson(J("{}")).Port);
        Assert.Equal(9100, PtSourceSettings.FromJson(J("""{"port":0}""")).Port);
        Assert.Equal(9100, PtSourceSettings.FromJson(J("""{"port":"x"}""")).Port);
        var s = PtSourceSettings.FromJson(J("""{"port":9200}"""));
        Assert.Equal(s, PtSourceSettings.FromJson(s.ToJson()));
    }

    [Fact]
    public void FactoryDescribesTheInput()
    {
        var f = new PtAdapterFactory();
        Assert.Equal("papertracker", f.Kind);
        Assert.True(f.IsSource);
        Assert.Same(FaceType.Instance, f.DataType);
        Assert.Equal(9100, f.ListenPort(J("{}")));
        Assert.Contains(f.Fields, x => x.IsPort);
        Assert.Throws<NotSupportedException>(() => f.CreateOutput("o", "o", J("{}")));
    }

    [Fact]
    public void ReceivesOverUdp()
    {
        int port;
        using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        using var source = new PtSource("in", "in", J($$"""{"port":{{port}}}"""));
        source.Start();
        Assert.Equal(port, source.LocalPort);
        using var sender = new UdpClient();
        var to = new IPEndPoint(IPAddress.Loopback, port);
        var snap = new FaceFrame();
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            sender.Send(Msg("/avatar/parameters/PT/jawOpen", 0.4f), to);
            sender.Send(Msg("/avatar/parameters/PT/jawRight", 0.2f), to);
            Thread.Sleep(20);
            source.Frames.Snapshot(snap);
            if (snap.TryGet(FaceKey.JawRight, out _) && source.Status.State == EndpointState.Running) break;
        }
        Assert.Equal(0.4f, Get(snap, FaceKey.JawOpen));
        Assert.Equal(0.2f, Get(snap, FaceKey.JawRight));
        Assert.Equal(EndpointState.Running, source.Status.State);
        source.Stop();
        Assert.Equal(EndpointState.Stopped, source.Status.State);
    }
}
