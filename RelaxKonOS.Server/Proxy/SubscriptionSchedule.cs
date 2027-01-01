using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Proxy;

// Grants are local operator configuration. A restored subscription has a new identity,
// no downloaded material and no authority to fetch until it is explicitly rebound.
internal static class SubscriptionSchedule
{
    private const string Grants = "/etc/relaxkonos/subscription-refresh.json";

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Metadata
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Owner;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal ulong Size;
        [FieldOffset(96)] internal long Seconds;
        [FieldOffset(104)] internal uint Nanos;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int directory, string path, int flags, uint mask, out Metadata metadata);

    internal static string FetchExecutor(bool offline) => offline ? "mihomo.fetch.offline" : "mihomo.fetch.core";
    internal static string DraftExecutor(bool offline) => offline ? "mihomo.draft.offline" : "mihomo.draft.core";

    internal static async Task<bool> ReconcileFetchAsync(RelaxKonOsDbContext db, Guid id, Guid operation, CancellationToken ct)
    {
        var claims = new ContinuousTaskClaims(db);
        if (await claims.PendingAsync(id, ct) is not [var pending] || pending.OperationId != operation) return false;
        return await FailFetchAsync(db, id, operation, pending.ExecutorId, pending.SlotUtc, ct);
    }

    internal static async Task<bool> FailFetchAsync(RelaxKonOsDbContext db, Guid id, Guid operation,
        string executor, long slot, CancellationToken ct)
    {
        if (slot % 3600 != 0 || executor != FetchExecutor(true) && executor != FetchExecutor(false)) return false;
        var key = operation.ToString("D");
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE p4_task_claims SET State='Failed'
            WHERE TaskId={id} AND OperationId={operation} AND ExecutorId={executor} AND SlotUtc={slot} AND State='Pending'
              AND NOT EXISTS (SELECT 1 FROM proxy_subscriptions
                  WHERE pending_draft_operation_id={key} COLLATE NOCASE
                     OR last_draft_refresh_operation_id={key} COLLATE NOCASE)
            """, ct) == 1;
    }

    internal static async Task<bool> VerifyDraftSlotAsync(RelaxKonOsDbContext db, Guid id, Guid op,
        DateTimeOffset time, string writer, bool applied, CancellationToken token)
    {
        if (writer != DraftExecutor(true) && writer != DraftExecutor(false)) return false;
        var row = await new ContinuousTaskClaims(db).InspectSlotAsync(id, time, token);
        if (row?.OperationId != op || row.ExecutorId != writer) return false;
        var terminal = applied ? "Completed" : "Failed";
        if (row.State != "Pending") return row.State == terminal;

        // A restart may find a durable receipt with the original claim still
        // pending. Recheck both records together, never replay the download.
        var subscriptionKey = id.ToString("D");
        var receiptKey = op.ToString("D");
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE p4_task_claims SET State={terminal}
            WHERE TaskId={id} AND OperationId={op} AND SlotUtc={row.SlotUtc}
              AND ExecutorId={writer} AND State='Pending'
              AND EXISTS (SELECT 1 FROM proxy_subscriptions
                  WHERE subscription_id={subscriptionKey} AND last_draft_refresh_operation_id={receiptKey}
                    AND pending_draft_operation_id IS NULL AND pending_draft_abandoning=0
                    AND pending_draft_executor IS NULL AND pending_draft_slot IS NULL
                    AND last_draft_executor={writer} AND last_draft_slot={row.SlotUtc}
                    AND (last_draft_not_applied_at IS NULL)={applied})
            """, token) == 1;
    }

    internal static Guid[] Read()
    {
        if (OperatingSystem.IsWindows()) return WindowsSubscriptionGrants.Read();
        if (!OperatingSystem.IsLinux()) return [];
        const uint fields = 0x31f | 0x80;
        foreach (var path in new[] { "/etc", "/etc/relaxkonos" })
        {
            if (statx(-100, path, 0x100, fields, out var dir) != 0)
            {
                if (Marshal.GetLastPInvokeError() == 2) return [];
                throw new InvalidDataException();
            }
            if ((dir.Mask & fields) != fields || dir.Owner != 0 || (dir.Mode & 0xf012) != 0x4000)
                throw new InvalidDataException();
        }
        if (statx(-100, Grants, 0x100, fields, out var before) != 0)
        {
            if (Marshal.GetLastPInvokeError() == 2) return [];
            throw new InvalidDataException();
        }
        if ((before.Mask & fields) != fields || before.Owner != 0 || before.Links != 1 ||
            (before.Mode & 0xf012) != 0x8000 || before.Size is 0 or > 4096) throw new InvalidDataException();
        using var file = File.OpenRead(Grants);
        var bytes = new byte[(int)before.Size];
        file.ReadExactly(bytes);
        if (statx(file.SafeFileHandle.DangerousGetHandle().ToInt32(), "", 0x1000, fields, out var opened) != 0 ||
            !opened.Equals(before) || statx(-100, Grants, 0x100, fields, out var after) != 0 ||
            !after.Equals(before)) throw new InvalidDataException();
        return Parse(bytes);
    }

    internal static Guid[] Parse(byte[] bytes)
    {
        var grants = JsonSerializer.Deserialize<Guid[]>(bytes);
        if (grants == null || grants.Length > 4 || grants.Contains(Guid.Empty) ||
            grants.Distinct().Count() != grants.Length) throw new InvalidDataException();
        return grants;
    }

    internal static async Task<bool> RunAsync(IServiceProvider root, Guid[] ids, bool offline, CancellationToken ct)
    {
        var success = true;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            await using var scope = root.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var executor = services.GetRequiredService<SubscriptionDraftExecutor>();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(1));
            try
            {
                var status = await executor.RefreshAsync(id, offline, DateTimeOffset.UtcNow, limit.Token);
                success &= status is not ("failed" or "pending");
                Console.WriteLine("proxy.subscription_schedule_" + status);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // Fetch exceptions may contain a secret-bearing URL.
                Console.WriteLine("proxy.subscription_schedule_failed");
                success = false;
            }
        }
        return success;
    }
}

internal sealed class SubscriptionDraftExecutor(RelaxKonOsDbContext db, IProxySubscriptionRepository subscriptions,
    IProxyProfileRepository profiles, IProxyPlatformPaths paths, MihomoPublicationStore publication,
    IProxyConfigurationTransactionService drafts, ProxySubscriptionDownloader downloader, IProxyDiagnosticLogStore diagnostics)
{
    // Only protocol constants may pass into diagnostics. Exceptions can contain the entire source URL.
    internal static string FailureCategory(string? problem) => problem switch
    {
        ProxyProblemCodes.SubscriptionFetchFailed or ProxyProblemCodes.SubscriptionInvalid or
        ProxyProblemCodes.RuntimeIntegrityFailed or ProxyProblemCodes.RuntimeNotInstalled or
        ProxyProblemCodes.RuntimeHealthCheckFailed or ProxyProblemCodes.GeodataUnavailable or
        ProxyProblemCodes.PrivilegedOperationUnavailable or ProxyProblemCodes.ConfigInvalid or
        ProxyProblemCodes.ConfigApplyFailed or ProxyProblemCodes.RecoveryRequired => problem,
        _ => "unavailable"
    };

    internal async Task<string> RefreshAsync(Guid id, bool offline, DateTimeOffset now, CancellationToken ct)
    {
        var claims = new ContinuousTaskClaims(db);
        await claims.ProvisionAsync(ct);
        var pending = await claims.PendingAsync(id, ct);
        if (pending.Count != 0)
        {
            // The scheduled loop is single-threaded. The offline pass also holds Core's
            // installation lock. An abandoned slot can only be inspected, never replayed.
            if (pending is not [var prior]) return "pending";
            if (prior.ExecutorId == SubscriptionSchedule.DraftExecutor(true) ||
                prior.ExecutorId == SubscriptionSchedule.DraftExecutor(false))
            {
                var recovered = await new ProxyDraftRefreshRecovery(paths, subscriptions, publication)
                    .ReconcileAsync(prior.OperationId, id, ct);
                if (recovered.Pending || recovered.Receipt == null ||
                    !await SubscriptionSchedule.VerifyDraftSlotAsync(db, id, prior.OperationId, DateTimeOffset.FromUnixTimeSeconds(prior.SlotUtc),
                        prior.ExecutorId, recovered.Receipt.Applied, ct)) return "pending";
            }
            else if (!await SubscriptionSchedule.FailFetchAsync(db, id, prior.OperationId, prior.ExecutorId, prior.SlotUtc, ct))
                return "pending";
        }

        var slot = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / 3600 * 3600);
        if (await claims.InspectSlotAsync(id, slot, ct) is { } existing)
            return existing.State == "Completed" ? "already_completed" : existing.State == "Failed" ? "failed" : "pending";
        var record = await subscriptions.GetAsync(id, ct);
        if (record is not { DownloadRoute: ProxySubscriptionDownloadRoute.Direct,
                Subscription: { IsActive: false, LastUpdatedAt: { } last } row } || row.Id != id ||
            !Uri.TryCreate(record.Url, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps ||
            source.UserInfo.Length != 0 || source.Fragment.Length != 0 || source.IsLoopback ||
            source.HostNameType != UriHostNameType.Dns) return "ineligible";
        if (last >= slot) return "not_due";
        var profile = await profiles.GetAsync(row.ProfileId, ct);
        if (profile is not { IsActive: false, EngineId: MihomoEngine.Id } ||
            await subscriptions.HasPendingDraftForProfileAsync(profile.Id, ct)) return "ineligible";
        var target = ProxyDraftRefreshRecovery.ProfilePath(paths, profile.Id);
        if (await ProxyDraftRefreshRecovery.ReadIdentityAsync(target, ct) is not { Length: 64 } previous)
            return "ineligible";
        var operation = Guid.NewGuid();
        var fetch = SubscriptionSchedule.FetchExecutor(offline);
        async Task<bool> StillEligibleAsync(CancellationToken token) =>
            await subscriptions.GetAsync(id, token) == record && await profiles.GetAsync(profile.Id, token) == profile &&
            SubscriptionSchedule.Read().Contains(id);
        async Task<bool> ReadyAsync(CancellationToken token) =>
            await StillEligibleAsync(token) && !await subscriptions.HasPendingDraftForProfileAsync(profile.Id, token) &&
            await ProxyDraftRefreshRecovery.ReadIdentityAsync(target, token) == previous;
        if (!await SubscriptionSlotHandoff.ClaimAsync(db, id, slot, offline, operation, ReadyAsync, ct))
            return "pending";

        var phase = "grant";
        try
        {
            if (!SubscriptionSchedule.Read().Contains(id)) return await FailAsync();
            phase = "download";
            var download = await downloader.DownloadAsync(record.Url, record.DownloadRoute, ct);
            phase = "eligibility";
            if (!await StillEligibleAsync(ct)) return await FailAsync();
            phase = "draft";
            var draft = new ProxyQueuedDraftRefresh(id, operation, DateTimeOffset.UtcNow)
            {
                Schedule = new(previous, new(slot.ToUnixTimeSeconds(), offline), StillEligibleAsync)
            };
            var problem = await drafts.StoreAsync(profile.Id, download.Content, ct, draft);
            if (problem != null) return await FailAsync(problem);
            phase = "receipt";
            var receipt = await subscriptions.ReadDraftRefreshReceiptAsync(operation, id, ct);
            return receipt is { Applied: true } ? await Finish(true) : "pending";
        }
        catch (Exception error)
        {
            return await FailAsync((error as ProxySubscriptionException)?.ProblemCode);
        }

        async Task<string> FailAsync(string? problem = null)
        {
            // Only a fetch that never acquired the draft is safe to close here.
            var outcome = await Finish(false);
            try
            {
                await diagnostics.WriteAsync("warning",
                    $"Scheduled subscription {phase} {outcome} ({FailureCategory(problem)}).", CancellationToken.None);
            }
            catch (Exception) { /* A diagnostic must not affect the claim outcome or trigger a retry. */ }
            return outcome;
        }

        async Task<string> Finish(bool ok)
        {
            var closed = ok
                ? await SubscriptionSchedule.VerifyDraftSlotAsync(db, id, operation, slot, SubscriptionSchedule.DraftExecutor(offline), true, CancellationToken.None)
                : await SubscriptionSchedule.FailFetchAsync(db, id, operation, fetch, slot.ToUnixTimeSeconds(), CancellationToken.None);
            return !closed ? "pending" : ok ? "completed" : "failed";
        }
    }
}
