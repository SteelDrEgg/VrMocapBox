namespace VrMocapBox.Core;

/// <summary>Converts channel values from one type to another.</summary>
public interface IChannelConverter
{
    ChannelType From { get; }
    ChannelType To { get; }
}

/// <summary>Decides which channel types may be connected. No converters are registered by default.</summary>
public sealed class ConverterRegistry
{
    private readonly object _lock = new();
    private volatile Dictionary<(ChannelType, ChannelType), IChannelConverter> _converters = new();

    /// <exception cref="InvalidOperationException">For BoneLocal -> TrackedPose, which is forbidden.</exception>
    public void Register(IChannelConverter converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        if (converter.From == converter.To)
            throw new ArgumentException("Converter must change the type.", nameof(converter));
        if (converter.From == ChannelType.BoneLocal && converter.To == ChannelType.TrackedPose)
            throw new InvalidOperationException("BoneLocal -> TrackedPose conversion is not allowed.");
        lock (_lock)
        {
            var copy = new Dictionary<(ChannelType, ChannelType), IChannelConverter>(_converters)
            {
                [(converter.From, converter.To)] = converter,
            };
            _converters = copy;
        }
    }

    public IChannelConverter? Find(ChannelType from, ChannelType to)
        => _converters.TryGetValue((from, to), out var c) ? c : null;

    /// <summary>True if the types are equal or a converter is registered.</summary>
    public bool CanConnect(ChannelType from, ChannelType to)
        => from == to || _converters.ContainsKey((from, to));
}
