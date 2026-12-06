using System.ComponentModel;
using Avalonia.Threading;
using VrMocapBox.Core;

namespace VrMocapBox.App.Localization;

/// <summary>
/// Binding source behind <see cref="Tr"/>: an indexer from locale key to text. When <see cref="Loc.LanguageChanged"/> fires (any thread)
/// it raises <c>Item</c> / <c>Item[]</c> on the UI thread, which refreshes every <c>{l:Tr key}</c> binding.
/// </summary>
public sealed class LocalizationSource : INotifyPropertyChanged
{
    public static LocalizationSource Instance { get; } = new();

    private LocalizationSource()
    {
        L.EnsureRegistered();
        Loc.LanguageChanged += OnLanguageChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Loc.T(key);

    private void OnLanguageChanged()
    {
        if (Dispatcher.UIThread.CheckAccess()) Raise();
        else Dispatcher.UIThread.Post(Raise);
    }

    private void Raise()
    {
        // Avalonia's indexer bindings on a custom type refresh when the changed property is an indexer property ("Item"); "Item[]" is the collection convention.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}
