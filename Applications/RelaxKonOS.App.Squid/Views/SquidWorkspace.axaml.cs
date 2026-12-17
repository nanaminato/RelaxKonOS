using RelaxKonOS.WindowManager;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Squid.Views;

/// <summary>Squid workspace with persistent draft fields and compact page navigation.</summary>
public partial class SquidWorkspace : UserControl
{
    private SquidViewModel? _viewModel;

    public Func<string, Control, Task>? ShowEditorAsync { get; set; }
    public Func<Control?>? CreateDependencySettings { get; init; }
    public Func<Control?>? CreateNativeObservation { get; init; }
    public Action? RefreshDependencySettings { get; init; }

    private async void EditorButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target } button || ShowEditorAsync is null) return;
        var parts = target.Split(':');
        var account = parts[0] == "AccountEditor" ? _viewModel : null;
        if (account is not null)
        {
            var creating = parts.Length == 2 && parts[1] == "new";
            if (creating) account.SelectedAccount = null;
            else if (!account.CanEditSelectedAccount) return;
            account.NewAccountName = account.AccountPassword = "";
            NewAccountFields.IsVisible = CreateAccount.IsVisible = creating;
            AccountIdentity.IsVisible = ExistingAccountActions.IsVisible = !creating;
        }
        var title = button.CommandParameter?.ToString() ?? button.Content?.ToString() ?? "";
        try { await WorkspaceEditorContent.OpenAsync(this, parts[0], title, ShowEditorAsync); }
        finally
        {
            if (account is not null) account.NewAccountName = account.AccountPassword = "";
        }
    }

    /// <summary>The adoption notice can only be resolved where the checkbox and apply button live.</summary>
    private void GoToPublishButton_Click(object? sender, RoutedEventArgs e) => ShowPage(4);

    public SquidWorkspace()
    {
        InitializeComponent();
        CompactWorkspaceNavigation.Install(this, WorkspaceBody, LocExtension.CreateBinding(this, "common.view"));
        AttachedToVisualTree += (_, _) => PageButton7.IsVisible = CreateNativeObservation is not null;
        ShowPage(0);
    }

    public SquidWorkspace(SquidViewModel viewModel) : this() => DataContext = viewModel;

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var page)) ShowPage(page);
    }

    private void ShowPage(int page)
    {
        for (var i = 0; i < 8; i++)
        {
            this.FindControl<StackPanel>($"Page{i}")!.IsVisible = i == page;
            this.FindControl<Button>($"PageButton{i}")!.Classes.Set("nav-selected", i == page);
        }
        if (page == 6)
        {
            DependencySettingsHost.Content ??= CreateDependencySettings?.Invoke();
            RefreshDependencySettings?.Invoke();
        }
        else if (page == 7)
        {
            NativeObservationHost.Content ??= CreateNativeObservation?.Invoke();
        }
        BodyScroll.Offset = default;
    }

    /// <summary>Moves the identity and refresh command into the host window's title bar.</summary>
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as SquidViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SquidViewModel.OutcomeText)) FailureViewport.Offset = default;
        if (e.PropertyName == nameof(SquidViewModel.PreviewText) && _viewModel is { HasPreview: true })
            ShowPage(4);
    }
}
