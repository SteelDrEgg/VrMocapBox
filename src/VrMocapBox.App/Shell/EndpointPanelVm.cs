using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.App.Endpoints;
using VrMocapBox.App.Services;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

/// <summary>An entry of the "+" menu: one adapter kind of the panel's side.</summary>
public sealed class AddKindVm(IAdapterFactory factory)
{
    public IAdapterFactory Factory { get; } = factory;
    public string Kind => Factory.Kind;
    /// <summary>Localized on every read.</summary>
    public string Label => Factory.KindLabel;
    /// <summary>The semantic type of the kind (localized on every read).</summary>
    public string TypeLabel => Factory.DataType.Label;
}

/// <summary>What a panel needs from the shell: refresh the lists, show a page, report a status.</summary>
public interface IShellActions
{
    /// <summary>Applies pending topology changes to the cards immediately.</summary>
    void RefreshNow();
    /// <summary>Selects the page with the given key in the detail area (no-op when the page does not exist).</summary>
    void ShowPage(string key);
    void Report(string status);
}

/// <summary>
/// The "Sources" or "Outputs" panel: the cards, the selected card and the "+" / trash commands.
/// Selection is shared between both panels by <see cref="MainViewModel"/>.
/// </summary>
public sealed partial class EndpointPanelVm : ObservableObject
{
    private readonly EngineHost _host;
    private readonly RoutingService _routing;
    private readonly IDialogService _dialogs;
    private readonly EndpointUiRegistry _ui;
    private readonly IEnvironmentState _environment;
    private readonly INavigator _navigator;
    private readonly IShellActions _shell;

    public EndpointPanelVm(bool isSource, EngineHost host, RoutingService routing, IDialogService dialogs, IEnvironmentState environment, INavigator navigator, EndpointUiRegistry ui, IShellActions shell)
    {
        IsSource = isSource;
        _host = host; _routing = routing; _dialogs = dialogs; _ui = ui; _environment = environment; _navigator = navigator; _shell = shell;
        AddKinds = host.Registry.Factories.Where(f => f.IsSource == isSource).Select(f => new AddKindVm(f)).ToList();
        Relabel();
    }

    public bool IsSource { get; }
    public ObservableCollection<EndpointCardVm> Cards { get; } = new();
    /// <summary>The kinds offered by the "+" menu.</summary>
    public IReadOnlyList<AddKindVm> AddKinds { get; }

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _addTip = "";
    [ObservableProperty] private string _deleteTip = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(DeleteCommand))] private EndpointCardVm? _selectedCard;

    public void Relabel()
    {
        Title = L.T(IsSource ? "app.panel.sources" : "app.panel.outputs");
        AddTip = L.T(IsSource ? "app.panel.add_source" : "app.panel.add_output");
        DeleteTip = L.T(IsSource ? "app.panel.delete_source" : "app.panel.delete_output");
        foreach (var c in Cards) c.Relabel();
    }

    /// <summary>Makes the cards match the engine's endpoints (same instances keep their card). Returns true when anything changed.</summary>
    public bool Sync()
    {
        var endpoints = IsSource ? _host.Engine.Sources.Cast<object>().ToList() : _host.Engine.Outputs.Cast<object>().ToList();
        if (endpoints.Count == Cards.Count && endpoints.Zip(Cards).All(p => ReferenceEquals(p.First, p.Second.Endpoint))) return false;
        string? selected = SelectedCard?.Id;
        var old = Cards.ToDictionary(c => c.Endpoint, ReferenceEqualityComparer.Instance);
        SelectedCard = null;
        Cards.Clear();
        foreach (var e in endpoints)
            Cards.Add(old.TryGetValue(e, out var card) ? card
                : e is ISource s ? new EndpointCardVm(_host, _routing, _dialogs, _environment, _navigator, _ui, s) : new EndpointCardVm(_host, _routing, _dialogs, _environment, _navigator, _ui, (IOutput)e));
        if (selected is not null) SelectedCard = Cards.FirstOrDefault(c => c.Id == selected);
        return true;
    }

    public void Refresh() { foreach (var c in Cards) c.Refresh(); }

    /// <summary>Selects the card and shows its settings page (double click on a card).</summary>
    public void OpenSettings(EndpointCardVm card)
    {
        SelectedCard = card;
        _shell.ShowPage("settings");
    }

    /// <summary>"+": creates an endpoint of the kind with a unique default name and non-conflicting default settings, selects it and opens its settings page.</summary>
    [RelayCommand]
    private async Task Add(AddKindVm? kind)
    {
        if (kind is null) return;
        try
        {
            string name = EndpointDefaults.SuggestName(_host.Registry, _host.Engine, kind.Kind, IsSource);
            var settings = EndpointDefaults.SuggestSettings(_host.Registry, _host.Engine, kind.Kind, IsSource);
            var created = IsSource ? (object)_host.AddSource(kind.Kind, name, settings) : _host.AddOutput(kind.Kind, name, settings);
            string id = created is ISource s ? s.Id : ((IOutput)created).Id;
            AttachDefaultTransceiver(id, kind.Factory.ProtocolId);
            _shell.RefreshNow();
            SelectedCard = Cards.FirstOrDefault(c => c.Id == id);
            _shell.ShowPage("settings");
            _shell.Report(L.F("app.status.added", name));
        }
        catch (Exception ex) { await _dialogs.MessageAsync(L.T("app.dialog.add_failed"), ex.Message); }
    }

    /// <summary>A new endpoint of a multi-type protocol starts on the first receiver / transmitter of its protocol, or on a new one when there is none.</summary>
    private void AttachDefaultTransceiver(string id, string? protocolId)
    {
        if (protocolId is null) return;
        var engine = _host.Engine;
        string? existing = IsSource
            ? engine.Receivers.FirstOrDefault(r => r.ProtocolId == protocolId)?.Id
            : engine.Transmitters.FirstOrDefault(t => t.ProtocolId == protocolId)?.Id;
        if (existing is null)
        {
            var service = new TransceiverService(_host);
            var r = IsSource ? service.CreateReceiver(protocolId) : service.CreateTransmitter(protocolId);
            if (!r.Ok) return; // stays unattached; the settings page shows none and offers New...
            existing = r.Id;
        }
        if (IsSource) _host.SetReceiver(id, existing); else _host.SetTransmitter(id, existing);
    }

    private bool HasSelection() => SelectedCard is not null;

    /// <summary>Trash: deletes the selected endpoint of this panel after a confirmation that names the route count.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Delete()
    {
        if (SelectedCard is not { } card) return;
        int routes = IsSource ? _host.CountRoutesForSource(card.Id) : _host.CountRoutesForOutput(card.Id);
        string title = L.T(IsSource ? "app.dialog.delete_source_title" : "app.dialog.delete_output_title");
        string message = L.N(IsSource ? "app.dialog.delete_source" : "app.dialog.delete_output", routes, card.Name, routes);
        if (!await _dialogs.ConfirmAsync(title, message)) return;
        if (IsSource) _host.RemoveSource(card.Id); else _host.RemoveOutput(card.Id);
        _shell.RefreshNow();
        _shell.Report(L.F("app.status.removed", card.Name));
    }
}
