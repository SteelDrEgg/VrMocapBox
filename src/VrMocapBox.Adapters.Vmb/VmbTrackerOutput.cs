using System.Diagnostics;
using System.Text.Json;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.OscTransport;

namespace VrMocapBox.Adapters.Vmb;

/// <summary>
/// VMB trackers output: per tick one <c>/VMB/Tra/Pos</c> for every device in the frame (with velocities when the pose has them), a
/// <c>/VMB/Tra/Info</c> when a serial first appears and then at most once per second, and <c>/VMB/Tra/End</c>.
/// </summary>
public sealed class VmbTrackerOutput : VmbOutputBase
{
    public const string KindName = "vmb-tracker";

    private static readonly long InfoIntervalTicks = Stopwatch.Frequency;

    private readonly Dictionary<string, long> _lastInfo = new(StringComparer.Ordinal);

    public VmbTrackerOutput(string id, string name, JsonElement settings) : base(id, name, TrackerType.Instance) { }

    public override string Kind => KindName;

    private protected override string EndAddress => VmbAddresses.TrackerEnd;

    private protected override void ResetState() => _lastInfo.Clear();

    private protected override int EncodeEntries(Frame frame, IOscSink sink)
    {
        var f = Cast<TrackerFrame>(frame);
        long now = sink.NowTicks;
        int count = 0;
        foreach (var serial in f.Serials)
        {
            if (!f.TryGet(serial, out var e)) continue;

            if (!_lastInfo.TryGetValue(serial, out long last) || now - last >= InfoIntervalTicks)
            {
                _lastInfo[serial] = now;
                Args[0] = OscArg.String(serial);
                Args[1] = OscArg.Int((int)e.Class);
                Args[2] = OscArg.String(e.DisplayName ?? "");
                sink.Add(VmbAddresses.TrackerInfo, Args.AsSpan(0, 3));
            }

            var p = e.Pose;
            Args[0] = OscArg.String(serial);
            SetVector(1, p.Position);
            Args[4] = OscArg.Float(p.Rotation.X);
            Args[5] = OscArg.Float(p.Rotation.Y);
            Args[6] = OscArg.Float(p.Rotation.Z);
            Args[7] = OscArg.Float(p.Rotation.W);
            Args[8] = OscArg.Int((int)p.State);
            int n = 9;
            if (p.Velocity is { } v)
            {
                SetVector(9, v);
                SetVector(12, p.AngularVelocity ?? default);
                n = 15;
            }
            sink.Add(VmbAddresses.TrackerPos, Args.AsSpan(0, n));
            count++;
        }
        return count;
    }
}
