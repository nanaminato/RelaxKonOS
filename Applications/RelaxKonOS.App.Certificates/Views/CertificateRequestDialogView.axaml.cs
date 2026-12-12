using RelaxKonOS.App.Certificates;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Certificates.Views;

public partial class CertificateRequestDialogView : UserControl
{
    private readonly CertificateManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;

    public CertificateRequestDialogView(CertificateManagerViewModel viewModel, ModalDialog<bool> dialog,
        Action<ModalDialog<bool>, Func<bool>, Func<bool>> attachDraftGuard)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.EditorStatus = default;
        var initial = (viewModel.Domains, viewModel.ContactEmail, viewModel.SelectedChallengeType,
            viewModel.SelectedKeyAlgorithm, viewModel.AcceptedTerms, viewModel.PublicReachabilityConfirmed);
        attachDraftGuard(dialog, () => !viewModel.CanEditCertificateDraft,
            () => initial != (viewModel.Domains, viewModel.ContactEmail, viewModel.SelectedChallengeType,
                viewModel.SelectedKeyAlgorithm, viewModel.AcceptedTerms, viewModel.PublicReachabilityConfirmed));
        var canDiscard = dialog.CanCancelAsync;
        dialog.CanCancelAsync = async () =>
        {
            if (canDiscard is not null && !await canDiscard()) return false;
            if (!viewModel.CanEditCertificateDraft) return false;
            viewModel.ResetPreflight();
            (viewModel.Domains, viewModel.ContactEmail, viewModel.SelectedChallengeType,
             viewModel.SelectedKeyAlgorithm, viewModel.AcceptedTerms, viewModel.PublicReachabilityConfirmed) = initial;
            return true;
        };
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();

    private async void Request_Click(object? sender, RoutedEventArgs e)
    {
        if (!await _viewModel.TryRequestCertificateAsync()) return;
        _viewModel.Domains = string.Empty;
        _viewModel.AcceptedTerms = false;
        _dialog.Close(true);
    }
}
