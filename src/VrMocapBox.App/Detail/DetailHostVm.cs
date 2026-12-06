using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VrMocapBox.App.Detail;

/// <summary>
/// Navigation + current page + outline of the detail area. Only the selected page receives ticks (a Force tick when it is activated).
/// <see cref="PreferredKey"/> is the page key the user chose last (or the one passed in); it survives selecting endpoints that lack it.
/// </summary>
public sealed partial class DetailHostVm : ObservableObject, IDisposable
{
    private IDetailPage? _selected;
    private bool _disposed;

    public DetailHostVm(IReadOnlyList<IDetailPage> pages, PageViewRegistry views, string? preferredKey = null)
    {
        Pages = pages;
        Views = views;
        PreferredKey = preferredKey;
        var first = pages.FirstOrDefault(p => p.Key == preferredKey) ?? pages.FirstOrDefault();
        if (first is not null) Select(first, remember: false);
    }

    public IReadOnlyList<IDetailPage> Pages { get; }
    public PageViewRegistry Views { get; }

    /// <summary>The key to show when it exists (changed only by selecting a page, not by falling back).</summary>
    public string? PreferredKey { get; private set; }

    public IDetailPage? SelectedPage
    {
        get => _selected;
        set { if (value is not null && !ReferenceEquals(value, _selected)) Select(value, remember: true); }
    }

    /// <summary>Outline of the selected page.</summary>
    public ObservableCollection<OutlineItem>? Outline => _selected?.Outline;

    public bool HasOutline => _selected is { Outline.Count: > 0 };

    /// <summary>Selects the page with the given key (no-op when there is none).</summary>
    public bool SelectKey(string key)
    {
        var page = Pages.FirstOrDefault(p => p.Key == key);
        if (page is null) return false;
        SelectedPage = page;
        return true;
    }

    private void Select(IDetailPage page, bool remember)
    {
        if (_selected is not null)
        {
            _selected.Outline.CollectionChanged -= OnOutlineChanged;
            _selected.OnDeactivated();
        }
        _selected = page;
        if (remember) PreferredKey = page.Key;
        page.Outline.CollectionChanged += OnOutlineChanged;
        page.OnActivated();
        page.Tick(DetailTick.ForceAll);
        OnPropertyChanged(nameof(SelectedPage));
        OnPropertyChanged(nameof(Outline));
        OnPropertyChanged(nameof(HasOutline));
    }

    private void OnOutlineChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(HasOutline));

    /// <summary>Forwards the tick to the selected page only.</summary>
    public void Tick(DetailTick tick)
    {
        if (!_disposed) _selected?.Tick(tick);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_selected is not null)
        {
            _selected.Outline.CollectionChanged -= OnOutlineChanged;
            _selected.OnDeactivated();
        }
        foreach (var p in Pages) p.Dispose();
    }
}
