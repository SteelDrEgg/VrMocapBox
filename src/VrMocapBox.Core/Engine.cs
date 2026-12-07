using System.Diagnostics;

namespace VrMocapBox.Core;

/// <summary>Run statistics of one scheduler thread (a scheduled output or a transmitter).</summary>
public readonly record struct RunStats(long FramesSent, long SendErrors, string? LastError, double MeasuredRateHz);

/// <summary>
/// Owns the four kinds of nodes (receivers, sources, outputs, transmitters), the attachments between them and the routes; merges
/// frames and schedules sending.
/// <para>Dataflow: receiver → source → (routes) → output → transmitter. Receivers and transmitters exist only for multi-type protocols
/// (<see cref="IProtocol"/>); a source/output with a <c>ProtocolId</c> is attached to one of them (or to none: then it is idle).</para>
/// <para>Scheduling: one thread per <see cref="IScheduledOutput"/> at its own rate, and one thread per started transmitter at the
/// transmitter's rate; both run the same "merge the frame, then hand it on" step (<see cref="BuildFrame"/>).</para>
/// <para>Ids are unique across all node kinds.</para>
/// </summary>
public sealed class Engine : IDisposable
{
    // Lock order: _lifecycle -> _gate. _lifecycle serialises Start/Stop/Dispose/Add*/Remove*/Replace*/Set*; _gate only guards the
    // collections. Node Start/Stop/Dispose and user events never run under _gate.
    private readonly object _lifecycle = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, Runner> _runners = new();
    private readonly Dictionary<string, string> _sourceReceiver = new();
    private readonly Dictionary<string, string> _outputTransmitter = new();
    private readonly HashSet<string> _activeOutputs = new();
    private readonly Dictionary<string, IOutput[]> _transmitterOutputs = new();
    // Transmitter ticks hold the read lock; removing/replacing an output takes the write lock once (a barrier) after detaching it,
    // so no tick still encodes with an output that is about to be stopped and disposed.
    private readonly ReaderWriterLockSlim _tickGate = new(LockRecursionPolicy.SupportsRecursion);
    private volatile ISource[] _sources = [];
    private volatile IOutput[] _outputs = [];
    private volatile IReceiver[] _receivers = [];
    private volatile ITransmitter[] _transmitters = [];
    private bool _running;
    private bool _disposed;

    public RoutingTable Routes { get; } = new();

    /// <summary>Entries not updated for this long are dropped when merging (per entry).</summary>
    public TimeSpan EntryTimeout { get; set; } = TimeSpan.FromSeconds(1);

    public IReadOnlyList<ISource> Sources => _sources;
    public IReadOnlyList<IOutput> Outputs => _outputs;
    public IReadOnlyList<IReceiver> Receivers => _receivers;
    public IReadOnlyList<ITransmitter> Transmitters => _transmitters;
    public bool IsRunning => _running;

    /// <summary>Raised when an output's or transmitter's Start/Send throws (node id, exception). May be raised on scheduler threads.</summary>
    public event Action<string, Exception>? Faulted;

    /// <summary>Raised after nodes were added, removed or replaced, or attachments changed.</summary>
    public event Action? TopologyChanged;

    public ISource? FindSource(string id) => Find(_sources, id, s => s.Id);
    public IOutput? FindOutput(string id) => Find(_outputs, id, o => o.Id);
    public IReceiver? FindReceiver(string id) => Find(_receivers, id, r => r.Id);
    public ITransmitter? FindTransmitter(string id) => Find(_transmitters, id, t => t.Id);

    private static T? Find<T>(T[] arr, string id, Func<T, string> idOf) where T : class
    {
        foreach (var x in arr)
            if (idOf(x) == id) return x;
        return null;
    }

    private bool IdInUse(string id) => FindSource(id) is not null || FindOutput(id) is not null || FindReceiver(id) is not null || FindTransmitter(id) is not null;

    /// <summary>True when a route from the source to the output is possible (both exist and have the same type).</summary>
    public bool CanRoute(string sourceId, string outputId)
        => FindSource(sourceId) is { } s && FindOutput(outputId) is { } o && ReferenceEquals(s.Frames.Type, o.InputType);

    // ---------------------------------------------------------------- attachments

    /// <summary>Receiver the source is attached to, or null.</summary>
    public string? ReceiverOf(string sourceId) { lock (_gate) return _sourceReceiver.TryGetValue(sourceId, out var r) ? r : null; }

    /// <summary>Transmitter the output is attached to, or null.</summary>
    public string? TransmitterOf(string outputId) { lock (_gate) return _outputTransmitter.TryGetValue(outputId, out var t) ? t : null; }

    public IReadOnlyList<ISource> SourcesOf(string receiverId)
    {
        lock (_gate) return _sources.Where(s => _sourceReceiver.TryGetValue(s.Id, out var r) && r == receiverId).ToArray();
    }

    public IReadOnlyList<IOutput> OutputsOf(string transmitterId)
    {
        lock (_gate) return _outputs.Where(o => _outputTransmitter.TryGetValue(o.Id, out var t) && t == transmitterId).ToArray();
    }

    /// <summary>Attaches the source to a receiver of its protocol (null = detach).</summary>
    /// <exception cref="ArgumentException">Unknown source/receiver, or protocol mismatch.</exception>
    public void SetReceiver(string sourceId, string? receiverId)
    {
        lock (_lifecycle)
        {
            var s = FindSource(sourceId) ?? throw new ArgumentException($"Unknown source '{sourceId}'.", nameof(sourceId));
            var r = receiverId is null ? null : CheckReceiver(s, receiverId);
            string? old = ReceiverOf(sourceId);
            if (old == receiverId) return;
            r?.Attach(s); // may throw: then nothing has changed
            if (old is not null) FindReceiver(old)?.Detach(s);
            lock (_gate)
            {
                if (receiverId is null) _sourceReceiver.Remove(sourceId);
                else _sourceReceiver[sourceId] = receiverId;
            }
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Attaches the output to a transmitter of its protocol (null = detach).</summary>
    /// <exception cref="ArgumentException">Unknown output/transmitter, or protocol mismatch.</exception>
    public void SetTransmitter(string outputId, string? transmitterId)
    {
        lock (_lifecycle)
        {
            var o = FindOutput(outputId) ?? throw new ArgumentException($"Unknown output '{outputId}'.", nameof(outputId));
            if (transmitterId is not null) CheckTransmitter(o, transmitterId);
            lock (_gate)
            {
                if (transmitterId is null) _outputTransmitter.Remove(outputId);
                else _outputTransmitter[outputId] = transmitterId;
                RebuildTransmitterOutputs();
            }
        }
        TopologyChanged?.Invoke();
    }

    private IReceiver CheckReceiver(ISource s, string receiverId)
    {
        var r = FindReceiver(receiverId) ?? throw new ArgumentException($"Unknown receiver '{receiverId}'.", nameof(receiverId));
        if (s.ProtocolId is null || s.ProtocolId != r.ProtocolId)
            throw new ArgumentException($"Source '{s.Id}' ({s.ProtocolId ?? "no protocol"}) cannot use receiver '{r.Id}' ({r.ProtocolId}).", nameof(receiverId));
        return r;
    }

    private ITransmitter CheckTransmitter(IOutput o, string transmitterId)
    {
        var t = FindTransmitter(transmitterId) ?? throw new ArgumentException($"Unknown transmitter '{transmitterId}'.", nameof(transmitterId));
        if (o.ProtocolId is null || o.ProtocolId != t.ProtocolId)
            throw new ArgumentException($"Output '{o.Id}' ({o.ProtocolId ?? "no protocol"}) cannot use transmitter '{t.Id}' ({t.ProtocolId}).", nameof(transmitterId));
        return t;
    }

    // Called with _gate held: the started outputs of each transmitter, in output order.
    private void RebuildTransmitterOutputs()
    {
        _transmitterOutputs.Clear();
        foreach (var o in _outputs)
        {
            if (!_activeOutputs.Contains(o.Id) || !_outputTransmitter.TryGetValue(o.Id, out var t)) continue;
            _transmitterOutputs[t] = _transmitterOutputs.TryGetValue(t, out var arr) ? [.. arr, o] : [o];
        }
    }

    private IOutput[] OutputsFor(string transmitterId)
    {
        lock (_gate) return _transmitterOutputs.TryGetValue(transmitterId, out var arr) ? arr : [];
    }

    // ---------------------------------------------------------------- sources

    /// <summary>Adds a source (started immediately if the engine is running), optionally attached to a receiver. The engine takes ownership.</summary>
    public void AddSource(ISource source, string? receiverId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_lifecycle)
        {
            bool running;
            IReceiver? r;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (IdInUse(source.Id)) throw new ArgumentException($"Id '{source.Id}' already exists.", nameof(source));
            }
            r = receiverId is null ? null : CheckReceiver(source, receiverId);
            r?.Attach(source); // may throw: then nothing has changed
            lock (_gate)
            {
                _sources = [.. _sources, source];
                if (receiverId is not null) _sourceReceiver[source.Id] = receiverId;
                running = _running;
            }
            if (running) TryStart(source);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Stops, disposes and removes a source together with its routes.</summary>
    public void RemoveSource(string id)
    {
        lock (_lifecycle)
        {
            ISource? s;
            string? rid;
            lock (_gate)
            {
                s = FindSource(id);
                if (s is null) return;
                _sources = _sources.Where(x => x != s).ToArray();
                _sourceReceiver.Remove(id, out rid);
            }
            if (rid is not null) FindReceiver(rid)?.Detach(s);
            Routes.RemoveSource(id);
            Quiet(s.Stop);
            Quiet(s.Dispose);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Replaces a source with a new instance of the same id (settings changed): routes and attachment are kept.</summary>
    public void ReplaceSource(ISource fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        lock (_lifecycle)
        {
            ISource old;
            string? rid;
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                old = FindSource(fresh.Id) ?? throw new ArgumentException($"Unknown source '{fresh.Id}'.", nameof(fresh));
                _sourceReceiver.TryGetValue(fresh.Id, out rid);
                running = _running;
            }
            var r = rid is null ? null : FindReceiver(rid);
            if (r is not null && fresh.ProtocolId != r.ProtocolId) r = null;
            r?.Detach(old);
            Quiet(old.Stop);
            Quiet(old.Dispose);
            lock (_gate)
            {
                _sources = _sources.Select(x => x == old ? fresh : x).ToArray();
                if (r is null) _sourceReceiver.Remove(fresh.Id);
            }
            r?.Attach(fresh);
            if (running) TryStart(fresh);
        }
        TopologyChanged?.Invoke();
    }

    // ---------------------------------------------------------------- outputs

    /// <summary>Adds an output (started immediately if the engine is running), optionally attached to a transmitter. The engine takes ownership.</summary>
    public void AddOutput(IOutput output, string? transmitterId = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        lock (_lifecycle)
        {
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (IdInUse(output.Id)) throw new ArgumentException($"Id '{output.Id}' already exists.", nameof(output));
            }
            if (transmitterId is not null) CheckTransmitter(output, transmitterId);
            lock (_gate)
            {
                _outputs = [.. _outputs, output];
                if (transmitterId is not null) _outputTransmitter[output.Id] = transmitterId;
                running = _running;
            }
            if (running) StartOutput(output);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Stops, disposes and removes an output together with its routes.</summary>
    public void RemoveOutput(string id)
    {
        lock (_lifecycle)
        {
            IOutput? o;
            Runner? runner;
            lock (_gate)
            {
                o = FindOutput(id);
                if (o is null) return;
                _outputs = _outputs.Where(x => x != o).ToArray();
                _outputTransmitter.Remove(id);
                _activeOutputs.Remove(id);
                RebuildTransmitterOutputs();
                _runners.Remove(id, out runner);
            }
            runner?.Stop();
            WaitForTicks();
            Routes.RemoveOutput(id);
            Quiet(o.Stop);
            Quiet(o.Dispose);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Replaces an output with a new instance of the same id (settings changed): routes and attachment are kept.</summary>
    public void ReplaceOutput(IOutput fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        lock (_lifecycle)
        {
            IOutput old;
            Runner? runner;
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                old = FindOutput(fresh.Id) ?? throw new ArgumentException($"Unknown output '{fresh.Id}'.", nameof(fresh));
                _activeOutputs.Remove(fresh.Id);
                if (_outputTransmitter.TryGetValue(fresh.Id, out var tid) && (FindTransmitter(tid) is not { } t || t.ProtocolId != fresh.ProtocolId))
                    _outputTransmitter.Remove(fresh.Id);
                RebuildTransmitterOutputs();
                _runners.Remove(fresh.Id, out runner);
                running = _running;
            }
            runner?.Stop();
            WaitForTicks();
            Quiet(old.Stop);
            Quiet(old.Dispose);
            lock (_gate) _outputs = _outputs.Select(x => x == old ? fresh : x).ToArray();
            if (running) StartOutput(fresh);
        }
        TopologyChanged?.Invoke();
    }

    // ---------------------------------------------------------------- receivers

    /// <summary>Adds a receiver (started immediately if the engine is running). The engine takes ownership.</summary>
    public void AddReceiver(IReceiver receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        lock (_lifecycle)
        {
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (IdInUse(receiver.Id)) throw new ArgumentException($"Id '{receiver.Id}' already exists.", nameof(receiver));
                _receivers = [.. _receivers, receiver];
                running = _running;
            }
            if (running) Quiet(receiver.Start);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Stops, disposes and removes a receiver; its sources stay but are detached.</summary>
    public void RemoveReceiver(string id)
    {
        lock (_lifecycle)
        {
            IReceiver? r;
            ISource[] attached;
            lock (_gate)
            {
                r = FindReceiver(id);
                if (r is null) return;
                _receivers = _receivers.Where(x => x != r).ToArray();
                attached = _sources.Where(s => _sourceReceiver.TryGetValue(s.Id, out var x) && x == id).ToArray();
                foreach (var s in attached) _sourceReceiver.Remove(s.Id);
            }
            foreach (var s in attached) Quiet(() => r.Detach(s));
            Quiet(r.Stop);
            Quiet(r.Dispose);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Replaces a receiver with a new instance of the same id (settings changed); attached sources move to it.</summary>
    public void ReplaceReceiver(IReceiver fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        lock (_lifecycle)
        {
            IReceiver old;
            ISource[] attached;
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                old = FindReceiver(fresh.Id) ?? throw new ArgumentException($"Unknown receiver '{fresh.Id}'.", nameof(fresh));
                if (old.ProtocolId != fresh.ProtocolId) throw new ArgumentException("A receiver's protocol cannot change.", nameof(fresh));
                attached = _sources.Where(s => _sourceReceiver.TryGetValue(s.Id, out var x) && x == fresh.Id).ToArray();
                running = _running;
            }
            foreach (var s in attached) Quiet(() => old.Detach(s));
            Quiet(old.Stop);
            Quiet(old.Dispose);
            lock (_gate) _receivers = _receivers.Select(x => x == old ? fresh : x).ToArray();
            foreach (var s in attached) fresh.Attach(s);
            if (running) Quiet(fresh.Start);
        }
        TopologyChanged?.Invoke();
    }

    // ---------------------------------------------------------------- transmitters

    /// <summary>Adds a transmitter (started and scheduled immediately if the engine is running). The engine takes ownership.</summary>
    public void AddTransmitter(ITransmitter transmitter)
    {
        ArgumentNullException.ThrowIfNull(transmitter);
        lock (_lifecycle)
        {
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (IdInUse(transmitter.Id)) throw new ArgumentException($"Id '{transmitter.Id}' already exists.", nameof(transmitter));
                _transmitters = [.. _transmitters, transmitter];
                running = _running;
            }
            if (running) StartTransmitter(transmitter);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Stops, disposes and removes a transmitter; its outputs stay but are detached.</summary>
    public void RemoveTransmitter(string id)
    {
        lock (_lifecycle)
        {
            ITransmitter? t;
            Runner? runner;
            lock (_gate)
            {
                t = FindTransmitter(id);
                if (t is null) return;
                _transmitters = _transmitters.Where(x => x != t).ToArray();
                foreach (var oid in _outputTransmitter.Where(kv => kv.Value == id).Select(kv => kv.Key).ToArray()) _outputTransmitter.Remove(oid);
                RebuildTransmitterOutputs();
                _runners.Remove(id, out runner);
            }
            runner?.Stop();
            Quiet(t.Stop);
            Quiet(t.Dispose);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Replaces a transmitter with a new instance of the same id (settings changed); attached outputs move to it.</summary>
    public void ReplaceTransmitter(ITransmitter fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        lock (_lifecycle)
        {
            ITransmitter old;
            Runner? runner;
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                old = FindTransmitter(fresh.Id) ?? throw new ArgumentException($"Unknown transmitter '{fresh.Id}'.", nameof(fresh));
                if (old.ProtocolId != fresh.ProtocolId) throw new ArgumentException("A transmitter's protocol cannot change.", nameof(fresh));
                _runners.Remove(fresh.Id, out runner);
                running = _running;
            }
            runner?.Stop();
            Quiet(old.Stop);
            Quiet(old.Dispose);
            lock (_gate) _transmitters = _transmitters.Select(x => x == old ? fresh : x).ToArray();
            if (running) StartTransmitter(fresh);
        }
        TopologyChanged?.Invoke();
    }

    // ---------------------------------------------------------------- running

    /// <summary>Run statistics of a scheduled output or a transmitter (null when it has no running scheduler).</summary>
    public RunStats? GetRunStats(string id)
    {
        lock (_gate) return _runners.TryGetValue(id, out var r) ? r.Stats : null;
    }

    /// <summary>Starts receivers, sources, transmitters and outputs (in that order) and the scheduler threads.</summary>
    public void Start()
    {
        lock (_lifecycle)
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_running) return;
                _running = true;
            }
            foreach (var r in _receivers) Quiet(r.Start);
            foreach (var s in _sources) TryStart(s);
            foreach (var t in _transmitters) StartTransmitter(t);
            foreach (var o in _outputs) StartOutput(o);
        }
    }

    /// <summary>Stops scheduler threads, then outputs, transmitters, sources and receivers.</summary>
    public void Stop()
    {
        lock (_lifecycle)
        {
            List<Runner> runners;
            lock (_gate)
            {
                if (!_running) return;
                _running = false;
                runners = _runners.Values.ToList();
                _runners.Clear();
                _activeOutputs.Clear();
                RebuildTransmitterOutputs();
            }
            foreach (var r in runners) r.Stop();
            foreach (var o in _outputs) Quiet(o.Stop);
            foreach (var t in _transmitters) Quiet(t.Stop);
            foreach (var s in _sources) Quiet(s.Stop);
            foreach (var r in _receivers) Quiet(r.Stop);
        }
    }

    /// <summary>
    /// Merges the output's frame: clears <paramref name="reuse"/> (a frame of the output's <see cref="IOutput.InputType"/>) and copies
    /// every routed entry from its source's published frame, dropping entries older than <see cref="EntryTimeout"/>.
    /// </summary>
    public Frame BuildFrame(string outputId, long nowTicks, Frame reuse)
    {
        ArgumentNullException.ThrowIfNull(reuse);
        reuse.Clear();
        var output = FindOutput(outputId);
        if (output is null) return reuse;
        if (!ReferenceEquals(reuse.Type, output.InputType))
            throw new ArgumentException($"Frame type {reuse.Type.Id} does not match output type {output.InputType.Id}.", nameof(reuse));
        long minTs = Math.Max(1, nowTicks - (long)(EntryTimeout.TotalSeconds * Stopwatch.Frequency));
        var sources = _sources;
        foreach (var plan in Routes.GetPlan(outputId))
        {
            var s = Find(sources, plan.SourceId, x => x.Id);
            if (s is null || !ReferenceEquals(s.Frames.Type, output.InputType)) continue;
            s.Frames.CopyTo(reuse, plan.Entries, minTs);
        }
        return reuse;
    }

    /// <summary>Merges a fresh frame (allocates; for tests and diagnostics).</summary>
    public Frame BuildFrame(string outputId, long nowTicks)
    {
        var o = FindOutput(outputId) ?? throw new ArgumentException($"Unknown output '{outputId}'.", nameof(outputId));
        return BuildFrame(outputId, nowTicks, o.InputType.CreateFrame());
    }

    public void Dispose()
    {
        lock (_lifecycle)
        {
            lock (_gate)
            {
                if (_disposed) return;
            }
            Stop();
            ISource[] sources; IOutput[] outputs; IReceiver[] receivers; ITransmitter[] transmitters;
            lock (_gate)
            {
                _disposed = true;
                sources = _sources; outputs = _outputs; receivers = _receivers; transmitters = _transmitters;
                _sources = []; _outputs = []; _receivers = []; _transmitters = [];
                _sourceReceiver.Clear();
                _outputTransmitter.Clear();
                _transmitterOutputs.Clear();
            }
            foreach (var o in outputs) Quiet(o.Dispose);
            foreach (var t in transmitters) Quiet(t.Dispose);
            foreach (var s in sources) Quiet(s.Dispose);
            foreach (var r in receivers) Quiet(r.Dispose);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private void WaitForTicks()
    {
        _tickGate.EnterWriteLock();
        _tickGate.ExitWriteLock();
    }

    private static void Quiet(Action a)
    {
        try { a(); } catch (Exception) { }
    }

    private static void TryStart(ISource s)
    {
        try { s.Start(); } catch (Exception) { /* the source reports its own error status */ }
    }

    // Called with _lifecycle held, never with _gate held (Start may block on DNS; RaiseFault runs user handlers).
    private void StartOutput(IOutput o)
    {
        try { o.Start(); }
        catch (Exception ex)
        {
            RaiseFault(o.Id, ex);
            return;
        }
        Runner? runner = null;
        bool keep;
        lock (_gate)
        {
            keep = _running && FindOutput(o.Id) == o;
            if (keep)
            {
                _activeOutputs.Add(o.Id);
                RebuildTransmitterOutputs();
                if (o is IScheduledOutput so)
                {
                    runner = new Runner(this, o.Id, () => so.RateHz, new ScheduledStep(this, so).Run);
                    _runners[o.Id] = runner;
                }
            }
        }
        if (!keep) { Quiet(o.Stop); return; }
        runner?.Begin();
    }

    private void StartTransmitter(ITransmitter t)
    {
        try { t.Start(); }
        catch (Exception ex)
        {
            RaiseFault(t.Id, ex);
            return;
        }
        Runner? runner = null;
        lock (_gate)
        {
            if (_running && FindTransmitter(t.Id) == t)
            {
                runner = new Runner(this, t.Id, () => t.Settings.RateHz, new TransmitStep(this, t).Run);
                _runners[t.Id] = runner;
            }
        }
        if (runner is null) { Quiet(t.Stop); return; }
        runner.Begin();
    }

    private void RaiseFault(string id, Exception ex)
    {
        try { Faulted?.Invoke(id, ex); } catch (Exception) { }
    }

    /// <summary>The per-tick work of a scheduled output (owns its reused frame).</summary>
    private sealed class ScheduledStep(Engine engine, IScheduledOutput output)
    {
        private readonly Frame _frame = output.InputType.CreateFrame();

        public void Run(long now) => output.Send(engine.BuildFrame(output.Id, now, _frame), now);
    }

    /// <summary>The per-tick work of a transmitter: merge the frame of each attached output, then transmit them together.</summary>
    private sealed class TransmitStep(Engine engine, ITransmitter transmitter)
    {
        private readonly Dictionary<IOutput, Frame> _frames = new(ReferenceEqualityComparer.Instance);
        private OutputFrame[] _batch = [];
        private IOutput[]? _last;

        public void Run(long now)
        {
            engine._tickGate.EnterReadLock();
            try { Tick(now); }
            finally { engine._tickGate.ExitReadLock(); }
        }

        private void Tick(long now)
        {
            var outputs = engine.OutputsFor(transmitter.Id);
            if (!ReferenceEquals(outputs, _last))
            {
                _last = outputs;
                foreach (var gone in _frames.Keys.Where(k => Array.IndexOf(outputs, k) < 0).ToArray()) _frames.Remove(gone);
                if (_batch.Length != outputs.Length) _batch = new OutputFrame[outputs.Length];
            }
            for (int i = 0; i < outputs.Length; i++)
            {
                var o = outputs[i];
                if (!_frames.TryGetValue(o, out var f)) _frames[o] = f = o.InputType.CreateFrame();
                _batch[i] = new OutputFrame(o, engine.BuildFrame(o.Id, now, f));
            }
            transmitter.Transmit(_batch.AsSpan(0, outputs.Length), now);
        }
    }

    /// <summary>A fixed-rate scheduler thread.</summary>
    private sealed class Runner
    {
        private readonly Engine _engine;
        private readonly string _id;
        private readonly Func<double> _rate;
        private readonly Action<long> _step;
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _thread;
        private long _frames, _errors;
        private volatile string? _lastError;
        private double _measured;

        public Runner(Engine engine, string id, Func<double> rate, Action<long> step)
        {
            _engine = engine;
            _id = id;
            _rate = rate;
            _step = step;
            _thread = new Thread(Run) { IsBackground = true, Name = "Send-" + id, Priority = ThreadPriority.AboveNormal };
        }

        public RunStats Stats => new(Interlocked.Read(ref _frames), Interlocked.Read(ref _errors), _lastError, Volatile.Read(ref _measured));

        public void Begin() => _thread.Start();

        public void Stop()
        {
            _cts.Cancel();
            if (Thread.CurrentThread != _thread && _thread.IsAlive) _thread.Join(3000);
        }

        private void Run()
        {
            var ct = _cts.Token;
            using var timer = new HighResolutionTimer();
            double rate = ClampRate(_rate());
            double period = Stopwatch.Frequency / rate;
            long start = Stopwatch.GetTimestamp();
            long n = 0;
            long windowStart = start;
            long windowFrames = 0;
            while (!ct.IsCancellationRequested)
            {
                double r = ClampRate(_rate());
                if (r != rate)
                {
                    rate = r;
                    period = Stopwatch.Frequency / rate;
                    start = Stopwatch.GetTimestamp();
                    n = 0;
                }
                n++;
                long next = start + (long)(n * period);
                timer.WaitUntil(next, ct);
                if (ct.IsCancellationRequested) break;
                long now = Stopwatch.GetTimestamp();
                if (now - next > (long)(period * 5))
                {
                    // Fell far behind (e.g. suspended); re-anchor instead of bursting.
                    start = now;
                    n = 0;
                }
                try
                {
                    _step(now);
                    Interlocked.Increment(ref _frames);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _errors);
                    _lastError = ex.Message;
                    _engine.RaiseFault(_id, ex);
                }
                windowFrames++;
                if (now - windowStart >= Stopwatch.Frequency)
                {
                    Volatile.Write(ref _measured, windowFrames * (double)Stopwatch.Frequency / (now - windowStart));
                    windowStart = now;
                    windowFrames = 0;
                }
            }
        }

        private static double ClampRate(double hz) => double.IsFinite(hz) && hz > 0 ? Math.Min(hz, 1000) : 60;
    }
}
