using RelaxKonOS.App.Certificates;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Certificates.Views;

public partial class SelfSignedCertificateDialogView : UserControl
{
    private readonly CertificateManagerViewModel _viewModel;
    private readonly ModalDialog<bool> _dialog;

    public SelfSignedCertificateDialogView(CertificateManagerViewModel viewModel, ModalDialog<bool> dialog,
        Action<ModalDialog<bool>, Func<bool>, Func<bool>> attachDraftGuard)
    {
        _viewModel = viewModel;
        _dialog = dialog;
        InitializeComponent();
        CertificateEditorLayout.Attach(this, DomainInput, Options, SecondOption, viewModel, name => name switch
        {
            nameof(viewModel.SelfSignedDomains) => DomainInput,
            nameof(viewModel.SelectedKeyAlgorithm) => AlgorithmInput,
            nameof(viewModel.SelfSignedValidityDays) => ValidityInput,
            _ => null
        });
        DataContext = viewModel;
        viewModel.EditorStatus = default;
        var initial = (viewModel.SelfSignedDomains, viewModel.SelfSignedValidityDays, viewModel.SelectedKeyAlgorithm);
        attachDraftGuard(dialog, () => !viewModel.CanEditCertificateDraft,
            () => initial != (viewModel.SelfSignedDomains, viewModel.SelfSignedValidityDays, viewModel.SelectedKeyAlgorithm));
        var canDiscard = dialog.CanCancelAsync;
        dialog.CanCancelAsync = async () =>
        {
            if (canDiscard is not null && !await canDiscard()) return false;
            if (!viewModel.CanEditCertificateDraft) return false;
            viewModel.EditorStatus = default;
            (viewModel.SelfSignedDomains, viewModel.SelfSignedValidityDays, viewModel.SelectedKeyAlgorithm) = initial;
            return true;
        };
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => _dialog.Cancel();

    private async void Create_Click(object? sender, RoutedEventArgs e)
    {
        if (!await _viewModel.TryCreateSelfSignedCertificateAsync()) return;
        _viewModel.SelfSignedDomains = string.Empty;
        _dialog.Close(true);
    }
}
