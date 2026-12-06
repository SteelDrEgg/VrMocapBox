using Avalonia.Data.Converters;
using Avalonia.Media;
using VrMocapBox.Core;

namespace VrMocapBox.App.Shell;

public static class Converters
{
    public static readonly IValueConverter StateBrush = new FuncValueConverter<EndpointState, IBrush>(s => s switch
    {
        EndpointState.Running => Brushes.LimeGreen,
        EndpointState.Starting => Brushes.Orange,
        EndpointState.Error => Brushes.Crimson,
        _ => Brushes.Gray,
    });

    /// <summary>Conflicting channels (leaves) are highlighted.</summary>
    public static readonly IValueConverter ConflictBrush = new FuncValueConverter<bool, IBrush>(leaf => leaf ? new SolidColorBrush(Color.FromArgb(70, 255, 160, 0)) : Brushes.Transparent);
}
