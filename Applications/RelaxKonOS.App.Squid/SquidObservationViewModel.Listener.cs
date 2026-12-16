using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.App.Squid;

public sealed partial class SquidObservationViewModel
{
    private SquidListenerReview? review;
    private SquidListenerReport? report;
    private long draft;
    [ObservableProperty] private string desiredPort = "";

    private SquidDirectiveItem? Listener => snapshot?.Configuration?.Directives.Items
        .SingleOrDefault(item => item.Actions.Any(a => a.Action == "preview" && a.Availability == ActionAvailability.Allowed))?.Value;
    public bool ShowListener => !disposed && snapshot != null && client.CanPreview(snapshot) && Listener?.Port != null;
    public bool CanEnterPort => ShowListener && !busy;
    public string ListenerLocation => Listener is { } item ? $"{Format("location", item.Source, item.Line)} · http_port {item.Port}" : "";
    public string Difference => review == null ? "" : $"{review.PreviousPort} → {review.Intent.DesiredPort} · " +
        Label(review.Running ? "running_impact" : "stopped_impact");
    public string Validation => report == null ? "" : Label("validation." + report.Outcome);
    public bool HasReview => review != null;
    private int Port => int.TryParse(DesiredPort, NumberStyles.None, CultureInfo.InvariantCulture, out var port) &&
        port is >= 1024 and <= 65535 && DesiredPort == port.ToString(CultureInfo.InvariantCulture) ? port : 0;
    public string PortProblem => string.IsNullOrEmpty(DesiredPort) ? "" :
        Port == 0 ? Labels("squid.problem.listener.port.invalid") : Port == Listener?.Port ? Label("unchanged") : "";
    private bool CanPreview() => CanEnterPort && Port != 0 && Port != Listener?.Port;
    private bool CanValidate() => CanPreview() && review != null && report == null &&
        review.ExpiresAt > DateTimeOffset.UtcNow && review.Intent.DesiredPort == Port;

    partial void OnDesiredPortChanged(string value)
    {
        InvalidateDraft();
        if (!busy) problem = null;
        NotifyReview();
    }

    private void InvalidateDraft()
    {
        draft++;
        review = null;
        report = null;
    }

    private void NotifyReview()
    {
        OnPropertyChanged(string.Empty);
        RefreshCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        ValidateCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanPreview))]
    private Task PreviewAsync() => RunReviewAsync(false);

    [RelayCommand(CanExecute = nameof(CanValidate))]
    private Task ValidateAsync() => RunReviewAsync(true);

    private async Task RunReviewAsync(bool validate)
    {
        CheckScope();
        if (snapshot == null || !(validate ? CanValidate() : CanPreview())) return;
        var observed = snapshot;
        var approval = review;
        var port = Port;
        InvalidateDraft();
        var attempt = draft;
        busy = true;
        problem = null;
        NotifyReview();
        try
        {
            var result = validate ? await client.ValidateAsync(approval!, lifetime.Token) : null;
            var next = validate ? result!.Review : await client.PreviewAsync(observed, port, lifetime.Token);
            if (disposed || attempt != draft || !client.IsCurrent(observed)) return;
            if (next.ExpiresAt <= DateTimeOffset.UtcNow || next.Intent.DesiredPort != port ||
                next.PreviousPort != Listener?.Port || validate && next != approval)
            {
                problem = "squid.preview_stale";
                return;
            }
            review = next;
            report = result;
        }
        catch (UnauthorizedAccessException)
        {
            if (!disposed && attempt == draft)
            {
                snapshot = null;
                DesiredPort = "";
                problem = "squid.observe.denied";
            }
        }
        catch (Exception)
        {
            if (!disposed && attempt == draft) problem = "squid.preview_stale";
        }
        finally
        {
            busy = false;
            CheckScope();
            NotifyReview();
        }
    }
}
