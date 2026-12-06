using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace VrMocapBox.App.Detail;

/// <summary>Explicit map from page / page-extra view model types to view factories (no reflection scanning). Filled by <c>EndpointUiRegistry</c> and the modules.</summary>
public sealed class PageViewRegistry
{
    private readonly Dictionary<Type, Func<Control>> _factories = new();

    public void Register<TViewModel>(Func<Control> factory) => _factories[typeof(TViewModel)] = factory;

    public bool Has(Type viewModelType) => Find(viewModelType) is not null;

    public Control? Create(object viewModel) => Find(viewModel.GetType())?.Invoke();

    private Func<Control>? Find(Type t)
    {
        for (var cur = t; cur is not null; cur = cur.BaseType)
            if (_factories.TryGetValue(cur, out var f)) return f;
        return null;
    }
}

/// <summary>Data template that builds the registered view for a page or extra view model. Added to the detail host's templates, so nested content controls find it too.</summary>
public sealed class PageViewLocator(PageViewRegistry registry) : IDataTemplate
{
    public bool Match(object? data) => data is not null && registry.Has(data.GetType());

    public Control? Build(object? param)
    {
        if (param is null) return null;
        var view = registry.Create(param);
        if (view is not null) view.DataContext = param;
        return view;
    }
}
