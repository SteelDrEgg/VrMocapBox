using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

public enum TransceiverChoiceKind { None, Item, New, Manage }

/// <summary>An entry of the receiver / transmitter dropdown: "(none)", a receiver / transmitter, "New..." or "Manage...".</summary>
public sealed record TransceiverChoice(TransceiverChoiceKind Kind, string? Id, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// The "receiver" / "transmitter" dropdown of the settings page of an endpoint on a multi-type protocol (<c>ProtocolId</c> not null):
/// lists the receivers / transmitters of the same protocol plus "New..." (creates one with a free port and selects it) and "Manage..."
/// (opens the window). A choice takes effect immediately (<c>EngineHost.SetReceiver/SetTransmitter</c>), no "apply".
/// </summary>
public sealed partial class TransceiverPicker : ObservableObject
{
    private readonly EndpointUiContext _ctx;
    private readonly TransceiverService _service;
    private readonly string _protocolId;
    private bool _loading;

    public TransceiverPicker(EndpointUiContext ctx, string protocolId)
    {
        _ctx = ctx; _protocolId = protocolId;
        _service = new TransceiverService(ctx.Host);
        IsReceiver = ctx.IsSource;
        Label = L.T(IsReceiver ? "app.settings.receiver" : "app.settings.transmitter");
        Refresh();
    }

    public bool IsReceiver { get; }
    public string Label { get; }
    public ObservableCollection<TransceiverChoice> Choices { get; } = new();

    [ObservableProperty] private TransceiverChoice? _selected;
    [ObservableProperty] private string? _error;
    public bool HasError => !string.IsNullOrEmpty(Error);
    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));

    private string? CurrentId => IsReceiver ? _ctx.Host.Engine.ReceiverOf(_ctx.Id) : _ctx.Host.Engine.TransmitterOf(_ctx.Id);

    /// <summary>Re-reads the list and the current attachment from the engine (the choice itself is never stale: it is the engine's).</summary>
    public void Refresh()
    {
        var items = IsReceiver
            ? _service.ListReceivers(_protocolId).Select(r => (r.Id, r.Alias)).ToList()
            : _service.ListTransmitters(_protocolId).Select(t => (t.Id, t.Alias)).ToList();
        var wanted = new List<TransceiverChoice> { new(TransceiverChoiceKind.None, null, L.T(IsReceiver ? "app.settings.no_receiver" : "app.settings.no_transmitter")) };
        wanted.AddRange(items.Select(i => new TransceiverChoice(TransceiverChoiceKind.Item, i.Id, i.Alias)));
        wanted.Add(new(TransceiverChoiceKind.New, null, L.T("app.settings.new_transceiver")));
        wanted.Add(new(TransceiverChoiceKind.Manage, null, L.T("app.settings.manage_transceivers")));
        _loading = true;
        try
        {
            if (!wanted.SequenceEqual(Choices))
            {
                Choices.Clear();
                foreach (var c in wanted) Choices.Add(c);
            }
            string? cur = CurrentId;
            var sel = Choices.FirstOrDefault(c => c.Kind == TransceiverChoiceKind.Item && c.Id == cur) ?? Choices[0];
            if (!Equals(Selected, sel)) Selected = sel;
        }
        finally { _loading = false; }
    }

    partial void OnSelectedChanged(TransceiverChoice? value)
    {
        if (_loading || value is null) return;
        // Deferred: Choose ends by resetting Selected (e.g. "Manage..." goes back to the real attachment), and changing the bound
        // property from inside the ComboBox's own selection update can be ignored by the binding.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Choose(value));
    }

    /// <summary>Applies a dropdown choice (called by the selection; public for the smoke test).</summary>
    public void Choose(TransceiverChoice choice)
    {
        Error = null;
        var host = _ctx.Host;
        try
        {
            switch (choice.Kind)
            {
                case TransceiverChoiceKind.None:
                    Attach(null);
                    break;
                case TransceiverChoiceKind.Item:
                    Attach(choice.Id);
                    break;
                case TransceiverChoiceKind.New:
                {
                    var r = IsReceiver ? _service.CreateReceiver(_protocolId) : _service.CreateTransmitter(_protocolId);
                    if (!r.Ok) Error = r.Error; else Attach(r.Id);
                    break;
                }
                case TransceiverChoiceKind.Manage:
                    _ctx.Navigator.ShowTransceivers(IsReceiver, CurrentId);
                    break;
            }
        }
        catch (Exception ex) { Error = ex.Message; }
        Refresh(); // "New..." / "Manage..." fall back to the real attachment
    }

    private void Attach(string? id)
    {
        if (IsReceiver) _ctx.Host.SetReceiver(_ctx.Id, id); else _ctx.Host.SetTransmitter(_ctx.Id, id);
    }
}
