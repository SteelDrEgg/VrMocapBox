using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.App.Detail;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

/// <summary>One titled group of fields on the settings page (also an outline entry and the target of its anchor).</summary>
public sealed class SettingsSection(string id, string title, bool isBasic, SettingsPage owner)
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    /// <summary>The basic section also shows the endpoint name (as its first row).</summary>
    public bool IsBasic { get; } = isBasic;
    /// <summary>The basic section of an endpoint on a multi-type protocol also shows the receiver / transmitter dropdown.</summary>
    public bool ShowTransceiver => IsBasic && Owner.HasTransceiver;
    public SettingsPage Owner { get; } = owner;
    public ObservableCollection<FieldVm> Fields { get; } = new();
}

/// <summary>
/// Settings of an endpoint generated from its field descriptors: name first (then the receiver / transmitter dropdown for endpoints on a
/// multi-type protocol, which takes effect immediately), then the fields grouped by <c>SectionKey</c>.
/// Edits only take effect with <see cref="TryApply"/> (the endpoint is rebuilt through <c>EngineHost.Replace*</c>); unsaved edits are dropped when the page is.
/// </summary>
public sealed partial class SettingsPage : DetailPageBase
{
    private readonly EndpointUiContext _ctx;
    private readonly List<FieldVm> _fields = new();
    private Dictionary<string, string> _baseline = new();
    private string _baselineName = "";
    private JsonElement _original;
    private bool _loading;

    public SettingsPage(EndpointUiContext ctx)
    {
        _ctx = ctx;
        if ((ctx.Source?.ProtocolId ?? ctx.Output?.ProtocolId) is { } protocol) Transceiver = new TransceiverPicker(ctx, protocol);
        Load();
    }

    public override string Key => "settings";
    public override string Title => L.T("app.page.settings");

    public ObservableCollection<SettingsSection> Sections { get; } = new();

    /// <summary>The receiver / transmitter dropdown (null for endpoints that do their own I/O).</summary>
    public TransceiverPicker? Transceiver { get; }
    public bool HasTransceiver => Transceiver is not null;

    public override void Tick(DetailTick tick)
    {
        if (tick.Force || tick.Slow || tick.TopologyChanged) Transceiver?.Refresh();
    }

    [ObservableProperty] private string _name = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ApplyCommand))] [NotifyCanExecuteChangedFor(nameof(RevertCommand))] private bool _isDirty;
    [ObservableProperty] private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);
    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnNameChanged(string value) => UpdateDirty();

    /// <summary>The live endpoint (Replace* keeps the id, so look it up each time).</summary>
    private (string Name, JsonElement Settings) Current()
    {
        if (_ctx.IsSource) { var s = _ctx.Host.Engine.FindSource(_ctx.Id); return (s?.Name ?? _ctx.Name, s?.GetSettings() ?? default); }
        var o = _ctx.Host.Engine.FindOutput(_ctx.Id);
        return (o?.Name ?? _ctx.Name, o?.GetSettings() ?? default);
    }

    /// <summary>(Re)reads name and fields from the endpoint and rebuilds the sections.</summary>
    private void Load()
    {
        _loading = true;
        try
        {
            foreach (var f in _fields) f.PropertyChanged -= OnFieldChanged;
            _fields.Clear();
            Sections.Clear();
            Outline.Clear();
            var (name, settings) = Current();
            _original = settings;
            Name = name;
            _fields.AddRange(EndpointSchemas.Create(_ctx.Factory, settings));
            // The basic section always comes first (it holds the name); other sections follow in order of first use.
            var order = new List<string?> { null };
            foreach (var f in _fields) if (!order.Contains(f.SectionKey)) order.Add(f.SectionKey);
            foreach (var key in order)
            {
                var section = new SettingsSection(key ?? "core.section.basic", Loc.T(key ?? "core.section.basic"), key is null, this);
                foreach (var f in _fields.Where(f => f.SectionKey == key)) section.Fields.Add(f);
                Sections.Add(section);
                Outline.Add(new OutlineItem(section.Id, section.Title));
            }
            foreach (var f in _fields) f.PropertyChanged += OnFieldChanged;
            _baseline = EndpointSchemas.Values(_fields);
            _baselineName = name;
            Error = null;
            IsDirty = false;
        }
        finally { _loading = false; }
    }

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e) => UpdateDirty();

    private void UpdateDirty()
    {
        if (_loading) return;
        var now = EndpointSchemas.Values(_fields);
        IsDirty = Name != _baselineName || now.Any(kv => !_baseline.TryGetValue(kv.Key, out var b) || b != kv.Value);
    }

    private bool CanChange() => IsDirty;

    /// <summary>Validates and rebuilds the endpoint with the edited values. Returns true on success (the error text is in <see cref="Error"/> otherwise).</summary>
    public bool TryApply()
    {
        var values = EndpointSchemas.Values(_fields);
        Error = EndpointValidator.Validate(_ctx.Host.Registry, _ctx.Host.Engine, _ctx.IsSource, _ctx.Id, _ctx.Kind, Name, values, _original);
        if (Error is not null) return false;
        try
        {
            var settings = EndpointSettingsCodec.BuildSettings(_ctx.Factory.Fields, values, _original);
            if (_ctx.IsSource) _ctx.Host.ReplaceSource(_ctx.Id, Name.Trim(), settings);
            else _ctx.Host.ReplaceOutput(_ctx.Id, Name.Trim(), settings);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return false;
        }
        Load(); // new baseline (the host rebuilds the detail on its next tick)
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Apply() => TryApply();

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void Revert() => Load();

    public override void Dispose()
    {
        foreach (var f in _fields) f.PropertyChanged -= OnFieldChanged;
    }
}
