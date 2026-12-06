using Avalonia.Controls;
using Avalonia.Interactivity;
using VrMocapBox.App.Dialogs;
using VrMocapBox.Core;

namespace VrMocapBox.App.Dialogs;

public partial class ConflictDialog : Window
{
    public ConflictDialog() => InitializeComponent();

    /// <summary>True when the user picked an action (not cancelled).</summary>
    public bool Chosen { get; private set; }

    private void Choose(ConflictResolution r)
    {
        ((ConflictVm)DataContext!).Choose(r);
        Chosen = true;
        Close();
    }

    private void OnReplaceAll(object? s, RoutedEventArgs e) => Choose(ConflictResolution.ReplaceAll);
    private void OnSkipAll(object? s, RoutedEventArgs e) => Choose(ConflictResolution.SkipAll);
    private void OnManual(object? s, RoutedEventArgs e) => Choose(ConflictResolution.Manual);
    private void OnCancel(object? s, RoutedEventArgs e) => Close();
}
