using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>Default name and settings proposed for a new endpoint of a kind.</summary>
public static class EndpointDefaults
{
    private const int MaxPortTries = 100;

    /// <summary>The factory's default name, or "Name 2", "Name 3"… when that name is already used by an endpoint of the same side.</summary>
    public static string SuggestName(AdapterRegistry registry, Engine engine, string kind, bool isSource)
    {
        string baseName = registry.Find(kind, isSource)?.DefaultName ?? kind;
        var used = (isSource ? engine.Sources.Select(s => s.Name) : engine.Outputs.Select(o => o.Name)).ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(baseName)) return baseName;
        for (int n = 2; ; n++)
        {
            string candidate = baseName + " " + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!used.Contains(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Settings built from the field defaults. For sources, while the port check reports a conflict every <see cref="EndpointField.IsPort"/>
    /// field is incremented by one (at most 100 tries, then the last attempt is returned).
    /// </summary>
    public static JsonElement SuggestSettings(AdapterRegistry registry, Engine engine, string kind, bool isSource)
    {
        var factory = registry.Find(kind, isSource) ?? throw new ArgumentException("Unknown kind: " + kind, nameof(kind));
        var values = EndpointSettingsCodec.ReadValues(factory.Fields, default);
        var settings = EndpointSettingsCodec.BuildSettings(factory.Fields, values);
        if (!isSource || !factory.Fields.Any(f => f.IsPort)) return settings;
        for (int i = 0; i < MaxPortTries && EndpointValidator.CheckSourcePort(registry, engine, null, kind, settings) is not null; i++)
        {
            foreach (var f in factory.Fields.Where(f => f.IsPort))
                if (int.TryParse(values[f.Key], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int port)) values[f.Key] = Math.Min(port + 1, 65535).ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings = EndpointSettingsCodec.BuildSettings(factory.Fields, values);
        }
        return settings;
    }
}
