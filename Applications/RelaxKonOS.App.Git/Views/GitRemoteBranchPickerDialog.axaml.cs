using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Git.Views;

internal partial class GitRemoteBranchPickerDialog : UserControl
{
    private readonly GitClientViewModel _viewModel;
    private readonly ModalDialog<(string Remote, string Branch)?> _dialog;
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);
    private IReadOnlyList<GitBranchDto> _branches = [];
    private string? _remote;

    public GitRemoteBranchPickerDialog(GitClientViewModel viewModel, ModalDialog<(string Remote, string Branch)?> dialog,
        string? currentRemote, string? currentBranch)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
        var names = viewModel.Remotes.Select(r => r.Name).ToArray();
        RemoteBox.ItemsSource = names;
        NoRemotes.IsVisible = names.Length == 0;
        RemoteBox.IsEnabled = names.Length != 0;
        RemoteBox.SelectedItem = string.IsNullOrWhiteSpace(currentRemote) ? names.FirstOrDefault()
            : names.FirstOrDefault(name => name == currentRemote);
        if (RemoteBox.SelectedItem is string initial) _drafts[initial] = currentBranch ?? "";
        RemoteBox.SelectionChanged += (_, _) => ChangeRemote();
        BranchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == ComboBox.TextProperty) Validate();
        };
        ChangeRemote();
        if (names.Length > 0) _ = LoadRemoteBranchesAsync();
        Loaded += (_, _) => (BranchBox.IsEnabled ? BranchBox : RemoteBox).Focus();
        KeyDown += (_, e) =>
        {
            if (RemoteBox.IsDropDownOpen || BranchBox.IsDropDownOpen) return;
            if (e.Key == Key.Escape) _dialog.Cancel();
            else if (e.Key == Key.Enter && BranchBox.IsKeyboardFocusWithin) Confirm();
            else return;
            e.Handled = true;
        };
    }

    private void ChangeRemote()
    {
        if (_remote is not null) _drafts[_remote] = BranchBox.Text ?? "";
        _remote = RemoteBox.SelectedItem as string;
        BranchBox.IsEnabled = _remote is not null;
        UpdateSuggestions(_remote is null ? "" : _drafts.GetValueOrDefault(_remote, ""));
    }

    private void UpdateSuggestions(string draft)
    {
        var prefix = _remote + "/";
        BranchBox.SelectedIndex = -1;
        BranchBox.ItemsSource = _branches.Where(b => b.IsRemote && b.Name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(b => b.Name[prefix.Length..]).Where(GitClientDialogs.IsValidBranchName)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        BranchBox.Text = draft;
        Validate();
    }

    private async Task LoadRemoteBranchesAsync()
    {
        Loading.IsVisible = true;
        Failure.IsVisible = false;
        try
        {
            _branches = await _viewModel.ReadPushBranchesAsync();
            UpdateSuggestions(BranchBox.Text ?? "");
        }
        catch { Failure.IsVisible = true; }
        finally { Loading.IsVisible = false; }
    }

    private void Validate()
    {
        var name = BranchBox.Text?.Trim() ?? "";
        InvalidBranch.IsVisible = name.Length > 0 && !GitClientDialogs.IsValidBranchName(name);
        ConfirmButton.IsEnabled = _remote is not null && name.Length > 0 && !InvalidBranch.IsVisible;
    }

    private void Confirm()
    {
        Validate();
        if (ConfirmButton.IsEnabled && _remote is not null)
            _dialog.Close((_remote, BranchBox.Text!.Trim()));
    }

    private async void Retry_Click(object? sender, RoutedEventArgs e) => await LoadRemoteBranchesAsync();
    private void Confirm_Click(object? sender, RoutedEventArgs e) => Confirm();
    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();
}
