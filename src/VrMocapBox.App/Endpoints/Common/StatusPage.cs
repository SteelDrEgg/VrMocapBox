using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.App.Detail;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

/// <summary>
/// Read-only state of an endpoint: state, message, rate, data type, entry count, receiver / transmitter (or address / target) and fault. Modules add view models to
/// <see cref="Extras"/> (rendered below the rows through the view locator; <see cref="ITickable"/> / <see cref="IDisposable"/> extras get ticks / disposed).
/// </summary>
public sealed partial class StatusPage : DetailPageBase
{
    private readonly EndpointUiContext _ctx;

    public StatusPage(EndpointUiContext ctx)
    {
        _ctx = ctx;
        bool onTransceiver = (ctx.Source?.ProtocolId ?? ctx.Output?.ProtocolId) is not null;
        AddressLabel = onTransceiver ? L.T(ctx.IsSource ? "app.status.receiver" : "app.status.transmitter")
            : L.T(ctx.IsSource ? "app.status.listen_address" : "app.status.target");
        TypeText = ctx.Factory.DataType.Label;
        RateLabel = L.T(!ctx.IsSource ? "app.status.rate_out"
            : ctx.Source?.Status.RateUnit == SourceRateUnit.Frames ? "app.status.rate_read" : "app.status.rate_in");
        Refresh();
    }

    public override string Key => "status";
    public override string Title => L.T("app.page.status");

    public string AddressLabel { get; }
    public string RateLabel { get; }
    /// <summary>The semantic type of the endpoint's data (<see cref="DataType.Label"/>).</summary>
    public string TypeText { get; }
    public ObservableCollection<object> Extras { get; } = new();

    [ObservableProperty] private EndpointState _state;
    [ObservableProperty] private string _stateText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _rateText = "";
    [ObservableProperty] private string _entryCountText = "";
    [ObservableProperty] private string _addressText = "";
    [ObservableProperty] private string _sendRateText = "";
    [ObservableProperty] private string? _faultText;

    public bool IsSource => _ctx.IsSource;
    public bool IsOutput => !_ctx.IsSource;
    public bool HasAddress => AddressText.Length > 0;
    public bool HasSendRate => IsOutput && SendRateText.Length > 0;
    partial void OnSendRateTextChanged(string value) => OnPropertyChanged(nameof(HasSendRate));
    public bool HasFault => !string.IsNullOrEmpty(FaultText);
    partial void OnAddressTextChanged(string value) => OnPropertyChanged(nameof(HasAddress));
    partial void OnFaultTextChanged(string? value) => OnPropertyChanged(nameof(HasFault));

    public override void Tick(DetailTick tick)
    {
        if (tick.Force || tick.Slow) Refresh();
        foreach (var e in Extras) (e as ITickable)?.Tick(tick);
    }

    private void Refresh()
    {
        var ci = CultureInfo.InvariantCulture;
        if (_ctx.Source is { } src)
        {
            var st = src.Status;
            State = st.State;
            Message = st.Message ?? "";
            RateText = string.Create(ci, $"{st.RatePerSecond:F0} {st.RateSuffix}");
            EntryCountText = src.Frames.Entries.Count.ToString(ci);
            AddressText = SourceTarget(src);
            FaultText = null;
        }
        else if (_ctx.Output is { } o)
        {
            var st = o.Status;
            _ctx.Host.Faults.TryGetValue(o.Id, out var fault);
            State = fault is not null && st.State != EndpointState.Running ? EndpointState.Error : st.State;
            Message = st.Message ?? "";
            RateText = string.Create(ci, $"{st.FramesPerSecond:F1} fps");
            EntryCountText = st.EntryCount.ToString(ci);
            AddressText = OutputTarget(o);
            SendRateText = OutputRates.RateHz(_ctx.Host.Engine, o) is double hz ? string.Create(ci, $"{hz:0.#} Hz") : "";
            FaultText = fault;
        }
        StateText = EndpointInfo.StateLabel(State);
    }

    /// <summary>Receiver alias with its address, or the address of a self-transport source.</summary>
    private string SourceTarget(ISource src)
    {
        var engine = _ctx.Host.Engine;
        string text = EndpointInfo.SourceAddress(engine, src, _ctx.Host.Registry);
        if (src.ProtocolId is not null && engine.ReceiverOf(src.Id) is { } id && engine.FindReceiver(id) is { } r)
            text += $"  ({EndpointInfo.ReceiverAddress(r)})";
        return text;
    }

    /// <summary>Transmitter alias with its target, or "host:port" of a self-transport output.</summary>
    private string OutputTarget(IOutput o)
    {
        var engine = _ctx.Host.Engine;
        string text = EndpointInfo.OutputTarget(engine, o);
        if (o.ProtocolId is not null && engine.TransmitterOf(o.Id) is { } id && engine.FindTransmitter(id) is { } t)
            text += $"  ({EndpointInfo.TransmitterAddress(t)})";
        return text;
    }

    public override void Dispose()
    {
        foreach (var e in Extras) (e as IDisposable)?.Dispose();
    }
}
