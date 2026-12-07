using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.App.Endpoints;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

/// <summary>A kind's card in the add window: one adapter kind of the panel's side.</summary>
public sealed class AddKindVm
{
    public AddKindVm(IAdapterFactory factory, IEndpointUiModule? module = null)
    {
        Factory = factory;
        if (module?.BadgeColor is { } c)
        {
            HasBadgeColor = true;
            BadgeBrush = new SolidColorBrush(c);
            BadgeTextBrush = EndpointCardVm.ContrastText(c);
        }
    }

    public IAdapterFactory Factory { get; }
    public string Kind => Factory.Kind;
    /// <summary>Localized on every read.</summary>
    public string Label => Factory.KindLabel;
    /// <summary>The semantic type of the kind (localized on every read).</summary>
    public string TypeLabel => Factory.DataType.Label;
    /// <summary>One line about what the kind talks to (localized on every read; may be empty).</summary>
    public string Description => Factory.Description;
    public bool HasDescription => Description.Length > 0;

    /// <summary>Type badge in the kind's module color (as on the endpoint cards), or the neutral theme colors.</summary>
    public bool HasBadgeColor { get; }
    public IBrush? BadgeBrush { get; }
    public IBrush? BadgeTextBrush { get; }
}

/// <summary>A category in the left column of the add window.</summary>
public sealed class AddCategoryVm(EndpointCategory category, IReadOnlyList<AddKindVm> kinds)
{
    public EndpointCategory Category { get; } = category;
    public string Label { get; } = L.T(category switch
    {
        EndpointCategory.Face => "app.add.category.face",
        EndpointCategory.Motion => "app.add.category.motion",
        _ => "app.add.category.other",
    });
    public IReadOnlyList<AddKindVm> Kinds { get; } = kinds;
    public string Count => Kinds.Count.ToString();
    public bool IsEmpty => Kinds.Count == 0;
}

/// <summary>
/// The add window ("+"): categories on the left (<see cref="EndpointCatalog"/>), the kinds of the selected one as cards on the right.
/// Clicking a card sets <see cref="Chosen"/> and closes the window.
/// </summary>
public sealed partial class AddEndpointVm : ObservableObject
{
    public AddEndpointVm(bool isSource, IReadOnlyList<AddKindVm> kinds)
    {
        IsSource = isSource;
        Title = L.T(isSource ? "app.panel.add_source" : "app.panel.add_output");
        var byFactory = kinds.ToDictionary(k => k.Factory);
        Categories = EndpointCatalog.Group(kinds.Select(k => k.Factory), isSource)
            .Select(g => new AddCategoryVm(g.Category, g.Kinds.Select(f => byFactory[f]).ToList()))
            .ToList();
        _selectedCategory = Categories.FirstOrDefault(c => !c.IsEmpty) ?? Categories[0];
    }

    public bool IsSource { get; }
    public string Title { get; }
    public IReadOnlyList<AddCategoryVm> Categories { get; }

    [ObservableProperty] private AddCategoryVm? _selectedCategory;

    /// <summary>The kind the user clicked, or null when the window was closed without choosing.</summary>
    public AddKindVm? Chosen { get; private set; }

    public void Choose(AddKindVm kind) => Chosen = kind;
}
