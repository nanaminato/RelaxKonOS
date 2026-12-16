using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

internal enum PreviewStatus { Idle, Reading, Ready, Partial, Unavailable, Stale }
internal sealed record UninstallPreviewResult(Guid PreviewId, string InputDigest, DateTimeOffset ObservedAtUtc,
    string RuleId, UninstallReport Report);

// One instance per dialog. Like ObservationRequestCoordinator, all calls and callbacks belong to the UI dispatcher.
internal sealed class UninstallPreviewCoordinator(IUninstallEvidenceReader reader, TimeProvider? clock = null) : IDisposable
{
    private readonly ObservationRequestCoordinator _requests = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long _revision;
    public PreviewStatus Status { get; private set; }
    public UninstallPreviewResult? Result { get; private set; }
    public event Action? Changed;

    public void Invalidate()
    {
        _revision++;
        _requests.Invalidate();
        Publish(PreviewStatus.Stale, null);
    }

    public void Cancel()
    {
        _revision++;
        _requests.Invalidate();
        Publish(PreviewStatus.Idle, null);
    }

    public async Task RefreshAsync(UninstallPreviewRequest request, CancellationToken ct = default)
    {
        using var ticket = _requests.Begin("uninstall", ct);
        var revision = ++_revision;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ticket.Token, deadline.Token);
        try
        {
            Publish(PreviewStatus.Reading, null);
            ticket.Token.ThrowIfCancellationRequested();
            UninstallEvidence evidence;
            try
            {
                evidence = await reader.ReadAsync(request.Target, linked.Token).WaitAsync(linked.Token);
                linked.Token.ThrowIfCancellationRequested();
                evidence.Observation.OnDeserialized();
            }
            catch (Exception error) when (error is not OutOfMemoryException && ticket.IsCurrent)
            {
                var code = deadline.IsCancellationRequested || error is TimeoutException ? "uninstall.timeout"
                    : error is UnauthorizedAccessException ? "uninstall.denied"
                    : error is JsonException or InvalidDataException ? "uninstall.invalid"
                    : "uninstall.read.failed";
                var summary = ObservationSummary.Create(_clock.GetUtcNow(),
                    [new("preview", ObservationSourceStatus.Failed, [new("preview", code, true)])]);
                evidence = new(request.Target, summary, null, null, Finding.Unknown, [], []);
            }
            if (!ticket.IsCurrent || revision != _revision) return;
            var target = request.Target;
            var rules = UninstallRules.Resolve(target.Entry, target.Mode, evidence.LauncherHash, evidence.EngineHash, evidence.Source);
            var report = UninstallImpactEvaluator.Evaluate(request, evidence);
            var status = report.Coverage switch
            {
                ObservationOutcome.Complete => PreviewStatus.Ready,
                ObservationOutcome.Partial => PreviewStatus.Partial,
                _ => PreviewStatus.Unavailable
            };
            var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
            if (ticket.IsCurrent && revision == _revision)
                Publish(status, new(Guid.NewGuid(), digest, evidence.Observation.ObservedAtUtc, rules.Id, report));
        }
        catch (Exception error) when (!ticket.IsCurrent && error is not OutOfMemoryException)
        {
            // A previous target's error is no longer relevant to this view.
        }
        finally
        {
            if (revision == _revision && !ticket.IsCurrent && Status == PreviewStatus.Reading)
                Publish(PreviewStatus.Idle, null);
        }
    }

    private void Publish(PreviewStatus status, UninstallPreviewResult? result)
    {
        Status = status;
        Result = result;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _revision++;
        _requests.Dispose();
        Changed = null;
        Result = null;
        Status = PreviewStatus.Idle;
    }
}
