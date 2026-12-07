using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.App.Endpoints;
using VrMocapBox.App.Services;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

/// <summary>
/// One card of a panel: a source or an output with status dot, name, kind badge, rate and a dimmed details line
/// (the module's <c>CardDetails</c>, or the error message while the endpoint is in error).
/// </summary>
public sealed partial class EndpointCardVm : ObservableObject
{
    private static readonly IBrush LightText = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly IBrush DarkText = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));

    private readonly EngineHost _host;
    private readonly IEndpointUiModule _module;

    public EndpointCardVm(EngineHost host, RoutingService routing, IDialogService dialogs, IEnvironmentState environment, INavigator navigator, EndpointUiRegistry ui, ISource source)
        : this(host, ui, EndpointUiContext.ForSource(host, routing, dialogs, environment, navigator, source)) { }

    public EndpointCardVm(EngineHost host, RoutingService routing, IDialogService dialogs, IEnvironmentState environment, INavigator navigator, EndpointUiRegistry ui, IOutput output)
        : this(host, ui, EndpointUiContext.ForOutput(host, routing, dialogs, environment, navigator, output)) { }

    private EndpointCardVm(EngineHost host, EndpointUiRegistry ui, EndpointUiContext context)
    {
        _host = host;
        Context = context;
        _module = ui.Find(context.Kind, context.IsSource);
        if (_module.BadgeColor is { } c)
        {
            HasBadgeColor = true;
            BadgeBrush = new SolidColorBrush(c);
            BadgeTextBrush = ContrastText(c);
        }
        Relabel();
        Refresh();
    }

    /// <summary>What the UI module needs to build pages and the details line.</summary>
    public EndpointUiContext Context { get; }
    public bool IsSource => Context.IsSource;
    public ISource? Source => Context.Source;
    public IOutput? Output => Context.Output;
    /// <summary>The endpoint instance (changes when the endpoint is rebuilt by an edit).</summary>
    public object Endpoint => (object?)Source ?? Output!;
    public string Id => Context.Id;
    public string Kind => Context.Kind;
    public string Name => Context.Name;

    public bool HasBadgeColor { get; }
    public IBrush? BadgeBrush { get; }
    public IBrush? BadgeTextBrush { get; }

    [ObservableProperty] private string _kindLabel = "";
    [ObservableProperty] private EndpointState _state;
    [ObservableProperty] private string _rate = "";
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private bool _isError;

    /// <summary>Re-reads the localized kind label (after a language change).</summary>
    public void Relabel() => KindLabel = Context.Factory.ShortLabel;

    /// <summary>Re-reads state, rate and the details line (called at ~2 Hz).</summary>
    public void Refresh()
    {
        string? error;
        if (Source is { } s)
        {
            var st = s.Status;
            State = st.State;
            Rate = string.Create(CultureInfo.InvariantCulture, $"{st.RatePerSecond:F0} {st.RateSuffix}");
            error = st.State == EndpointState.Error ? st.Message : null;
        }
        else
        {
            var o = Output!;
            var st = o.Status;
            _host.Faults.TryGetValue(o.Id, out var fault);
            State = fault is not null && st.State != EndpointState.Running ? EndpointState.Error : st.State;
            Rate = string.Create(CultureInfo.InvariantCulture, $"{st.FramesPerSecond:F0} fps");
            error = State == EndpointState.Error ? (fault ?? st.Message) : null;
        }
        IsError = State == EndpointState.Error;
        Details = IsError && !string.IsNullOrWhiteSpace(error) ? error! : string.Join("  ·  ", _module.CardDetails(Context).Where(t => t.Length > 0));
    }

    /// <summary>White or near-black text, whichever contrasts more with the badge color.</summary>
    internal static IBrush ContrastText(Color c)
    {
        static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        double lum = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        double withWhite = 1.05 / (lum + 0.05), withDark = (lum + 0.05) / 0.06;
        return withWhite >= withDark ? LightText : DarkText;
    }
}
