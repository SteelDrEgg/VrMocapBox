using Avalonia;
using Avalonia.Controls;

namespace VrMocapBox.App.Detail;

/// <summary>Attached property that marks a control (usually a section header) as the target of an <see cref="OutlineItem"/> with the same id.</summary>
public sealed class OutlineAnchor
{
    public static readonly AttachedProperty<string?> IdProperty = AvaloniaProperty.RegisterAttached<OutlineAnchor, Control, string?>("Id");

    public static string? GetId(Control c) => c.GetValue(IdProperty);
    public static void SetId(Control c, string? value) => c.SetValue(IdProperty, value);
}
