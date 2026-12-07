namespace VrMocapBox.Adapters.Vmt;

/// <summary>UI state of one virtual tracker row of a <see cref="VmtOutput"/>.</summary>
public enum VmtRowState
{
    /// <summary>Not registered with SteamVR and not sending: type and index are editable.</summary>
    Draft,
    /// <summary>The user wants it sending and data is flowing.</summary>
    Sending,
    /// <summary>Sending was requested but no data arrived within the timeout (the tracker is disabled in SteamVR, the index is kept).</summary>
    NoData,
    /// <summary>Registered with SteamVR, but not sending.</summary>
    Disconnected,
    /// <summary>No device feeds this tracker (it still exists in SteamVR; reusable by a new device).</summary>
    Unassigned,
}

/// <summary>Snapshot of one virtual tracker row.</summary>
/// <param name="Index">VMT index 0..57, unique across all VMT outputs.</param>
/// <param name="Type">The type the user chose for this row (what it registers as when it is next unlocked).</param>
/// <param name="EffectiveType">Type that is sent: the registered type when <paramref name="Locked"/>, otherwise <paramref name="Type"/>.</param>
/// <param name="Path">Serial of the tracker (an entry of the tracker type) feeding the row, or null (unassigned).</param>
/// <param name="Sending">The user's intent (the 发送/断开 toggle).</param>
/// <param name="Locked">The driver reports the index as registered in the current session: type and index cannot change until SteamVR restarts.</param>
/// <param name="RegisteredType">Type registered with SteamVR (when <paramref name="Locked"/>).</param>
/// <param name="NeedsRestart">Locked with a registered type different from <paramref name="Type"/>.</param>
public sealed record VmtTrackerInfo(
    int Index,
    int Type,
    int EffectiveType,
    string? Path,
    bool Sending,
    bool Locked,
    int? RegisteredType,
    VmtRowState State,
    bool NeedsRestart)
{
    /// <summary>Type and index may be edited (draft rows only).</summary>
    public bool Editable => !Locked && !Sending;
}
