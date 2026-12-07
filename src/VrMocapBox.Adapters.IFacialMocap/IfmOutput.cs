using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Adapters.IFacialMocap;

/// <summary>Settings of <see cref="IfmOutput"/>: where to send (the receiving app's PC and port) and how often.</summary>
public sealed record IfmOutputSettings(string Address = "127.0.0.1", int Port = IfmProtocol.DefaultPort, double RateHz = 60)
{
    public static IfmOutputSettings FromJson(JsonElement e)
    {
        var d = new IfmOutputSettings();
        if (e.ValueKind != JsonValueKind.Object) return d;
        string addr = d.Address;
        int port = d.Port;
        double rate = d.RateHz;
        if (e.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(a.GetString())) addr = a.GetString()!.Trim();
        if (e.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pi) && pi is > 0 and <= 65535) port = pi;
        if (e.TryGetProperty("rateHz", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out double rd) && double.IsFinite(rd) && rd > 0) rate = Math.Clamp(rd, 1, 1000);
        return new IfmOutputSettings(addr, port, rate);
    }

    public JsonElement ToJson() => JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["address"] = Address, ["port"] = Port, ["rateHz"] = RateHz });
}

/// <summary>
/// iFacialMocap output: acts like the phone app and sends the face (UE → ARKit 52, head, eyes) as iFacialMocap V1 datagrams to a
/// fixed address. It does not wait for the start message: the receiving app (VSeeFace, Warudo, ...) just has to listen on the port.
/// Nothing is sent while no routed entry is present.
/// </summary>
public sealed class IfmOutput : IScheduledOutput
{
    private readonly IfmOutputSettings _settings;
    private readonly IfmPacket _packet = new();
    private readonly object _lock = new();
    private Socket? _socket;
    private IPEndPoint? _target;
    private OutputStatus _status = OutputStatus.Stopped;
    private long _windowStart, _windowFrames, _errors;
    private double _fps;
    private int _lastCount;
    private string? _lastError;

    public IfmOutput(string id, string name, JsonElement settings)
    {
        Id = id;
        Name = name;
        _settings = IfmOutputSettings.FromJson(settings);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => IfmAdapterFactory.KindName;
    public DataType InputType => FaceType.Instance;
    public double RateHz => _settings.RateHz;
    public IfmOutputSettings Settings => _settings;
    public JsonElement GetSettings() => _settings.ToJson();

    public OutputStatus Status
    {
        get
        {
            lock (_lock)
                return _socket == null ? _status
                    : new OutputStatus(EndpointState.Running, _lastError ?? L.F("ifm.status.sending_to", _target), _fps, _lastCount, _errors);
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_socket != null) return;
            try
            {
                if (!IPAddress.TryParse(_settings.Address, out var ip))
                    ip = Dns.GetHostAddresses(_settings.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                         ?? throw new InvalidOperationException(L.F("ifm.status.bad_address", _settings.Address));
                _target = new IPEndPoint(ip, _settings.Port);
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                if (OperatingSystem.IsWindows())
                    try { s.IOControl(unchecked((int)0x9800000C), new byte[4], null); } catch (Exception) { }
                _socket = s;
            }
            catch (Exception ex)
            {
                _status = new OutputStatus(EndpointState.Error, ex.Message);
                throw;
            }
            _windowStart = _windowFrames = _errors = 0;
            _fps = 0;
            _lastCount = 0;
            _lastError = null;
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _socket?.Dispose();
            _socket = null;
            _status = OutputStatus.Stopped;
        }
    }

    public void Dispose() => Stop();

    public void Send(Frame frame, long nowTicks)
    {
        var face = (FaceFrame)frame;
        lock (_lock)
        {
            if (_socket == null) return;
            if (face.Count == 0) { _lastCount = 0; Tick(nowTicks, false); return; }
            ArkitMapping.FromFace(face, _packet);
            _lastCount = face.Count;
            var bytes = Encoding.ASCII.GetBytes(IfmProtocol.Format(_packet));
            try
            {
                _socket.SendTo(bytes, _target!);
                _lastError = null;
            }
            catch (SocketException ex)
            {
                _errors++;
                _lastError = ex.Message;
            }
            Tick(nowTicks, true);
        }
    }

    private void Tick(long now, bool sent)
    {
        if (sent) _windowFrames++;
        if (_windowStart == 0) { _windowStart = now; return; }
        if (now - _windowStart < Stopwatch.Frequency) return;
        _fps = _windowFrames * (double)Stopwatch.Frequency / (now - _windowStart);
        _windowStart = now;
        _windowFrames = 0;
    }
}
