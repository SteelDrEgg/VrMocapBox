using System.Text.Json;

namespace VrMocapBox.Core;

/// <summary>How a settings field is edited and stored in the endpoint settings JSON.</summary>
public enum EndpointFieldKind
{
    /// <summary>Free text, stored as a JSON string.</summary>
    Text,
    /// <summary>Integer, stored as a JSON number.</summary>
    Int,
    /// <summary>Floating point number, stored as a JSON number.</summary>
    Double,
    /// <summary>Check box, stored as a JSON boolean.</summary>
    Bool,
    /// <summary>One of <see cref="EndpointField.Choices"/>, stored as a JSON string.</summary>
    Choice,
    /// <summary>One of <see cref="EndpointField.Choices"/> whose values are integers, stored as a JSON number.</summary>
    IntChoice,
}

/// <summary>One selectable value of a <see cref="EndpointFieldKind.Choice"/> / <see cref="EndpointFieldKind.IntChoice"/> field. <paramref name="LabelKey"/> is a locale key.</summary>
public sealed record EndpointChoice(string Value, string LabelKey);

/// <summary>
/// Describes one editable setting of an endpoint kind. <see cref="DefaultValue"/> is the text form of the default
/// (<c>"true"</c>/<c>"false"</c> for <see cref="EndpointFieldKind.Bool"/>, the choice value for choices).
/// <see cref="IsPort"/> marks an <see cref="EndpointFieldKind.Int"/> field that holds a UDP port (validated to 1-65535).
/// <see cref="LabelKey"/>, <see cref="SectionKey"/> and <see cref="HintKey"/> are locale keys (resolve with <c>Loc.T</c> on every read).
/// A null <see cref="SectionKey"/> means the basic section (<c>core.section.basic</c>); a null <see cref="HintKey"/> means no hint text.
/// <see cref="AllowEmpty"/> lets a <see cref="EndpointFieldKind.Text"/> field be left empty (it must be non-empty otherwise).
/// </summary>
public sealed record EndpointField(
    string Key,
    string LabelKey,
    EndpointFieldKind Kind,
    string DefaultValue,
    IReadOnlyList<EndpointChoice>? Choices = null,
    bool IsPort = false,
    string? SectionKey = null,
    string? HintKey = null,
    bool AllowEmpty = false);

/// <summary>
/// Optional capability of an <see cref="IAdapterFactory"/> whose sources do their own I/O (no <see cref="IAdapterFactory.ProtocolId"/>)
/// and listen on a UDP port themselves. Used for port conflict checks together with the receivers' ports.
/// </summary>
public interface IUdpPortClaim
{
    /// <summary>The UDP port a source created with <paramref name="settings"/> listens on, or null when it claims none.</summary>
    int? ListenPort(JsonElement settings);

    /// <summary>True when that source only binds the loopback interface.</summary>
    bool IsLoopbackOnly(JsonElement settings) => false;
}

/// <summary>Observer of routing table changes, registered on the <see cref="AdapterRegistry"/> (e.g. to reconcile adapter-side state).</summary>
public interface IRouteObserver
{
    /// <summary>Called after the routes of <paramref name="engine"/> changed (the host coalesces compound operations into one call).</summary>
    void OnRoutesChanged(Engine engine);
}
