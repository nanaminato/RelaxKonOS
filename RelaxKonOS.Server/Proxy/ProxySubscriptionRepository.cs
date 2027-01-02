using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Proxy;

/// <summary>Host-global subscription metadata. Subscription URLs are encrypted before they reach SQLite.</summary>
public interface IProxySubscriptionRepository
{
    Task<IReadOnlyList<ProxySubscriptionDto>> ListAsync(CancellationToken cancellationToken);
    Task<ProxySubscriptionRecord?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<ProxySubscriptionDto> CreateAsync(string name, Guid profileId, string url, ProxySubscriptionDownloadRoute downloadRoute, Func<Task<bool>> canCommit, CancellationToken cancellationToken);
    Task<ProxySubscriptionDto> RestoreInactiveAsync(string name, string profileName, string url,
        ProxySubscriptionDownloadRoute route, Func<Task> requireCurrent, CancellationToken ct);
    Task<bool> PrepareDraftRefreshAsync(ProxyDraftRefreshIntent intent, CancellationToken ct);
    Task<bool> CommitPreparedDraftRefreshAsync(ProxyDraftRefreshIntent intent, CancellationToken ct);
    Task<bool> BeginDraftAbandonmentAsync(ProxyDraftRefreshIntent intent, CancellationToken ct);
    Task<bool> CompleteDraftAbandonmentAsync(ProxyDraftRefreshIntent intent, DateTimeOffset completedAt, CancellationToken ct);
    Task<ProxyDraftRefreshIntent?> ReadDraftRefreshIntentAsync(Guid operationId, CancellationToken ct);
    Task<ProxyDraftRefreshReceipt?> ReadDraftRefreshReceiptAsync(Guid operationId, Guid? subscriptionId, CancellationToken ct);
    Task<bool> HasPendingDraftForProfileAsync(Guid profileId, CancellationToken ct);
}

public sealed record ProxySubscriptionRecord(ProxySubscriptionDto Subscription, string Url, ProxySubscriptionDownloadRoute DownloadRoute);
public sealed record ProxyDraftSchedule(long SlotUtc, bool Offline);
public sealed record ProxyDraftRefreshIntent(Guid SubscriptionId, Guid ProfileId, Guid OperationId,
    string Identity, DateTimeOffset RetrievedAt, string? PreviousIdentity = null, bool Abandoning = false,
    ProxyDraftSchedule? Schedule = null);
public sealed record ProxyDraftRefreshReceipt(bool Applied, DateTimeOffset At);

public sealed class SqliteProxySubscriptionRepository(
    IHostEnvironment environment,
    IOptions<StorageOptions> storage,
    IDataProtectionProvider dataProtection) : IProxySubscriptionRepository
{
    private readonly string _connectionString = $"Data Source={Path.Combine(environment.ContentRootPath, storage.Value.DatabasePath)}";
    private readonly IDataProtector _protector = dataProtection.CreateProtector("RelaxKonOS.Proxy.SubscriptionSecretStore.v1");

    public async Task<IReadOnlyList<ProxySubscriptionDto>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT s.subscription_id,s.name,s.profile_id,p.is_active,s.last_updated_at,s.created_at,s.updated_at FROM proxy_subscriptions s JOIN proxy_profiles p ON p.profile_id=s.profile_id ORDER BY s.name COLLATE NOCASE;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var subscriptions = new List<ProxySubscriptionDto>();
        while (await reader.ReadAsync(cancellationToken)) subscriptions.Add(ReadDto(reader));
        return subscriptions;
    }

    public async Task<ProxySubscriptionRecord?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT s.subscription_id,s.name,s.profile_id,p.is_active,s.last_updated_at,s.created_at,s.updated_at,s.protected_url,s.download_route FROM proxy_subscriptions s JOIN proxy_profiles p ON p.profile_id=s.profile_id WHERE s.subscription_id=$id;";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        try
        {
            var route = reader.GetInt64(8) is (long)ProxySubscriptionDownloadRoute.Direct or (long)ProxySubscriptionDownloadRoute.SystemProxy
                ? (ProxySubscriptionDownloadRoute)reader.GetInt64(8)
                : throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
            return new ProxySubscriptionRecord(ReadDto(reader), _protector.Unprotect(reader.GetString(7)), route);
        }
        catch (CryptographicException) { throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid); }
    }

    public async Task<ProxySubscriptionDto> CreateAsync(string name, Guid profileId, string url, ProxySubscriptionDownloadRoute downloadRoute, Func<Task<bool>> canCommit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 128 || !Enum.IsDefined(downloadRoute))
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        using var transaction = connection.BeginTransaction(deferred: false);
        command.Transaction = transaction;
        // A concurrent delete may have won after the draft was written. Never persist
        // an encrypted source without its profile, even if the caller still holds the ID.
        command.CommandText = """
            INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,download_route,last_updated_at,created_at,updated_at)
            SELECT $id,$name,profile_id,$url,$route,$last,$created,$updated
            FROM proxy_profiles WHERE profile_id=$profile;
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue("$profile", profileId.ToString("D"));
        command.Parameters.AddWithValue("$url", _protector.Protect(url));
        command.Parameters.AddWithValue("$route", (int)downloadRoute);
        command.Parameters.AddWithValue("$last", now.ToString("O"));
        command.Parameters.AddWithValue("$created", now.ToString("O"));
        command.Parameters.AddWithValue("$updated", now.ToString("O"));
        try
        {
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid);
        }
        catch (SqliteException) { throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionInvalid); }
        if (!await canCommit()) throw new ProxySubscriptionException(ProxyProblemCodes.PermissionDenied);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return new ProxySubscriptionDto(id, name.Trim(), profileId, false, now, now, now);
    }

    public async Task<ProxySubscriptionDto> RestoreInactiveAsync(string name, string profileName, string url,
        ProxySubscriptionDownloadRoute route, Func<Task> requireCurrent, CancellationToken ct)
    {
        // Fresh IDs prevent old files and publication receipts from attaching to a restored draft.
        var now = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        var profile = Guid.NewGuid();
        await using var connection = await OpenAsync(ct);
        await using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO proxy_profiles(profile_id,name,engine_id,is_active,revision,created_at,updated_at)
                VALUES($profile,$profileName,$engine,0,1,$now,$now);
            INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,download_route,last_updated_at,created_at,updated_at)
                VALUES($id,$name,$profile,$protected,$route,NULL,$now,$now);
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$profile", profile.ToString("D"));
        command.Parameters.AddWithValue("$engine", Mihomo.MihomoEngine.Id);
        command.Parameters.AddWithValue("$profileName", profileName);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$protected", _protector.Protect(url));
        command.Parameters.AddWithValue("$route", (int)route);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        try
        {
            await command.ExecuteNonQueryAsync(ct);
            await requireCurrent();
            ct.ThrowIfCancellationRequested();
            transaction.Commit();
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionRecoveryConflict);
        }
        return new(id, name, profile, false, null, now, now);
    }

    public Task<bool> PrepareDraftRefreshAsync(ProxyDraftRefreshIntent intent, CancellationToken ct) =>
        WriteDraftRefreshAsync(intent, """
            UPDATE proxy_subscriptions
            SET pending_draft_operation_id=$operation,pending_draft_identity=$identity,pending_draft_retrieved_at=$retrieved,
                pending_draft_previous_identity=$previous,pending_draft_abandoning=0,
                pending_draft_executor=$executor,pending_draft_slot=$slot
            WHERE subscription_id=$id AND profile_id=$profile AND pending_draft_operation_id IS NULL
              AND pending_draft_executor IS NULL AND pending_draft_slot IS NULL
              AND EXISTS (SELECT 1 FROM proxy_profiles WHERE profile_id=$profile AND is_active=0);
            """, ct, preparing: true);

    public Task<bool> CommitPreparedDraftRefreshAsync(ProxyDraftRefreshIntent intent, CancellationToken ct) =>
        WriteDraftRefreshAsync(intent, CommitDraftSql, ct, applied: true);

    private const string CommitDraftSql = """
            UPDATE proxy_subscriptions
            SET last_updated_at=$retrieved,updated_at=$retrieved,last_draft_refresh_operation_id=$operation,last_draft_not_applied_at=NULL,
                last_draft_executor=$executor,last_draft_slot=$slot,pending_draft_executor=NULL,pending_draft_slot=NULL,
                pending_draft_operation_id=NULL,pending_draft_identity=NULL,pending_draft_retrieved_at=NULL,pending_draft_previous_identity=NULL
            WHERE subscription_id=$id AND profile_id=$profile AND pending_draft_operation_id=$operation
              AND pending_draft_executor=$executor AND pending_draft_slot IS $slot
              AND pending_draft_identity=$identity AND pending_draft_retrieved_at=$retrieved
              AND pending_draft_previous_identity IS $previous AND pending_draft_abandoning=0
              AND EXISTS (SELECT 1 FROM proxy_profiles WHERE profile_id=$profile AND is_active=0);
            """;

    public Task<bool> BeginDraftAbandonmentAsync(ProxyDraftRefreshIntent intent, CancellationToken ct) =>
        WriteDraftRefreshAsync(intent, """
            UPDATE proxy_subscriptions SET pending_draft_abandoning=1
            WHERE subscription_id=$id AND profile_id=$profile AND pending_draft_operation_id=$operation
              AND pending_draft_executor=$executor AND pending_draft_slot IS $slot
              AND pending_draft_identity=$identity AND pending_draft_retrieved_at=$retrieved
              AND pending_draft_previous_identity=$previous AND pending_draft_abandoning=0
              AND EXISTS (SELECT 1 FROM proxy_profiles WHERE profile_id=$profile AND is_active=0);
            """, ct);

    public Task<bool> CompleteDraftAbandonmentAsync(ProxyDraftRefreshIntent intent, DateTimeOffset completedAt, CancellationToken ct) =>
        WriteDraftRefreshAsync(intent, """
            UPDATE proxy_subscriptions
            SET last_draft_refresh_operation_id=$operation,last_draft_not_applied_at=$abandoned,
                last_draft_executor=$executor,last_draft_slot=$slot,pending_draft_executor=NULL,pending_draft_slot=NULL,
                pending_draft_operation_id=NULL,pending_draft_identity=NULL,pending_draft_retrieved_at=NULL,
                pending_draft_previous_identity=NULL,pending_draft_abandoning=0
            WHERE subscription_id=$id AND profile_id=$profile AND pending_draft_operation_id=$operation
              AND pending_draft_executor=$executor AND pending_draft_slot IS $slot
              AND pending_draft_identity=$identity AND pending_draft_retrieved_at=$retrieved
              AND pending_draft_previous_identity=$previous AND pending_draft_abandoning=1
              AND EXISTS (SELECT 1 FROM proxy_profiles WHERE profile_id=$profile AND is_active=0);
            """, ct, completedAt, applied: false);

    private async Task<bool> WriteDraftRefreshAsync(ProxyDraftRefreshIntent intent, string sql, CancellationToken ct,
        DateTimeOffset? abandoned = null, bool preparing = false, bool? applied = null)
    {
        await using var connection = await OpenAsync(ct);
        // A scheduled writer must promote its own fetch and reserve the draft in
        // the same commit. An interrupted fetch can then be failed without guessing
        // whether a replacement may have started. Manual drafts need no task table.
        using var transaction = connection.BeginTransaction();
        if (!await ApplyDraftAsync(connection, transaction, intent, sql, ct, abandoned, preparing, applied))
            return false;
        transaction.Commit();
        return true;
    }

    private static async Task<bool> ApplyDraftAsync(SqliteConnection connection, SqliteTransaction transaction,
        ProxyDraftRefreshIntent intent, string sql, CancellationToken ct, DateTimeOffset? abandoned,
        bool preparing, bool? applied)
    {
        if (intent.Schedule is { } schedule && schedule.SlotUtc % 3600 != 0) return false;
        if (preparing && intent.Schedule is { } scheduled)
        {
            var offline = scheduled.Offline;
            await using var claim = connection.CreateCommand();
            claim.Transaction = transaction;
            claim.CommandText = """
                UPDATE p4_task_claims SET ExecutorId=$writer
                WHERE TaskId=$task AND OperationId=$op AND ExecutorId=$fetch AND SlotUtc=$slot AND State='Pending'
                """;
            claim.Parameters.AddWithValue("$slot", scheduled.SlotUtc);
            claim.Parameters.AddWithValue("$task", intent.SubscriptionId);
            claim.Parameters.AddWithValue("$op", intent.OperationId);
            claim.Parameters.AddWithValue("$fetch", SubscriptionSchedule.FetchExecutor(offline));
            claim.Parameters.AddWithValue("$writer", SubscriptionSchedule.DraftExecutor(offline));
            if (await claim.ExecuteNonQueryAsync(ct) != 1) return false;
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        BindSchedule(command, intent.Schedule);
        command.Parameters.AddWithValue("$id", intent.SubscriptionId.ToString("D"));
        command.Parameters.AddWithValue("$profile", intent.ProfileId.ToString("D"));
        command.Parameters.AddWithValue("$operation", intent.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$identity", intent.Identity);
        command.Parameters.AddWithValue("$retrieved", intent.RetrievedAt.ToString("O"));
        command.Parameters.AddWithValue("$previous", (object?)intent.PreviousIdentity ?? DBNull.Value);
        if (abandoned is { } completedAt) command.Parameters.AddWithValue("$abandoned", completedAt.ToString("O"));
        if (await command.ExecuteNonQueryAsync(ct) != 1) return false;
        return await CheckDraftClaimAsync(connection, transaction, intent, applied, ct);
    }

    private static void BindSchedule(SqliteCommand command, ProxyDraftSchedule? schedule)
    {
        command.Parameters.AddWithValue("$executor", schedule == null ? "manual" : SubscriptionSchedule.DraftExecutor(schedule.Offline));
        command.Parameters.AddWithValue("$slot", (object?)schedule?.SlotUtc ?? DBNull.Value);
    }

    // A receipt can be superseded by the next manual edit. Close its scheduled
    // slot in the receipt transaction, including when recovering an interrupted write.
    private static async Task<bool> CheckDraftClaimAsync(SqliteConnection connection, SqliteTransaction? transaction,
        ProxyDraftRefreshIntent intent, bool? applied, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE((SELECT type FROM sqlite_schema WHERE name='p4_task_claims' COLLATE NOCASE),'missing')";
        var kind = await command.ExecuteScalarAsync(ct);
        if (kind is not "table") return kind is "missing" && intent.Schedule == null;

        command.Parameters.AddWithValue("$op", intent.OperationId);
        command.Parameters.AddWithValue("$task", intent.SubscriptionId);
        command.CommandText = """
            SELECT COUNT(*) FROM p4_task_claims
            WHERE OperationId=$op COLLATE NOCASE OR (TaskId=$task COLLATE NOCASE AND State='Pending'
                AND ExecutorId IN ($offline,$online))
            """;
        command.Parameters.AddWithValue("$offline", SubscriptionSchedule.DraftExecutor(true));
        command.Parameters.AddWithValue("$online", SubscriptionSchedule.DraftExecutor(false));
        var matches = (long)(await command.ExecuteScalarAsync(ct))!;
        if (intent.Schedule == null) return matches == 0;
        if (matches != 1) return false;
        BindSchedule(command, intent.Schedule);
        if (!applied.HasValue)
        {
            command.CommandText = """
                SELECT EXISTS(SELECT 1 FROM p4_task_claims
                    WHERE TaskId=$task AND OperationId=$op AND State='Pending' AND ExecutorId=$executor AND SlotUtc=$slot)
                """;
            return await command.ExecuteScalarAsync(ct) is 1L;
        }
        command.CommandText = """
            UPDATE p4_task_claims SET State=$state
            WHERE TaskId=$task AND OperationId=$op AND State='Pending' AND ExecutorId=$executor AND SlotUtc=$slot
            """;
        command.Parameters.AddWithValue("$state", applied.Value ? "Completed" : "Failed");
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<ProxyDraftRefreshIntent?> ReadDraftRefreshIntentAsync(Guid operationId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        return await ReadIntentAsync(connection, null, operationId, ct);
    }

    private static async Task<ProxyDraftRefreshIntent?> ReadIntentAsync(SqliteConnection connection,
        SqliteTransaction? transaction, Guid operationId, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT subscription_id,profile_id,pending_draft_identity,pending_draft_retrieved_at,
                pending_draft_previous_identity,pending_draft_abandoning,pending_draft_executor,pending_draft_slot
            FROM proxy_subscriptions WHERE pending_draft_operation_id=$operation;
            """;
        command.Parameters.AddWithValue("$operation", operationId.ToString("D"));
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        if (!Guid.TryParse(row.GetString(0), out var subscription) || subscription == Guid.Empty
            || !Guid.TryParse(row.GetString(1), out var profile) || profile == Guid.Empty
            || row.IsDBNull(2) || row.IsDBNull(3)
            || !DateTimeOffset.TryParseExact(row.GetString(3), "O", null, System.Globalization.DateTimeStyles.None, out var retrieved))
            throw new InvalidDataException("Invalid draft refresh checkpoint.");
        var identity = row.GetString(2);
        var previous = row.IsDBNull(4) ? null : row.GetString(4);
        var abandoning = row.GetInt64(5);
        if (!IsDigest(identity) || previous is not null && !IsDigest(previous) || abandoning is not (0 or 1)
            || abandoning == 1 && previous is null)
            throw new InvalidDataException("Invalid draft abandonment checkpoint.");
        ProxyDraftSchedule? schedule = (row.GetValue(6), row.GetValue(7)) switch
        {
            ("manual", DBNull) => null,
            (string owner, long slot) when slot % 3600 == 0 && owner == SubscriptionSchedule.DraftExecutor(true) => new(slot, true),
            (string owner, long slot) when slot % 3600 == 0 && owner == SubscriptionSchedule.DraftExecutor(false) => new(slot, false),
            _ => throw new InvalidDataException("Invalid draft executor checkpoint.")
        };
        var intent = new ProxyDraftRefreshIntent(subscription, profile, operationId, identity, retrieved, previous, abandoning == 1, schedule);
        if (await row.ReadAsync(ct)) throw new InvalidDataException("Duplicate draft refresh checkpoint.");
        await row.DisposeAsync();
        if (intent.Abandoning && transaction == null)
        {
            // A resumed abandonment may unlink the stage without another decision write.
            // Revalidate the writer even if the decision was durable before the crash.
            if (!await CheckDraftClaimAsync(connection, null, intent, null, ct))
                throw new InvalidDataException("Unverified draft abandonment claim.");
        }
        return intent;
    }

    internal static async Task<bool> ReconcileRevokedDraftAsync(SqliteConnection connection, IProxyPlatformPaths paths,
        Guid taskId, Guid operationId, Func<bool> stillRevoked, CancellationToken ct)
    {
        // Keep claim validation, proof inspection and the original receipt in
        // one immediate transaction. No subscription URL or key ring is needed.
        using var transaction = connection.BeginTransaction();
        await using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = """
            SELECT COUNT(*)=1 AND MAX(TaskId=$task AND OperationId=$op AND ExecutorId IN ($online,$offline))
              AND NOT EXISTS (SELECT 1 FROM proxy_subscriptions WHERE last_draft_refresh_operation_id=$op COLLATE NOCASE)
              AND (SELECT COUNT(*) FROM proxy_subscriptions WHERE pending_draft_operation_id=$op COLLATE NOCASE)=1
            FROM p4_task_claims WHERE TaskId=$task COLLATE NOCASE AND State='Pending'
            """;
        check.Parameters.AddWithValue("$task", taskId);
        check.Parameters.AddWithValue("$op", operationId);
        check.Parameters.AddWithValue("$online", SubscriptionSchedule.DraftExecutor(false));
        check.Parameters.AddWithValue("$offline", SubscriptionSchedule.DraftExecutor(true));
        if (await check.ExecuteScalarAsync(ct) is not 1L) return false;
        var intent = await ReadIntentAsync(connection, transaction, operationId, ct);
        if (intent is not { Abandoning: false, PreviousIdentity: not null } || intent.SubscriptionId != taskId ||
            !await ProxyDraftRefreshRecovery.VerifyPublishedAsync(paths, intent, ct) ||
            !await ApplyDraftAsync(connection, transaction, intent, CommitDraftSql, ct,
                abandoned: null, preparing: false, applied: true) ||
            !stillRevoked()) return false;
        transaction.Commit();
        return true;
    }

    private static bool IsDigest(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    public async Task<ProxyDraftRefreshReceipt?> ReadDraftRefreshReceiptAsync(Guid operationId, Guid? subscriptionId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(last_draft_not_applied_at,last_updated_at),last_draft_not_applied_at IS NULL FROM proxy_subscriptions
            WHERE last_draft_refresh_operation_id=$operation AND ($id IS NULL OR subscription_id=$id);
            """;
        command.Parameters.AddWithValue("$operation", operationId.ToString("D"));
        command.Parameters.AddWithValue("$id", (object?)subscriptionId?.ToString("D") ?? DBNull.Value);
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        if (row.IsDBNull(0) || !DateTimeOffset.TryParseExact(row.GetString(0), "O", null,
            System.Globalization.DateTimeStyles.None, out var retrieved))
            throw new InvalidDataException("Invalid draft refresh receipt.");
        var receipt = new ProxyDraftRefreshReceipt(row.GetInt64(1) != 0, retrieved);
        if (await row.ReadAsync(ct)) throw new InvalidDataException("Duplicate draft refresh receipt.");
        return receipt;
    }

    public async Task<bool> HasPendingDraftForProfileAsync(Guid profileId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM proxy_subscriptions WHERE profile_id=$profile AND (pending_draft_operation_id IS NOT NULL OR pending_draft_executor IS NOT NULL OR pending_draft_slot IS NOT NULL);";
        command.Parameters.AddWithValue("$profile", profileId.ToString("D"));
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static ProxySubscriptionDto ReadDto(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)), reader.GetString(1), Guid.Parse(reader.GetString(2)), reader.GetInt64(3) != 0,
        reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), null, System.Globalization.DateTimeStyles.RoundtripKind),
        DateTimeOffset.Parse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
        DateTimeOffset.Parse(reader.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind));
}

public sealed class ProxySubscriptionException(string problemCode) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
}
