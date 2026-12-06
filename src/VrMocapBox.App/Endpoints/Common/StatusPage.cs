using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.App.Detail;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

/// <summary>
/// Read-only state of an endpoint: state, message, rate, channel count, address/target and fault. Modules add view models to
/// <see cref="Extras"/> (rendered below the rows through the view locator; <see cref="ITickable"/> / <see cref="IDisposable"/> extras get ticks / disposed).
/// </summary>
public sealed partial class StatusPage : DetailPageBase
{
    private readonly EndpointUiContext _ctx;

    public StatusPage(EndpointUiContext ctx)
    {
        _ctx = ctx;
        AddressLabel = ctx.IsSource ? L.T("app.status.listen_address") : L.T("app.status.target");
        RateLabel = L.T(!ctx.IsSource ? "app.status.rate_out"
            : ctx.Source?.Status.RateUnit == SourceRateUnit.Frames ? "app.status.rate_read" : "app.status.rate_in");
        Refresh();
    }

    public override string Key => "status";
    public override string Title => L.T("app.page.status");

    public string AddressLabel { get; }
    public string RateLabel { get; }
    public ObservableCollection<object> Extras { get; } = new();

    [ObservableProperty] private EndpointState _state;
    [ObservableProperty] private string _stateText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _rateText = "";
    [ObservableProperty] private string _channelCountText = "";
    [ObservableProperty] private string _addressText = "";
    [ObservableProperty] private string _sendRateText = "";
    [ObservableProperty] private string? _faultText;

    public bool IsSource => _ctx.IsSource;
    public bool IsOutput => !_ctx.IsSource;
    public bool HasAddress => AddressText.Length > 0;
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
            ChannelCountText = src.Store.Channels.Count.ToString(ci);
            AddressText = EndpointInfo.SourceAddress(src, _ctx.Host.Registry);
            FaultText = null;
        }
        else if (_ctx.Output is { } o)
        {
            var st = o.Status;
            _ctx.Host.Faults.TryGetValue(o.Id, out var fault);
            State = fault is not null && st.State != EndpointState.Running ? EndpointState.Error : st.State;
            Message = st.Message ?? "";
            RateText = string.Create(ci, $"{st.FramesPerSecond:F1} fps");
            ChannelCountText = st.ChannelCount.ToString(ci);
            AddressText = EndpointInfo.OutputTarget(o);
            SendRateText = string.Create(ci, $"{o.RateHz:0.#} Hz");
            FaultText = fault;
        }
        StateText = EndpointInfo.StateLabel(State);
    }

    public override void Dispose()
    {
        foreach (var e in Extras) (e as IDisposable)?.Dispose();
    }
}
