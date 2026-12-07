using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.Adapters.Vmt;

namespace VrMocapBox.App.Endpoints.Vmt;

/// <summary>Entry of a row's type dropdown.</summary>
public sealed record VmtTypeOption(int Type, string Text)
{
    public override string ToString() => Text;
}

/// <summary>Entry of a row's index dropdown.</summary>
public sealed record VmtIndexChoice(int Index)
{
    public override string ToString() => VmtUiLogic.IndexText(Index);
}

/// <summary>Entry of a row's device dropdown: a tracker of a source (by serial), or "未分配" (null serial). Equality ignores the text.</summary>
public sealed class VmtDeviceOption(string? sourceId, string? serial, string text) : IEquatable<VmtDeviceOption>
{
    public string? SourceId { get; } = sourceId;
    public string? Serial { get; } = serial;
    public string Text { get; } = text;
    public bool Equals(VmtDeviceOption? o) => o is not null && SourceId == o.SourceId && Serial == o.Serial;
    public override bool Equals(object? obj) => Equals(obj as VmtDeviceOption);
    public override int GetHashCode() => HashCode.Combine(SourceId, Serial);
    public override string ToString() => Text;
}

/// <summary>One row (virtual tracker) of the SteamVR output list. Updated in place (keyed by index) so open dropdowns survive refreshes.</summary>
public sealed partial class VmtTrackerRowVm : ObservableObject
{
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#2E9E4F"));
    private static readonly IBrush Gray = Brushes.Gray;
    private static readonly IBrush Amber = new SolidColorBrush(Color.Parse("#FFB300"));

    private readonly VmtTrackersPage _owner;
    private readonly VmtOutput _vmt;
    private bool _loading;

    public VmtTrackerRowVm(VmtTrackersPage owner, VmtOutput vmt, int index, IReadOnlyList<VmtTypeOption> typeOptions)
    {
        _owner = owner; _vmt = vmt; Index = index; TypeOptions = typeOptions;
    }

    /// <summary>VMT index at the time the row was created (rows are keyed by it).</summary>
    public int Index { get; }
    public IReadOnlyList<VmtTypeOption> TypeOptions { get; }

    [ObservableProperty] private IReadOnlyList<VmtDeviceOption> _deviceOptions = [];
    [ObservableProperty] private VmtDeviceOption? _selectedDevice;
    [ObservableProperty] private VmtTypeOption? _selectedType;
    [ObservableProperty] private IReadOnlyList<VmtIndexChoice> _indexOptions = [];
    [ObservableProperty] private VmtIndexChoice? _selectedIndex;
    [ObservableProperty] private bool _isEditable;
    [ObservableProperty] private string _typeText = "";
    [ObservableProperty] private string _indexText = "";
    [ObservableProperty] private string? _lockTip;
    [ObservableProperty] private bool _isLocked;
    [ObservableProperty] private string _stateText = "";
    [ObservableProperty] private IBrush _stateBrush = Gray;
    [ObservableProperty] private string? _restartNote;
    [ObservableProperty] private string _toggleText = VmtUiLogic.SendText;
    [ObservableProperty] private bool _canToggle;
    [ObservableProperty] private string? _error;

    public bool IsReadOnly => !IsEditable;
    public bool HasRestartNote => !string.IsNullOrEmpty(RestartNote);
    public bool HasError => !string.IsNullOrEmpty(Error);
    partial void OnIsEditableChanged(bool value) => OnPropertyChanged(nameof(IsReadOnly));
    partial void OnRestartNoteChanged(string? value) => OnPropertyChanged(nameof(HasRestartNote));
    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(HasError));

    public void Update(VmtTrackerInfo t, IReadOnlyList<VmtDeviceOption> devices, VmtDeviceOption current, IReadOnlyList<VmtIndexChoice> indices)
    {
        _loading = true;
        try
        {
            if (!devices.SequenceEqual(DeviceOptions) || !devices.Select(d => d.Text).SequenceEqual(DeviceOptions.Select(d => d.Text))) DeviceOptions = devices;
            var dev = DeviceOptions.FirstOrDefault(d => d.Equals(current)) ?? current;
            if (!Equals(SelectedDevice, dev)) SelectedDevice = dev;
            var ty = TypeOptions.FirstOrDefault(o => o.Type == t.Type) ?? TypeOptions[0];
            if (!Equals(SelectedType, ty)) SelectedType = ty;
            if (!indices.SequenceEqual(IndexOptions)) IndexOptions = indices;
            var ix = IndexOptions.FirstOrDefault(o => o.Index == t.Index);
            if (!Equals(SelectedIndex, ix)) SelectedIndex = ix;
            IsEditable = t.Editable;
            TypeText = VmtUiLogic.TypeOptionText(t.EffectiveType);
            IndexText = VmtUiLogic.IndexText(t.Index);
            IsLocked = t.Locked;
            LockTip = t.Locked ? VmtUiLogic.LockedHint : t.Sending ? VmtUiLogic.SendingLockHint : null;
            StateText = VmtUiLogic.StateText(t.State);
            StateBrush = t.State switch { VmtRowState.Sending => Green, VmtRowState.NoData => Amber, _ => Gray };
            RestartNote = VmtUiLogic.RestartNote(t);
            ToggleText = t.Sending ? VmtUiLogic.DisconnectText : VmtUiLogic.SendText;
            CanToggle = t.Path != null;
        }
        finally { _loading = false; }
    }

    partial void OnSelectedDeviceChanged(VmtDeviceOption? value)
    {
        if (_loading || value is null) return;
        Error = null;
        _owner.AssignDevice(Index, value);
    }

    partial void OnSelectedTypeChanged(VmtTypeOption? value)
    {
        if (_loading || value is null) return;
        if (_vmt.TrySetType(Index, value.Type, out var err)) Error = null;
        else { Error = err; _owner.RequestRefresh(); }
    }

    partial void OnSelectedIndexChanged(VmtIndexChoice? value)
    {
        if (_loading || value is null) return;
        if (_vmt.TrySetIndex(Index, value.Index, out var err)) Error = null;
        else { Error = err; _owner.RequestRefresh(); }
    }

    [RelayCommand]
    private void Toggle()
    {
        var cur = _vmt.Trackers.FirstOrDefault(r => r.Index == Index);
        if (cur is null) return;
        _vmt.SetSending(Index, !cur.Sending);
    }
}
