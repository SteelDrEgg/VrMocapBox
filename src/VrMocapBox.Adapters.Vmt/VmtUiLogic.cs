namespace VrMocapBox.Adapters.Vmt;

/// <summary>Pure presentation logic (localized texts) for the SteamVR output tracker list.</summary>
public static class VmtUiLogic
{
    public static string UnassignedDeviceText => L.T("vmt.device.unassigned");
    public static string LockedHint => L.T("vmt.row.locked_hint");
    public static string SendText => L.T("vmt.row.send");
    public static string DisconnectText => L.T("vmt.row.disconnect");
    /// <summary>Tooltip of a sending (not yet locked) row: type and index can only change after disconnecting.</summary>
    public static string SendingLockHint => L.T("vmt.row.sending_lock_hint");
    /// <summary>Text of the "no route" device entry (a tracker row whose route is gone).</summary>
    public static string NoRouteText => L.T("vmt.device.no_route");

    /// <summary>Label of a device type (shared by the tracker list and the endpoint editor).</summary>
    public static string TypeLabel(int type) => type switch
    {
        VmtDeviceTypes.Generic => L.T("vmt.device_type.generic"),
        VmtDeviceTypes.LeftController => L.T("vmt.device_type.left_controller"),
        VmtDeviceTypes.RightController => L.T("vmt.device_type.right_controller"),
        VmtDeviceTypes.IndexLeft => L.T("vmt.device_type.index_left"),
        VmtDeviceTypes.IndexRight => L.T("vmt.device_type.index_right"),
        VmtDeviceTypes.CompatibleTracker => L.T("vmt.device_type.compatible_tracker"),
        _ => L.F("vmt.device_type.unknown", type),
    };

    /// <summary>"&lt;n&gt; - &lt;label&gt;".</summary>
    public static string TypeOptionText(int type) => $"{type} - {TypeLabel(type)}";

    /// <summary>Locale key of the "n - label" text of a selectable type (used by the endpoint field choices).</summary>
    public static string TypeOptionKey(int type) => type switch
    {
        VmtDeviceTypes.Generic => "vmt.type_option.generic",
        VmtDeviceTypes.LeftController => "vmt.type_option.left_controller",
        VmtDeviceTypes.RightController => "vmt.type_option.right_controller",
        VmtDeviceTypes.IndexLeft => "vmt.type_option.index_left",
        VmtDeviceTypes.IndexRight => "vmt.type_option.index_right",
        VmtDeviceTypes.CompatibleTracker => "vmt.type_option.compatible_tracker",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a selectable VMT device type."),
    };

    /// <summary>All selectable types as (type, "n - label"), in display order.</summary>
    public static IReadOnlyList<(int Type, string Text)> TypeOptions()
        => VmtDeviceTypes.All.Select(t => (t.Type, TypeOptionText(t.Type))).ToArray();

    public static string StateText(VmtRowState state) => state switch
    {
        VmtRowState.Draft => L.T("vmt.row_state.draft"),
        VmtRowState.Sending => L.T("vmt.row_state.sending"),
        VmtRowState.NoData => L.T("vmt.row_state.no_data"),
        VmtRowState.Disconnected => L.T("vmt.row_state.disconnected"),
        VmtRowState.Unassigned => L.T("vmt.row_state.unassigned"),
        _ => state.ToString(),
    };

    /// <summary>Amber note shown when the registered type differs from the type the row wants, or null.</summary>
    public static string? RestartNote(VmtTrackerInfo t)
        => t.NeedsRestart ? L.F("vmt.row.restart_note", TypeLabel(t.Type)) : null;

    /// <summary>"显示名 (源名)" for the device dropdown.</summary>
    public static string DeviceOptionText(string displayName, string sourceName) => $"{displayName} ({sourceName})";

    public static string IndexText(int index) => $"#{index}";
}
