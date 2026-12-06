using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Data;

namespace VrMocapBox.App.Localization;

/// <summary>
/// Markup extension for localized texts in XAML: <c>Text="{l:Tr app.menu.file}"</c> (xmlns:l="using:VrMocapBox.App.Localization").
/// Yields a one-way binding to <see cref="LocalizationSource"/>, so the text follows language changes. Texts with format arguments
/// are built in view models with <c>Loc.F/Loc.N</c> (the view models are rebuilt on language change, see MainViewModel).
/// </summary>
public sealed class Tr : MarkupExtension
{
    public Tr() { }
    public Tr(string key) => Key = key;

    /// <summary>Locale key, e.g. <c>app.menu.file</c>.</summary>
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
        => new ReflectionBindingExtension($"[{Key}]") { Source = LocalizationSource.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
