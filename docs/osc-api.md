# OSC and protocol reference

Contents: the `VrMocapBox.Osc` library API, the `VrMocapBox.OscTransport` receiver/transmitter API, the VMC notes and the VMB protocol message table.

## VrMocapBox.Osc public API (namespace `VrMocapBox.Osc`)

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

## VrMocapBox.OscTransport public API (namespace `VrMocapBox.OscTransport`)

Generic receiver/transmitter for OSC-over-UDP multi-type protocols (VMC, VMB). It knows no concrete protocol: addresses, encoding and per-frame framing come from the adapters. Details and behaviour contracts: [OscTransport README](../src/VrMocapBox.OscTransport/README.md).

```csharp
// Implemented by sources (ISource) of an OSC protocol; called on the receiver thread, one packet at a time.
interface IOscInput {
  bool HandleMessage(OscMessage message, long nowTicks);   // true = address recognised (even if the message was then ignored or malformed)
  void EndPacket(long nowTicks);                           // after the last message of a packet; inputs Publish() their frame here
}
// Where outputs (and the framer) put messages during one transmitter tick.
interface IOscSink {
  long NowTicks { get; }
  void Add(string address, ReadOnlySpan<OscArg> args);     // allocation-free; conflict key = address + first argument when it is a string
  void Add(OscMessage message);                            // e.g. raw VMC messages passed through unchanged
  bool HasSent(string address);                            // added by any output earlier in this tick
}
// Implemented by outputs (IOutput) of an OSC protocol; called on the transmitter's scheduler thread with the merged frame.
interface IOscOutput { void Encode(Frame frame, IOscSink sink); }
// Per-frame framing of a protocol, called once per tick after all outputs (VMC: Blend/Apply, T, OK; VMB: periodic /VMB/Hello). One instance per transmitter.
interface IOscFramer { void EndFrame(IOscSink sink); }

sealed class OscProtocol : IProtocol {                      // register with AdapterRegistry.RegisterProtocol
  OscProtocol(string id, Func<string> label, int defaultReceivePort, int defaultTransmitPort,
              Func<IOscFramer>? framerFactory = null, IEnumerable<string>? controlAddresses = null, int maxDatagramSize = 1400);
  IReceiver CreateReceiver(string id, ReceiverSettings settings);          // -> OscReceiver
  ITransmitter CreateTransmitter(string id, TransmitterSettings settings); // -> OscTransmitter
  IReadOnlySet<string> ControlAddresses;   // never counted as "unknown" on a receiver
}
sealed class OscReceiver : IReceiver {      // one UDP socket, dispatches every message to all attached IOscInput
  const int MaxUnknownAddresses = 32;
  int LocalPort; long InputErrorCount; ReceiverStatus Status;   // Status: state, packets/s, unknown message count, unknown addresses
  void Start();   // never throws: a bind error becomes Status.State = Error
  void Stop(); void Attach(ISource source); void Detach(ISource source); void Dispose();   // Attach: ArgumentException when the source is not an IOscInput
}
sealed class OscTransmitter : ITransmitter { // each tick: every output encodes into one OscBundleBuilder, framer once, then send
  void Start();   // throws on an unresolvable host
  void Stop(); void Transmit(ReadOnlySpan<OutputFrame> frames, long nowTicks); void Dispose();
  IReadOnlyList<byte[]> EncodeToDatagrams(ReadOnlySpan<OutputFrame> frames, long nowTicks);   // test seam: same path as Transmit, no socket
  TransmitterStatus Status;   // frames/s, errors, EntryConflict list (two outputs sent the same address+first-string-argument in one tick)
}
sealed class CollectingOscSink : IOscSink { IReadOnlyList<OscMessage> Messages; void Clear(); }   // tests / diagnostics
```

A message is "unknown" on a receiver when no attached input returned true for it and its address is not a control address of the protocol (malformed packets count as unknown too, without an address).

## VMC

Only the messages of the [official VMC specification](https://protocol.vmc.info/specification); there are no custom addresses. Which endpoint reads or writes what: [Adapters.Vmc README](../src/VrMocapBox.Adapters.Vmc/README.md). Defaults: receive port 39540, transmit port 39539. The per-frame control messages `/VMC/Ext/Blend/Apply`, `/VMC/Ext/T`, `/VMC/Ext/OK` are produced by the protocol's framer (once per transmitter tick) and never stored or passed through by inputs.

## VMB protocol (version `"1"`)

VrMocapBox's own OSC-over-UDP protocol for VMB-to-VMB links (e.g. across machines). Default receive and transmit port 39590. All positions and rotations are Unity left-handed, meters; a rotation is a quaternion `x y z w`. There is no sender id and no notion of a coordinate space. A frame is one message per present entry, closed by the type's `End` message; receivers publish the frame on `End`, so a frame split over several datagrams still takes effect together. Implementation: [Adapters.Vmb README](../src/VrMocapBox.Adapters.Vmb/README.md) (the table below must match it).

| Address | Arguments | Notes |
|---|---|---|
| `/VMB/Hello` | `s:version` | Sent by the transmitter's framer on the first tick and then at least every second. A receiver that gets a different version reports an error and ignores data messages until a matching Hello arrives |
| `/VMB/Tra/Pos` | `s:serial` `f f f` `f f f f` `i:state` [`f f f:velocity` `f f f:angular velocity`] | `state` = `TrackingState` integer (0 Ok, 1 Lost, 2 Invalid). 9 arguments without velocity, 15 with; other counts are malformed |
| `/VMB/Tra/Info` | `s:serial` `i:deviceClass` `s:displayName` | `deviceClass` = `DeviceClass` integer (0 Unknown, 1 Hmd, 2 Controller, 3 Tracker, 4 TrackingReference); empty display name = none. Sent as soon as a serial first appears in a frame, then at most once per second per serial |
| `/VMB/Tra/End` | `i:frame number` | One per tick and output (only when at least one entry was sent); the number increments per output, starting at 0 on `Start()` |
| `/VMB/Pose/Root` | `f f f` `f f f f` | Position, rotation |
| `/VMB/Pose/Bone` | `s:bone name` `f f f` `f f f f` | Bone name = `HumanBone` (Unity `HumanBodyBones`) |
| `/VMB/Pose/End` | `i:frame number` | Same as `Tra/End` |
| `/VMB/Face/Val` | `s:entry name` `f:value` | One per present face scalar. Entry name = `FaceKey` name (VRCFT Unified Expressions, then `EyeLeftX`…`PupilDiameterRight`); unknown names are dropped and counted, not malformed |
| `/VMB/Face/Head` | `f f f` `f f f f` | Head pose (offset from the tracking neutral position), only when present |
| `/VMB/Face/End` | `i:frame number` | Same as `Tra/End` |

All float arguments must be finite; otherwise the whole message is malformed. VMT (the SteamVR driver) does not take velocity, so velocity only matters on VMB-to-VMB links.
