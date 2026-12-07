using VrMocapBox.Osc;

namespace VrMocapBox.OscTransport;

/// <summary>An <see cref="IOscSink"/> that just collects the messages (tests, diagnostics). Not thread-safe.</summary>
public sealed class CollectingOscSink : IOscSink
{
    private readonly List<OscMessage> _messages = new();

    public CollectingOscSink(long nowTicks = 0) => NowTicks = nowTicks;

    public long NowTicks { get; set; }

    public IReadOnlyList<OscMessage> Messages => _messages;

    public void Add(string address, ReadOnlySpan<OscArg> args)
    {
        var objs = new object[args.Length];
        for (int i = 0; i < args.Length; i++) objs[i] = args[i].ToObject();
        _messages.Add(new OscMessage(address, objs));
    }

    public void Add(OscMessage message) => _messages.Add(message ?? throw new ArgumentNullException(nameof(message)));

    public bool HasSent(string address) => _messages.Any(m => m.Address == address);

    public void Clear() => _messages.Clear();
}
