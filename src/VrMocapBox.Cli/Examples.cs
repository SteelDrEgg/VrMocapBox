using System.Text.Json;
using VrMocapBox.Core;

namespace VrMocapBox.Cli;

/// <summary>Example profiles written by <c>vrmocapbox-cli example</c>.</summary>
public static class Examples
{
    public static readonly string[] Kinds = ["passthrough", "merge", "steamvr-to-vmc", "vmc-to-vmt"];

    private static JsonElement J(object o) => JsonSerializer.SerializeToElement(o);

    private static IEnumerable<string> AllBodyPaths() => new[] { "Root" }.Concat(HumanBones.All.Select(b => "Body/" + b));

    private static bool IsFinger(string bone) =>
        new[] { "Thumb", "Index", "Middle", "Ring", "Little" }.Any(f => bone.Contains(f, StringComparison.Ordinal));

    public static ProfileConfig? Create(string kind)
    {
        switch (kind.ToLowerInvariant())
        {
            case "passthrough":
                return new ProfileConfig(
                    [new("in", "vmc", "VMC 输入", J(new { port = 39540 }))],
                    [new("out", "vmc", "VMC 输出", J(new { host = "127.0.0.1", port = 39539, rateHz = 60 }))],
                    AllBodyPaths().Select(p => new RouteConfig("out", p, "in")).ToList());

            case "merge":
            {
                var routes = new List<RouteConfig>();
                foreach (var p in AllBodyPaths())
                {
                    bool finger = p.StartsWith("Body/", StringComparison.Ordinal) && IsFinger(p);
                    routes.Add(new RouteConfig("out", p, finger ? "gloves" : "body"));
                }
                return new ProfileConfig(
                    [new("body", "vmc", "身体 (VMC 39540)", J(new { port = 39540 })),
                     new("gloves", "vmc", "手套 (VMC 39541)", J(new { port = 39541 }))],
                    [new("out", "vmc", "合并输出", J(new { host = "127.0.0.1", port = 39539, rateHz = 60 }))],
                    routes);
            }

            case "steamvr-to-vmc": // machine 1; Device/* routes are created at runtime with --route-all
                return new ProfileConfig(
                    [new("steamvr", "steamvr", "SteamVR", J(new { rateHz = 60, excludeVirtual = true }))],
                    [new("to-machine2", "vmc", "发送到机器 2", J(new { host = "192.168.1.2", port = 39540, rateHz = 90 }))],
                    []);

            case "vmc-to-vmt": // machine 2
                return new ProfileConfig(
                    [new("from-machine1", "vmc", "来自机器 1", J(new { port = 39540 }))],
                    [new("vmt", "vmt", "SteamVR 输出", J(new { rateHz = 60, space = "room", deviceType = 1 }))],
                    []);
        }
        return null;
    }
}
