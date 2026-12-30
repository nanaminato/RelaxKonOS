using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer;

internal sealed partial class WebServerOperationStore
{
    private const string PublicationKind = "site-publication";
    private const string PublicationUnknown = "webserver.publication_unconfirmed";

    internal ValueTask<Residency.ResidentBackgroundWorkOwner.Work> AdmitPublicationAsync(CancellationToken ct) =>
        _workOwner.AdmitAsync(ct);

    private bool HasPendingPublication(string instance) => _operations.Values.Any(op =>
        op.InstanceId == instance && op.Publication != null && op.State == WebServerOperationState.Running);

    private static bool ValidPublication(PersistedOperation item)
    {
        if (item.Publication is not { } proof) return item.Kind != PublicationKind && item.PublicationCheckpoint == null;
        if (item.PublicationCheckpoint != null && (item.PublicationCheckpoint.Length is 0 or > 4096 ||
            proof.Outcome is not ("inProgress" or "unconfirmed"))) return false;
        if (item.Kind != PublicationKind || item.OperationId == Guid.Empty || item.OperationId != proof.OperationId
            || item.IdempotencyKey != $"{PublicationKind}:{item.OperationId:N}" || item.Actor is not { Length: 64 }
            || !item.Actor.All(char.IsAsciiHexDigitLower) || string.IsNullOrWhiteSpace(item.InstanceId)
            || item.StartedAt == null || item.SiteChange != null || item.Integration != null || item.WebRoot != null
            || item.Compensation != null || item.WebRootReceiptIds != null || item.SnapshotId != null
            || item.NativeReceiptRetirementPending && proof.Outcome is not ("committed" or "acknowledged")
            || item.Stage != proof.Outcome || proof.UpdatedAt.HasValue != (proof.Outcome == "committed" && !proof.Withdrawn))
            return false;
        return proof.Outcome switch
        {
            "inProgress" => item.State == WebServerOperationState.Running && item.ProblemCode == "" && item.CompletedAt == null,
            "unconfirmed" => item.State == WebServerOperationState.Running && item.ProblemCode == PublicationUnknown && item.CompletedAt == null,
            "committed" => item.State == WebServerOperationState.Succeeded && item.ProblemCode == "" && item.CompletedAt != null,
            "acknowledged" => item.State == WebServerOperationState.Failed && item.ProblemCode == PublicationUnknown && item.CompletedAt != null,
            _ => false
        };
    }

    private static PersistedOperation UnconfirmedPublication(PersistedOperation item) => item with
    {
        Stage = "unconfirmed", ProblemCode = PublicationUnknown,
        Publication = item.Publication! with { Outcome = "unconfirmed" }
    };

    internal async Task<Guid?> PendingPublicationAsync(string instance, string actor, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            return _operations.Values.SingleOrDefault(op => op.InstanceId == instance && op.Actor == actor
                && op.Publication != null && op.State == WebServerOperationState.Running)?.OperationId;
        }
        finally { _gate.Release(); }
    }

    internal async Task<NginxPublicationReceipt?> PublicationAsync(string instance, Guid id, string actor, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            return _operations.TryGetValue(id, out var op) && op.InstanceId == instance && op.Actor == actor
                ? op.Publication : null;
        }
        finally { _gate.Release(); }
    }

    // Called inside IntegrationGate, after revision checks, before any anchor, ACL or file write.
    internal async Task BeginPublicationAsync(string instance, string actor, NginxPublicationReview review, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            var id = review.OperationId;
            if (_operations.ContainsKey(id) || HasActiveSiteChange() || _operations.Values.Any(op =>
                op.InstanceId == instance && (op.State is WebServerOperationState.Queued or WebServerOperationState.Running
                    || op.ProblemCode is NativeRecoveryRequired or IntegrationCleanupRequired)))
                throw new NginxWebServerManager.WebServerSiteConflictException("webserver.site_changed");
            var key = $"{PublicationKind}:{id:N}";
            var item = new PersistedOperation(id, key, instance, PublicationKind, actor,
                WebServerOperationState.Running, "inProgress", "", null, DateTimeOffset.UtcNow, null,
                Publication: new(id, "inProgress", review.Withdraw, null));
            if (!ValidPublication(item)) throw new InvalidDataException();
            _byIdempotency.Add(key, id);
            await PersistSiteAsync(item);
        }
        finally { _gate.Release(); }
    }

    internal async Task FinishPublicationAsync(Guid id, NginxPublicationResult? result)
    {
        var retire = false;
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            RequireReady();
            var item = _operations[id];
            if (item.Publication is not { Outcome: "inProgress" } proof) throw new InvalidDataException();
            var complete = result != null && result.OperationId == id && result.Withdrawn == proof.Withdrawn
                && (result.Record == null) == proof.Withdrawn;
            if (complete && item.PublicationCheckpoint != null)
            {
                var checkpoint = ReadPublicationCheckpoint(item);
                complete = !checkpoint.WindowsReloadPending && checkpoint.Undo == null && result!.SiteId == checkpoint.SiteId && (result.Record == null ||
                    result.Record.Id == checkpoint.SiteId && result.Record.ServerId == item.InstanceId);
                retire = complete && checkpoint.TrackedReload;
            }
            await PersistSiteAsync(complete ? item with
            {
                NativeReceiptRetirementPending = retire,
                PublicationCheckpoint = null, Stage = "committed", State = WebServerOperationState.Succeeded, CompletedAt = DateTimeOffset.UtcNow,
                Publication = proof with { Outcome = "committed", UpdatedAt = result!.Record?.UpdatedAt }
            } : UnconfirmedPublication(item));
        }
        finally { _gate.Release(); }
        if (retire) await SchedulePublicationRetirementAsync(id);
    }

    internal async Task<NginxPublicationReceipt?> AcknowledgePublicationAsync(string instance, Guid id, string actor,
        Func<CancellationToken, Task> revalidate, CancellationToken ct)
    {
        PersistedOperation item;
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            if (!_operations.TryGetValue(id, out var current) || current.InstanceId != instance || current.Actor != actor
                || current.Publication is not { } proof) return null;
            if (proof.Outcome == "acknowledged") return proof;
            if (proof.Outcome != "unconfirmed")
                throw new NginxWebServerManager.WebServerSiteConflictException("webserver.site_changed");
            item = current;
        }
        finally { _gate.Release(); }

        // The manager holds the configuration gate. Never hold the operation
        // ledger lock across Helper calls or the final graph/authority check.
        var retire = false;
        if (item.PublicationCheckpoint != null)
        {
            PublicationCheckpoint checkpoint;
            try { checkpoint = ReadPublicationCheckpoint(item); }
            catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or
                System.Text.Json.JsonException or InvalidDataException or InvalidOperationException or FormatException)
            {
                throw new NginxWebServerManager.WebServerSiteConflictException("webserver.site_changed");
            }
            if (checkpoint.WindowsReloadPending)
            {
                if (_nativeOperations == null ||
                    await NginxWebServerManager.WindowsRunningAsync(_nativeOperations, ct) != false)
                    throw new NginxWebServerManager.WebServerSiteConflictException("webserver.site_changed");
                await revalidate(ct);
            }
            else if (checkpoint.TrackedReload)
            {
                if (_nativeOperations == null)
                    throw new NginxWebServerManager.WebServerSiteConflictException("webserver.site_changed");
                var closed = await _nativeOperations.SealPublicationReloadAsync(id, ct);
                if (!closed.Success || closed.NginxReloadReceipt is { } native && native.OperationId != id)
                    throw new NginxWebServerManager.WebServerSiteConflictException("webserver.site_changed");
                retire = closed.NginxReloadReceipt != null;
                await revalidate(ct);
            }
        }

        var receipt = item.Publication with { Outcome = "acknowledged" };
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            if (_operations[id] != item)
                throw new NginxWebServerManager.WebServerSiteConflictException("webserver.site_changed");
            await PersistSiteAsync(item with
            {
                PublicationCheckpoint = null, Publication = receipt, Stage = receipt.Outcome,
                NativeReceiptRetirementPending = retire, State = WebServerOperationState.Failed, CompletedAt = DateTimeOffset.UtcNow
            });
        }
        finally { _gate.Release(); }
        if (retire) await SchedulePublicationRetirementAsync(id);
        return receipt;
    }
}
