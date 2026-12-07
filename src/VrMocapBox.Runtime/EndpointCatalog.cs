using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>The groups of the add window, in display order.</summary>
public enum EndpointCategory { Face, Motion, Other }

/// <summary>One group of the add window and its kinds (registry order).</summary>
public sealed record EndpointCategoryGroup(EndpointCategory Category, IReadOnlyList<IAdapterFactory> Kinds);

/// <summary>Groups adapter kinds for the add window. The category follows from the kind's semantic type, so new adapters need nothing extra.</summary>
public static class EndpointCatalog
{
    /// <summary>Face → face capture; pose and tracker → motion capture; anything else (e.g. raw VMC) → other.</summary>
    public static EndpointCategory CategoryOf(DataType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type == FaceType.Instance) return EndpointCategory.Face;
        if (type == PoseType.Instance || type == TrackerType.Instance) return EndpointCategory.Motion;
        return EndpointCategory.Other;
    }

    /// <summary>Every category (empty ones included, so the list never changes shape) with the kinds of one side.</summary>
    public static IReadOnlyList<EndpointCategoryGroup> Group(IEnumerable<IAdapterFactory> factories, bool isSource)
    {
        var side = factories.Where(f => f.IsSource == isSource).ToList();
        return Enum.GetValues<EndpointCategory>()
            .Select(c => new EndpointCategoryGroup(c, side.Where(f => CategoryOf(f.DataType) == c).ToList()))
            .ToList();
    }
}
