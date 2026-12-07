using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.PaperTracker;

/// <summary>Settings of <see cref="PtSource"/>: the local UDP port PaperTracker's output extension sends to.</summary>
public sealed record PtSourceSettings(int Port = PtSourceSettings.DefaultPort)
{
    /// <summary>PaperTracker's default output-extension port.</summary>
    public const int DefaultPort = 9100;

    public static PtSourceSettings FromJson(JsonElement e)
    {
        var d = new PtSourceSettings();
        if (e.ValueKind != JsonValueKind.Object) return d;
        int port = d.Port;
        if (e.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pi) && pi is > 0 and <= 65535) port = pi;
        return new PtSourceSettings(port);
    }

    public JsonElement ToJson() => JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["port"] = Port });
}

/// <summary>
/// PaperTracker input: listens on a UDP port for the OSC messages of PaperTracker's output extension (one float per parameter,
/// single messages or bundles), recognizes each parameter by the last segment of its address (<see cref="PtMapping"/>) and
/// publishes a face frame whenever the socket has no more queued datagrams, so one burst of parameters becomes one frame.
/// </summary>
public sealed class PtSource : ISource
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);
    private static readonly long DataTimeoutTicks = Stopwatch.Frequency * 2;
    private const int MaxUnknownNames = 64;
    /// <summary>Address prefix of the sync-mode meta message that starts every bundle (<c>/pt/meta/face/sync</c>, <c>/pt/meta/eye/sync</c>).</summary>
    internal const string MetaPrefix = "/pt/meta/";
    /// <summary>How long a frame split over several bundles may wait for its remaining chunks before it is published anyway.</summary>
    private static readonly long ChunkWaitTicks = Stopwatch.Frequency / 20;

    private readonly PtSourceSettings _settings;
    private readonly FrameStore<FaceFrame> _frames = new(FaceType.Instance);
    private readonly float[] _values = new float[PtMapping.Params.Count];
    private readonly long[] _stamps = new long[PtMapping.Params.Count];
    private readonly HashSet<string> _unknown = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private Socket? _socket;
    private volatile SourceStatus _status = SourceStatus.Stopped;
    private bool _dirty;
    private readonly HashSet<string> _awaitingChunks = new(StringComparer.Ordinal);
    private long _awaitSince;
    private int _known;
    private long _windowStart, _windowMessages;
    private readonly HashSet<int> _windowParams = [];
    private double _rate;

    public PtSource(string id, string name, JsonElement settings)
    {
        Id = id;
        Name = name;
        _settings = PtSourceSettings.FromJson(settings);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => PtAdapterFactory.KindName;
    public FrameStore Frames => _frames;
    public SourceStatus Status => _status;
    public PtSourceSettings Settings => _settings;
    public JsonElement GetSettings() => _settings.ToJson();

    /// <summary>Bound local port while running (tests use port 0).</summary>
    public int? LocalPort => (_socket?.LocalEndPoint as IPEndPoint)?.Port;

    /// <summary>Names of received parameters that are not recognized (at most <see cref="MaxUnknownNames"/>), sorted.</summary>
    public IReadOnlyList<string> UnknownNames
    {
        get { lock (_unknown) return _unknown.Order(StringComparer.Ordinal).ToArray(); }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_thread != null) return;
            _cts = new CancellationTokenSource();
            _status = new SourceStatus(EndpointState.Starting, L.T("pt.status.starting"));
            var ct = _cts.Token;
            TryBind();
            _thread = new Thread(() => Run(ct)) { IsBackground = true, Name = "PaperTracker " + Id };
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
            _status = new SourceStatus(EndpointState.Error, L.F("pt.status.bind_failed", _settings.Port, ex.Message));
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
        long lastData = 0;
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
                if (lastData == 0 || Stopwatch.GetTimestamp() - lastData >= DataTimeoutTicks) UpdateWaitingStatus();

                int n;
                try { n = s.ReceiveFrom(buffer, ref from); }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    PublishIfDirty(Stopwatch.GetTimestamp(), force: true);
                    continue;
                }
                catch (Exception) when (ct.IsCancellationRequested) { break; }

                long ts = Stopwatch.GetTimestamp();
                if (n > 0 && HandleDatagram(buffer.AsSpan(0, n), ts) > 0) lastData = ts;
                bool more;
                try { more = s.Available > 0; }
                catch (Exception) { more = false; }
                if (!more) PublishIfDirty(ts);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _status = new SourceStatus(EndpointState.Error, ex.Message);
        }
        catch (Exception) { }
    }

    /// <summary>Decodes one datagram (message or bundle) into the received-value table. Returns the number of recognized parameters.</summary>
    internal int HandleDatagram(ReadOnlySpan<byte> datagram, long ts)
    {
        int recognized = 0;
        OscParser.Parse(datagram, m => { if (HandleMessage(m, ts)) recognized++; });
        return recognized;
    }

    private bool HandleMessage(OscMessage m, long ts)
    {
        if (m.Address.StartsWith(MetaPrefix, StringComparison.Ordinal))
        {
            HandleMeta(m, ts);
            return false;
        }
        if (m.Count < 1 || !m.TryGetFloat(0, out float v) || !float.IsFinite(v)) return false;
        var name = PtMapping.NameOf(m.Address);
        if (!PtMapping.TryGet(name.ToString(), out var p))
        {
            lock (_unknown) if (_unknown.Count < MaxUnknownNames) _unknown.Add(name.ToString());
            return false;
        }
        if (_stamps[p.Index] == 0) _known++;
        _values[p.Index] = v;
        _stamps[p.Index] = ts;
        _dirty = true;
        _windowMessages++;
        _windowParams.Add(p.Index);
        return true;
    }

    /// <summary>
    /// Sync-mode meta message <c>/pt/meta/&lt;stream&gt;/sync</c> (int64 arguments: sequence, chunk index, chunk count, timestamp in
    /// microseconds, camera frame numbers…). A frame that does not fit in one datagram is sent as several bundles; until its last
    /// chunk arrived the frame is not published.
    /// </summary>
    private void HandleMeta(OscMessage m, long ts)
    {
        if (!m.TryGetLong(1, out long index) || !m.TryGetLong(2, out long count)) return;
        var stream = m.Address[MetaPrefix.Length..];
        if (index + 1 < count)
        {
            if (_awaitingChunks.Count == 0) _awaitSince = ts;
            _awaitingChunks.Add(stream);
        }
        else _awaitingChunks.Remove(stream);
    }

    /// <summary>
    /// Converts the received values to the working frame and publishes it, if anything arrived since the last publish. While a sync-mode
    /// frame still misses chunks it waits (at most <see cref="ChunkWaitTicks"/>) unless <paramref name="force"/>.
    /// </summary>
    internal void PublishIfDirty(long now, bool force = false)
    {
        if (_awaitingChunks.Count > 0 && !force && now - _awaitSince < ChunkWaitTicks) { UpdateRate(now); return; }
        _awaitingChunks.Clear();
        if (_dirty)
        {
            PtMapping.ToFace(_values, _stamps, _frames.Working);
            _frames.Publish();
            _dirty = false;
        }
        UpdateRate(now);
    }

    private void UpdateWaitingStatus()
    {
        if (_status.State == EndpointState.Error && _socket == null) return;
        string msg = L.F("pt.status.listening", _settings.Port);
        if (_status.State != EndpointState.Starting || _status.Message != msg) _status = new SourceStatus(EndpointState.Starting, msg);
    }

    /// <summary>Rate = parameter updates per second divided by the number of distinct parameters, i.e. PaperTracker's frame rate.</summary>
    private void UpdateRate(long now)
    {
        if (_windowStart == 0) { _windowStart = now; return; }
        bool windowDone = now - _windowStart >= Stopwatch.Frequency;
        if (windowDone)
        {
            int distinct = Math.Max(1, _windowParams.Count);
            _rate = _windowMessages / (double)distinct * Stopwatch.Frequency / (now - _windowStart);
            _windowStart = now;
            _windowMessages = 0;
            _windowParams.Clear();
        }
        if (_known > 0 && (windowDone || _status.State != EndpointState.Running))
            _status = new SourceStatus(EndpointState.Running, RunningMessage(), _rate, SourceRateUnit.Frames);
    }

    private string RunningMessage()
    {
        string msg = L.F("pt.status.receiving", _known);
        int unknown;
        string sample;
        lock (_unknown)
        {
            unknown = _unknown.Count;
            sample = string.Join(", ", _unknown.Order(StringComparer.Ordinal).Take(5));
        }
        return unknown == 0 ? msg : msg + L.F("pt.status.unknown", unknown, sample);
    }
}
