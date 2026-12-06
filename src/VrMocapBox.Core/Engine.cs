using System.Diagnostics;

namespace VrMocapBox.Core;

/// <summary>Run statistics of one output scheduler thread.</summary>
public readonly record struct OutputRunStats(long FramesSent, long SendErrors, string? LastError, double MeasuredRateHz);

/// <summary>Owns sources, outputs, routes; runs one fixed-rate scheduler thread per output.</summary>
public sealed class Engine : IDisposable
{
    // Lock order: _lifecycle -> _gate. _lifecycle serialises Start/Stop/Dispose/Add*; _gate only guards the collections.
    private readonly object _lifecycle = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, OutputRunner> _runners = new();
    private volatile ISource[] _sources = [];
    private volatile IOutput[] _outputs = [];
    private bool _running;
    private bool _disposed;

    public RoutingTable Routes { get; } = new();
    public ConverterRegistry Converters { get; } = new();
    public TimeSpan ChannelTimeout { get; set; } = TimeSpan.FromSeconds(1);

    public IReadOnlyList<ISource> Sources => _sources;
    public IReadOnlyList<IOutput> Outputs => _outputs;
    public bool IsRunning => _running;

    /// <summary>Raised when an exception happens in an output's Start/Send (outputId, exception). May be raised on scheduler threads.</summary>
    public event Action<string, Exception>? OutputFaulted;

    /// <summary>Raised after sources or outputs were added or removed.</summary>
    public event Action? TopologyChanged;

    public ISource? FindSource(string id) => Find(_sources, id);
    public IOutput? FindOutput(string id) => Find(_outputs, id);

    private static T? Find<T>(T[] arr, string id) where T : class
    {
        foreach (var x in arr)
            if ((x is ISource s ? s.Id : ((IOutput)x).Id) == id) return x;
        return null;
    }

    /// <summary>Adds a source (started immediately if the engine is running). The engine takes ownership.</summary>
    public void AddSource(ISource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_lifecycle)
        {
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (Find(_sources, source.Id) is not null || Find(_outputs, source.Id) is not null)
                    throw new ArgumentException($"Id '{source.Id}' already exists.", nameof(source));
                _sources = [.. _sources, source];
                running = _running;
            }
            if (running) TryStart(source);
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Stops, disposes and removes a source together with its routes.</summary>
    public void RemoveSource(string id)
    {
        ISource? s;
        lock (_gate)
        {
            s = Find(_sources, id);
            if (s is null) return;
            _sources = _sources.Where(x => x != s).ToArray();
        }
        Routes.RemoveSource(id);
        try { s.Stop(); } catch (Exception) { }
        try { s.Dispose(); } catch (Exception) { }
        TopologyChanged?.Invoke();
    }

    /// <summary>Adds an output (started immediately if the engine is running). The engine takes ownership.</summary>
    public void AddOutput(IOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        lock (_lifecycle)
        {
            bool running;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (Find(_sources, output.Id) is not null || Find(_outputs, output.Id) is not null)
                    throw new ArgumentException($"Id '{output.Id}' already exists.", nameof(output));
                _outputs = [.. _outputs, output];
                running = _running;
            }
            if (running) StartOutput(output); // may block (DNS) and raises user events: never under _gate
        }
        TopologyChanged?.Invoke();
    }

    /// <summary>Stops, disposes and removes an output together with its routes.</summary>
    public void RemoveOutput(string id)
    {
        IOutput? o;
        OutputRunner? runner = null;
        lock (_gate)
        {
            o = Find(_outputs, id);
            if (o is null) return;
            _outputs = _outputs.Where(x => x != o).ToArray();
            if (_runners.Remove(id, out var r)) runner = r;
        }
        runner?.Stop();
        Routes.RemoveOutput(id);
        try { o.Stop(); } catch (Exception) { }
        try { o.Dispose(); } catch (Exception) { }
        TopologyChanged?.Invoke();
    }

    public OutputRunStats? GetRunStats(string outputId)
    {
        lock (_gate) return _runners.TryGetValue(outputId, out var r) ? r.Stats : null;
    }

    /// <summary>Starts all sources, outputs and the per-output scheduler threads.</summary>
    public void Start()
    {
        lock (_lifecycle)
        {
            ISource[] sources;
            IOutput[] outputs;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_running) return;
                _running = true;
                sources = _sources;
                outputs = _outputs;
            }
            foreach (var s in sources) TryStart(s);
            foreach (var o in outputs) StartOutput(o);
        }
    }

    /// <summary>Stops scheduler threads, outputs and sources.</summary>
    public void Stop()
    {
        lock (_lifecycle)
        {
            List<OutputRunner> runners;
            ISource[] sources;
            IOutput[] outputs;
            lock (_gate)
            {
                if (!_running) return;
                _running = false;
                runners = _runners.Values.ToList();
                _runners.Clear();
                sources = _sources;
                outputs = _outputs;
            }
            foreach (var r in runners) r.Stop();
            foreach (var o in outputs) { try { o.Stop(); } catch (Exception) { } }
            foreach (var s in sources) { try { s.Stop(); } catch (Exception) { } }
        }
    }

    /// <summary>Resolves the output's routes into a frame using the current store values.</summary>
    public OutputFrame BuildFrame(string outputId, long nowTicks) => BuildFrame(outputId, nowTicks, new OutputFrame());

    /// <summary>Like <see cref="BuildFrame(string,long)"/> but clears and refills <paramref name="reuse"/> (no per-tick allocation).</summary>
    public OutputFrame BuildFrame(string outputId, long nowTicks, OutputFrame reuse)
    {
        ArgumentNullException.ThrowIfNull(reuse);
        var frame = reuse;
        frame.Clear();
        frame.TimestampTicks = nowTicks;
        var output = Find(_outputs, outputId);
        if (output is null) return frame;
        var accepted = output.AcceptedTypes;
        var sources = _sources;
        long timeout = (long)(ChannelTimeout.TotalSeconds * Stopwatch.Frequency);
        var routes = Routes.GetRoutesForOutput(outputId);
        for (int i = 0; i < routes.Count; i++)
        {
            var route = routes[i];
            var source = Find(sources, route.SourceId);
            if (source is null) continue;
            var store = source.Store;
            if (!store.TryGetDescriptor(route.Path, out var desc)) continue;
            if (!accepted.Contains(desc.Type)) continue;
            long ts;
            switch (desc.Type)
            {
                case ChannelType.TrackedPose:
                    if (store.TryReadPose(route.Path, out var pose, out ts) && nowTicks - ts <= timeout)
                        frame.Poses.Add((desc, pose));
                    break;
                case ChannelType.BoneLocal:
                    if (store.TryReadBone(route.Path, out var bone, out ts) && nowTicks - ts <= timeout)
                        frame.Bones.Add((desc, bone));
                    break;
                case ChannelType.Scalar:
                    if (store.TryReadScalar(route.Path, out var sc, out ts) && nowTicks - ts <= timeout)
                        frame.Scalars.Add((desc, sc));
                    break;
            }
        }
        return frame;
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
            ISource[] sources;
            IOutput[] outputs;
            lock (_gate)
            {
                _disposed = true;
                sources = _sources;
                outputs = _outputs;
                _sources = [];
                _outputs = [];
            }
            foreach (var o in outputs) { try { o.Dispose(); } catch (Exception) { } }
            foreach (var s in sources) { try { s.Dispose(); } catch (Exception) { } }
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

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
        OutputRunner? runner = null;
        lock (_gate)
        {
            if (_running && Find(_outputs, o.Id) == o)
            {
                runner = new OutputRunner(this, o);
                _runners[o.Id] = runner;
            }
        }
        if (runner is null)
        {
            // Removed (or engine stopped) while starting.
            try { o.Stop(); } catch (Exception) { }
            return;
        }
        runner.Begin();
    }

    private void RaiseFault(string id, Exception ex)
    {
        try { OutputFaulted?.Invoke(id, ex); } catch (Exception) { }
    }

    private sealed class OutputRunner
    {
        private readonly Engine _engine;
        private readonly IOutput _output;
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _thread;
        private long _frames, _errors;
        private volatile string? _lastError;
        private double _measured;
        private readonly OutputFrame _frame = new();

        public OutputRunner(Engine engine, IOutput output)
        {
            _engine = engine;
            _output = output;
            _thread = new Thread(Run) { IsBackground = true, Name = "Output-" + output.Id, Priority = ThreadPriority.AboveNormal };
        }

        public OutputRunStats Stats => new(Interlocked.Read(ref _frames), Interlocked.Read(ref _errors), _lastError, Volatile.Read(ref _measured));

        public void Begin() => _thread.Start();

        public void Stop()
        {
            _cts.Cancel();
            if (Thread.CurrentThread != _thread) _thread.Join(3000);
        }

        private void Run()
        {
            var ct = _cts.Token;
            using var timer = new HighResolutionTimer();
            double rate = ClampRate(_output.RateHz);
            double period = Stopwatch.Frequency / rate;
            long start = Stopwatch.GetTimestamp();
            long n = 0;
            long windowStart = start;
            long windowFrames = 0;
            while (!ct.IsCancellationRequested)
            {
                double r = ClampRate(_output.RateHz);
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
                    var frame = _engine.BuildFrame(_output.Id, now, _frame);
                    _output.Send(frame);
                    Interlocked.Increment(ref _frames);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _errors);
                    _lastError = ex.Message;
                    _engine.RaiseFault(_output.Id, ex);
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
