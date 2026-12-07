using System.Globalization;
using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>Status line of a receiver plus its unrecognised OSC addresses (sorted).</summary>
public sealed record ReceiverDiagnostics(string Text, long UnknownMessageCount, IReadOnlyList<string> UnknownAddresses);

/// <summary>Status line of a transmitter plus its recent entry conflicts as display texts ("A and B both sent K").</summary>
public sealed record TransmitterDiagnostics(string Text, IReadOnlyList<string> ConflictTexts);

/// <summary>Display texts that depend on endpoint state or settings (backend knowledge, no UI types).</summary>
public static class EndpointInfo
{
    public static string StateLabel(EndpointState s) => s switch
    {
        EndpointState.Running => L.T("runtime.state.running"), EndpointState.Starting => L.T("runtime.state.starting"), EndpointState.Error => L.T("runtime.state.error"), _ => L.T("runtime.state.stopped"),
    };

    /// <summary>
    /// Where an output sends to: the alias of its transmitter, "未选择发射器" (localized) when it needs one and has none, otherwise
    /// "host:port" of an output that has such settings, else "".
    /// </summary>
    public static string OutputTarget(Engine engine, IOutput o)
    {
        if (o.ProtocolId is not null)
            return engine.TransmitterOf(o.Id) is { } tid && engine.FindTransmitter(tid) is { } t ? t.Settings.Alias : L.T("runtime.endpoint.no_transmitter");
        return SettingsTarget(o);
    }

    /// <summary>"host:port" from the output's own settings (self-transport outputs), else "".</summary>
    public static string SettingsTarget(IOutput o)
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

    /// <summary>
    /// Where a source gets its data: for sources on a protocol, the alias of the receiver (e.g. "VMC :39540")
    /// or "未选择接收器" (localized) when none is attached; for self-transport sources whose factory claims a UDP port, "address:port";
    /// otherwise "".
    /// </summary>
    public static string SourceAddress(Engine engine, ISource source, AdapterRegistry registry)
    {
        try
        {
            if (source.ProtocolId is not null)
            {
                if (engine.ReceiverOf(source.Id) is not { } rid || engine.FindReceiver(rid) is not { } r) return L.T("runtime.endpoint.no_receiver");
                return r.Settings.Alias;
            }
            if (registry.Find(source.Kind, true) is not IUdpPortClaim claim) return "";
            var settings = source.GetSettings();
            if (claim.ListenPort(settings) is not int port) return "";
            return $"{(claim.IsLoopbackOnly(settings) ? "127.0.0.1" : "0.0.0.0")}:{port.ToString(CultureInfo.InvariantCulture)}";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>"address:port" a receiver listens on ("0.0.0.0:39540" or "127.0.0.1:39540").</summary>
    public static string ReceiverAddress(IReceiver r)
        => $"{(r.Settings.LoopbackOnly ? "127.0.0.1" : "0.0.0.0")}:{r.Settings.Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>"host:port" a transmitter sends to.</summary>
    public static string TransmitterAddress(ITransmitter t) => $"{t.Settings.Host}:{t.Settings.Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// UDP ports that listen for other computers, sorted and distinct: ports of receivers that are not loopback-only plus ports claimed by
    /// self-transport sources (<see cref="IUdpPortClaim"/>, not loopback-only). These are the ports the firewall check looks at
    /// (<see cref="FirewallEvaluator.Evaluate"/>).
    /// </summary>
    public static IReadOnlyList<int> NetworkListenPorts(Engine engine, AdapterRegistry registry)
    {
        var ports = new SortedSet<int>();
        foreach (var r in engine.Receivers)
            if (!r.Settings.LoopbackOnly && r.Settings.Port > 0) ports.Add(r.Settings.Port);
        foreach (var source in engine.Sources)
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

    /// <summary>The ports of <see cref="NetworkListenPorts"/> that belong to the given receiver (empty when it is loopback-only).</summary>
    public static IReadOnlyList<int> NetworkListenPorts(IReceiver receiver)
        => receiver.Settings.LoopbackOnly || receiver.Settings.Port <= 0 ? [] : [receiver.Settings.Port];

    /// <summary>Diagnostics line of the source detail ("Status ... Received ... pkt/s" or "... Read ... frames/s").</summary>
    public static string DescribeSource(ISource source)
    {
        var st = source.Status;
        return L.F(st.RateUnit == SourceRateUnit.Frames ? "runtime.source_diag.line_frames" : "runtime.source_diag.line", StateLabel(st.State), st.Message, st.RatePerSecond);
    }

    /// <summary>Diagnostics of a receiver: status line, unknown message count and the sorted unknown addresses.</summary>
    public static ReceiverDiagnostics DescribeReceiver(IReceiver receiver)
    {
        var st = receiver.Status;
        string text = L.F("runtime.receiver_diag.line", StateLabel(st.State), st.Message, st.PacketsPerSecond)
            + L.F("runtime.receiver_diag.unknown", st.UnknownMessageCount);
        var addrs = (st.UnknownAddresses ?? []).OrderBy(a => a, StringComparer.Ordinal).ToList();
        return new(text, st.UnknownMessageCount, addrs);
    }

    /// <summary>Diagnostics of a transmitter: status line (state, rate, errors) and one text per recent entry conflict.</summary>
    public static TransmitterDiagnostics DescribeTransmitter(Engine engine, ITransmitter transmitter)
    {
        var st = transmitter.Status;
        string text = L.F("runtime.transmitter_diag.line", StateLabel(st.State), st.Message, st.FramesPerSecond, st.ErrorCount);
        var conflicts = (st.Conflicts ?? []).Select(c => DescribeConflict(engine, c)).ToList();
        return new(text, conflicts);
    }

    /// <summary>"&lt;output A&gt; and &lt;output B&gt; both sent &lt;key&gt;" (output names from the engine, ids when an output is gone).</summary>
    public static string DescribeConflict(Engine engine, EntryConflict c)
        => L.F("runtime.transmitter_diag.conflict", engine.FindOutput(c.FirstOutputId)?.Name ?? c.FirstOutputId,
            engine.FindOutput(c.SecondOutputId)?.Name ?? c.SecondOutputId, c.Key);
}
