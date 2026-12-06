using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace VrMocapBox.App.Detail;

public partial class DetailHostView : UserControl
{
    private PageViewLocator? _locator;

    public DetailHostView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => InstallLocator();
    }

    // The locator is a data template of this control, so every content control inside a page (e.g. the extras of the status page) finds it.
    private void InstallLocator()
    {
        if (_locator is not null) { DataTemplates.Remove(_locator); _locator = null; }
        if (DataContext is DetailHostVm vm)
        {
            _locator = new PageViewLocator(vm.Views);
            DataTemplates.Add(_locator);
        }
    }

    private void OnOutlineClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: OutlineItem item }) return;
        FindAnchor(item.Id)?.BringIntoView();
    }

    /// <summary>The first control in the current page view that carries <see cref="OutlineAnchor"/> with the given id.</summary>
    internal Control? FindAnchor(string id)
    {
        var content = this.FindControl<ContentControl>("PageHost");
        if (content is null) return null;
        foreach (var c in content.GetVisualDescendants())
            if (c is Control ctl && OutlineAnchor.GetId(ctl) == id) return ctl;
        return null;
    }
}
