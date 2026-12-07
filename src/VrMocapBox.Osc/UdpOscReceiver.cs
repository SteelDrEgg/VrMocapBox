using System.Net;
using System.Net.Sockets;

namespace VrMocapBox.Osc;

public sealed class OscBindException : Exception
{
    public int Port { get; }
    public OscBindException(int port, SocketException inner)
        : base($"Cannot bind UDP port {port}: the port is probably already in use by another program or source ({inner.Message}).", inner)
    {
        Port = port;
    }
}

public sealed class UdpOscReceiver : IDisposable
{
    private readonly bool _loopbackOnly;
    private Socket? _socket;
    private Thread? _thread;
    private long _packets, _messages, _malformed, _handlerErrors, _bytes;
    private volatile bool _stopping;

    /// <summary>Requested port (0 = ephemeral; see <see cref="LocalPort"/> after Start).</summary>
    public int Port { get; }
    public int LocalPort { get; private set; }
    public bool IsRunning => _socket != null;

    /// <summary>Raised on the receive thread for every message (bundles flattened).</summary>
    public event Action<OscMessage, IPEndPoint>? MessageReceived;

    /// <summary>Raised on the receive thread when a packet arrived, before any of its <see cref="MessageReceived"/> events.</summary>
    public event Action? PacketStarted;

    /// <summary>Raised on the receive thread after all messages of a packet were delivered; the argument is false when the packet
    /// was malformed (messages decoded before the error were still delivered).</summary>
    public event Action<bool>? PacketCompleted;

    public long PacketsReceived => Interlocked.Read(ref _packets);
    public long MessagesReceived => Interlocked.Read(ref _messages);
    public long MalformedPackets => Interlocked.Read(ref _malformed);
    public long BytesReceived => Interlocked.Read(ref _bytes);
    /// <summary>Exceptions thrown by <see cref="MessageReceived"/> handlers (swallowed and counted).</summary>
    public long HandlerErrors => Interlocked.Read(ref _handlerErrors);

    public UdpOscReceiver(int port, bool loopbackOnly = false)
    {
        if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        Port = port;
        _loopbackOnly = loopbackOnly;
    }

    /// <summary>Checks whether a UDP port can be bound exclusively on all interfaces.</summary>
    public static bool IsPortAvailable(int port) => IsPortAvailable(port, false);

    public static bool IsPortAvailable(int port, bool loopbackOnly)
    {
        try
        {
            using var s = CreateBoundSocket(port, loopbackOnly);
            return true;
        }
        catch (SocketException) { return false; }
    }

    private static Socket CreateBoundSocket(int port, bool loopbackOnly)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (OperatingSystem.IsWindows()) s.ExclusiveAddressUse = true;
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
            s.Bind(new IPEndPoint(loopbackOnly ? IPAddress.Loopback : IPAddress.Any, port));
            return s;
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    /// <exception cref="OscBindException">The port could not be bound.</exception>
    public void Start()
    {
        if (_socket != null) throw new InvalidOperationException("Receiver already started.");
        Socket s;
        try { s = CreateBoundSocket(Port, _loopbackOnly); }
        catch (SocketException ex) { throw new OscBindException(Port, ex); }

        try { s.ReceiveBufferSize = 1 << 20; } catch { }
        OscSocketHelpers.DisableConnReset(s);
        LocalPort = ((IPEndPoint)s.LocalEndPoint!).Port;
        _socket = s;
        _stopping = false;
        _thread = new Thread(() => ReceiveLoop(s)) { IsBackground = true, Name = $"OscReceiver:{LocalPort}" };
        _thread.Start();
    }

    private void ReceiveLoop(Socket s)
    {
        var buffer = new byte[65536];
        var sa = new SocketAddress(AddressFamily.InterNetwork);
        var template = new IPEndPoint(IPAddress.Any, 0);
        int consecutiveErrors = 0;
        while (!_stopping)
        {
            int n;
            try
            {
                sa.Size = 16; // reset capacity before each receive
                n = s.ReceiveFrom(buffer, SocketFlags.None, sa);
            }
            catch (SocketException)
            {
                if (_stopping) break;
                // Transient (e.g. connreset); loop again. Repeated failures must not spin a core.
                if (++consecutiveErrors > 3) Thread.Sleep(10);
                continue;
            }
            catch (ObjectDisposedException) { break; }

            consecutiveErrors = 0;
            Interlocked.Increment(ref _packets);
            Interlocked.Add(ref _bytes, n);
            IPEndPoint source = (IPEndPoint)template.Create(sa);
            bool ok;
            try { PacketStarted?.Invoke(); }
            catch { Interlocked.Increment(ref _handlerErrors); }
            try
            {
                ok = OscParser.Parse(buffer.AsSpan(0, n), m =>
                {
                    Interlocked.Increment(ref _messages);
                    try { MessageReceived?.Invoke(m, source); }
                    catch { Interlocked.Increment(ref _handlerErrors); }
                });
            }
            catch { ok = false; }
            if (!ok) Interlocked.Increment(ref _malformed);
            try { PacketCompleted?.Invoke(ok); }
            catch { Interlocked.Increment(ref _handlerErrors); }
        }
    }

    public void Stop()
    {
        var s = _socket;
        if (s == null) return;
        _stopping = true;
        _socket = null;
        try { s.Close(); } catch { }
        var t = _thread;
        _thread = null;
        if (t != null && t != Thread.CurrentThread) t.Join(2000);
        s.Dispose();
    }

    public void Dispose() => Stop();
}
