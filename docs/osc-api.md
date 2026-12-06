# VrMocapBox.Osc public API (namespace `VrMocapBox.Osc`)

BCL-only OSC 1.0 library. Argument CLR types: `int` i, `float` f, `string` s, `byte[]` b, `long` h, `double` d, `bool` T/F, `OscNil.Value` N.

## Messages / bundles
```csharp
sealed class OscMessage {
  OscMessage(string address, params object[] args); OscMessage(string address, IReadOnlyList<object> args);
  string Address; IReadOnlyList<object> Arguments; int Count; string TypeTags;   // TypeTags e.g. "sffffffff"
  // Lenient: float accepts float/double/int/long; int accepts int/long(in range)/integral float; double accepts any numeric; long int/long
  bool TryGetFloat(int i, out float v); float GetFloat(int i);     // Get* throw FormatException on missing/mismatch
  bool TryGetInt(int i, out int v);     int GetInt(int i);
  bool TryGetLong / GetLong; TryGetDouble / GetDouble; TryGetBool / GetBool;
  bool TryGetString(int i, out string? v); string GetString(int i);
  bool TryGetBlob(int i, out byte[]? v);   byte[] GetBlob(int i);
}
sealed class OscBundle { OscBundle(ulong timeTag, IReadOnlyList<object> elements); OscBundle(IReadOnlyList<object> elements);
  ulong TimeTag; IReadOnlyList<object> Elements /* OscMessage | OscBundle */; IEnumerable<OscMessage> Flatten(); }
static class OscTimeTag { const ulong Immediate = 1; }
sealed class OscNil { static readonly OscNil Value; }
```

## Allocation-free argument struct
```csharp
readonly struct OscArg {
  static OscArg Int(int), Float(float), String(string), Blob(byte[]), Long(long), Double(double), Bool(bool), Nil();
  // implicit conversions from int, float, string, long, double, bool, byte[]
}
```

## Parser (never throws on malformed data)
```csharp
static class OscParser {
  const int MaxBundleDepth = 16;
  // Calls onMessage per message, flattening bundles. false = malformed (messages before the bad part may already be delivered).
  static bool Parse(ReadOnlySpan<byte> packet, Action<OscMessage> onMessage);
  // result is OscMessage or OscBundle
  static bool TryParse(ReadOnlySpan<byte> packet, out object? result);
}
```

## Writer
```csharp
static class OscWriter {
  static int GetSize(OscMessage); static int GetSize(string address, ReadOnlySpan<OscArg> args); static int GetSize(OscBundle);
  static int Write(OscMessage, Span<byte> buf);                  // throws ArgumentException if too small
  static int Write(string address, ReadOnlySpan<OscArg> args, Span<byte> buf);
  static int Write(OscBundle, Span<byte> buf);
  static bool TryWrite(OscMessage, Span<byte> buf, out int written);
  static bool TryWrite(string address, ReadOnlySpan<OscArg> args, Span<byte> buf, out int written);
  static byte[] ToBytes(OscMessage); static byte[] ToBytes(OscBundle);
}
```

## OscBundleBuilder (reusable, not thread-safe)
```csharp
sealed class OscBundleBuilder {
  const int DefaultMaxDatagramSize = 1400;
  OscBundleBuilder(int maxDatagramSize = 1400);
  ulong TimeTag { get; set; }  // default Immediate
  int MaxDatagramSize; int MessageCount;
  void Add(OscMessage m);
  void AddMessage(string address, ReadOnlySpan<OscArg> args);   // no per-message allocation
  IReadOnlyList<ReadOnlyMemory<byte>> Flush();                  // closes open bundle; valid until next Add*/Reset
  void Flush(Action<ReadOnlyMemory<byte>> send);
  void Reset();
}
```
Messages are packed into bundles of at most `MaxDatagramSize` bytes, order preserved. A message that cannot fit in a bundle within the limit is emitted alone as a bare (non-bundle) message. After `Flush()` the next `Add*` auto-resets. Typical tick: `AddMessage(...)` x N, then `foreach (var d in b.Flush()) sender.Send(d.Span);`

## Network
```csharp
sealed class OscBindException : Exception { int Port; /* InnerException is SocketException */ }
sealed class UdpOscReceiver : IDisposable {
  UdpOscReceiver(int port, bool loopbackOnly = false);   // port 0 = ephemeral
  int Port; int LocalPort; bool IsRunning;
  event Action<OscMessage, IPEndPoint>? MessageReceived;   // raised on the receive thread; handler exceptions are swallowed+counted
  long PacketsReceived, MessagesReceived, MalformedPackets, BytesReceived, HandlerErrors;
  void Start();    // throws OscBindException if port in use (exclusive bind, no SO_REUSEADDR)
  void Stop(); void Dispose();
  static bool IsPortAvailable(int port); static bool IsPortAvailable(int port, bool loopbackOnly);
}
sealed class UdpOscSender : IDisposable {
  UdpOscSender(string host, int port);
  void SetTarget(string host, int port);   // resolves once (IPv4 preferred); throws on unresolvable host / bad port
  string Host; int Port; IPEndPoint? ResolvedEndPoint;
  bool Send(ReadOnlySpan<byte> datagram);  // false + counted on socket error; never throws for socket errors
  long PacketsSent, BytesSent, SendErrors; SocketError LastError;
}
```

## VMC 扩展地址（`VrMocapBox.Adapters.Vmc.VmcAddresses`）
- `/VMB/Tra/Vel  s:serial f:vx f:vy f:vz f:avx f:avy f:avz` — 设备速度（Unity 左手系）。
- `/VMB/Dev/Info  s:serial i:deviceClass s:displayName` — 设备信息；`deviceClass` 为 Core `DeviceClass` 整数值（0 Unknown、1 Hmd、2 Controller、3 Tracker、4 TrackingReference）。`VmcOutput` 对每个设备首次出现时发送，之后约每秒一次；`VmcSource` 据此更新通道显示名和类别。
