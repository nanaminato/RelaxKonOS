using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Views.Login;

internal sealed class LocalUninstallPreviewPanel : StackPanel, IDisposable
{
    private readonly UninstallPreviewCoordinator _preview;

    public LocalUninstallPreviewPanel(ServerHostSnapshotDto reviewed, CheckBox removeData, CheckBox keepGuardian,
        LoginLocalizationService localization, IUninstallEvidenceReader reader, Func<long, PreviewTargetBinding> bind)
    {
        _preview = new(reader);
        var text = new UninstallPreviewText(localization.Get);
        var read = new Button { Name = "CheckUninstallImpact", Margin = new Thickness(0, 0, 12, 0) };
        var cancel = new Button { Name = "CancelUninstallPreview", Content = text.Label("cancel") };
        var summary = LocalManagementLayout.Text("");
        summary.Name = "UninstallPreviewSummary";
        var steps = LocalManagementLayout.Text("", 13);
        var details = new Expander { Header = text.Label("details"), Content = steps };
        var actions = new WrapPanel();
        actions.Children.Add(read);
        actions.Children.Add(cancel);
        Spacing = 10;
        Children.Add(actions);
        Children.Add(summary);
        Children.Add(details);
        var generation = 0L;
        var selection = UninstallSelection.Local(ServerDataRetention.Retain);
        void Render()
        {
            var reading = _preview.Status == PreviewStatus.Reading;
            read.IsEnabled = !reading;
            read.Content = text.Label(_preview.Status == PreviewStatus.Idle ? "check" : "refresh");
            cancel.IsVisible = reading;
            AutomationProperties.SetName(read, (string)read.Content);
            AutomationProperties.SetName(cancel, text.Label("cancel"));
            var result = _preview.Result;
            details.IsVisible = result is not null;
            if (result is null) details.IsExpanded = false;
            summary.Text = result is null || reviewed.Mode is not { } mode ? text.Label(_preview.Status.ToString()) :
                text.Summary(result, mode, reviewed.InstallationId, selection);
            steps.Text = result is null ? "" : text.Details(result);
        }
        _preview.Changed += Render;
        removeData.IsCheckedChanged += (_, _) => _preview.Invalidate();
        keepGuardian.IsCheckedChanged += (_, _) => _preview.Invalidate();
        cancel.Click += (_, _) => _preview.Cancel();
        read.Click += async (_, _) =>
        {
            if (_preview.Status == PreviewStatus.Reading) return;
            selection = UninstallSelection.Local(removeData.IsChecked == true ? ServerDataRetention.Delete : ServerDataRetention.Retain)
                with { KeepGuardian = keepGuardian.IsChecked == true };
            try
            {
                var target = bind(++generation);
                await _preview.RefreshAsync(new(target, selection, generation));
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidDataException
                or System.Security.SecurityException or InvalidOperationException)
            {
                _preview.Invalidate();
                summary.Text = text.Label("Unavailable");
            }
        };
        Render();
    }

    public void Invalidate() => _preview.Invalidate();
    public void Dispose() => _preview.Dispose();
}
