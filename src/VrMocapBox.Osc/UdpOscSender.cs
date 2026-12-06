using System.Net;
using System.Net.Sockets;

namespace VrMocapBox.Osc;

public sealed class UdpOscSender : IDisposable
{
    private readonly object _lock = new();
    private Socket? _socket;
    private SocketAddress? _target;
    private AddressFamily _family;
    private long _packets, _bytes, _errors;

    public string Host { get; private set; } = "";
    public int Port { get; private set; }
    public IPEndPoint? ResolvedEndPoint { get; private set; }

    public long PacketsSent => Interlocked.Read(ref _packets);
    public long BytesSent => Interlocked.Read(ref _bytes);
    /// <summary>Socket errors swallowed during Send (including ICMP unreachable).</summary>
    public long SendErrors => Interlocked.Read(ref _errors);
    public SocketError LastError { get; private set; }

    public UdpOscSender(string host, int port) => SetTarget(host, port);

    /// <summary>Resolves the host once (IPv4 preferred) and switches the target. Throws on unresolvable host.</summary>
    public void SetTarget(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var ip = ResolveHost(host);
        var ep = new IPEndPoint(ip, port);
        lock (_lock)
        {
            if (_socket == null || _family != ip.AddressFamily)
            {
                _socket?.Dispose();
                var s = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                OscSocketHelpers.DisableConnReset(s);
                _socket = s;
                _family = ip.AddressFamily;
            }
            _target = ep.Serialize();
            ResolvedEndPoint = ep;
            Host = host;
            Port = port;
        }
    }

    private static IPAddress ResolveHost(string host)
    {
        if (IPAddress.TryParse(host, out var ip)) return ip;
        var addrs = Dns.GetHostAddresses(host);
        return addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
               ?? addrs.FirstOrDefault()
               ?? throw new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>Sends one datagram. Returns false (and counts an error) on socket failure; never throws for socket errors.</summary>
    public bool Send(ReadOnlySpan<byte> datagram)
    {
        lock (_lock)
        {
            if (_socket == null || _target == null) return false;
            try
            {
                int n = _socket.SendTo(datagram, SocketFlags.None, _target);
                Interlocked.Increment(ref _packets);
                Interlocked.Add(ref _bytes, n);
                return true;
            }
            catch (SocketException ex)
            {
                LastError = ex.SocketErrorCode;
                Interlocked.Increment(ref _errors);
                return false;
            }
            catch (ObjectDisposedException) { return false; }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _socket?.Dispose();
            _socket = null;
        }
    }
}
