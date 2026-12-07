using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.App.Services;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Transceivers;

/// <summary>A protocol offered by the window's "add" row.</summary>
public sealed record ProtocolItemVm(string Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A source / output that uses a receiver / transmitter; clicking it selects the endpoint in the main window.</summary>
public sealed class TransceiverUserVm(TransceiverUser user, string kindLabel, string sideLabel, Action<TransceiverUser> open)
{
    public string Name { get; } = user.Name;
    public string KindLabel { get; } = kindLabel;
    public string SideLabel { get; } = sideLabel;
    public IRelayCommand OpenCommand { get; } = new RelayCommand(() => open(user));
}

/// <summary>
/// One receiver or transmitter of the window: list row, edit form with inline validation, status, firewall hint (receivers),
/// unknown addresses (receivers), entry conflicts (transmitters) and the users.
/// </summary>
public sealed partial class TransceiverItemVm : ObservableObject
{
    private readonly TransceiversVm _owner;
    private bool _loading;
    private ReceiverInfo? _rx;
    private TransmitterInfo? _tx;

    internal TransceiverItemVm(TransceiversVm owner, string id, bool isReceiver, HintsVm? hints)
    {
        _owner = owner; Id = id; IsReceiver = isReceiver; Hints = hints;
    }

    public string Id { get; }
    public bool IsReceiver { get; }
    public bool IsTransmitter => !IsReceiver;
    /// <summary>Firewall hint of a receiver (null for transmitters).</summary>
    public HintsVm? Hints { get; }

    public ObservableCollection<string> UnknownAddresses { get; } = new();
    public ObservableCollection<string> Conflicts { get; } = new();
    public ObservableCollection<TransceiverUserVm> Users { get; } = new();

    // ---- list row ----
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _protocolLabel = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private EndpointState _state;
    [ObservableProperty] private string _stateText = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RemoveCommand))] private bool _inUse;
    [ObservableProperty] private string _usageText = "";

    // ---- details ----
    [ObservableProperty] private string _diagnostics = "";
    [ObservableProperty] private string? _fault;
    [ObservableProperty] private string _unknownSummary = "";
    [ObservableProperty] private string _removeTip = "";

    // ---- edit form ----
    [ObservableProperty] private string _alias = "";
    [ObservableProperty] private string _portText = "";
    [ObservableProperty] private bool _loopbackOnly;
    [ObservableProperty] private string _hostText = "";
    [ObservableProperty] private string _rateText = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ApplyCommand))] [NotifyCanExecuteChangedFor(nameof(RevertCommand))] private bool _isDirty;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ApplyCommand))] private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasFault => !string.IsNullOrEmpty(Fault);
    public bool HasUnknownAddresses => UnknownAddresses.Count > 0;
    public bool HasConflicts => Conflicts.Count > 0;
    public bool HasHints => Hints is { Items.Count: > 0 };
    public bool HasUsers => Users.Count > 0;
    public bool IsUnused => !InUse;

    internal void NotifyHints() => OnPropertyChanged(nameof(HasHints));

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnFaultChanged(string? value) => OnPropertyChanged(nameof(HasFault));
    partial void OnInUseChanged(bool value) => OnPropertyChanged(nameof(IsUnused));
    partial void OnAliasChanged(string value) => EditChanged();
    partial void OnPortTextChanged(string value) => EditChanged();
    partial void OnLoopbackOnlyChanged(bool value) => EditChanged();
    partial void OnHostTextChanged(string value) => EditChanged();
    partial void OnRateTextChanged(string value) => EditChanged();

    // ---- refresh from the service ----

    internal void Update(ReceiverInfo info, IReadOnlyList<TransceiverUserVm> users, string diagnostics, IReadOnlyList<string> unknown)
    {
        _rx = info;
        Title = info.Alias;
        ProtocolLabel = info.ProtocolLabel;
        Summary = L.F("app.transceivers.rx_summary", info.LoopbackOnly ? "127.0.0.1" : "0.0.0.0", info.Port);
        State = info.State;
        StateText = info.StateLabel;
        Diagnostics = diagnostics;
        Fault = info.State == EndpointState.Error ? info.Message : null;
        UnknownSummary = L.F("app.transceivers.unknown_summary", info.UnknownMessageCount, unknown.Count);
        SyncList(UnknownAddresses, unknown);
        OnPropertyChanged(nameof(HasUnknownAddresses));
        Finish(info.InUse, users);
        if (!IsDirty) LoadFields();
    }

    internal void Update(TransmitterInfo info, IReadOnlyList<TransceiverUserVm> users, string diagnostics, IReadOnlyList<string> conflicts)
    {
        _tx = info;
        Title = info.Alias;
        ProtocolLabel = info.ProtocolLabel;
        Summary = L.F("app.transceivers.tx_summary", info.Host, info.Port, info.RateHz.ToString("0.#", CultureInfo.InvariantCulture));
        State = info.State;
        StateText = info.StateLabel;
        Diagnostics = diagnostics;
        Fault = info.Fault;
        SyncList(Conflicts, conflicts);
        OnPropertyChanged(nameof(HasConflicts));
        Finish(info.InUse, users);
        if (!IsDirty) LoadFields();
    }

    private void Finish(bool inUse, IReadOnlyList<TransceiverUserVm> users)
    {
        InUse = inUse;
        UsageText = inUse ? L.N("app.transceivers.users_count", users.Count, users.Count) : L.T("app.transceivers.unused");
        if (users.Count != Users.Count || users.Zip(Users).Any(p => p.First.Name != p.Second.Name || p.First.KindLabel != p.Second.KindLabel))
        {
            Users.Clear();
            foreach (var u in users) Users.Add(u);
        }
        RemoveTip = inUse ? L.F("app.transceivers.remove_blocked", string.Join(", ", users.Select(u => u.Name))) : "";
        OnPropertyChanged(nameof(HasUsers));
        OnPropertyChanged(nameof(HasHints));
    }

    private static void SyncList(ObservableCollection<string> target, IReadOnlyList<string> items)
    {
        if (target.SequenceEqual(items)) return;
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    // ---- editing ----

    private void LoadFields()
    {
        _loading = true;
        try
        {
            var ci = CultureInfo.InvariantCulture;
            if (_rx is { } r) { Alias = r.Alias; PortText = r.Port.ToString(ci); LoopbackOnly = r.LoopbackOnly; }
            else if (_tx is { } t) { Alias = t.Alias; HostText = t.Host; PortText = t.Port.ToString(ci); RateText = t.RateHz.ToString("0.###", ci); }
            IsDirty = false;
            Error = null;
        }
        finally { _loading = false; }
    }

    private bool BaselineDiffers()
    {
        var ci = CultureInfo.InvariantCulture;
        if (_rx is { } r) return Alias != r.Alias || PortText != r.Port.ToString(ci) || LoopbackOnly != r.LoopbackOnly;
        if (_tx is { } t) return Alias != t.Alias || HostText != t.Host || PortText != t.Port.ToString(ci) || RateText != t.RateHz.ToString("0.###", ci);
        return false;
    }

    private void EditChanged()
    {
        if (_loading) return;
        IsDirty = BaselineDiffers();
        Error = IsDirty ? Validate() : null;
    }

    /// <summary>Inline validation: number syntax here, the rules (ranges, port conflicts, port in use) in <see cref="TransceiverService"/>.</summary>
    private string? Validate()
    {
        var ci = CultureInfo.InvariantCulture;
        if (!int.TryParse(PortText.Trim(), NumberStyles.Integer, ci, out int port)) return L.T("app.transceivers.err_port");
        if (_rx is not null) return _owner.Service.ValidateReceiver(Id, Alias, port, LoopbackOnly);
        if (!double.TryParse(RateText.Trim(), NumberStyles.Float, ci, out double rate)) return L.T("app.transceivers.err_rate");
        return _owner.Service.ValidateTransmitter(Alias, HostText, port, rate);
    }

    private bool CanApply() => IsDirty && Error is null;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        Error = Validate();
        if (Error is not null) return;
        var ci = CultureInfo.InvariantCulture;
        int port = int.Parse(PortText.Trim(), ci);
        var result = _rx is not null
            ? _owner.Service.UpdateReceiver(Id, Alias.Trim(), port, LoopbackOnly)
            : _owner.Service.UpdateTransmitter(Id, Alias.Trim(), HostText.Trim(), port, double.Parse(RateText.Trim(), ci));
        if (!result.Ok) { Error = result.Error; return; }
        IsDirty = false;
        _owner.Refresh(); // new baseline from the engine
    }

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private void Revert() => LoadFields();

    private bool CanRemove() => !InUse;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove() => _owner.Remove(this);
}

/// <summary>
/// View model of the receivers window or the transmitters window (one class, two instances): the list of receivers / transmitters,
/// adding by protocol, removal (refused while in use) and the selected item's details. All logic is in <see cref="TransceiverService"/>.
/// </summary>
public sealed partial class TransceiversVm : ObservableObject
{
    private readonly EngineHost _host;
    private readonly IEnvironmentState _environment;
    private readonly INavigator _navigator;
    private readonly Action<string, bool> _selectEndpoint;
    private readonly Dictionary<string, TransceiverItemVm> _byId = new();

    /// <param name="selectEndpoint">Selects a source (true) / output (false) by id in the main window.</param>
    public TransceiversVm(EngineHost host, TransceiverService service, IEnvironmentState environment, INavigator navigator, bool isReceiver, Action<string, bool> selectEndpoint)
    {
        _host = host; Service = service; _environment = environment; _navigator = navigator; IsReceiver = isReceiver; _selectEndpoint = selectEndpoint;
        Refresh();
    }

    public TransceiverService Service { get; }
    public bool IsReceiver { get; }
    public bool IsTransmitter => !IsReceiver;
    /// <summary>Raised after a user was clicked: the shell brings the main window forward.</summary>
    public event Action? EndpointOpened;

    public ObservableCollection<TransceiverItemVm> Items { get; } = new();
    public ObservableCollection<ProtocolItemVm> Protocols { get; } = new();

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private TransceiverItemVm? _selected;
    [ObservableProperty] private ProtocolItemVm? _selectedProtocol;
    [ObservableProperty] private string? _message;

    public bool HasSelected => Selected is not null;
    public bool IsEmpty => Items.Count == 0;
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    partial void OnSelectedChanged(TransceiverItemVm? value) => OnPropertyChanged(nameof(HasSelected));
    partial void OnMessageChanged(string? value) => OnPropertyChanged(nameof(HasMessage));

    /// <summary>Selects the item with the id (no-op when there is none).</summary>
    public void Select(string id)
    {
        Refresh();
        if (_byId.TryGetValue(id, out var item)) Selected = item;
    }

    /// <summary>Re-reads the list and the details (the window calls it at ~2 Hz and after changes). Edits in progress are kept.</summary>
    public void Refresh()
    {
        Title = L.T(IsReceiver ? "app.transceivers.receivers_title" : "app.transceivers.transmitters_title");
        var protocols = Service.Protocols.Select(p => new ProtocolItemVm(p.Id, p.Label)).ToList();
        if (!protocols.SequenceEqual(Protocols))
        {
            string? keep = SelectedProtocol?.Id;
            Protocols.Clear();
            foreach (var p in protocols) Protocols.Add(p);
            SelectedProtocol = Protocols.FirstOrDefault(p => p.Id == keep) ?? Protocols.FirstOrDefault();
        }

        var ids = new List<string>();
        if (IsReceiver)
            foreach (var info in Service.ListReceivers())
            {
                ids.Add(info.Id);
                var item = Item(info.Id);
                var rx = _host.Engine.FindReceiver(info.Id);
                var diag = rx is null ? new ReceiverDiagnostics("", 0, []) : EndpointInfo.DescribeReceiver(rx);
                item.Update(info, UserVms(info.Users), diag.Text, diag.UnknownAddresses);
            }
        else
            foreach (var info in Service.ListTransmitters())
            {
                ids.Add(info.Id);
                var item = Item(info.Id);
                var tx = _host.Engine.FindTransmitter(info.Id);
                var diag = tx is null ? new TransmitterDiagnostics("", []) : EndpointInfo.DescribeTransmitter(_host.Engine, tx);
                item.Update(info, UserVms(info.Users), diag.Text, diag.ConflictTexts);
            }

        foreach (var gone in _byId.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            if (ReferenceEquals(Selected, _byId[gone])) Selected = null;
            Items.Remove(_byId[gone]);
            _byId.Remove(gone);
        }
        // keep the engine's order
        for (int i = 0; i < ids.Count; i++)
        {
            var item = _byId[ids[i]];
            int cur = Items.IndexOf(item);
            if (cur < 0) Items.Insert(i, item);
            else if (cur != i) Items.Move(cur, i);
        }
        Selected ??= Items.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
        foreach (var item in Items) item.Hints?.Tick(DetailTick.ForceAll);
    }

    private TransceiverItemVm Item(string id)
    {
        if (_byId.TryGetValue(id, out var item)) return item;
        HintsVm? hints = null;
        if (IsReceiver)
            hints = NetworkSourceHints.ForPorts(_environment, _navigator,
                () => _host.Engine.FindReceiver(id) is { } r ? EndpointInfo.NetworkListenPorts(r) : []);
        item = new TransceiverItemVm(this, id, IsReceiver, hints);
        if (hints is not null)
        {
            var created = item;
            hints.Items.CollectionChanged += (_, _) => created.NotifyHints();
        }
        _byId[id] = item;
        return item;
    }

    private IReadOnlyList<TransceiverUserVm> UserVms(IReadOnlyList<TransceiverUser> users)
        => users.Select(u => new TransceiverUserVm(u,
            _host.Registry.Find(u.Kind, u.IsSource)?.ShortLabel ?? u.Kind,
            L.T(u.IsSource ? "app.transceivers.side_source" : "app.transceivers.side_output"), OpenUser)).ToList();

    private void OpenUser(TransceiverUser user)
    {
        _selectEndpoint(user.Id, user.IsSource);
        EndpointOpened?.Invoke();
    }

    [RelayCommand]
    private void Add()
    {
        Message = null;
        if (SelectedProtocol is not { } p) return;
        var r = IsReceiver ? Service.CreateReceiver(p.Id) : Service.CreateTransmitter(p.Id);
        if (!r.Ok) { Message = r.Error; return; }
        Select(r.Id!);
    }

    internal void Remove(TransceiverItemVm item)
    {
        Message = null;
        var r = IsReceiver ? Service.RemoveReceiver(item.Id) : Service.RemoveTransmitter(item.Id);
        if (!r.Ok) Message = r.Error;
        Refresh();
    }
}
