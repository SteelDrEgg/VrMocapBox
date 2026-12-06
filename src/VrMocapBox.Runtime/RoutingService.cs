using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

public sealed record SourceChoiceInfo(string Id, string Name);

/// <summary>One routed channel of an output: where it sits in the tree, its label and the sources that could feed it.</summary>
/// <param name="GroupPath">Group names from the top (<see cref="ChannelGrouping.GetGroupPath"/>).</param>
/// <param name="Choices">Sources that currently declare the channel with an accepted type, plus <paramref name="Current"/> when it is not among them.</param>
/// <param name="Missing">The routed source does not declare the channel (any more) or no longer exists.</param>
public sealed record OutputRouteInfo(ChannelPath Path, string SourceId, string Label, IReadOnlyList<string> GroupPath,
    IReadOnlyList<SourceChoiceInfo> Choices, SourceChoiceInfo Current, bool Missing);

/// <summary>
/// Routing state of a group of channels of one source towards one output (a checkbox cell).
/// <paramref name="Total"/> = channels the output accepts, <paramref name="Routed"/> = of those routed from this source,
/// <paramref name="OtherCount"/> = of those taken by other sources (first one's name in <paramref name="OtherSourceName"/>).
/// </summary>
public sealed record RouteCellInfo(int Total, int Routed, int OtherCount, string? OtherSourceName)
{
    /// <summary>True = all routed, false = none, null = partly.</summary>
    public bool? State => Total == 0 || Routed == 0 ? false : Routed == Total ? true : null;
    /// <summary>The output accepts at least one of the channels.</summary>
    public bool Enabled => Total > 0;
}

/// <param name="Applied">True when the routes were applied (no conflicts). Otherwise nothing changed and <paramref name="Conflicts"/> must be resolved with <see cref="RoutingService.Resolve"/>.</param>
public sealed record RouteApplyResult(bool Applied, IReadOnlyList<RouteConflict> Conflicts);

/// <summary>Routing operations on the engine's routing table: apply with conflict detection/resolution, removal and queries for route views.</summary>
public sealed class RoutingService(EngineHost host)
{
    private static readonly Dictionary<string, int> BoneRank = HumanBones.All.Select((b, i) => (b, i)).ToDictionary(x => "Body/" + x.b, x => x.i + 1);

    private RoutingTable Routes => host.Engine.Routes;

    /// <summary>Display name of a source id (the id itself when the source does not exist).</summary>
    public string SourceName(string sourceId) => host.Engine.FindSource(sourceId)?.Name ?? sourceId;

    /// <summary>The paths of <paramref name="channels"/> whose type the output accepts.</summary>
    public IReadOnlyList<ChannelPath> FilterAccepted(IOutput output, IEnumerable<ChannelDescriptor> channels)
        => channels.Where(c => output.AcceptedTypes.Contains(c.Type)).Select(c => c.Path).ToList();

    // ---- changing routes ----

    /// <summary>Routes <paramref name="paths"/> from the source to the output. Without conflicts they are applied; otherwise nothing changes and the conflicts are returned.</summary>
    public RouteApplyResult Apply(string sourceId, string outputId, IReadOnlyList<ChannelPath> paths)
    {
        var conflicts = Routes.FindConflicts(outputId, sourceId, paths);
        if (conflicts.Count > 0) return new(false, conflicts);
        Routes.Apply(outputId, sourceId, paths, ConflictResolution.ReplaceAll);
        return new(true, conflicts);
    }

    /// <summary>Applies after the user decided about the conflicts of <see cref="Apply"/>.</summary>
    public void Resolve(string sourceId, string outputId, IReadOnlyList<ChannelPath> paths, ConflictResolution resolution, IReadOnlySet<ChannelPath>? replaceSet = null)
        => Routes.Apply(outputId, sourceId, paths, resolution, replaceSet);

    /// <summary>Removes those of <paramref name="paths"/> that are currently routed from <paramref name="sourceId"/> (routes of other sources stay).</summary>
    public void RemoveFromSource(string sourceId, string outputId, IEnumerable<ChannelPath> paths)
    {
        foreach (var p in paths)
            if (Routes.GetSource(outputId, p) == sourceId) Routes.Remove(outputId, p);
    }

    /// <summary>Takes the channel from another source (replaces an existing route without asking).</summary>
    public void ChangeSource(string outputId, ChannelPath path, string sourceId)
        => Routes.Apply(outputId, sourceId, [path], ConflictResolution.ReplaceAll);

    public void Remove(string outputId, ChannelPath path) => Routes.Remove(outputId, path);

    // ---- queries ----

    public string? GetRoutedSource(string outputId, ChannelPath path) => Routes.GetSource(outputId, path);

    /// <summary>Number of outputs that have at least one route from the source.</summary>
    public int CountOutputsFedBy(string sourceId) => Routes.GetRoutesForSource(sourceId).Select(r => r.OutputId).Distinct().Count();

    /// <summary>Routing state of the given channels (leaves of one tree node) of <paramref name="sourceId"/> for <paramref name="output"/>.</summary>
    public RouteCellInfo GetCell(string sourceId, IOutput output, IEnumerable<ChannelDescriptor> channels)
    {
        int total = 0, routed = 0, other = 0;
        string? otherName = null;
        foreach (var c in channels)
        {
            if (!output.AcceptedTypes.Contains(c.Type)) continue;
            total++;
            var src = Routes.GetSource(output.Id, c.Path);
            if (src == sourceId) routed++;
            else if (src is not null) { other++; otherName ??= SourceName(src); }
        }
        return new(total, routed, other, otherName);
    }

    /// <summary>All routes of the output in display order (Root, bones in anatomical order, then alphabetical).</summary>
    public IReadOnlyList<OutputRouteInfo> GetOutputRoutes(string outputId)
    {
        var engine = host.Engine;
        var output = engine.FindOutput(outputId);
        var list = new List<OutputRouteInfo>();
        foreach (var r in Routes.GetRoutesForOutput(outputId).OrderBy(r => RankOf(r.Path)).ThenBy(r => r.Path.Value, StringComparer.Ordinal))
        {
            var choices = new List<SourceChoiceInfo>();
            foreach (var s in engine.Sources)
                if (s.Store.TryGetDescriptor(r.Path, out var d) && output?.AcceptedTypes.Contains(d.Type) == true)
                    choices.Add(new SourceChoiceInfo(s.Id, s.Name));
            var cur = engine.FindSource(r.SourceId);
            var curChoice = choices.FirstOrDefault(c => c.Id == r.SourceId);
            bool missing = curChoice is null;
            if (curChoice is null)
            {
                curChoice = new SourceChoiceInfo(r.SourceId, cur is null ? L.F("runtime.routing.choice_deleted", r.SourceId) : L.F("runtime.routing.choice_no_channel", cur.Name));
                choices.Insert(0, curChoice);
            }
            list.Add(new OutputRouteInfo(r.Path, r.SourceId, LeafLabel(r.Path), ChannelGrouping.GetGroupPath(r.Path).ToArray(), choices, curChoice, missing));
        }
        return list;
    }

    /// <summary>Warnings about the output's routes (the common Root/Hips mismatch gets a localized message, the rest comes from the library).</summary>
    public IReadOnlyList<string> GetWarnings(string outputId)
    {
        var routes = Routes;
        var root = routes.GetSource(outputId, ChannelPath.Root);
        var hips = routes.GetSource(outputId, ChannelPath.Body("Hips"));
        if (root is not null && hips is not null && root != hips)
            return [L.F("runtime.routing.root_hips_mismatch", SourceName(root), SourceName(hips))];
        return routes.Validate(outputId).ToList();
    }

    /// <summary>Anatomical order for body channels (Root first), alphabetical for everything else.</summary>
    private static int RankOf(ChannelPath p) => p.IsRoot ? 0 : BoneRank.TryGetValue(p.Value, out var i) ? i : 1000;

    private string LeafLabel(ChannelPath p)
    {
        if (p.IsRoot) return "Root";
        if (!p.IsDevice) return p.Leaf;
        foreach (var s in host.Engine.Sources)
            if (s.Store.TryGetDescriptor(p, out var d) && !string.IsNullOrEmpty(d.Metadata.DisplayName) && d.Metadata.DisplayName != p.Leaf)
                return $"{p.Leaf} - {d.Metadata.DisplayName} [{d.Metadata.DeviceClass}]";
        return p.Leaf;
    }
}
