using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Input;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Explorer;

internal sealed class ExplorerWorkspaceView : UserControl
{
    private readonly IExplorerWindowPresentation _presentation;

    public ExplorerWorkspaceView(IExplorerWindowPresentation presentation)
    {
        _presentation = presentation;
        Content = presentation.Browser;
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
            if (kind is PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)
                e.Handled = NavigateHistory(kind == PointerUpdateKind.XButton2Pressed);
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.BrowserBack or Key.BrowserForward)
                e.Handled = NavigateHistory(e.Key == Key.BrowserForward);
        }, RoutingStrategies.Tunnel);
    }

    private bool NavigateHistory(bool forward)
    {
        if (_presentation.IsCloudStorageOpen || _presentation.IsTextEditing || _presentation.IsBusy) return false;
        var command = forward ? _presentation.GoForward : _presentation.GoBack;
        if (!command.CanExecute(null)) return false;
        command.Execute(null);
        return true;
    }

    public void Attach(ManagedWindow window)
    {
        _presentation.AttachHeader(window);
        window.KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object? sender, RemoteKeyEventArgs e)
    {
        if (_presentation.IsCloudStorageOpen) return;
        if (!e.Handled && !e.IsRepeat)
        {
            if (WindowShortcut.TryExecute(e, RemoteKey.Letter('T'), RemoteKeyModifiers.Control, _presentation.NewTab)
                || WindowShortcut.TryExecute(e, RemoteKey.Letter('W'), RemoteKeyModifiers.Control, _presentation.CloseTab)) return;
            if (e.Key == new RemoteKey("Tab") && (e.Modifiers == RemoteKeyModifiers.Control
                || e.Modifiers == (RemoteKeyModifiers.Control | RemoteKeyModifiers.Shift)))
            {
                _ = _presentation.CycleTabAsync(e.Modifiers.HasFlag(RemoteKeyModifiers.Shift) ? -1 : 1);
                e.Handled = true;
                return;
            }
        }
        if ((e.Key == RemoteKey.Letter('L') && e.Modifiers == RemoteKeyModifiers.Control)
            || (e.Key == RemoteKey.Letter('D') && e.Modifiers == RemoteKeyModifiers.Alt))
        {
            _presentation.FocusAddress();
            e.Handled = true;
            return;
        }

        if (e.Key == RemoteKey.Letter('F') && e.Modifiers == RemoteKeyModifiers.Control)
        {
            _presentation.FocusSearch();
            e.Handled = true;
            return;
        }
        // Text editing owns Delete / clipboard shortcuts; never mutate remote files here.
        if (_presentation.IsTextEditing || _presentation.IsBusy) return;

        _ = WindowShortcut.TryExecute(e, RemoteKey.Left, RemoteKeyModifiers.Alt, _presentation.GoBack)
            || WindowShortcut.TryExecute(e, RemoteKey.Right, RemoteKeyModifiers.Alt, _presentation.GoForward)
            || WindowShortcut.TryExecute(e, RemoteKey.Up, RemoteKeyModifiers.Alt, _presentation.GoUp)
            || WindowShortcut.TryExecute(e, new RemoteKey("F5"), RemoteKeyModifiers.None, _presentation.Refresh)
            || WindowShortcut.TryExecute(e, RemoteKey.Letter('N'), RemoteKeyModifiers.Control | RemoteKeyModifiers.Shift, _presentation.NewFolder)
            || WindowShortcut.TryExecute(e, new RemoteKey("F2"), RemoteKeyModifiers.None, _presentation.Rename)
            || WindowShortcut.TryExecute(e, RemoteKey.Delete, RemoteKeyModifiers.None, _presentation.Delete)
            || WindowShortcut.TryExecute(e, RemoteKey.Letter('C'), RemoteKeyModifiers.Control, _presentation.Copy)
            || WindowShortcut.TryExecute(e, RemoteKey.Letter('X'), RemoteKeyModifiers.Control, _presentation.Cut)
            || WindowShortcut.TryExecute(e, RemoteKey.Letter('V'), RemoteKeyModifiers.Control, _presentation.Paste);
    }
}
