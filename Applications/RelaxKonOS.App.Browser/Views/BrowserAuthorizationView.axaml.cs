using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.App.Browser.Views;

public partial class BrowserAuthorizationView : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Action? close;
    private bool closing;

    public BrowserAuthorizationView() => InitializeComponent();

    public BrowserAuthorizationView(IBrowserUninstallAuthorization approval, Action closeDialog) : this()
    {
        var history = approval is HistoryUninstallAuthorization;
        LinuxOption.Text = history ? "--history-authorization" : "--bookmark-authorization";
        WindowsOption.Text = history ? "-HistoryAuthorization" : "-BookmarkAuthorization";
        close = closeDialog;
        Plan.Text = approval.PlanId;
        Deadline.Text = approval.ExpiresAt.ToLocalTime().ToString("T");
        Reveal.IsCheckedChanged += (_, _) =>
        {
            var visible = !closing && Reveal.IsChecked == true && approval.ExpiresAt > DateTimeOffset.UtcNow;
            Code.Text = visible ? approval.AuthorizationId : "";
            Code.IsVisible = visible;
        };
        timer.Tick += (_, _) =>
        {
            if (DateTimeOffset.UtcNow >= approval.ExpiresAt) CloseDialog();
        };
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            Reveal.IsChecked = false;
            Code.Text = "";
        };
    }

    private void RevokeClick(object? sender, RoutedEventArgs args) => CloseDialog();

    private void CloseDialog()
    {
        if (closing) return;
        closing = true;
        timer.Stop();
        Code.Text = "";
        close?.Invoke();
    }
}
