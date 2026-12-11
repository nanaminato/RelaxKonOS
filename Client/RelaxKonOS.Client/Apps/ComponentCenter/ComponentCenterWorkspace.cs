using Avalonia;
using Avalonia.Controls;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public sealed class ComponentCenterWorkspace : UserControl
{
    /// <summary>Receives the owning application id of the selected component.</summary>
    public Action<string>? OpenApplication { get; set; }

    internal ComponentCenterWorkspace(ComponentCenterViewModel model, Func<ComponentCenterPresentation, Control> createView,
        Func<Control> createModulesView)
    {
        DataContext = model;

        var modules = createModulesView();
        modules.DataContext = model.ServerModules;
        var layout = createView(new ComponentCenterPresentation(model, modules, model.NginxSelection, () =>
        {
            if (model.SelectedApplicationId is { } application)
                OpenApplication?.Invoke(application);
        }));

        var names = new NameScope();
        names.Register("WorkspaceLayout", layout);
        names.Complete();
        NameScope.SetNameScope(this, names);
        Content = layout;

    }
}
