using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Services;

namespace VrMocapBox.App.Endpoints.Common;

/// <summary>A button of a hint: names a navigation target, the shell knows how to open it.</summary>
public sealed record HintButton(string Label, NavigationTarget Target);

/// <summary>One warning box: a short text and its buttons (the first one is the primary action).</summary>
public sealed record HintItem(string Text, IReadOnlyList<HintButton> Buttons)
{
    public HintItem(string text, params HintButton[] buttons) : this(text, (IReadOnlyList<HintButton>)buttons) { }

    public bool SameAs(HintItem other) => Text == other.Text && Buttons.SequenceEqual(other.Buttons);
}

/// <summary>A hint button bound to the navigator.</summary>
public sealed class HintButtonVm(HintButton button, bool isPrimary, INavigator navigator)
{
    public string Label { get; } = button.Label;
    public bool IsPrimary { get; } = isPrimary;
    public ICommand Command { get; } = new AsyncRelayCommand(() => navigator.NavigateAsync(button.Target));
}

/// <summary>A rendered hint.</summary>
public sealed class HintItemVm(HintItem item, INavigator navigator)
{
    public HintItem Item { get; } = item;
    public string Text => Item.Text;
    public IReadOnlyList<HintButtonVm> Buttons { get; } = item.Buttons.Select((b, i) => new HintButtonVm(b, i == 0, navigator)).ToList();
    public bool HasButtons => Buttons.Count > 0;
}

/// <summary>
/// Extra of a status page: warning boxes computed from the environment (see <c>IEnvironmentState</c>). The items are recomputed on the
/// slow / force ticks and the collection is only touched when they changed, so the boxes do not flicker and buttons keep their focus.
/// </summary>
public sealed partial class HintsVm : ObservableObject, ITickable
{
    private readonly INavigator _navigator;
    private readonly Func<IReadOnlyList<HintItem>> _compute;

    public HintsVm(INavigator navigator, Func<IReadOnlyList<HintItem>> compute)
    {
        _navigator = navigator; _compute = compute;
        Recompute();
    }

    public ObservableCollection<HintItemVm> Items { get; } = new();

    public void Tick(DetailTick tick)
    {
        if (tick.Force || tick.Slow) Recompute();
    }

    private void Recompute()
    {
        IReadOnlyList<HintItem> next;
        try { next = _compute(); }
        catch (Exception) { next = []; }
        if (next.Count == Items.Count && next.Zip(Items).All(p => p.First.SameAs(p.Second.Item))) return;
        // keep the boxes that did not change, replace the rest
        for (int i = 0; i < next.Count; i++)
        {
            if (i < Items.Count && next[i].SameAs(Items[i].Item)) continue;
            var vm = new HintItemVm(next[i], _navigator);
            if (i < Items.Count) Items[i] = vm; else Items.Add(vm);
        }
        while (Items.Count > next.Count) Items.RemoveAt(Items.Count - 1);
    }
}
