using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.Imaging;

namespace RelaxKonOS.App.ImageViewer;

/// <summary>Loads remote bitmap and vector images for display.</summary>
public sealed partial class ImageViewerViewModel : ObservableObject, IDisposable
{
    private readonly ISystemLanguage _language;
    private readonly Func<string, CancellationToken, Task<byte[]?>>? _readFile;
    private readonly bool _isSshSession;
    private readonly Func<string, string?, string?>? _title;
    private CancellationTokenSource? _loadCts;
    private int _statusVersion;
    private long _selection;
    internal long BeginSelection() => ++_selection;
    internal bool IsSelected(long selection) => CanReadFiles && selection == _selection;
    internal Func<bool>? HasReadPermission { get; set; }
    private string _statusKey = "image_viewer.status.open_hint";
    private bool _disposed;
    private bool _expired;
    private IDisposable? _connectionObservation;
    internal enum ZoomMode { Manual, Fit, Width, Height }
    private ZoomMode _mode;
    internal ZoomMode Mode
    {
        get => _mode;
        private set => SetProperty(ref _mode, value);
    }
    private double _viewportWidth;
    private double _scrollableWidth;
    private double _scrollableHeight;
    private double _viewportHeight;

    public ImageViewerViewModel(ISystemLanguage language, Func<string, CancellationToken, Task<byte[]?>>? readFile,
        bool isSshSession = false, Func<string, string?, string?>? title = null)
    {
        _language = language;
        _readFile = readFile;
        _isSshSession = isSshSession;
        _title = title;
        _language.LanguageChanged += OnLanguageChanged;
    }

    [ObservableProperty] private IImage? _imageSource;
    [ObservableProperty] private string? _currentPath;
    [ObservableProperty] private int _pixelWidth;
    [ObservableProperty] private int _pixelHeight;
    [ObservableProperty] private double _zoomPercent = 100;
    [ObservableProperty] private double _displayWidth;
    [ObservableProperty] private double _displayHeight;
    [ObservableProperty] private bool _isLoading;

    public string ViewerTitle => _title?.Invoke(_language.CurrentLanguage, CurrentPath) ?? Text("image_viewer.title");
    public string DocumentName => string.IsNullOrWhiteSpace(CurrentPath) ? ViewerTitle : Path.GetFileName(CurrentPath);
    public string DimensionsText => PixelWidth > 0 ? Format("image_viewer.dimensions", PixelWidth, PixelHeight) : string.Empty;
    public string ImageFormatText => string.IsNullOrWhiteSpace(CurrentPath)
        ? string.Empty
        : Path.GetExtension(CurrentPath).TrimStart('.').ToUpperInvariant();
    public string SessionText => _isSshSession ? Text("image_viewer.session.ssh") : Text("image_viewer.session.server");
    private string? _retryPath;
    public string? RetryPath => _retryPath;
    public string? RetryFileName => Path.GetFileName(_retryPath);
    public string ShowPathText => Text("image_viewer.show_path");
    public string RetryText => Text("image_viewer.retry");
    internal bool IsPicking { get; private set; }
    public bool ShowRetry => CanReadFiles && !IsLoading && _retryPath is not null;
    public bool CanRetry => ShowRetry && !IsPicking;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => CanRetry ? OpenPathAsync(_retryPath!) : Task.CompletedTask;

    public string PermissionsText => Text("image_viewer.permissions");
    public bool NeedsPermission => OpenPermissionsAsync is not null &&
        _statusKey is "image_viewer.status.permission_denied" or "image_viewer.status.settings_failed";
    internal Func<Task>? OpenPermissionsAsync { get; set; }

    private bool CanShowPermissions => CanReadFiles && NeedsPermission && !IsPicking;

    [RelayCommand(CanExecute = nameof(CanShowPermissions))]
    private async Task ShowPermissionsAsync()
    {
        if (!CanShowPermissions) return;
        var version = _statusVersion;
        try
        {
            await OpenPermissionsAsync!();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception)
        {
            if (CanReadFiles && version == _statusVersion) SetStatus("image_viewer.status.settings_failed", _retryPath);
            return;
        }
        // Opening Settings does not confirm a grant. Only the next read can do that.
        if (CanReadFiles && version == _statusVersion) SetStatus("image_viewer.status.permission_denied", _retryPath);
    }

    public string OpenText => Text("image_viewer.open");
    public string ImageFilterText => Text("image_viewer.image_filter");
    public string ZoomLevelText => Text("image_viewer.zoom_level");
    public string ZoomInText => Text("image_viewer.zoom_in");
    public string ZoomOutText => Text("image_viewer.zoom_out");
    public string MoreText => Text("image_viewer.more");
    public string RotateRightText => Text("image_viewer.rotate_right");
    public string ResetRotationText => Text("image_viewer.reset_rotation");
    public string RotateLeftText => Text("image_viewer.rotate_left");
    public string FitWidthText => Text("image_viewer.fit_width");
    public string FitHeightText => Text("image_viewer.fit_height");
    public string FitText => Text("image_viewer.fit_to_view");
    public string ResetZoomText => Text("image_viewer.reset_zoom");
    public string ShortcutsText => Text("image_viewer.shortcuts");
    public string StatusText => _statusKey switch
    {
        "image_viewer.status.opened" => Format(_statusKey, SessionText, ImageFormatText),
        _ => Text(_statusKey),
    };
    public bool HasImage => ImageSource is not null;

    partial void OnCurrentPathChanged(string? value)
    {
        OnPropertyChanged(nameof(ViewerTitle));
        OnPropertyChanged(nameof(DocumentName));
        OnPropertyChanged(nameof(ImageFormatText));
    }
    partial void OnPixelWidthChanged(int value) => OnPropertyChanged(nameof(DimensionsText));
    partial void OnPixelHeightChanged(int value) => OnPropertyChanged(nameof(DimensionsText));
    public string ZoomText => ZoomPercent < 0.1 ? "<0.1%" : $"{ZoomPercent:0.#}%";

    partial void OnZoomPercentChanged(double value)
    {
        UpdateDisplaySize();
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(ToggleZoomText));
        ZoomInCommand.NotifyCanExecuteChanged();
        ZoomOutCommand.NotifyCanExecuteChanged();
    }

    partial void OnImageSourceChanged(IImage? value)
    {
        OnPropertyChanged(nameof(HasImage));
        ZoomInCommand.NotifyCanExecuteChanged();
        ZoomOutCommand.NotifyCanExecuteChanged();
        SelectZoomCommand.NotifyCanExecuteChanged();
        ResetZoomCommand.NotifyCanExecuteChanged();
        ToggleZoomCommand.NotifyCanExecuteChanged();
        FitToViewCommand.NotifyCanExecuteChanged();
        FitWidthCommand.NotifyCanExecuteChanged();
        FitHeightCommand.NotifyCanExecuteChanged();
        RotateRightCommand.NotifyCanExecuteChanged();
        RotateLeftCommand.NotifyCanExecuteChanged();
        ResetRotationCommand.NotifyCanExecuteChanged();
    }

    private bool CanZoomIn => HasImage && ZoomPercent < 400;
    private bool CanZoomOut => HasImage && ZoomPercent > 1;

    [RelayCommand(CanExecute = nameof(CanZoomIn))]
    private void ZoomIn() => SetManualZoom(ZoomPercent < 25 ? Math.Min(25, ZoomPercent * 2) : ZoomPercent + 25);

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    private void ZoomOut() => SetManualZoom(ZoomPercent <= 25 ? ZoomPercent / 2 : Math.Max(25, ZoomPercent - 25));

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void ResetZoom() => SetManualZoom(100);

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void SelectZoom(int percent) => SetManualZoom(percent);

    private int _rotation;
    public int Rotation
    {
        get => _rotation;
        private set
        {
            if (SetProperty(ref _rotation, value)) ResetRotationCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void RotateRight() => Rotate(90);

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void RotateLeft() => Rotate(270);

    private bool CanResetRotation => HasImage && Rotation != 0;

    [RelayCommand(CanExecute = nameof(CanResetRotation))]
    private void ResetRotation() => Rotate(360 - Rotation);

    private void Rotate(int degrees)
    {
        if (Mode == ZoomMode.Manual) ManualRotationStarting?.Invoke();
        Rotation = (Rotation + degrees) % 360;
        if (Mode != ZoomMode.Manual) ApplyFit(Mode);
        else ManualZoomChanged?.Invoke();
    }

    private bool IsActualSize => Mode == ZoomMode.Manual && ZoomPercent == 100;
    public string ToggleZoomText => $"{ZoomText} · {(IsActualSize ? FitText : ResetZoomText)}";

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void ToggleZoom()
    {
        if (IsActualSize) FitToView();
        else ResetZoom();
    }

    internal event Action? ManualRotationStarting;
    internal event Action? ManualZoomChanged;

    private void SetManualZoom(double percent)
    {
        Mode = ZoomMode.Manual;
        var next = Math.Clamp(percent, Math.Min(1, ZoomPercent), 400);
        if (next == ZoomPercent)
        {
            OnPropertyChanged(nameof(ToggleZoomText));
            return;
        }
        ZoomPercent = next;
        ManualZoomChanged?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void FitToView() => ApplyFit(ZoomMode.Fit);

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void FitWidth() => ApplyFit(ZoomMode.Width);

    [RelayCommand(CanExecute = nameof(HasImage))]
    private void FitHeight() => ApplyFit(ZoomMode.Height);

    private void ApplyFit(ZoomMode mode)
    {
        var wasActualSize = IsActualSize;
        Mode = mode;
        if (wasActualSize) OnPropertyChanged(nameof(ToggleZoomText));
        if (PixelWidth <= 0 || PixelHeight <= 0 || _viewportWidth <= 0 || _viewportHeight <= 0) return;

        // Match the canvas padding. Large images may need less than one percent to fit.
        var sideways = Rotation is 90 or 270;
        var availableWidth = mode == ZoomMode.Width ? _scrollableWidth : _viewportWidth;
        var availableHeight = mode == ZoomMode.Height ? _scrollableHeight : _viewportHeight;
        var byWidth = Math.Max(1, availableWidth - 72) / (sideways ? PixelHeight : PixelWidth);
        var byHeight = Math.Max(1, availableHeight - 72) / (sideways ? PixelWidth : PixelHeight);
        var scale = mode switch
        {
            ZoomMode.Width => byWidth,
            ZoomMode.Height => byHeight,
            _ => Math.Min(byWidth, byHeight)
        };
        ZoomPercent = Math.Min(scale * 100, 400);
    }

    public void SetViewportSize(double width, double height, double? scrollableWidth = null, double? scrollableHeight = null)
    {
        _scrollableWidth = scrollableWidth ?? width;
        _scrollableHeight = scrollableHeight ?? height;
        _viewportWidth = width;
        _viewportHeight = height;
        if (Mode != ZoomMode.Manual && HasImage) ApplyFit(Mode);
    }

    private Func<Task<string?>>? _requestImageAsync;
    internal Func<Task<string?>>? RequestImageAsync
    {
        get => _requestImageAsync;
        set
        {
            _requestImageAsync = value;
            OpenImageCommand.NotifyCanExecuteChanged();
        }
    }

    internal bool CanReadFiles => !_disposed && !_expired;
    private bool CanOpenImage => CanReadFiles && !IsLoading && !IsPicking && RequestImageAsync is not null;

    private void SetPicking(bool picking)
    {
        IsPicking = picking;
        OnPropertyChanged(nameof(IsPicking));
        OpenImageCommand.NotifyCanExecuteChanged();
        ShowPermissionsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRetry));
        RetryCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsLoadingChanged(bool value)
    {
        OpenImageCommand.NotifyCanExecuteChanged();
        NotifyRetry();
    }

    private void NotifyRetry()
    {
        OnPropertyChanged(nameof(RetryPath));
        OnPropertyChanged(nameof(RetryFileName));
        OnPropertyChanged(nameof(ShowRetry));
        OnPropertyChanged(nameof(CanRetry));
        RetryCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanOpenImage))]
    private async Task OpenImageAsync()
    {
        if (!CanOpenImage) return;
        var selection = BeginSelection();
        SetPicking(true);
        try
        {
            var path = await RequestImageAsync!();
            if (IsSelected(selection) && !string.IsNullOrWhiteSpace(path)) await OpenPathAsync(path);
        }
        catch (OperationCanceledException) { }
        catch (UnauthorizedAccessException)
        {
            if (!IsSelected(selection)) return;
            if (HasReadPermission?.Invoke() == false) ClearPreview();
            SetStatus("image_viewer.status.permission_denied");
        }
        catch (Exception)
        {
            if (IsSelected(selection)) SetStatus("image_viewer.status.open_failed");
        }
        finally { SetPicking(false); }
    }

    public async Task OpenPathAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!CanReadFiles || cancellationToken.IsCancellationRequested) return;
        var selection = BeginSelection();
        if (_readFile is null)
        {
            SetStatus("image_viewer.status.connect_before_open");
            return;
        }

        _loadCts?.Cancel();
        using var load = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loadCts = load;
        var ct = load.Token;
        IsLoading = true;
        SetStatus("image_viewer.status.loading");

        try
        {
            var bytes = await _readFile(path, ct);
            ct.ThrowIfCancellationRequested();
            if (!IsSelected(selection)) return;
            if (HasReadPermission?.Invoke() == false) throw new UnauthorizedAccessException();
            if (bytes is null)
            {
                SetStatus("image_viewer.status.file_missing");
                return;
            }

            var image = ImageDecoder.Load(path, bytes);
            if (ct.IsCancellationRequested || !IsSelected(selection))
            {
                (image as IDisposable)?.Dispose();
                return;
            }

            if (HasReadPermission?.Invoke() == false)
            {
                (image as IDisposable)?.Dispose();
                throw new UnauthorizedAccessException();
            }
            var previous = ImageSource;
            Rotation = 0;
            ImageSource = image;
            (previous as IDisposable)?.Dispose();
            CurrentPath = path;
            PixelWidth = image is Bitmap bitmap ? bitmap.PixelSize.Width : checked((int)Math.Ceiling(image.Size.Width));
            PixelHeight = image is Bitmap raster ? raster.PixelSize.Height : checked((int)Math.Ceiling(image.Size.Height));
            ZoomPercent = 100;
            FitToView();
            UpdateDisplaySize();
            SetStatus("image_viewer.status.opened");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A newer request or window close cancelled this load.
        }
        catch (UnauthorizedAccessException)
        {
            if (!ct.IsCancellationRequested && IsSelected(selection))
            {
                if (HasReadPermission?.Invoke() == false) ClearPreview();
                SetStatus("image_viewer.status.permission_denied", path);
            }
        }
        catch (ImageTooLargeException)
        {
            if (!ct.IsCancellationRequested) SetStatus("image_viewer.status.too_large");
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested) SetStatus("image_viewer.status.open_failed", path);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, load))
            {
                _loadCts = null;
                IsLoading = false;
            }
        }
    }

    internal void ObserveConnection(IExternalServerConnection connection) =>
        _connectionObservation = connection.ObserveInvalidation(ExpireConnection);

    private void ExpireConnection()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ExpireConnection);
            return;
        }
        if (_disposed || _expired) return;
        _expired = true;
        RequestImageAsync = null;
        OpenPermissionsAsync = null;
        _loadCts?.Cancel();
        IsLoading = false;
        ClearPreview();
        SetStatus("image_viewer.status.reopen");
    }

    private void ClearPreview()
    {
        ReleaseImage();
        CurrentPath = null;
        PixelWidth = PixelHeight = 0;
        DisplayWidth = DisplayHeight = 0;
    }

    private void ReleaseImage()
    {
        var image = ImageSource;
        Rotation = 0;
        ImageSource = null;
        (image as IDisposable)?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _retryPath = null;
        NotifyRetry();
        RequestImageAsync = null;
        OpenPermissionsAsync = null;
        _language.LanguageChanged -= OnLanguageChanged;
        _loadCts?.Cancel();
        _connectionObservation?.Dispose();
        ReleaseImage();
    }

    private string Text(string key) => ImageViewerText.Get(_language.CurrentLanguage, key);

    private string Format(string key, params object?[] arguments) => string.Format(CultureInfo.CurrentCulture, Text(key), arguments);

    private void SetStatus(string key, string? retryPath = null)
    {
        _retryPath = retryPath;
        NotifyRetry();
        _statusVersion++;
        _statusKey = key;
        OnPropertyChanged(nameof(NeedsPermission));
        ShowPermissionsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshText();
        else Dispatcher.UIThread.Post(RefreshText);
    }

    private void RefreshText()
    {
        if (_disposed) return;
        foreach (var property in new[] { nameof(ViewerTitle), nameof(DocumentName), nameof(DimensionsText), nameof(SessionText),
                     nameof(ShowPathText), nameof(RetryText), nameof(PermissionsText), nameof(OpenText), nameof(ImageFilterText), nameof(ZoomLevelText), nameof(ZoomInText), nameof(ZoomOutText), nameof(MoreText), nameof(RotateRightText), nameof(RotateLeftText), nameof(ResetRotationText), nameof(FitText), nameof(FitWidthText), nameof(FitHeightText), nameof(ResetZoomText),
                     nameof(ShortcutsText), nameof(ToggleZoomText), nameof(StatusText) })
            OnPropertyChanged(property);
    }

    private void UpdateDisplaySize()
    {
        DisplayWidth = PixelWidth * (ZoomPercent / 100d);
        DisplayHeight = PixelHeight * (ZoomPercent / 100d);
    }
}
