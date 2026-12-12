using Avalonia.Controls;
using Avalonia.Threading;
using Field = RelaxKonOS.UI.ServerInstallation.ServerInstallationWizardViewModel.Field;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace RelaxKonOS.UI.ServerInstallation;

public partial class ServerInstallationWizardView : UserControl
{
    private readonly ServerInstallationWizardViewModel _viewModel;
    private readonly ServerInstallationFilePicker _pickFile;
    private long _pickerVersion;

    public ServerInstallationWizardView(ServerInstallationWizardViewModel viewModel, ServerInstallationFilePicker pickFile)
    {
        _viewModel = viewModel;
        _pickFile = pickFile;
        InitializeComponent();
        DataContext = viewModel;
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.ValidationFailed += FocusInvalidField;
            viewModel.PropertyChanged += OnWizardChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _pickerVersion++;
            viewModel.ValidationFailed -= FocusInvalidField;
            viewModel.PropertyChanged -= OnWizardChanged;
        };
    }

    private void OnWizardChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(_viewModel.SelectedSource) or nameof(_viewModel.SelectedCertificateFormat)
            or nameof(_viewModel.SelectedCertificateMode) or nameof(_viewModel.StepIndex))
            _pickerVersion++;
        if (e.PropertyName == nameof(_viewModel.StepIndex)) StepScroll.ScrollToHome();
    }

    private void FocusInvalidField(Field field)
    {
        Control input = field switch
        {
            Field.Url => UrlInput,
            Field.Digest => DigestInput,
            Field.Port => PortInput,
            Field.Certificate => ChooseCertificateButton,
            Field.PrivateKey => ChoosePrivateKeyButton,
            _ => _viewModel.IsRemoteBundle ? ChooseServerBundleButton : ChooseBundleButton
        };
        Dispatcher.UIThread.Post(() =>
        {
            if (!input.IsEffectivelyVisible || !_viewModel.HasError) return;
            input.Focus();
            input.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private async void ChooseBundle_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null) return;
        var source = _viewModel.SelectedSource;
        var version = ++_pickerVersion;

        var selected = await _pickFile(topLevel.StorageProvider, new FilePickerOpenOptions
        {
            Title = _viewModel.ChooseBundleText,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(_viewModel.BundleFileTypeText) { Patterns = ["*.zip"] }]
        }, "ServerInstallationWizardView.axaml.0");
        var path = selected.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path) && CanAcceptSelection(topLevel, version) && _viewModel.SelectedSource == source)
            _viewModel.SetLocalBundle(path);
    }

    private async void ChooseCertificate_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null) return;
        var format = _viewModel.SelectedCertificateFormat;
        var version = ++_pickerVersion;
        var selected = await _pickFile(topLevel.StorageProvider, new FilePickerOpenOptions
        {
            Title = _viewModel.ChooseCertificateText,
            AllowMultiple = false,
            FileTypeFilter = _viewModel.IsPemCertificate
                ? [new FilePickerFileType("PEM certificate") { Patterns = ["*.pem", "*.crt", "*.cer"] }]
                : [new FilePickerFileType("PFX certificate") { Patterns = ["*.pfx", "*.p12"] }]
        }, "ServerInstallationWizardView.axaml.1");
        var path = selected.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path) && CanAcceptSelection(topLevel, version) && _viewModel.SelectedCertificateFormat == format)
            _viewModel.SetCertificate(path);
    }

    private async void ChoosePrivateKey_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null) return;
        var version = ++_pickerVersion;
        var selected = await _pickFile(topLevel.StorageProvider, new FilePickerOpenOptions
        {
            Title = _viewModel.ChoosePrivateKeyText,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PEM private key") { Patterns = ["*.key", "*.pem"] }]
        }, "ServerInstallationWizardView.axaml.2");
        var path = selected.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path) && CanAcceptSelection(topLevel, version) && _viewModel.IsPemCertificate)
            _viewModel.SetCertificatePrivateKey(path);
    }

    private bool CanAcceptSelection(TopLevel owner, long version)
        => version == _pickerVersion && !_viewModel.IsBusy && owner.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner);
}

public delegate Task<IReadOnlyList<IStorageFile>> ServerInstallationFilePicker(
    IStorageProvider storage, FilePickerOpenOptions options, string purpose);
