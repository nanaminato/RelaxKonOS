using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Data;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ComponentCenter;

public partial class ComponentRuntimeView : UserControl
{
    private IDisposable? _releaseBinding;
    private ComponentRuntimeSection? _section;

    public ComponentRuntimeView() => InitializeComponent();

    internal static ComponentRuntimeView Create(IComponentRuntimeContext context, bool taskDialog)
    {
        var view = new ComponentRuntimeView();
        view.AttachedToVisualTree += (_, _) =>
        {
            context.PropertyChanged += ContextChanged;
            Update();
        };
        view.DetachedFromVisualTree += (_, _) => context.PropertyChanged -= ContextChanged;
        Update();
        return view;

        void ContextChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName is nameof(IComponentRuntimeContext.DetailRuntime)
                or nameof(IComponentRuntimeContext.RuntimeSection) or nameof(IComponentRuntimeContext.ShowTaskDomainProgress))
                Update();
        }

        void Update()
        {
            view.DataContext = context.DetailRuntime;
            view.ShowSection(taskDialog ? ComponentRuntimeSection.Tasks : context.RuntimeSection,
                taskDialog && !context.ShowTaskDomainProgress);
        }
    }

    private void ShowSection(ComponentRuntimeSection section, bool showDomainActivity)
    {
        var tasks = section == ComponentRuntimeSection.Tasks;
        var sources = section == ComponentRuntimeSection.Sources;
        StatePanel.IsVisible = !tasks && !sources;
        EnvironmentSection.IsVisible = !tasks && !sources;
        RecoverySection.IsVisible = tasks;
        SourcesPanel.IsVisible = sources;
        ReleasesPanel.IsVisible = !tasks && !sources;
        ChangesPanel.IsVisible = !tasks && !sources;
        ActivityPanel.IsVisible = tasks && showDomainActivity;
        if (_section == section) return;
        _section = section;
        _releaseBinding?.Dispose();
        _releaseBinding = ReleaseList.Bind(ItemsControl.ItemsSourceProperty, new Binding(
            section == ComponentRuntimeSection.Updates ? nameof(IComponentRuntimePanel.Updates) : nameof(IComponentRuntimePanel.Releases)));
    }
}
