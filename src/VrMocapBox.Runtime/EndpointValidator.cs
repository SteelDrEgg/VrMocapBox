using System.Globalization;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Runtime;

/// <summary>Validation of the add/edit endpoint input, driven by the factory descriptors. Messages are user-facing and localized.</summary>
public static class EndpointValidator
{
    /// <summary>Checks the name and every field value against its descriptor. Returns an error message or null.</summary>
    public static string? ValidateFields(IReadOnlyList<EndpointField> fields, string name, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(name)) return L.T("runtime.validator.name_empty");
        foreach (var f in fields)
        {
            string text = (values.TryGetValue(f.Key, out var v) ? v : f.DefaultValue).Trim();
            switch (f.Kind)
            {
                case EndpointFieldKind.Int:
                    if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return L.F("runtime.validator.must_be_int", Loc.T(f.LabelKey));
                    if (f.IsPort && (n < 1 || n > 65535)) return L.F("runtime.validator.port_range", Loc.T(f.LabelKey));
                    break;
                case EndpointFieldKind.Double:
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d) || d <= 0 || d > 1000)
                        return L.F("runtime.validator.rate_range", Loc.T(f.LabelKey));
                    break;
                case EndpointFieldKind.Text:
                    if (text.Length == 0 && !f.AllowEmpty) return L.F("runtime.validator.field_empty", Loc.T(f.LabelKey));
                    break;
                case EndpointFieldKind.IntChoice:
                    if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return L.F("runtime.validator.must_be_int", Loc.T(f.LabelKey));
                    break;
            }
        }
        return null;
    }

    /// <summary>
    /// Full validation of an add/edit request: <see cref="ValidateFields"/>, then (for sources that claim a UDP port themselves) the
    /// port conflict check. <paramref name="original"/> are the current settings when editing (default when adding).
    /// </summary>
    public static string? Validate(AdapterRegistry registry, Engine engine, bool isSource, string? editingId, string kind, string name,
        IReadOnlyDictionary<string, string> values, JsonElement original = default)
    {
        var factory = registry.Find(kind, isSource);
        if (factory is null) return L.F("runtime.validator.unknown_kind", kind);
        var error = ValidateFields(factory.Fields, name, values);
        if (error is not null) return error;
        if (!isSource) return null;
        var settings = EndpointSettingsCodec.BuildSettings(factory.Fields, values, editingId is null ? default : original);
        return CheckSourcePort(registry, engine, editingId, kind, settings);
    }

    /// <summary>
    /// Port conflict check for sources that do their own I/O and whose factory implements <see cref="IUdpPortClaim"/>: another
    /// receiver or claiming source of the engine using the same port, or the port being occupied by another process.
    /// Returns an error message or null.
    /// </summary>
    public static string? CheckSourcePort(AdapterRegistry registry, Engine engine, string? editingId, string kind, JsonElement settings)
    {
        if (registry.Find(kind, true) is not IUdpPortClaim claim || claim.ListenPort(settings) is not int port || port <= 0) return null;
        bool loopback = claim.IsLoopbackOnly(settings);
        if (FindPortOwner(registry, engine, port, null, editingId) is { } owner) return owner;
        // When editing, the source being edited may currently hold the port itself.
        bool ownPort = editingId is not null && engine.FindSource(editingId) is { } cur
            && registry.Find(cur.Kind, true) is IUdpPortClaim curClaim && curClaim.ListenPort(cur.GetSettings()) == port;
        if (!ownPort && !UdpOscReceiver.IsPortAvailable(port, loopback))
            return L.F("runtime.validator.port_used_by_process", port);
        return null;
    }

    /// <summary>
    /// Error message when <paramref name="port"/> is already used by a receiver of the engine (other than <paramref name="exceptReceiverId"/>) or
    /// claimed by a source (other than <paramref name="exceptSourceId"/>), else null. Does not look at other processes.
    /// </summary>
    public static string? FindPortOwner(AdapterRegistry registry, Engine engine, int port, string? exceptReceiverId = null, string? exceptSourceId = null)
    {
        foreach (var r in engine.Receivers)
            if (r.Id != exceptReceiverId && r.Settings.Port == port)
                return L.F("runtime.validator.port_used_by_receiver", port, r.Settings.Alias);
        foreach (var s in engine.Sources)
        {
            if (s.Id == exceptSourceId || registry.Find(s.Kind, true) is not IUdpPortClaim other) continue;
            try
            {
                if (other.ListenPort(s.GetSettings()) == port) return L.F("runtime.validator.port_used_by_source", port, s.Name);
            }
            catch (Exception) { }
        }
        return null;
    }
}
