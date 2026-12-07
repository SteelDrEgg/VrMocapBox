using System.Text.Json;

using VrMocapBox.Core;

namespace VrMocapBox.Cli;

/// <summary>Example profiles written by <c>vrmocapbox-cli example</c> (and stored as <c>samples/*.json</c>).</summary>
public static class Examples
{
    public static readonly string[] Kinds = ["passthrough", "merge", "steamvr-to-vmc", "vmc-to-vmt", "vmb-bridge"];

    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement.Clone();

    private static JsonElement J(object o) => JsonSerializer.SerializeToElement(o);

    /// <summary>"Root" and every humanoid bone (the entries of a pose).</summary>
    private static IEnumerable<string> AllPoseEntries() => PoseType.EntryNames;

    private static bool IsFinger(string bone) =>
        new[] { "Thumb", "Index", "Middle", "Ring", "Little" }.Any(f => bone.Contains(f, StringComparison.Ordinal));

    public static ProfileConfig? Create(string kind)
    {
        switch (kind.ToLowerInvariant())
        {
            case "passthrough": // VMC (raw) in -> out, unchanged. Root and bones are routed; add --route-all to forward everything else (blend shapes...).
            {
                var keys = new List<string> { "/VMC/Ext/Root/Pos|root" };
                keys.AddRange(AllPoseEntries().Where(n => n != PoseType.RootName).Select(n => "/VMC/Ext/Bone/Pos|" + n));
                return new ProfileConfig
                {
                    Receivers = [new("vmc-rx-1", "vmc", "VMC :39540", 39540)],
                    Transmitters = [new("vmc-tx-1", "vmc", "VMC → 127.0.0.1:39539", "127.0.0.1", 39539, 60)],
                    Sources = [new("vmc-in-1", "vmc", "VMC 输入", Empty, "vmc-rx-1")],
                    Outputs = [new("vmc-out-1", "vmc", "VMC 输出", Empty, "vmc-tx-1")],
                    Routes = keys.Select(k => new RouteConfig("vmc-out-1", k, "vmc-in-1")).ToList(),
                };
            }

            case "merge": // body from one VMC sender, fingers from another, one VMC pose output
            {
                var routes = AllPoseEntries()
                    .Select(n => new RouteConfig("vmc-pose-out-1", n, IsFinger(n) ? "vmc-pose-in-2" : "vmc-pose-in-1"))
                    .ToList();
                return new ProfileConfig
                {
                    Receivers =
                    [
                        new("vmc-rx-1", "vmc", "身体 VMC :39540", 39540),
                        new("vmc-rx-2", "vmc", "手套 VMC :39541", 39541),
                    ],
                    Transmitters = [new("vmc-tx-1", "vmc", "VMC → 127.0.0.1:39539", "127.0.0.1", 39539, 60)],
                    Sources =
                    [
                        new("vmc-pose-in-1", "vmc-pose", "身体 (VMC 39540)", Empty, "vmc-rx-1"),
                        new("vmc-pose-in-2", "vmc-pose", "手套 (VMC 39541)", Empty, "vmc-rx-2"),
                    ],
                    Outputs = [new("vmc-pose-out-1", "vmc-pose", "合并输出", Empty, "vmc-tx-1")],
                    Routes = routes,
                };
            }

            case "steamvr-to-vmc": // machine 1; tracker routes are created at runtime with --route-all
                return new ProfileConfig
                {
                    Transmitters = [new("vmc-tx-1", "vmc", "VMC → 192.168.1.2:39540", "192.168.1.2", 39540, 90)],
                    Sources = [new("steamvr-in-1", "steamvr", "SteamVR", J(new { rateHz = 60, excludeVirtual = true }))],
                    Outputs = [new("vmc-tracker-out-1", "vmc-tracker", "发送到机器 2", Empty, "vmc-tx-1")],
                };

            case "vmc-to-vmt": // machine 2; tracker routes are created at runtime with --route-all
                return new ProfileConfig
                {
                    Receivers = [new("vmc-rx-1", "vmc", "VMC :39540", 39540)],
                    Sources = [new("vmc-tracker-in-1", "vmc-tracker", "来自机器 1", Empty, "vmc-rx-1")],
                    Outputs = [new("vmt-out-1", "vmt", "SteamVR 输出", J(new { rateHz = 60, space = "room", deviceType = 1 }))],
                };

            case "vmb-bridge": // machine 1: SteamVR trackers to another machine over VMB (keeps velocity and device info)
                return new ProfileConfig
                {
                    Transmitters = [new("vmb-tx-1", "vmb", "VMB → 192.168.1.2:39590", "192.168.1.2", 39590, 90)],
                    Sources = [new("steamvr-in-1", "steamvr", "SteamVR", J(new { rateHz = 60, excludeVirtual = true }))],
                    Outputs = [new("vmb-tracker-out-1", "vmb-tracker", "发送到机器 2 (VMB)", Empty, "vmb-tx-1")],
                };
        }
        return null;
    }
}
