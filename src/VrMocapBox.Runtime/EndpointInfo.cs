using System.Text.Json;
using VrMocapBox.Adapters.Vmc;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>Status line of a source plus the list of unrecognised OSC addresses (VMC sources only).</summary>
public sealed record SourceDiagnostics(string Text, IReadOnlyList<string> UnknownAddresses);

/// <summary>Display texts that depend on endpoint state or settings (backend knowledge, no UI types).</summary>
public static class EndpointInfo
{
    public static string StateLabel(EndpointState s) => s switch
    {
        EndpointState.Running => L.T("runtime.state.running"), EndpointState.Starting => L.T("runtime.state.starting"), EndpointState.Error => L.T("runtime.state.error"), _ => L.T("runtime.state.stopped"),
    };

    /// <summary>"host:port" of an output that has such settings, else "".</summary>
    public static string OutputTarget(IOutput o)
    {
        try
        {
            var s = o.GetSettings();
            if (s.ValueKind == JsonValueKind.Object)
            {
                string host = s.TryGetProperty("host", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString()! : "";
                string port = s.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetRawText() : "";
                if (host.Length > 0 || port.Length > 0) return $"{host}:{port}";
            }
        }
        catch (Exception) { }
        return "";
    }

    /// <summary>"address:port" a source listens on (e.g. "0.0.0.0:39540", "127.0.0.1:39540") when its factory claims a UDP port, else "".</summary>
    public static string SourceAddress(ISource source, AdapterRegistry registry)
    {
        try
        {
            if (registry.Find(source.Kind, true) is not IUdpPortClaim claim) return "";
            var settings = source.GetSettings();
            if (claim.ListenPort(settings) is not int port) return "";
            return $"{(claim.IsLoopbackOnly(settings) ? "127.0.0.1" : "0.0.0.0")}:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>
    /// UDP ports that sources listen on for other computers (claimed by their factory, not loopback-only), sorted and distinct.
    /// These are the ports the firewall check looks at (<see cref="FirewallEvaluator.Evaluate"/>).
    /// </summary>
    public static IReadOnlyList<int> NetworkListenPorts(IEnumerable<ISource> sources, AdapterRegistry registry)
    {
        var ports = new SortedSet<int>();
        foreach (var source in sources)
        {
            try
            {
                if (registry.Find(source.Kind, true) is not IUdpPortClaim claim) continue;
                var settings = source.GetSettings();
                if (claim.ListenPort(settings) is int port && port > 0 && !claim.IsLoopbackOnly(settings)) ports.Add(port);
            }
            catch (Exception) { }
        }
        return ports.ToList();
    }

    /// <summary>Diagnostics line of the source detail ("Status ... Received ... pkt/s" or "... Read ... frames/s", VMC adds the unknown address count).</summary>
    public static SourceDiagnostics DescribeSource(ISource source)
    {
        var st = source.Status;
        string text = L.F(st.RateUnit == SourceRateUnit.Frames ? "runtime.source_diag.line_frames" : "runtime.source_diag.line", StateLabel(st.State), st.Message, st.RatePerSecond);
        IReadOnlyList<string> addrs = [];
        if (source is VmcSource v)
        {
            text += L.F("runtime.source_diag.unknown_addresses", st.UnknownAddressCount);
            addrs = v.UnknownAddresses.OrderBy(a => a, StringComparer.Ordinal).ToList();
        }
        return new(text, addrs);
    }

    /// <summary>Label of a channel leaf in the source tree (devices show "serial - name [class]").</summary>
    public static string SourceLeafLabel(ChannelDescriptor d)
    {
        if (d.Path.IsDevice)
        {
            var m = d.Metadata;
            string serial = d.Path.Leaf;
            return string.IsNullOrEmpty(m.DisplayName) || m.DisplayName == serial ? $"{serial} [{m.DeviceClass}]" : $"{serial} - {m.DisplayName} [{m.DeviceClass}]";
        }
        return d.Path.IsRoot ? "Root" : d.Path.Leaf;
    }
}
