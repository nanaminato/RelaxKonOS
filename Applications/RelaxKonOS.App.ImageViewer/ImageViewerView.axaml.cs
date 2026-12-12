using Avalonia.Controls;
using Avalonia.Media.Imaging;
using RelaxKonOS.Core.Input;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ImageViewer;

public partial class ImageViewerView : UserControl
{
    private static readonly Lazy<Bitmap> Icon = new(() =>
    {
        using var stream = typeof(ImageViewerView).Assembly.GetManifestResourceStream("ImageViewer.Icon.png")!;
        return new Bitmap(stream);
    });

    public void AttachWindow(ManagedWindow window)
    {
        if (DataContext is not ImageViewerViewModel viewModel)
            throw new InvalidOperationException("The image viewer requires an ImageViewerViewModel.");

        Header.DataContext = viewModel;
        Header.Attach(window, HeaderActions);
        window.Title = viewModel.ViewerTitle;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ImageViewerViewModel.ViewerTitle)) window.Title = viewModel.ViewerTitle;
        };
        window.KeyDown += (_, e) =>
        {
            if (!e.Handled && e.Modifiers == RemoteKeyModifiers.None && viewModel.HasImage)
            {
                var offset = ImageViewport.Offset;
                if (e.Key == RemoteKey.Left) ImageViewport.LineLeft();
                else if (e.Key == RemoteKey.Right) ImageViewport.LineRight();
                else if (e.Key == RemoteKey.Up) ImageViewport.LineUp();
                else if (e.Key == RemoteKey.Down) ImageViewport.LineDown();
                if (ImageViewport.Offset != offset)
                {
                    e.Handled = true;
                    return;
                }
            }
            switch (e.Modifiers)
            {
                case RemoteKeyModifiers.Control when e.Key == RemoteKey.Letter('O'):
                    WindowShortcut.TryExecute(e, e.Key, RemoteKeyModifiers.Control, viewModel.OpenImageCommand);
                    break;
                case RemoteKeyModifiers.Control | RemoteKeyModifiers.Shift when e.Key.Value == "OemPlus":
                case RemoteKeyModifiers.Control when e.Key.Value is "Add" or "OemPlus":
                    WindowShortcut.TryExecute(e, e.Key, e.Modifiers, viewModel.ZoomInCommand);
                    break;
                case RemoteKeyModifiers.Control when e.Key.Value is "Subtract" or "OemMinus":
                    WindowShortcut.TryExecute(e, e.Key, RemoteKeyModifiers.Control, viewModel.ZoomOutCommand);
                    break;
                default:
                {
                    if (e.Key == RemoteKey.Letter('F'))
                        WindowShortcut.TryExecute(e, RemoteKey.Letter('F'), RemoteKeyModifiers.None, viewModel.FitToViewCommand);
                    else
                        WindowShortcut.TryExecute(e, RemoteKey.Digit(0), RemoteKeyModifiers.Control, viewModel.ResetZoomCommand);
                    break;
                }
            }
        };
    }

    public ImageViewerView()
    {
        InitializeComponent();
        Header.IconSource = Icon.Value;
        SizeChanged += (_, e) =>
        {
            ZoomLabel.IsVisible = e.NewSize.Width >= 600;
            CompactZoomLabel.IsVisible = !ZoomLabel.IsVisible;
            ShortcutHint.IsVisible = e.NewSize.Width >= 640;
        };
        ImageViewport.SizeChanged += (_, _) => ReportViewportSize();
        AttachedToVisualTree += (_, _) => ReportViewportSize();
    }

    private void ReportViewportSize()
    {
        EmptyHint.MaxWidth = Math.Max(80, ImageViewport.Bounds.Width - 72);
        if (DataContext is ImageViewerViewModel viewModel)
            viewModel.SetViewportSize(ImageViewport.Bounds.Width, ImageViewport.Bounds.Height);
    }
}
