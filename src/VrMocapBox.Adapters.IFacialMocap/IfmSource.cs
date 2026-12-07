using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.IFacialMocap;

/// <summary>Settings of <see cref="IfmSource"/>: the phone's address (empty = only listen) and the local UDP port.</summary>
public sealed record IfmSourceSettings(string PhoneAddress = "", int Port = IfmProtocol.DefaultPort)
{
    public static IfmSourceSettings FromJson(JsonElement e)
    {
        var d = new IfmSourceSettings();
        if (e.ValueKind != JsonValueKind.Object) return d;
        string addr = d.PhoneAddress;
        int port = d.Port;
        if (e.TryGetProperty("phoneAddress", out var a) && a.ValueKind == JsonValueKind.String) addr = a.GetString()!.Trim();
        if (e.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pi) && pi is > 0 and <= 65535) port = pi;
        return new IfmSourceSettings(addr, port);
    }

    public JsonElement ToJson() => JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["phoneAddress"] = PhoneAddress, ["port"] = Port });
}

/// <summary>
/// iFacialMocap input: listens on a UDP port, sends the start message to the phone (again every few seconds while no data
/// arrives), and converts each datagram (ARKit 52 + head) to the face type.
/// </summary>
public sealed class IfmSource : ISource
{
    private static readonly TimeSpan HandshakeInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);
    private static readonly long DataTimeoutTicks = Stopwatch.Frequency * 2;

    private readonly IfmSourceSettings _settings;
    private readonly FrameStore<FaceFrame> _frames = new(FaceType.Instance);
    private readonly IfmPacket _packet = new();
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private Socket? _socket;
    private volatile SourceStatus _status = SourceStatus.Stopped;
    private long _windowStart, _windowCount;
    private double _rate;

    public IfmSource(string id, string name, JsonElement settings)
    {
        Id = id;
        Name = name;
        _settings = IfmSourceSettings.FromJson(settings);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => IfmAdapterFactory.KindName;
    public FrameStore Frames => _frames;
    public SourceStatus Status => _status;
    public IfmSourceSettings Settings => _settings;
    public JsonElement GetSettings() => _settings.ToJson();

    /// <summary>Port the start message goes to (the app always listens on <see cref="IfmProtocol.DefaultPort"/>; tests change it).</summary>
    internal int PhonePort { get; init; } = IfmProtocol.DefaultPort;

    /// <summary>Bound local port while running (tests use port 0).</summary>
    public int? LocalPort => (_socket?.LocalEndPoint as IPEndPoint)?.Port;

    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            _cts = new CancellationTokenSource();
            _status = new SourceStatus(EndpointState.Starting, L.T("ifm.status.starting"));
            var ct = _cts.Token;
            // Bind synchronously when possible so LocalPort is known right after Start; the thread retries otherwise.
            TryBind();
            _thread = new Thread(() => Run(ct)) { IsBackground = true, Name = "iFacialMocap " + Id };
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
            _status = new SourceStatus(EndpointState.Error, L.F("ifm.status.bind_failed", _settings.Port, ex.Message));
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
        var buffer = new byte[16 * 1024];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        long lastData = 0, lastHandshake = 0;
        IPEndPoint? phone = null;
        long lastResolve = 0;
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
                long now = Stopwatch.GetTimestamp();

                bool receiving = lastData != 0 && now - lastData < DataTimeoutTicks;
                if (!receiving && _settings.PhoneAddress.Length > 0 && Stopwatch.GetElapsedTime(lastHandshake, now) >= HandshakeInterval)
                {
                    lastHandshake = now;
                    if (phone == null && Stopwatch.GetElapsedTime(lastResolve, now) >= RetryInterval)
                    {
                        lastResolve = now;
                        phone = Resolve(_settings.PhoneAddress, PhonePort);
                    }
                    if (phone != null)
                    {
                        try { s.SendTo(Encoding.ASCII.GetBytes(IfmProtocol.StartMessage), phone); }
                        catch (SocketException) { }
                    }
                }
                if (!receiving) UpdateWaitingStatus(phone);

                int n;
                try { n = s.ReceiveFrom(buffer, ref from); }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    UpdateRate(Stopwatch.GetTimestamp(), false);
                    continue;
                }
                catch (Exception) when (ct.IsCancellationRequested) { break; }

                long ts = Stopwatch.GetTimestamp();
                if (n <= 0 || !HandlePacket(Encoding.UTF8.GetString(buffer, 0, n), ts)) continue;
                lastData = ts;
                UpdateRate(ts, true);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _status = new SourceStatus(EndpointState.Error, ex.Message);
        }
        catch (Exception) { }
    }

    /// <summary>Decodes one datagram into the working frame and publishes it. Returns false when it was not iFacialMocap data.</summary>
    internal bool HandlePacket(string text, long ts)
    {
        if (!IfmProtocol.TryParse(text, _packet)) return false;
        ArkitMapping.ToFace(_packet, _frames.Working, ts);
        _frames.Publish();
        return true;
    }

    private void UpdateWaitingStatus(IPEndPoint? phone)
    {
        if (_status.State == EndpointState.Error && _socket == null) return;
        string msg = _settings.PhoneAddress.Length == 0 ? L.F("ifm.status.listening", _settings.Port)
            : phone == null ? L.F("ifm.status.bad_address", _settings.PhoneAddress)
            : L.F("ifm.status.waiting", _settings.PhoneAddress);
        if (_status.State != EndpointState.Starting || _status.Message != msg) _status = new SourceStatus(EndpointState.Starting, msg);
    }

    private void UpdateRate(long now, bool got)
    {
        if (got) _windowCount++;
        bool windowDone = false;
        if (_windowStart == 0) _windowStart = now;
        else if (now - _windowStart >= Stopwatch.Frequency)
        {
            _rate = _windowCount * (double)Stopwatch.Frequency / (now - _windowStart);
            _windowStart = now;
            _windowCount = 0;
            windowDone = true;
        }
        if (got && (windowDone || _status.State != EndpointState.Running))
            _status = new SourceStatus(EndpointState.Running, L.T("ifm.status.receiving"), _rate);
    }

    private static IPEndPoint? Resolve(string address, int port)
    {
        try
        {
            if (!IPAddress.TryParse(address, out var ip))
                ip = Dns.GetHostAddresses(address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return ip == null ? null : new IPEndPoint(ip, port);
        }
        catch (Exception) { return null; }
    }
}
