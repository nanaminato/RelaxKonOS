using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RelaxKonOS.Client.ViewModels.Login;
using System.ComponentModel;
using RelaxKonOS.Client.Services.Auth;

namespace RelaxKonOS.Client.Views.Login;

public partial class LoginView : UserControl
{
    private LoginViewModel? _viewModel;
    private int? _passwordCaret;
    private bool _hostKeyDialogOpen;
    private bool _certificateDialogOpen;

    public LoginView()
    {
        InitializeComponent();
        DataContextChanged += LoginView_DataContextChanged;
        SizeChanged += (_, args) => ArrangeForm(args.NewSize.Width < 540);
        void AdvanceFromAddress(object? sender, KeyEventArgs args)
        {
            if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None ||
                sender is ComboBox { IsDropDownOpen: true } || AccountInput.IsReadOnly ||
                !AccountInput.IsEffectivelyVisible || !AccountInput.IsEffectivelyEnabled) return;
            args.Handled = AccountInput.Focus(NavigationMethod.Tab);
        }
        ServerAddressInput.KeyDown += AdvanceFromAddress;
        SshAddress.AddHandler(KeyDownEvent, AdvanceFromAddress, RoutingStrategies.Tunnel);
        AccountInput.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None ||
                !PasswordInput.IsEffectivelyVisible || !PasswordInput.IsEffectivelyEnabled) return;
            args.Handled = PasswordInput.Focus(NavigationMethod.Tab);
        };
        PasswordInput.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None ||
                _viewModel is not { } model || !model.ConnectCommand.CanExecute(null)) return;
            args.Handled = true;
            _passwordCaret = PasswordInput.CaretIndex;
            model.ConnectCommand.Execute(null);
            if (!model.ConnectCommand.IsRunning) _passwordCaret = null;
        };
        CancelConnection.PropertyChanged += TrackCancellation;
        CancelDeviceSignIn.PropertyChanged += TrackCancellation;
        void TrackCancellation(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property != IsVisibleProperty || _viewModel is not { } model) return;
            if (sender is not Button cancel) return;
            var device = cancel == CancelDeviceSignIn;
            var command = device ? model.ConnectOwnerDeviceCommand : model.ConnectCommand;
            var running = cancel.IsVisible;
            var caret = _passwordCaret;
            if (!running) _passwordCaret = null;
            Dispatcher.UIThread.Post(() =>
            {
                if (_viewModel != model || running != command.IsRunning ||
                    !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } top) return;
                if (running) cancel.Focus(NavigationMethod.Tab);
                else
                {
                    if (top.FocusManager?.GetFocusedElement() is { } focused && focused != cancel) return;
                    if (caret is int position && PasswordInput.Focus(NavigationMethod.Directional))
                        PasswordInput.CaretIndex = Math.Min(position, PasswordInput.Text?.Length ?? 0);
                    else (device ? DeviceSignIn : ConnectButton).Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Input);
        }
        KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None || _viewModel is not { } model) return;
            var command = model.ConnectOwnerDeviceCommand.IsRunning ? model.ConnectOwnerDeviceCommand : model.ConnectCommand;
            if (!command.CanBeCanceled) return;
            command.Cancel();
            args.Handled = true;
        };
    }

    private bool? _compact;

    private void ArrangeForm(bool compact)
    {
        if (_compact == compact) return;
        _compact = compact;
        Brand.Margin = compact ? new Thickness(16, 12, 16, 6) : new Thickness(28, 22, 28, 16);
        Form.Margin = compact ? new Thickness(16, 8, 16, 12) : new Thickness(28, 12, 28, 18);
        Footer.Padding = compact ? new Thickness(16, 10) : new Thickness(28, 14);
        Feedback.MaxHeight = compact ? 68 : 92;
        foreach (var row in new[] { ModeRow, LanguageRow, AddressRow, AccountRow, PasswordRow, BootstrapRow, DeviceRow })
        {
            row.RowDefinitions = new RowDefinitions(compact ? "Auto,Auto" : "Auto");
            var label = row.Children[0];
            Grid.SetColumnSpan(label, compact ? row.ColumnDefinitions.Count : 1);
            label.Margin = compact ? new Thickness(0, 0, 0, 5) : new Thickness(0, 7, 12, 0);
            foreach (var input in row.Children.Skip(1))
            {
                Grid.SetRow(input, compact ? 1 : 0);
                if (row == BootstrapRow || row == DeviceRow)
                {
                    Grid.SetColumn(input, compact ? 0 : 1);
                    Grid.SetColumnSpan(input, compact ? 2 : 1);
                }
            }
        }
    }

    private void LoginView_DataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= LoginViewModel_PropertyChanged;
            _viewModel.AcceptOwnerDevicePairingCommand.PropertyChanged -= PairingStateChanged;
            _viewModel.ConfirmServerCertificateAsync = null;
            _viewModel.ConfirmTunnelHostKeyAsync = null;
            _viewModel.ShowLocalInstallationAsync = null;
        }
        _passwordCaret = null;
        _viewModel = DataContext as LoginViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += LoginViewModel_PropertyChanged;
            _viewModel.AcceptOwnerDevicePairingCommand.PropertyChanged += PairingStateChanged;
            var viewModel = _viewModel;
            viewModel.ShowLocalInstallationAsync = ShowLocalInstallationAsync;
            viewModel.ConfirmServerCertificateAsync = review => ShowCertificateDialogAsync(viewModel, review);
            viewModel.ConfirmTunnelHostKeyAsync = async (rejected, previous) =>
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return false;
                return await new SshHostKeyDialog(viewModel.HostKeyDialogTitle,
                    viewModel.DescribeHostKey(rejected.Observation),
                    viewModel.ObservedFingerprintLabel, rejected.Observation.GroupedFingerprint,
                    viewModel.PinnedFingerprintLabel, previous ?? "",
                    "", viewModel.ConfirmHostKeyText, viewModel.CancelText).ShowDialog<bool>(owner);
            };
        }
    }

    private async Task<string?> ShowLocalInstallationAsync()
    {
        if (!OperatingSystem.IsWindows() || TopLevel.GetTopLevel(this) is not Window owner) return null;
        return await new LocalServerInstallationWindow().ShowDialog<string?>(owner);
    }

    private async Task<bool> ShowCertificateDialogAsync(LoginViewModel viewModel, ServerCertificateReview review)
    {
        if (_certificateDialogOpen || TopLevel.GetTopLevel(this) is not Window owner) return false;
        _certificateDialogOpen = true;
        try
        {
            return await new SshHostKeyDialog(viewModel.CertificateDialogTitle, viewModel.CertificateReviewText(review),
                viewModel.CertificateFingerprintLabel, review.Fingerprint, viewModel.PreviousCertificateFingerprintLabel,
                review.PreviousFingerprint ?? string.Empty, string.Empty, viewModel.TrustCertificateText,
                viewModel.CancelText).ShowDialog<bool>(owner);
        }
        finally { _certificateDialogOpen = false; }
    }

    private void PairingStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is not { } model || e.PropertyName != nameof(model.AcceptOwnerDevicePairingCommand.IsRunning)
            || model.AcceptOwnerDevicePairingCommand.IsRunning || !model.HasError) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel != model || model.IsConnecting || !model.HasError ||
                !PairingCodeInput.IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } top) return;
            if (top.FocusManager?.GetFocusedElement() is { } focused && focused != PairDevice) return;
            var input = DevicePassphrase.IsEffectivelyVisible && string.IsNullOrEmpty(DevicePassphrase.Text)
                ? DevicePassphrase : PairingCodeInput;
            input.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Input);
    }

    private void LoginViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LoginViewModel.ErrorMessage) or nameof(LoginViewModel.StatusMessage))
            Feedback.Offset = default;
        if (e.PropertyName == nameof(LoginViewModel.NeedsHostKeyConfirmation) &&
            _viewModel is { NeedsHostKeyConfirmation: true })
            _ = ShowHostKeyDialogAsync(_viewModel);
    }

    private async Task ShowHostKeyDialogAsync(LoginViewModel viewModel)
    {
        if (_hostKeyDialogOpen || TopLevel.GetTopLevel(this) is not Window owner) return;
        var pending = viewModel.PendingHostKey;
        if (pending is null) return;
        _hostKeyDialogOpen = true;
        try
        {
            var accepted = await new SshHostKeyDialog(
                viewModel.HostKeyDialogTitle, viewModel.HostKeyMessage,
                viewModel.ObservedFingerprintLabel, viewModel.HostKeyFingerprint,
                viewModel.PinnedFingerprintLabel, viewModel.PreviousHostKeyFingerprint,
                viewModel.PreviousHostKeyConfirmedText,
                viewModel.ConfirmHostKeyText, viewModel.CancelText).ShowDialog<bool>(owner);
            if (_viewModel != viewModel || !ReferenceEquals(pending, viewModel.PendingHostKey)) return;
            if (accepted) await viewModel.ConfirmHostKeyFromDialogAsync();
            else viewModel.CancelHostKeyConfirmation();
        }
        finally
        {
            _hostKeyDialogOpen = false;
            if (_viewModel is { NeedsHostKeyConfirmation: true } current &&
                !ReferenceEquals(current.PendingHostKey, pending))
                _ = ShowHostKeyDialogAsync(current);
        }
    }

    private async void ServerAddress_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel viewModel && !viewModel.IsConnecting)
            await viewModel.DiscoverServerEndpointAsync();
    }

    private void RelaxLogin_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel login) login.UseSshLogin = false;
    }

    private void SshLogin_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel login) login.UseSshLogin = true;
    }
}
