using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.Client.Localization;

namespace RelaxKonOS.Client.Apps.Explorer.Dialogs;

public partial class DeleteConfirmationView : UserControl
{
    public DeleteConfirmationView(IReadOnlyList<string> paths, Action<bool> complete)
    {
        InitializeComponent();
        Warning.Text = LocalizedText.Format("explorer.batch.delete_confirm", paths.Count);
        Paths.ItemsSource = paths;
        Delete.IsEnabled = paths.Count > 0;
        Loaded += (_, _) => Cancel.Focus(NavigationMethod.Tab);
        var answered = false;
        void Finish(bool accepted)
        {
            if (answered || accepted && !Delete.IsEnabled) return;
            answered = true;
            complete(accepted);
        }
        Cancel.Click += (_, _) => Finish(false);
        Delete.Click += (_, _) => Finish(true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Escape: Finish(false); break;
                case Key.PageDown: PathScroll.PageDown(); break;
                case Key.PageUp: PathScroll.PageUp(); break;
                case Key.Home: PathScroll.ScrollToHome(); break;
                case Key.End: PathScroll.ScrollToEnd(); break;
                default: return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
}
