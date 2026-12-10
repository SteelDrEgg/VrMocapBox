using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.VrChat;

/// <summary>
/// Settings of <see cref="VrcftSource"/>: the local UDP port VRCFT sends to (its OSC output port), and whether the expressions
/// (<see cref="Face"/>) and the eye entries (<see cref="Eyes"/>) are provided. The native blob has no "absent": a part VRCFT has no
/// module for is all zero, so turning it off keeps it from overriding another source.
/// </summary>
public sealed record VrcftSourceSettings(int Port = VrcftSourceSettings.DefaultPort, bool Face = true, bool Eyes = true)
{
    /// <summary>VRCFT's default OSC output port (VRChat's input port).</summary>
    public const int DefaultPort = 9000;

    public static VrcftSourceSettings FromJson(JsonElement e)
    {
        var d = new VrcftSourceSettings();
        if (e.ValueKind != JsonValueKind.Object) return d;
        int port = d.Port;
        if (e.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pi) && pi is > 0 and <= 65535) port = pi;
        return new VrcftSourceSettings(port, Bool(e, "face", d.Face), Bool(e, "eyes", d.Eyes));
    }

    private static bool Bool(JsonElement e, string name, bool fallback) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    public JsonElement ToJson() => JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["port"] = Port, ["face"] = Face, ["eyes"] = Eyes });
}

/// <summary>
/// VRCFT input: listens on a UDP port for VRCFaceTracking's OSC output and publishes a face frame for every native face tracking blob
/// (<see cref="NativeFace"/>, in a bundle or alone). Everything else is ignored, except that Animator parameters
/// (<c>/avatar/parameters/FT/…</c>) without blobs mean VRCFT has loaded a VRChat avatar and stopped sending the blob; the status says so.
/// See VRCFT.md in this project.
/// </summary>
public sealed class VrcftSource : ISource
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);
    private static readonly long DataTimeoutTicks = Stopwatch.Frequency * 2;
    /// <summary>Address prefix of VRCFT's Animator parameters.</summary>
    internal const string AnimatorPrefix = "/avatar/parameters/FT/";

    private readonly VrcftSourceSettings _settings;
    private readonly FrameStore<FaceFrame> _frames = new(FaceType.Instance);
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private Socket? _socket;
    private volatile SourceStatus _status = SourceStatus.Stopped;
    private long _lastBlob, _lastAnimator;
    private long _windowStart, _windowBlobs;
    private double _rate;

    public VrcftSource(string id, string name, JsonElement settings)
    {
        Id = id;
        Name = name;
        _settings = VrcftSourceSettings.FromJson(settings);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => VrcftAdapterFactory.KindName;
    public FrameStore Frames => _frames;
    public SourceStatus Status => _status;
    public VrcftSourceSettings Settings => _settings;
    public JsonElement GetSettings() => _settings.ToJson();

    /// <summary>Bound local port while running (tests use port 0).</summary>
    public int? LocalPort => (_socket?.LocalEndPoint as IPEndPoint)?.Port;

    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            _cts = new CancellationTokenSource();
            _status = new SourceStatus(EndpointState.Starting, L.T("vrcft.status.starting"));
            var ct = _cts.Token;
            TryBind();
            _thread = new Thread(() => Run(ct)) { IsBackground = true, Name = "VRCFT " + Id };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? t;
        CancellationTokenSource? cts;
        lock (_gate) { t = _thread; cts = _cts; _thread = null; _cts = null; }
        if (t == null) return;
        cts!.Cancel();
        CloseSocket();
        t.Join();
        cts.Dispose();
        _status = SourceStatus.Stopped;
    }

    public void Dispose() => Stop();

    private bool TryBind()
    {
        if (_socket != null) return true;
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                s.ExclusiveAddressUse = true;
                try { s.IOControl(unchecked((int)0x9800000C), new byte[4], null); } catch (Exception) { } // no WSAECONNRESET on UDP
            }
            s.Bind(new IPEndPoint(IPAddress.Any, _settings.Port));
            s.ReceiveTimeout = 250;
            _socket = s;
            return true;
        }
        catch (SocketException ex)
        {
            s.Dispose();
            _status = new SourceStatus(EndpointState.Error, L.F("vrcft.status.bind_failed", _settings.Port, ex.Message));
            return false;
        }
    }

    private void CloseSocket()
    {
        var s = Interlocked.Exchange(ref _socket, null);
        try { s?.Dispose(); } catch (Exception) { }
    }

    private void Run(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_socket == null && !TryBind())
                {
                    ct.WaitHandle.WaitOne(RetryInterval);
                    continue;
                }
                var s = _socket!;
                int n;
                try { n = s.ReceiveFrom(buffer, ref from); }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    UpdateStatus(Stopwatch.GetTimestamp());
                    continue;
                }
                catch (Exception) when (ct.IsCancellationRequested) { break; }

                long ts = Stopwatch.GetTimestamp();
                if (n > 0) HandleDatagram(buffer.AsSpan(0, n), ts);
                UpdateStatus(ts);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _status = new SourceStatus(EndpointState.Error, ex.Message);
        }
        catch (Exception) { }
    }

    /// <summary>Decodes one datagram (message or bundle), publishing a frame per native blob. Returns the number of blobs.</summary>
    internal int HandleDatagram(ReadOnlySpan<byte> datagram, long ts)
    {
        int blobs = 0;
        OscParser.Parse(datagram, m => { if (HandleMessage(m, ts)) blobs++; });
        return blobs;
    }

    private bool HandleMessage(OscMessage m, long ts)
    {
        if (m.Address == NativeFace.Address)
        {
            if (!m.TryGetBlob(0, out var blob) || blob.Length != NativeFace.BlobLength) return false;
            NativeFace.ToFace(blob, _settings.Face, _settings.Eyes, ts, _frames.Working);
            _frames.Publish();
            _lastBlob = ts;
            _windowBlobs++;
            return true;
        }
        if (m.Address.StartsWith(AnimatorPrefix, StringComparison.Ordinal)) _lastAnimator = ts;
        return false;
    }

    /// <summary>Running with the blob rate while blobs arrive; otherwise waiting, with a hint when only Animator parameters arrive.</summary>
    internal void UpdateStatus(long now)
    {
        if (_windowStart == 0) _windowStart = now;
        bool windowDone = now - _windowStart >= Stopwatch.Frequency;
        if (windowDone)
        {
            _rate = _windowBlobs * (double)Stopwatch.Frequency / (now - _windowStart);
            _windowStart = now;
            _windowBlobs = 0;
        }
        if (_lastBlob != 0 && now - _lastBlob < DataTimeoutTicks)
        {
            if (windowDone || _status.State != EndpointState.Running)
                _status = new SourceStatus(EndpointState.Running, L.T("vrcft.status.receiving"), _rate, SourceRateUnit.Frames);
            return;
        }
        if (_status.State == EndpointState.Error && _socket == null) return;
        string msg = _lastAnimator != 0 && now - _lastAnimator < DataTimeoutTicks
            ? L.T("vrcft.status.animator_only")
            : L.F("vrcft.status.listening", _settings.Port);
        if (_status.State != EndpointState.Starting || _status.Message != msg) _status = new SourceStatus(EndpointState.Starting, msg);
    }
}
