using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;
using static RelaxKonOS.Server.WebServer.NativeSiteStage;

namespace RelaxKonOS.Server.WebServer;

internal enum SiteExchange { Unknown, Conflict, Applied }
internal enum SiteReload { Unknown, Failed, Confirmed }

// Bound by the execution side to one operation, trusted launch, effective identity and target.
// All actions must be bounded. No command lines or target paths come from the wire.
internal interface INativeSiteExecution
{
    // Capture a protected snapshot and validate the complete entry in an equivalent isolated view.
    Task<bool> PrepareAsync(NginxPlannedChange plan, CancellationToken ct);
    // Compare file, parent, graph and security metadata under the execution-side lock.
    Task<SiteExchange> ExchangeAsync(bool restore, CancellationToken ct);
    // Re-observe the physical graph, verify exact bytes and validate the real entry.
    Task<bool> ValidateAsync(bool original, CancellationToken ct);
    Task<SiteReload> ReloadAsync(bool original, CancellationToken ct);
    // Check both the affected route and unaffected controls, including negative deletion evidence.
    Task<bool> ProbeAsync(bool original, CancellationToken ct);
}

internal sealed partial class WebServerOperationStore
{
    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // The Helper holds its own durable pending barrier across Core restarts. Serialize dispatch
    // with existing integration writes and drain the original RPC before releasing this lease.
    internal async Task<IResult> DispatchNativeSiteAsync(Guid id, Func<CancellationToken, Task<IResult>> dispatch,
        CancellationToken ct)
    {
        using var work = await _workOwner.AdmitAsync(ct);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, work.Token);
        await NginxWebServerManager.IntegrationGate.WaitAsync(linked.Token);
        try
        {
            await _gate.WaitAsync(linked.Token);
            try
            {
                RequireReady();
                if (_operations.ContainsKey(id) || _operations.Values.Any(item =>
                    item.State is WebServerOperationState.Queued or WebServerOperationState.Running
                    || item.ProblemCode is NativeRecoveryRequired or IntegrationCleanupRequired))
                    throw new InvalidOperationException("nginx.busy");
            }
            finally { _gate.Release(); }
            return await dispatch(linked.Token);
        }
        finally { NginxWebServerManager.IntegrationGate.Release(); }
    }

    internal async Task<NativeSiteCheckpoint> ExecuteSiteAsync(Guid id, string actor, string instance,
        SiteChangeIntent intent, string review, Func<CancellationToken, Task<NginxPlannedChange>> evaluate,
        INativeSiteExecution execution, CancellationToken ct)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(actor) || !NginxReadSession.ValidInstanceRef(instance)
            || !intent.IsValid() || review is not { Length: 83 })
            throw new ArgumentException("nginx.intent");
        var hash = Digest(JsonSerializer.SerializeToUtf8Bytes(new { intent, review }));
        using var work = await _workOwner.AdmitAsync(ct);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, work.Token);
        if (await ExistingSiteAsync(id, actor, instance, hash, linked.Token) is { } prior) return prior;
        await NginxWebServerManager.IntegrationGate.WaitAsync(linked.Token);
        try
        {
            if (await AdmitSiteAsync(id, actor, instance, hash, linked.Token) is { } existing) return existing;
            var stage = Preparing;
            bool? validated = null, reloaded = null, probed = null;
            async Task<NativeSiteCheckpoint> Save(NativeSiteStage next, NativeSiteProof? proof = null)
            {
                var checkpoint = await RecordSiteAsync(id, next, proof, validated, reloaded, probed);
                stage = next;
                return checkpoint;
            }

            // After dispatch, client cancellation cannot abandon recovery or cause a second exchange.
            var drain = CancellationToken.None;
            async Task<NativeSiteCheckpoint> Restore(bool running)
            {
                await Save(Restoring);
                if (await execution.ExchangeAsync(true, drain) != SiteExchange.Applied
                    || !await execution.ValidateAsync(true, drain)) return await Save(RecoveryRequired);
                await Save(RestoredDisk);
                if (running)
                {
                    await Save(RestoringService);
                    if (await execution.ReloadAsync(true, drain) != SiteReload.Confirmed
                        || !await execution.ProbeAsync(true, drain)) return await Save(RecoveryRequired);
                }
                return await Save(Restored);
            }

            try
            {
                var plan = await evaluate(linked.Token);
                if (plan.Preview.ReviewId != review) return await Save(Conflict);
                if (!await execution.PrepareAsync(plan, linked.Token))
                {
                    validated = false;
                    return await Save(ValidationFailed);
                }
                var current = await evaluate(linked.Token);
                if (current.Preview.ReviewId != review || current.GraphRevision != plan.GraphRevision
                    || current.Patch.Origin.Identity != plan.Patch.Origin.Identity
                    || !current.Patch.Candidate.Span.SequenceEqual(plan.Patch.Candidate.Span))
                    return await Save(Conflict);
                linked.Token.ThrowIfCancellationRequested();
                var running = current.Preview.RequiresReload;
                await Save(Switching, NativeSiteProof.From(current));
                var exchange = await execution.ExchangeAsync(false, drain);
                if (exchange == SiteExchange.Conflict) return await Save(Conflict);
                if (exchange != SiteExchange.Applied) return await Save(RecoveryRequired);
                await Save(Switched);
                validated = await execution.ValidateAsync(false, drain);
                if (validated != true) return await Restore(running);
                if (!running) return await Save(DiskVerified);
                await Save(Reloading);
                var receipt = await execution.ReloadAsync(false, drain);
                reloaded = receipt switch { SiteReload.Failed => false, SiteReload.Confirmed => true, _ => null };
                if (receipt == SiteReload.Failed) return await Restore(true);
                if (receipt != SiteReload.Confirmed) return await Save(RecoveryRequired);
                await Save(Reloaded);
                probed = await execution.ProbeAsync(false, drain);
                if (probed != true) return await Restore(true);
                return await Save(Verified);
            }
            catch (Exception error) when (_ready && error is not OutOfMemoryException)
            {
                return await Save(stage == Preparing
                    ? error is InvalidOperationException ? Conflict : Rejected
                    : RecoveryRequired);
            }
        }
        catch (Exception error) when (!_ready)
        {
            work.Fail(error);
            throw;
        }
        finally { NginxWebServerManager.IntegrationGate.Release(); }
    }
}
