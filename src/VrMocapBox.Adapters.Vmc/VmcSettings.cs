using System.Text.Json;

namespace VrMocapBox.Adapters.Vmc;

/// <summary>Settings of the VMC source: <c>{ "port": 39540, "loopbackOnly": false }</c>.</summary>
public sealed record VmcSourceSettings(int Port = 39540, bool LoopbackOnly = false)
{
    public static VmcSourceSettings Parse(JsonElement e)
    {
        var d = new VmcSourceSettings();
        if (e.ValueKind != JsonValueKind.Object) return d;
        int port = d.Port;
        bool lo = d.LoopbackOnly;
        foreach (var p in e.EnumerateObject())
        {
            if (Eq(p.Name, "port") && p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var v)) port = v;
            else if (Eq(p.Name, "loopbackOnly") && p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) lo = p.Value.GetBoolean();
        }
        if (port < 0 || port > 65535) port = d.Port;
        return new VmcSourceSettings(port, lo);
    }

    internal static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public JsonElement ToJson()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { port = Port, loopbackOnly = LoopbackOnly }));
        return doc.RootElement.Clone();
    }
}

/// <summary>Settings of the VMC output: <c>{ "host": "127.0.0.1", "port": 39539, "rateHz": 60, "maxDatagramSize": 1400, "sendVelocity": true }</c>.</summary>
public sealed record VmcOutputSettings(string Host = "127.0.0.1", int Port = 39539, double RateHz = 60, int MaxDatagramSize = 1400, bool SendVelocity = true)
{
    public static VmcOutputSettings Parse(JsonElement e)
    {
        var d = new VmcOutputSettings();
        if (e.ValueKind != JsonValueKind.Object) return d;
        string host = d.Host; int port = d.Port; double rate = d.RateHz; int max = d.MaxDatagramSize; bool vel = d.SendVelocity;
        foreach (var p in e.EnumerateObject())
        {
            var v = p.Value;
            if (VmcSourceSettings.Eq(p.Name, "host") && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())) host = v.GetString()!.Trim();
            else if (VmcSourceSettings.Eq(p.Name, "port") && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) port = i;
            else if (VmcSourceSettings.Eq(p.Name, "rateHz") && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var r)) rate = r;
            else if (VmcSourceSettings.Eq(p.Name, "maxDatagramSize") && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var m)) max = m;
            else if (VmcSourceSettings.Eq(p.Name, "sendVelocity") && v.ValueKind is JsonValueKind.True or JsonValueKind.False) vel = v.GetBoolean();
        }
        if (port < 1 || port > 65535) port = d.Port;
        if (!double.IsFinite(rate) || rate <= 0) rate = d.RateHz;
        rate = Math.Min(rate, 1000);
        if (max < 128) max = max <= 0 ? d.MaxDatagramSize : 128;
        if (max > 65000) max = 65000;
        return new VmcOutputSettings(host, port, rate, max, vel);
    }

    public JsonElement ToJson()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { host = Host, port = Port, rateHz = RateHz, maxDatagramSize = MaxDatagramSize, sendVelocity = SendVelocity }));
        return doc.RootElement.Clone();
    }
}
