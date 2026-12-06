using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Common;

public sealed record ChoiceItem(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One editable field generated from an <see cref="EndpointField"/> descriptor (label and hint are resolved when the VM is built).</summary>
public abstract class FieldVm : ObservableObject
{
    protected FieldVm(string key, string label, string? sectionKey = null, string? hint = null)
    {
        Key = key; Label = label; SectionKey = sectionKey; Hint = hint;
    }
    public string Key { get; }
    public string Label { get; }
    /// <summary>Locale key of the section (null = basic section).</summary>
    public string? SectionKey { get; }
    public string? Hint { get; }
    public bool HasHint => !string.IsNullOrEmpty(Hint);
}

public sealed partial class TextFieldVm : FieldVm
{
    public TextFieldVm(string key, string label, EndpointFieldKind kind, string text, string? sectionKey = null, string? hint = null) : base(key, label, sectionKey, hint) { Kind = kind; _text = text; }
    public EndpointFieldKind Kind { get; }
    [ObservableProperty] private string _text;
}

public sealed partial class BoolFieldVm : FieldVm
{
    public BoolFieldVm(string key, string label, bool value, string? sectionKey = null, string? hint = null) : base(key, label, sectionKey, hint) { _value = value; }
    [ObservableProperty] private bool _value;
}

public sealed partial class ChoiceFieldVm : FieldVm
{
    public ChoiceFieldVm(string key, string label, IReadOnlyList<ChoiceItem> choices, string current, string? sectionKey = null, string? hint = null) : base(key, label, sectionKey, hint)
    {
        Choices = choices;
        _selected = choices.FirstOrDefault(c => c.Value == current) ?? choices[0];
    }
    public IReadOnlyList<ChoiceItem> Choices { get; }
    [ObservableProperty] private ChoiceItem _selected;
}

/// <summary>Builds field view models from the field descriptors of an adapter factory and reads their values back.</summary>
public static class EndpointSchemas
{
    public static List<FieldVm> Create(IAdapterFactory factory, JsonElement cur)
    {
        var values = EndpointSettingsCodec.ReadValues(factory.Fields, cur);
        var list = new List<FieldVm>();
        foreach (var f in factory.Fields)
        {
            string v = values[f.Key];
            string label = Loc.T(f.LabelKey);
            string? hint = f.HintKey is null ? null : Loc.T(f.HintKey);
            switch (f.Kind)
            {
                case EndpointFieldKind.Bool:
                    list.Add(new BoolFieldVm(f.Key, label, v == "true", f.SectionKey, hint));
                    break;
                case EndpointFieldKind.Choice or EndpointFieldKind.IntChoice:
                    list.Add(new ChoiceFieldVm(f.Key, label, (f.Choices ?? []).Select(c => new ChoiceItem(c.Value, Loc.T(c.LabelKey))).ToList(), v, f.SectionKey, hint));
                    break;
                default:
                    list.Add(new TextFieldVm(f.Key, label, f.Kind, v, f.SectionKey, hint));
                    break;
            }
        }
        return list;
    }

    /// <summary>The current field values in the text form the Runtime codec/validator use.</summary>
    public static Dictionary<string, string> Values(IEnumerable<FieldVm> fields)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in fields)
            d[f.Key] = f switch
            {
                TextFieldVm t => t.Text,
                BoolFieldVm b => b.Value ? "true" : "false",
                ChoiceFieldVm c => c.Selected.Value,
                _ => "",
            };
        return d;
    }
}
