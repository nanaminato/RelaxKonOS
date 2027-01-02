using RelaxKonOS.ManagedRuntimes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.Proxy;

namespace RelaxKonOS.Server.ProxyServer;

public sealed record StoredPrincipal(Guid Id, string DisplayName, string? RelaxKonOSUserId);

/// <summary>A principal's secret and every inbound it may use. The value never leaves the Server except as an export.</summary>
public sealed record StoredCredential(
    Guid Id, Guid PrincipalId, string Name, Guid[] InboundIds, string Value, bool Enabled, DateTimeOffset? ExpiresAt)
{
    internal bool IsActiveAt(DateTimeOffset now) => Enabled && (ExpiresAt is null || ExpiresAt > now);
}

/// <summary>Only the hash of a subscription bearer token is persisted.</summary>
public sealed record StoredSubscription(
    Guid Id, Guid CredentialId, string TokenHash, string[] Formats, DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt, bool Revoked);

public sealed record ProxyServerReceipt(string Fingerprint, Guid OperationId, DateTimeOffset IssuedAt, Guid? ResourceId = null);

public sealed record ProxyServerState(
    ProxyServerConfiguration Configuration,
    StoredPrincipal[] Principals,
    StoredCredential[] Credentials,
    ProxyServerRealityKey[] Keys,
    ProxyServerMaterial? Published,
    ProxyServerMaterial? PreviousPublished,
    StoredSubscription[] Subscriptions,
    Dictionary<string, ProxyServerReceipt> Receipts)
{
    [JsonInclude] internal ProxyExpiryClaim? LastExpiryClaim { get; init; }
    public ProxyServerMaterial? PendingPublication { get; init; }
    public Guid? PendingPublicationOperationId { get; init; }
    public string? PendingPreviousHash { get; init; }
    public bool PendingRollback { get; init; }
    public bool PendingQueuedPublication { get; init; }
    public Dictionary<Guid, ProxyServerPublicationOutcome> QueuedPublicationCompletions { get; init; } = [];
    public static ProxyServerState Empty => new(new ProxyServerConfiguration(0, []), [], [], [], null, null, [], new Dictionary<string, ProxyServerReceipt>(StringComparer.Ordinal));
}

internal readonly record struct ProxyServerExpirySchedule(bool PendingPublication, DateTimeOffset? DueAt)
{
    internal bool RequiresPass(DateTimeOffset now) => PendingPublication || DueAt <= now;
}

public sealed partial class ProxyServerStore(IProxyPlatformPaths paths, IDataProtectionProvider protection, Guid instanceId)
{
    internal static ProxyServerStore ForHost(IServiceProvider services)
    {
        // Use the same retained installation identity in Core, the expiry service
        // and the orphaned-work inspector. Never derive it from the backup.
        Guid.TryParseExact(services.GetService<IConfiguration>()?["Observability:InstanceId"], "D", out var instance);
        return new(services.GetRequiredService<IProxyPlatformPaths>(),
            services.GetRequiredService<IDataProtectionProvider>(), instance);
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private const int MaximumIndexBytes = 4096;
    private sealed record ExpiryIndex(string StateDigest, ProxyServerExpirySchedule Schedule);

    // On Windows only the inbound subdirectories are shared with the expiry service SID.
    internal static string StateDirectory(IProxyPlatformPaths paths) => OperatingSystem.IsWindows()
        ? Path.Combine(paths.GetStateDirectory(), "inbound") : paths.GetStateDirectory();
    internal static string AuthorityDirectory(IProxyPlatformPaths paths) => OperatingSystem.IsWindows()
        ? Path.Combine(paths.GetProtectedConfigurationDirectory(), "inbound") : paths.GetProtectedConfigurationDirectory();

    public ProxyPublicationGate Gate { get; } = new(paths);
    private readonly IDataProtector _protector = protection.CreateProtector("RelaxKonOS.ProxyServer.State.v1");
    private readonly IDataProtector _expiryProtector = protection.CreateProtector("RelaxKonOS.ProxyServer.ExpiryIndex.v1");
    private string PathName => Path.Combine(StateDirectory(paths), "proxy-server.protected");
    private string ExpiryPath => PathName + ".expiry";

    // The key ring can be recovered independently of the installation. A
    // restored head must not grant this host authority over another host's ledger.
    private readonly IDataProtector? _authority = instanceId == Guid.Empty ? null :
        protection.CreateProtector("RelaxKonOS.ProxyServer.AuthorizationHead.v2", instanceId.ToString("N"));
    private IDataProtector Authority => _authority ??
        throw new ProtectionFailure(new InvalidDataException("Missing proxy installation identity."));
    private string HeadPath => Path.Combine(AuthorityDirectory(paths), "proxy-server.head");
    private string StagedPath => PathName + ".staged";

    // A disabled module and an idle scheduler must not create a publication lock or
    // directories on a machine that has never hosted an inbound. Check both roots:
    // a missing ledger with an existing authorization head is an error, not an empty store.
    internal static bool HasPublicationFiles(IProxyPlatformPaths paths) => HasActiveFiles(paths) || HasRetirement(paths);

    private static bool HasActiveFiles(IProxyPlatformPaths paths)
    {
        var ledger = InboundRecordTransition.Ledger(paths);
        var head = Path.Combine(AuthorityDirectory(paths), "proxy-server.head");
        // Unlike staging during the first write, these sidecars are produced
        // only after a committed generation. Never reset a partial restore.
        return Exists(ledger) || Exists(head) || Exists(ledger + ".expiry") || Exists(ledger + ".expiry.new") ||
            Exists(ledger + InboundRecordTransition.Prepared) || Exists(head + InboundRecordTransition.Prepared) || Exists(PreparedSeal(paths));
    }

    // Keep loss of the protected ledger distinguishable from other failures
    // (including an unavailable audit provider) at the HTTP boundary.
    internal sealed class ProtectionFailure(Exception cause)
        : CryptographicException("proxy_server.recovery_required", cause);

    internal static bool RequiresRecovery(Exception error) => error is ProtectionFailure
        or InvalidDataException { Message: "proxy_server.authorization_head_missing"
            or "proxy_server.authorization_head_invalid" or "proxy_server.authorization_head_mismatch"
            or "proxy_server.state_invalid" };

    public async Task<ProxyServerState> ReadAsync(CancellationToken ct)
    {
        try
        {
            if (await ReadArchiveAsync(ct) is { } archive)
                return ProxyServerState.Empty with
                {
                    Configuration = new(archive.Revision, []), Receipts = archive.Receipts,
                    LastExpiryClaim = archive.LastExpiryClaim, QueuedPublicationCompletions = archive.Completions
                };
            var current = await OpenCurrentAsync(ct);
            if (current is null) return ProxyServerState.Empty;
            await using var stream = current.Value.Stream;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Decode(await reader.ReadToEndAsync(ct));
        }
        catch (Exception error) when (error is not ProtectionFailure && error is (CryptographicException or JsonException or FormatException))
        {
            throw new ProtectionFailure(error);
        }
    }

    private static FileStream? OpenOptional(string path)
    {
        RuntimeSourceStore.RequireNoLinks(path);
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    // The authority stays outside the state backup. Replaying both an authentic old ledger and
    // its authentic expiry index must not re-enable a credential, subscription or pending grant.
    private async Task<(FileStream Stream, string Digest)?> OpenCurrentAsync(CancellationToken ct)
    {
        await using var head = OpenOptional(HeadPath);
        if (head is null)
        {
            if (!HasActiveFiles(paths)) return null;
            throw new InvalidDataException("proxy_server.authorization_head_missing");
        }
        if (head.Length is <= 0 or > MaximumIndexBytes) throw new InvalidDataException("proxy_server.authorization_head_invalid");
        var sealedDigest = new byte[head.Length];
        await head.ReadExactlyAsync(sealedDigest, ct);
        var authority = Authority;
        byte[] expected;
        try { expected = authority.Unprotect(sealedDigest); }
        catch (CryptographicException error) { throw new ProtectionFailure(error); }
        if (expected.Length != 32) throw new InvalidDataException("proxy_server.authorization_head_invalid");
        foreach (var path in new[] { PathName, StagedPath })
        {
            var stream = OpenOptional(path);
            if (stream is null) continue;
            try
            {
                var actual = await SHA256.HashDataAsync(stream, ct);
                if (CryptographicOperations.FixedTimeEquals(actual, expected))
                {
                    stream.Position = 0;
                    if (path == StagedPath) Promote();
                    return (stream, Convert.ToHexString(actual));
                }
            }
            catch { stream.Dispose(); throw; }
            stream.Dispose();
        }
        throw new InvalidDataException("proxy_server.authorization_head_mismatch");
    }

    private void Promote()
    {
        RuntimeSourceStore.RequireNoLinks(PathName);
        RuntimeSourceStore.RequireNoLinks(StagedPath);
        File.Move(StagedPath, PathName, true);
        if (OperatingSystem.IsLinux()) RelaxKonOS.Protocol.Privileged.LinuxDirectorySync.Flush(StateDirectory(paths));
    }

    private ProxyServerState Decode(string protectedState) =>
        JsonSerializer.Deserialize<ProxyServerState>(_protector.Unprotect(protectedState), Json)
        ?? throw new InvalidDataException("proxy_server.state_invalid");

    internal async Task<ProxyServerExpirySchedule> ReadExpiryScheduleAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!HasPublicationFiles(paths)) return default;
        await Gate.WaitAsync(ct);
        try
        {
            if (HasRetirement(paths)) return BuildExpirySchedule(await ReadAsync(ct));
            var current = await OpenCurrentAsync(ct);
            if (current is null) return default;
            var (stream, digest) = current.Value;
            await using (stream)
            {
                var index = await ReadIndexAsync(ct);
                if (index?.StateDigest == digest) return index.Schedule;

                stream.Position = 0;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var schedule = BuildExpirySchedule(Decode(await reader.ReadToEndAsync(ct)));
                await TryWriteIndexAsync(new ExpiryIndex(digest, schedule), ct);
                return schedule;
            }
        }
        finally { Gate.Release(); }
    }

    private async Task<ExpiryIndex?> ReadIndexAsync(CancellationToken ct)
    {
        try
        {
            RuntimeSourceStore.RequireNoLinks(ExpiryPath);
            await using var stream = new FileStream(ExpiryPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > MaximumIndexBytes) return null;
            var bytes = new byte[MaximumIndexBytes + 1];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
            if (count > MaximumIndexBytes) return null;
            return DecodeIndex(bytes.AsSpan(0, count));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException or FormatException or RuntimePolicyException)
        {
            // The sidecar is an optimization. Only the original protected ledger can establish responsibility.
            return null;
        }
    }

    private ExpiryIndex? DecodeIndex(ReadOnlySpan<byte> bytes) =>
        JsonSerializer.Deserialize<ExpiryIndex>(_expiryProtector.Unprotect(Encoding.UTF8.GetString(bytes)), Json);

    private static ProxyServerExpirySchedule BuildExpirySchedule(ProxyServerState state)
    {
        if (state.PendingPublication is not null) return new ProxyServerExpirySchedule(true, null);
        DateTimeOffset? earliest = null;
        if (state.Published is not { } published) return default;
        foreach (var grant in published.Credentials)
        {
            var credential = FindEnabledCredential(state, grant);
            if (credential is null) return new ProxyServerExpirySchedule(false, DateTimeOffset.MinValue);
            if (credential.ExpiresAt is { } expiry && (earliest is null || expiry < earliest))
                earliest = expiry;
        }
        return new ProxyServerExpirySchedule(false, earliest);
    }

    internal static StoredCredential? FindEnabledCredential(ProxyServerState state, ProxyServerSecret grant)
    {
        var grants = state.Credentials.Where(c => c.Id == grant.Id).Take(2).ToArray();
        return grants.Length == 1 && grants[0].Enabled && grants[0].Value == grant.Value
            && grant.InboundIds.All(grants[0].InboundIds.Contains) ? grants[0] : null;
    }

    // Compare the complete protected domain snapshot, including unpublished grants and
    // the pending Helper operation. The expiry index alone cannot establish ownership.
    internal async Task<bool> MatchesAsync(ProxyServerState expected, CancellationToken ct)
    {
        var actual = await ReadAsync(ct);
        return JsonSerializer.SerializeToUtf8Bytes(actual, Json).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected, Json));
    }

    internal IProxyPlatformPaths PlatformPaths => paths;

    internal (byte[] Ledger, byte[] Head) ProtectTransition(ProxyServerState state)
    {
        var bytes = Encoding.UTF8.GetBytes(_protector.Protect(JsonSerializer.Serialize(state, Json)));
        return (bytes, Authority.Protect(SHA256.HashData(bytes)));
    }

    public async Task WriteAsync(ProxyServerState state, CancellationToken ct, Func<Task<bool>>? canCommit = null)
    {
        _ = Authority;
        // Even a direct writer must not replace a foreign or unverifiable
        // generation. The caller holds the cross-process publication gate.
        var archive = await ReadArchiveAsync(ct);
        if (archive != null && !Preserved(state, archive)) throw InvalidArchive();
        if (await OpenCurrentAsync(ct) is { } current)
            await current.Stream.DisposeAsync();
        var (protectedState, head) = ProtectTransition(state);
        RuntimeSourceStore.RequireNoLinks(PathName);
        RuntimeSourceStore.RequireNoLinks(HeadPath);
        Directory.CreateDirectory(StateDirectory(paths));
        Directory.CreateDirectory(AuthorityDirectory(paths));
        InboundRecordTransition.Discard(paths);
        // Commit at the protected head. Before it changes the old ledger is still current.
        // Afterwards a crash is repaired only from staging with the exact committed digest.
        await WriteAtomicAsync(StagedPath, protectedState, ct);
        var digest = SHA256.HashData(protectedState);
        // A rejected head must never leave a staged first generation behind.
        // Once the rename starts the head may already point to staging, even on an I/O failure.
        var publishing = false;
        try
        {
            await WriteAtomicAsync(HeadPath, head, ct, async () =>
            {
                if (canCommit != null && !await canCommit())
                    throw new ProxyOperationValidationException(RelaxKonOS.Protocol.Proxy.ProxyProblemCodes.PermissionDenied);
                ct.ThrowIfCancellationRequested();
                publishing = true;
            });
        }
        finally
        {
            if (!publishing) File.Delete(StagedPath);
        }
        Promote();
        if (archive != null) await ReadArchiveAsync(CancellationToken.None);
        await TryWriteIndexAsync(new ExpiryIndex(Convert.ToHexString(digest), BuildExpirySchedule(state)), CancellationToken.None);
    }

    private async Task TryWriteIndexAsync(ExpiryIndex index, CancellationToken ct)
    {
        try
        {
            RuntimeSourceStore.RequireNoLinks(ExpiryPath);
            RuntimeSourceStore.RequireNoLinks(ExpiryPath + ".new");
            var protectedIndex = Encoding.UTF8.GetBytes(_expiryProtector.Protect(JsonSerializer.Serialize(index, Json)));
            await WriteAtomicAsync(ExpiryPath, protectedIndex, ct);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or RuntimePolicyException) { }
    }

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct, Func<Task>? beforeMove = null)
    {
        RuntimeSourceStore.RequireNoLinks(path);
        var temporary = path + ".new";
        RuntimeSourceStore.RequireNoLinks(temporary);
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var file = new FileStream(temporary, options))
            {
                await file.WriteAsync(bytes, ct);
                file.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            if (beforeMove != null) await beforeMove();
            File.Move(temporary, path, true);
            if (OperatingSystem.IsLinux()) RelaxKonOS.Protocol.Privileged.LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
        }
        finally { File.Delete(temporary); }
    }
}
