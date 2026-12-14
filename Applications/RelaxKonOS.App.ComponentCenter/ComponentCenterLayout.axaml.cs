using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ComponentCenter;

public partial class ComponentCenterLayout : UserControl
{
    public static readonly StyledProperty<Control?> ModulesViewProperty =
        AvaloniaProperty.Register<ComponentCenterLayout, Control?>(nameof(ModulesView));

    public static readonly StyledProperty<Control?> NginxViewProperty =
        AvaloniaProperty.Register<ComponentCenterLayout, Control?>(nameof(NginxView));

    public static readonly StyledProperty<Control?> RuntimeViewProperty =
        AvaloniaProperty.Register<ComponentCenterLayout, Control?>(nameof(RuntimeView));

    private bool _compact;

    public ComponentCenterLayout()
    {
        InitializeComponent();
        Navigation.ComponentTree.Tapped += (_, e) =>
        {
            // Filtering can preselect the only match, so tapping it does not raise a selection change.
            if (_compact && e.Source is Control target &&
                target.FindAncestorOfType<TreeViewItem>(includeSelf: true) is
                    { IsSelected: true, DataContext: IComponentCenterTreeItem { ShowStatus: true } })
                CloseCompactNavigation();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || Navigation.CompactPage.IsDropDownOpen || DataContext is not IComponentCenterNavigation { ShowComponentBrowser: true } model) return;
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                if (_compact) NavigationToggle.IsChecked = true;
                Navigation.FocusSearch();
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && Navigation.EditingSearch)
            {
                if (!string.IsNullOrEmpty(model.Search)) Navigation.ClearQuery();
                else if (_compact) CloseCompactNavigation();
                else return;
            }
            else if (_compact && Navigation.EditingSearch && Navigation.Search.IsFocused &&
                e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && model.HasResults && model.SelectedNode != null)
                CloseCompactNavigation();
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    public static ComponentCenterLayout Create(ComponentCenterPresentation presentation)
    {
        var layout = new ComponentCenterLayout
        {
            ModulesView = presentation.ModulesView,
            NginxView = presentation.NginxSelection is { } nginx ? new CurrentNginxSelectionView { DataContext = nginx } : null,
            RuntimeView = ComponentRuntimeView.Create(presentation.Model, taskDialog: false),
            DataContext = presentation.Model,
        };
        layout.OpenApplicationRequested += (_, _) => presentation.OpenApplication();
        if (presentation.Model is INotifyPropertyChanged model)
        {
            layout.AttachedToVisualTree += (_, _) => model.PropertyChanged += SelectionChanged;
            layout.DetachedFromVisualTree += (_, _) => model.PropertyChanged -= SelectionChanged;
        }

        void SelectionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IComponentCenterNavigation.SelectedNavigation) ||
                (e.PropertyName == nameof(IComponentCenterNavigation.SelectedNode) && !layout.Navigation.EditingSearch))
                layout.CloseCompactNavigation();
        }
        return layout;
    }

    public Control? ModulesView
    {
        get => GetValue(ModulesViewProperty);
        set => SetValue(ModulesViewProperty, value);
    }

    public Control? NginxView
    {
        get => GetValue(NginxViewProperty);
        set => SetValue(NginxViewProperty, value);
    }

    public Control? RuntimeView
    {
        get => GetValue(RuntimeViewProperty);
        set => SetValue(RuntimeViewProperty, value);
    }

    public event EventHandler<RoutedEventArgs>? OpenApplicationRequested;

    private void OpenApplication_Click(object? sender, RoutedEventArgs e) =>
        OpenApplicationRequested?.Invoke(this, e);

    public void CloseCompactNavigation()
    {
        if (_compact)
            NavigationToggle.IsChecked = false;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var compact = e.NewSize.Width < 840;
        if (compact == _compact) return;
        var toggleFocused = NavigationToggle.IsKeyboardFocusWithin;
        _compact = compact;
        WorkspaceBody.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "288,*");
        Grid.SetColumn(DetailsScroll, compact ? 0 : 1);
        Grid.SetRow(DetailsScroll, compact ? 1 : 0);
        Grid.SetRowSpan(DetailsScroll, compact ? 1 : 2);
        Grid.SetRow(NavigationPane, compact ? 1 : 0);
        Grid.SetRowSpan(NavigationPane, compact ? 1 : 2);
        Grid.SetColumnSpan(NavigationToggle, compact ? 1 : 2);
        NavigationToggle.IsVisible = compact;
        NavigationToggle.IsChecked = false;
        UpdateNavigation();
        if (!compact && toggleFocused) Navigation.FocusSearch();
    }
    private void NavigationToggle_Changed(object? sender, RoutedEventArgs e) => UpdateNavigation();
    private void UpdateNavigation()
    {
        if (NavigationPane is null || DetailsScroll is null) return;
        var navigationFocused = NavigationPane.IsKeyboardFocusWithin;
        var showNavigation = !_compact || NavigationToggle.IsChecked == true;
        NavigationPane.IsVisible = showNavigation;
        DetailsScroll.IsVisible = !_compact || !showNavigation;
        if (_compact && !showNavigation && navigationFocused) NavigationToggle.Focus();
    }
}
