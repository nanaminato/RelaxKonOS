using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

internal static class UninstallPreviewCoordinatorChecks
{
    private sealed class Delayed : IUninstallEvidenceReader
    {
        internal readonly List<(TaskCompletionSource<UninstallEvidence> Task, CancellationToken Token)> Calls = [];
        public Task<UninstallEvidence> ReadAsync(PreviewTargetBinding target, CancellationToken ct)
        {
            var response = new TaskCompletionSource<UninstallEvidence>();
            Calls.Add((response, ct));
            return response.Task;
        }
    }

    public static async Task RunAsync()
    {
        var reader = new Delayed();
        using var view = new UninstallPreviewCoordinator(reader);
        var target = new PreviewTargetBinding(PreviewEntry.RemoteSsh, "private-host", 1, "private-user", "trust",
            ServerInstallMode.LinuxSystem, ServerInstallationId.NewId());
        var first = new UninstallPreviewRequest(target, new(ServerDataRetention.Retain, Removal.None, SelectionOrigin.Initial), 1);
        var second = first with { Target = target with { HostRef = "new-host", ConnectionGeneration = 2 }, Generation = 2 };
        var summary = ObservationSummary.Create(DateTimeOffset.UnixEpoch, [new("metadata", ObservationSourceStatus.Succeeded, [])]);
        UninstallEvidence Facts(PreviewTargetBinding binding) => new(binding, summary, binding.Mode, binding.InstallationId,
            Finding.Present, [], []);
        var old = view.RefreshAsync(first);
        var latest = view.RefreshAsync(second);
        Check(reader.Calls[0].Token.IsCancellationRequested && view.Status == PreviewStatus.Reading);
        reader.Calls[1].Task.SetResult(Facts(second.Target));
        await latest;
        var visible = view.Result;
        Check(visible is not null && view.Status == PreviewStatus.Partial);
        reader.Calls[0].Task.SetException(new IOException("private-host"));
        await old;
        Check(view.Result == visible);

        var stale = view.RefreshAsync(second);
        view.Invalidate();
        reader.Calls[2].Task.SetResult(Facts(second.Target));
        await stale;
        Check(view.Status == PreviewStatus.Stale && view.Result is null);
        for (var i = 0; i < 2; i++)
        {
            var waiting = view.RefreshAsync(first);
            view.Cancel();
            await waiting;
            Check(view.Status == PreviewStatus.Idle && view.Result is null && reader.Calls.Last().Token.IsCancellationRequested);
        }
        using var source = new CancellationTokenSource();
        var cancelled = view.RefreshAsync(first, source.Token);
        source.Cancel();
        await cancelled;
        Check(view.Status == PreviewStatus.Idle && view.Result is null);
        var denied = view.RefreshAsync(first);
        reader.Calls.Last().Task.SetException(new UnauthorizedAccessException("private-user"));
        await denied;
        Check(view.Status == PreviewStatus.Unavailable && view.Result!.Report.Issues.Any(i => i.Code == "uninstall.denied")
            && !System.Text.Json.JsonSerializer.Serialize(view.Result).Contains("private-", StringComparison.Ordinal));
        var closing = view.RefreshAsync(first);
        view.Dispose();
        await closing;
        Check(view.Status == PreviewStatus.Idle && view.Result is null);
        Console.WriteLine("PASS: Preview supersession, stale error, invalidation, cancellation, disposal and redaction.");
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Preview coordinator assertion failed at {line}.");
    }
}
