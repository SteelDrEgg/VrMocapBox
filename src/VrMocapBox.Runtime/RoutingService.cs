using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

public sealed record SourceChoiceInfo(string Id, string Name);

/// <summary>One routed entry of an output: where it sits in the tree, its label and the sources that could feed it.</summary>
/// <param name="Entry">The entry (name = what profiles store: bone name, tracker serial, face key, VMC message key).</param>
/// <param name="GroupPath">Group names from the top (<see cref="EntryInfo.GroupPath"/>).</param>
/// <param name="Choices">Sources of the output's type that currently have the entry, plus <paramref name="Current"/> when it is not among them.</param>
/// <param name="Missing">The routed source does not have the entry (any more) or no longer exists.</param>
public sealed record OutputRouteInfo(EntryKey Entry, string SourceId, string Label, IReadOnlyList<string> GroupPath,
    IReadOnlyList<SourceChoiceInfo> Choices, SourceChoiceInfo Current, bool Missing);

/// <summary>
/// Routing state of a group of entries of one source towards one output (a checkbox cell).
/// <paramref name="Total"/> = entries given (0 when the output's type differs from the source's), <paramref name="Routed"/> = of those routed
/// from this source, <paramref name="OtherCount"/> = of those taken by other sources (first one's name in <paramref name="OtherSourceName"/>).
/// </summary>
public sealed record RouteCellInfo(int Total, int Routed, int OtherCount, string? OtherSourceName)
{
    /// <summary>True = all routed, false = none, null = partly.</summary>
    public bool? State => Total == 0 || Routed == 0 ? false : Routed == Total ? true : null;
    /// <summary>At least one entry can be routed (same type and entries given).</summary>
    public bool Enabled => Total > 0;
}

/// <param name="Applied">True when the routes were applied (no conflicts). Otherwise nothing changed and <paramref name="Conflicts"/> must be resolved with <see cref="RoutingService.Resolve"/>.</param>
public sealed record RouteApplyResult(bool Applied, IReadOnlyList<RouteConflict> Conflicts);

/// <summary>
/// Routing operations on the engine's routing table: apply with conflict detection/resolution, removal and queries for route views.
/// Routes exist per entry and only between a source and an output of the same <see cref="DataType"/> (<see cref="CanRoute"/>), and
/// only for entries the output accepts (<see cref="IOutput.AcceptsEntry"/>): others are skipped silently.
/// </summary>
public sealed class RoutingService(EngineHost host)
{
    private RoutingTable Routes => host.Engine.Routes;

    /// <summary>Display name of a source id (the id itself when the source does not exist).</summary>
    public string SourceName(string sourceId) => host.Engine.FindSource(sourceId)?.Name ?? sourceId;

    // ---- types ----

    /// <summary>True when both exist and have the same <see cref="DataType"/> (entries the output does not accept still cannot be routed).</summary>
    public bool CanRoute(string sourceId, string outputId) => host.Engine.CanRoute(sourceId, outputId);

    /// <summary>The outputs a source can be routed to (same type), in engine order. Views show columns for exactly these.</summary>
    public IReadOnlyList<IOutput> RoutableOutputs(ISource source)
        => host.Engine.Outputs.Where(o => ReferenceEquals(o.InputType, source.Frames.Type)).ToList();

    /// <summary>The sources that can feed an output (same type), in engine order.</summary>
    public IReadOnlyList<ISource> RoutableSources(IOutput output)
        => host.Engine.Sources.Where(s => ReferenceEquals(s.Frames.Type, output.InputType)).ToList();

    // ---- changing routes ----

    /// <summary>Routes <paramref name="entries"/> from the source to the output. Without conflicts they are applied; otherwise nothing changes and the conflicts are returned.</summary>
    /// <exception cref="ArgumentException">Source or output unknown, or their types differ.</exception>
    public RouteApplyResult Apply(string sourceId, string outputId, IReadOnlyList<EntryKey> entries)
    {
        entries = Accepted(Check(sourceId, outputId), entries);
        var conflicts = Routes.FindConflicts(outputId, sourceId, entries);
        if (conflicts.Count > 0) return new(false, conflicts);
        Routes.Apply(outputId, sourceId, entries, ConflictResolution.ReplaceAll);
        return new(true, conflicts);
    }

    /// <summary>Applies after the user decided about the conflicts of <see cref="Apply"/>. <paramref name="replaceSet"/> = entry names taken over with <see cref="ConflictResolution.Manual"/>.</summary>
    public void Resolve(string sourceId, string outputId, IReadOnlyList<EntryKey> entries, ConflictResolution resolution, IReadOnlySet<string>? replaceSet = null)
    {
        entries = Accepted(Check(sourceId, outputId), entries);
        Routes.Apply(outputId, sourceId, entries, resolution, replaceSet);
    }

    /// <summary>Removes those of <paramref name="entries"/> that are currently routed from <paramref name="sourceId"/> (routes of other sources stay).</summary>
    public void RemoveFromSource(string sourceId, string outputId, IEnumerable<EntryKey> entries)
    {
        foreach (var e in entries)
            if (Routes.GetSource(outputId, e) == sourceId) Routes.Remove(outputId, e);
    }

    /// <summary>Takes the entry from another source (replaces an existing route without asking).</summary>
    /// <exception cref="ArgumentException">Source or output unknown, or their types differ.</exception>
    public void ChangeSource(string outputId, EntryKey entry, string sourceId)
    {
        if (!Check(sourceId, outputId).AcceptsEntry(entry)) return;
        Routes.Apply(outputId, sourceId, [entry], ConflictResolution.ReplaceAll);
    }

    public void Remove(string outputId, EntryKey entry) => Routes.Remove(outputId, entry);

    /// <returns>The output.</returns>
    private IOutput Check(string sourceId, string outputId)
    {
        var e = host.Engine;
        if (e.FindSource(sourceId) is null) throw new ArgumentException(L.T("runtime.engine.source_missing"), nameof(sourceId));
        var o = e.FindOutput(outputId) ?? throw new ArgumentException(L.T("runtime.engine.output_missing"), nameof(outputId));
        if (!e.CanRoute(sourceId, outputId)) throw new ArgumentException(L.F("runtime.routing.type_mismatch", SourceName(sourceId), o.Name), nameof(outputId));
        return o;
    }

    private static IReadOnlyList<EntryKey> Accepted(IOutput output, IReadOnlyList<EntryKey> entries)
    {
        foreach (var k in entries)
            if (!output.AcceptsEntry(k)) return entries.Where(output.AcceptsEntry).ToList();
        return entries;
    }

    // ---- queries ----

    public string? GetRoutedSource(string outputId, EntryKey entry) => Routes.GetSource(outputId, entry);

    /// <summary>Number of outputs that have at least one route from the source.</summary>
    public int CountOutputsFedBy(string sourceId) => Routes.GetRoutesForSource(sourceId).Select(r => r.OutputId).Distinct().Count();

    /// <summary>Routing state of the given entries (the leaves of one tree node) of <paramref name="sourceId"/> for <paramref name="output"/>; entries the output does not accept are not counted.</summary>
    public RouteCellInfo GetCell(string sourceId, IOutput output, IEnumerable<EntryKey> entries)
    {
        if (!host.Engine.CanRoute(sourceId, output.Id)) return new(0, 0, 0, null);
        int total = 0, routed = 0, other = 0;
        string? otherName = null;
        foreach (var e in entries)
        {
            if (!output.AcceptsEntry(e)) continue;
            total++;
            var src = Routes.GetSource(output.Id, e);
            if (src == sourceId) routed++;
            else if (src is not null) { other++; otherName ??= SourceName(src); }
        }
        return new(total, routed, other, otherName);
    }

    /// <summary>All routes of the output in display order (the type's <see cref="DataType.SortRank"/>, then by name).</summary>
    public IReadOnlyList<OutputRouteInfo> GetOutputRoutes(string outputId)
    {
        var engine = host.Engine;
        var output = engine.FindOutput(outputId);
        var list = new List<OutputRouteInfo>();
        var routes = Routes.GetRoutesForOutput(outputId);
        var ordered = output is null
            ? routes.OrderBy(r => r.Entry.Name, StringComparer.Ordinal)
            : routes.OrderBy(r => output.InputType.SortRank(r.Entry)).ThenBy(r => r.Entry.Name, StringComparer.Ordinal);
        foreach (var r in ordered)
        {
            var choices = new List<SourceChoiceInfo>();
            EntryInfo? info = null;
            foreach (var s in engine.Sources)
            {
                if (output is null || !ReferenceEquals(s.Frames.Type, output.InputType) || !s.Frames.TryGetEntry(r.Entry.Name, out var i)) continue;
                choices.Add(new SourceChoiceInfo(s.Id, s.Name));
                if (s.Id == r.SourceId || info is null) info = i;
            }
            var cur = engine.FindSource(r.SourceId);
            var curChoice = choices.FirstOrDefault(c => c.Id == r.SourceId);
            bool missing = curChoice is null;
            if (curChoice is null)
            {
                curChoice = new SourceChoiceInfo(r.SourceId, cur is null ? L.F("runtime.routing.choice_deleted", r.SourceId) : L.F("runtime.routing.choice_no_entry", cur.Name));
                choices.Insert(0, curChoice);
            }
            list.Add(new OutputRouteInfo(r.Entry, r.SourceId, info?.Label ?? r.Entry.Name,
                info?.GroupPath ?? output?.InputType.GroupPath(r.Entry) ?? [], choices, curChoice, missing));
        }
        return list;
    }

    /// <summary>Warnings about the output's routes: for pose outputs, Root and Hips coming from different sources (the body would jump).</summary>
    public IReadOnlyList<string> GetWarnings(string outputId)
    {
        if (host.Engine.FindOutput(outputId)?.InputType is not PoseType) return [];
        var root = Routes.GetSource(outputId, PoseType.RootName);
        var hips = Routes.GetSource(outputId, "Hips");
        if (root is not null && hips is not null && root != hips)
            return [L.F("runtime.routing.root_hips_mismatch", SourceName(root), SourceName(hips))];
        return [];
    }
}
