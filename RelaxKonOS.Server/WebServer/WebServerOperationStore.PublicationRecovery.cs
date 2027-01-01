using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer;

// Only the operation-scoped stage holds the proposed records. The protected
// checkpoint binds it to the verified graph, old files and the required reload evidence.
internal sealed record PublicationUndo(string? CandidateConfig, int? OriginalIndex = null);
internal sealed record PublicationCheckpoint(string SiteId, bool UpdateBinding,
    string? Previous, string Candidate, string Revision,
    [property: System.Text.Json.Serialization.JsonRequired] bool TrackedReload, string? PreviousConfig, PublicationUndo? Undo = null,
    [property: System.Text.Json.Serialization.JsonRequired] bool WindowsReloadPending = false);

internal sealed partial class WebServerOperationStore
{
    private IDataProtector PublicationProtector(PersistedOperation item) =>
        (_publicationKeys ?? throw new InvalidOperationException()).CreateProtector(
            "RelaxKonOS.Nginx.Publication.v1", item.InstanceId, item.OperationId.ToString("N"),
            item.Actor!, item.Publication!.Withdrawn ? "withdraw" : "publish");

    private PublicationCheckpoint ReadPublicationCheckpoint(PersistedOperation item) =>
        JsonSerializer.Deserialize<PublicationCheckpoint>(
            PublicationProtector(item).Unprotect(item.PublicationCheckpoint!), Json)
            ?? throw new InvalidDataException();

    private async Task SchedulePublicationRetirementAsync(Guid id)
    {
        // Never retire a Helper receipt until the public outcome is durable.
        // The existing startup scan owns any retry interrupted by shutdown.
        using var work = await AdmitPublicationAsync(CancellationToken.None);
        work.Run(token => RetireNativeReceiptsAsync([id], token));
    }

    internal async Task PreparePublicationAsync(Guid id, PublicationCheckpoint checkpoint, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            var item = _operations[id];
            if (item.Publication is not { Outcome: "inProgress" } ||
                checkpoint.WindowsReloadPending && (checkpoint.TrackedReload || checkpoint.Undo != null ||
                    item.PublicationCheckpoint == null) ||
                checkpoint.Undo != null && (checkpoint.TrackedReload ||
                    item.Publication.Withdrawn != (checkpoint.Undo.CandidateConfig == null)))
                throw new InvalidDataException();
            if (item.PublicationCheckpoint != null)
            {
                // Replace the pre-dispatch rollback proof atomically. Once a
                // reload could have escaped, a rollback is never inferred.
                var before = ReadPublicationCheckpoint(item);
                if (before.WindowsReloadPending)
                {
                    // Only a successful reply can seal this exact graph. Never
                    // re-arm rollback after the Helper could have seen a reload.
                    if (before with { WindowsReloadPending = false } != checkpoint)
                        throw new InvalidDataException();
                }
                else if (before.Undo == null || checkpoint.Undo != null ||
                    before with { Undo = null, Revision = checkpoint.Revision, TrackedReload = checkpoint.TrackedReload,
                        WindowsReloadPending = checkpoint.WindowsReloadPending } != checkpoint)
                    throw new InvalidDataException();
            }
            var prepared = item with { PublicationCheckpoint = PublicationProtector(item).Protect(
                JsonSerializer.Serialize(checkpoint, Json)) };
            if (!ValidPublication(prepared)) throw new InvalidDataException();
            await PersistSiteAsync(prepared);
        }
        finally { _gate.Release(); }
    }

    internal async Task RecoverPublicationsAsync(
        Func<string, Guid, bool, PublicationCheckpoint, CancellationToken, Task<NginxPublicationResult?>> reconcile,
        CancellationToken ct)
    {
        PersistedOperation[] pending;
        await _gate.WaitAsync(ct);
        try
        {
            // A failed ledger load already retained its recovery lease. Do
            // not reopen admission or turn that module failure into a Core
            // startup failure in the next hosted service.
            if (!_ready) return;
            pending = _operations.Values.Where(item => item.Publication is { Outcome: "unconfirmed" }
                && item.PublicationCheckpoint != null).ToArray();
        }
        finally { _gate.Release(); }

        if (pending.Length == 0) return;
        using var work = await AdmitPublicationAsync(ct);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, work.Token);
        try
        {
            await ReconcilePendingPublicationsAsync(pending, reconcile, linked.Token);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            await _gate.WaitAsync(CancellationToken.None);
            try { _ready = false; }
            finally { _gate.Release(); }
            work.QuarantineStartupFailure(error);
            _logger.LogError(error, "Nginx publication recovery failed. Web-server operation admission remains closed.");
        }
    }

    private async Task ReconcilePendingPublicationsAsync(PersistedOperation[] pending,
        Func<string, Guid, bool, PublicationCheckpoint, CancellationToken, Task<NginxPublicationResult?>> reconcile,
        CancellationToken ct)
    {
        foreach (var item in pending)
        {
            ct.ThrowIfCancellationRequested();
            NginxPublicationResult? result;
            PublicationCheckpoint checkpoint;
            try
            {
                checkpoint = ReadPublicationCheckpoint(item);
                var verifyWindowsReload = checkpoint.WindowsReloadPending;
                if (verifyWindowsReload)
                {
                    if (!OperatingSystem.IsWindows() || _nativeOperations == null ||
                        !await NginxWebServerManager.WindowsReloadAsync(_nativeOperations, item.OperationId, query: true, ct))
                        continue;
                    // Recovery still validates the frozen metadata and complete candidate graph.
                    // Leave the persisted barrier in place until the final ledger commit.
                    checkpoint = checkpoint with { WindowsReloadPending = false };
                }
                if (checkpoint.TrackedReload)
                {
                    if (_nativeOperations == null) continue;
                    var observed = await _nativeOperations.QueryReloadReceiptAsync(item.OperationId, ct);
                    if (observed is not { Success: true, NginxReloadReceipt: { Succeeded: true } receipt }
                        || receipt.OperationId != item.OperationId || !(await _nativeOperations.ConfirmServiceIdleAsync(ct)).Success)
                        continue;
                }
                result = await reconcile(item.InstanceId, item.OperationId, item.Publication!.Withdrawn, checkpoint, ct);
                if (checkpoint.Undo != null || result == null || result.OperationId != item.OperationId || result.SiteId != checkpoint.SiteId ||
                    result.Withdrawn != item.Publication.Withdrawn || (result.Record == null) != result.Withdrawn ||
                    result.Record != null && (result.Record.Id != checkpoint.SiteId || result.Record.ServerId != item.InstanceId))
                    continue;

                // Reconciliation may move metadata and update certificate bindings. A worker
                // replacement during that work invalidates the earlier reload proof.
                if (verifyWindowsReload &&
                    !await NginxWebServerManager.WindowsReloadAsync(_nativeOperations!, item.OperationId, query: true, ct))
                    continue;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // A timed-out dependency cannot confirm this operation. Keep its barrier.
                continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                or InvalidOperationException or JsonException or CryptographicException or FormatException
                or NotSupportedException or ArgumentException or TimeoutException or Microsoft.Data.Sqlite.SqliteException
                or NginxWebServerManager.WebServerSiteApplyException)
            {
                ct.ThrowIfCancellationRequested();
                continue;
            }

            await _gate.WaitAsync(ct);
            try
            {
                RequireReady();
                if (_operations[item.OperationId] != item) continue;
                await PersistSiteAsync(item with
                {
                    Stage = "committed", State = WebServerOperationState.Succeeded, CompletedAt = DateTimeOffset.UtcNow,
                    ProblemCode = "", PublicationCheckpoint = null, NativeReceiptRetirementPending = checkpoint.TrackedReload,
                    Publication = item.Publication with { Outcome = "committed", UpdatedAt = result.Record?.UpdatedAt }
                });
            }
            finally { _gate.Release(); }
            if (checkpoint.TrackedReload) await SchedulePublicationRetirementAsync(item.OperationId);
        }
    }
}
