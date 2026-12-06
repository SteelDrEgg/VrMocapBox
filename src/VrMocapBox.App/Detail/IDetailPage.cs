using System.Collections.ObjectModel;
using System.ComponentModel;

namespace VrMocapBox.App.Detail;

/// <summary>What changed since the last tick of the detail area (the host fills it from the engine host's version counters).</summary>
/// <param name="Force">Refresh everything (page activated, selection changed).</param>
/// <param name="Slow">The ~2 Hz tick (every 15th 30 Hz tick): refresh state texts and other cheap-but-not-per-frame data.</param>
public readonly record struct DetailTick(bool Force, bool Slow, bool TopologyChanged, bool RoutesChanged, bool ChannelsChanged)
{
    public static DetailTick ForceAll => new(true, true, true, true, true);
}

/// <summary>Entry of the outline (small table of contents) of a page: <paramref name="Id"/> matches an <see cref="OutlineAnchor"/> in the page view.</summary>
public sealed record OutlineItem(string Id, string Title);

/// <summary>
/// One tab of the detail area. Pages are created for an endpoint by its UI module and live as long as that endpoint's detail host.
/// <see cref="Title"/> is read when the page is shown; pages are rebuilt (with the same <see cref="Key"/>) when the language changes,
/// so a page may cache localized texts in its fields.
/// </summary>
public interface IDetailPage : INotifyPropertyChanged, IDisposable
{
    /// <summary>Stable id such as "status", "settings", "routing"; the host keeps the selected key when another endpoint is selected.</summary>
    string Key { get; }

    /// <summary>Localized tab title.</summary>
    string Title { get; }

    /// <summary>Sections of the page; the outline column is hidden while this is empty.</summary>
    ObservableCollection<OutlineItem> Outline { get; }

    void OnActivated();
    void OnDeactivated();

    /// <summary>Called at ~30 Hz on the UI thread, only while the page is the selected one (and once with <see cref="DetailTick.Force"/> when it becomes selected).</summary>
    void Tick(DetailTick tick);
}

/// <summary>Optional: a view model shown inside a page (see <c>StatusPage.Extras</c>) that wants the page's ticks.</summary>
public interface ITickable
{
    void Tick(DetailTick tick);
}

/// <summary>Convenience base for pages: observable object, empty outline, no-op hooks.</summary>
public abstract class DetailPageBase : CommunityToolkit.Mvvm.ComponentModel.ObservableObject, IDetailPage
{
    public abstract string Key { get; }
    public abstract string Title { get; }
    public ObservableCollection<OutlineItem> Outline { get; } = new();

    public virtual void OnActivated() { }
    public virtual void OnDeactivated() { }
    public virtual void Tick(DetailTick tick) { }
    public virtual void Dispose() { }
}
