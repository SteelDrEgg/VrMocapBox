using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>
/// Converts between an endpoint's settings JSON and the text values of its <see cref="EndpointField"/>s, driven only by the descriptors.
/// Values are strings: numbers/text as typed, <c>"true"</c>/<c>"false"</c> for bool fields, the choice value for choice fields.
/// </summary>
public static class EndpointSettingsCodec
{
    /// <summary>Field values from <paramref name="current"/> (default/undefined = all defaults); missing or mistyped keys fall back to the field default.</summary>
    public static Dictionary<string, string> ReadValues(IReadOnlyList<EndpointField> fields, JsonElement current)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in fields) values[f.Key] = Read(current, f.Key, f.DefaultValue);
        return values;
    }

    private static string Read(JsonElement e, string key, string def)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
                    return p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString() ?? def,
                        JsonValueKind.Number => p.Value.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => def,
                    };
        return def;
    }

    /// <summary>
    /// <paramref name="original"/> (when it is an object; unknown keys such as the VMT trackers list are preserved) with the field
    /// values overlaid, each stored with the JSON type of its field kind. Values must have passed <see cref="EndpointValidator.ValidateFields"/>.
    /// </summary>
    public static JsonElement BuildSettings(IReadOnlyList<EndpointField> fields, IReadOnlyDictionary<string, string> values, JsonElement original = default)
    {
        var obj = original.ValueKind == JsonValueKind.Object ? JsonNode.Parse(original.GetRawText())!.AsObject() : new JsonObject();
        foreach (var f in fields)
        {
            string text = values.TryGetValue(f.Key, out var v) ? v : f.DefaultValue;
            if (f.Kind != EndpointFieldKind.Bool && f.Kind != EndpointFieldKind.Choice) text = text.Trim();
            obj[f.Key] = f.Kind switch
            {
                EndpointFieldKind.Int or EndpointFieldKind.IntChoice => JsonValue.Create(int.Parse(text, CultureInfo.InvariantCulture)),
                EndpointFieldKind.Double => JsonValue.Create(double.Parse(text, CultureInfo.InvariantCulture)),
                EndpointFieldKind.Bool => JsonValue.Create(text == "true"),
                _ => JsonValue.Create(text),
            };
        }
        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return doc.RootElement.Clone();
    }
}
