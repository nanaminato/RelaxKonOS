using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.Server.Proxy.Mihomo;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MihomoPendingPublication(Guid OperationId, MihomoPublishedRuntime Candidate, string Identity,
    [property: JsonRequired] RuntimeConfigurationPlan? ConfigurationPlan,
    [property: JsonRequired] RuntimeChangePlan? InstallationPlan,
    [property: JsonRequired] RuntimeChangePlan? RemovalPlan,
    [property: JsonRequired] MihomoSettingsPublication? Settings,
    [property: JsonRequired] MihomoProfilePublication? Profile,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MihomoTunNetworkIntent? TunIntent = null);
public sealed record MihomoPublicationCompletion(Guid OperationId, string RequestHash, bool Confirmed, bool NotStarted);
public sealed record MihomoSubscriptionPublicationCompletion(bool Confirmed, DateTimeOffset CompletedAt);
public enum MihomoDirectCompensationStage { ReloadDispatched, ReloadConfirmed, HostDispatched }
public sealed record MihomoDirectCompensation(Guid Id, MihomoDirectCompensationStage Stage);
public sealed record MihomoDirectReload(Guid OperationId, string? PreviousYaml, string CandidateIdentity,
    MihomoProfilePublication? Profile = null, bool ProfileReloadConfirmed = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MihomoSettingsPublication? ConfirmedSettings = null,
    bool TrackedHostPolicy = false, bool HostGuardSuperseded = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MihomoDirectCompensation? Compensation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool HostGuardDeferred = false)
{
    [JsonIgnore]
    internal bool CanCompensate => (HostGuardSuperseded || HostGuardDeferred) && PreviousYaml is not null;
    [JsonIgnore]
    internal bool RequiresSavedListener => TrackedHostPolicy && ConfirmedSettings is { Previous.SystemProxyEnabled: true } intent
        && intent.Previous.MixedPort != intent.Candidate.MixedPort;
    [JsonIgnore]
    internal string ProblemCode => Compensation is not null ? MihomoPublicationStore.DirectCompensationPending
        : TrackedHostPolicy ? MihomoPublicationStore.DirectTrackedHostPending
        : ConfirmedSettings is not null ? MihomoPublicationStore.DirectSettingsCommitPending
        : ProfileReloadConfirmed ? MihomoPublicationStore.DirectProfileCommitPending : MihomoPublicationStore.DirectReloadUnverified;
}

/// <summary>Server-private encrypted state, never returned by ordinary management reads.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MihomoPublicationState(int SchemaVersion, long Revision, MihomoPublishedRuntime? Published,
    string? Identity, Guid? LastOperationId, MihomoPendingPublication? Pending,
    [property: JsonRequired] MihomoPublicationCompletion? LastConfiguration,
    [property: JsonRequired] MihomoPublicationCompletion? LastInstallation,
    [property: JsonRequired] MihomoPublicationCompletion? LastRemoval,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<Guid, MihomoSubscriptionPublicationCompletion>? SubscriptionRefreshCompletions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MihomoDirectReload? DirectReload = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HashSet<Guid>? DirectProfileCompletions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HashSet<Guid>? DirectSettingsCompletions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<Guid, Guid>? DirectCompensations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Dictionary<Guid, MihomoSubscriptionPublicationCompletion>? SubscriptionActivationCompletions = null)
{
    public static MihomoPublicationState Empty => new(1, 0, null, null, null, null, null, null, null);

    internal bool HasDirectCompletion(Guid id) =>
        DirectProfileCompletions?.Contains(id) == true || DirectSettingsCompletions?.Contains(id) == true;

    internal RuntimeSwitchResult? DirectCompensationReceipt(Guid id) =>
        DirectCompensations?.TryGetValue(id, out var compensation) == true
            ? new RuntimeSwitchResult(id, RuntimeSwitchOutcome.Interrupted, "runtime.direct_settings_compensated", compensation) : null;
}

/// <summary>
/// Publication authority for runtime switches. All domain writers and lifecycle callers must hold Gate.
/// Starting a publication never authorizes a binary switch; only an observed, confirmed identity does.
/// </summary>
public sealed class MihomoPublicationStore(IProxyPlatformPaths paths, IDataProtectionProvider protection)
{
    internal const string DirectReloadUnverified = "runtime.direct_reload_unverified";
    internal const string DirectProfileCommitPending = "runtime.direct_profile_commit_pending";
    internal const string DirectSettingsCommitPending = "runtime.direct_settings_commit_pending";
    internal const string DirectTrackedHostPending = "runtime.direct_tracked_host_pending";
    internal const string DirectCompensationPending = "runtime.direct_compensation_pending";
    public SemaphoreSlim Gate { get; } = new(1, 1);
    private readonly IDataProtector _protector = protection.CreateProtector("RelaxKonOS.Mihomo.Publication.v1");
    private readonly IDataProtector _scheduleProtector = protection.CreateProtector("RelaxKonOS.Mihomo.PublicationSchedule.v1");
    private string StatePath => Path.Combine(paths.GetStateDirectory(), "mihomo-publication.protected");
    private const int MaximumBytes = 32 * 1024 * 1024;

    /// <summary>Uncoordinated file writers cannot bypass an established or unresolved authority. An
    /// unreadable authority is unknown, never evidence that the old direct-write path is available.</summary>
    public async Task<string?> UncoordinatedWriteProblemAsync(CancellationToken ct)
    {
        try
        {
            var state = await ReadAsync(ct);
            return state.Pending is not null || state.DirectReload is not null ? RelaxKonOS.Protocol.Proxy.ProxyProblemCodes.RecoveryRequired
                : state.Published is not null ? RelaxKonOS.Protocol.Proxy.ProxyProblemCodes.NotSupported : null;
        }
        catch (Exception ex) when (ex is RuntimePolicyException or IOException or UnauthorizedAccessException)
        { return RelaxKonOS.Protocol.Proxy.ProxyProblemCodes.RecoveryRequired; }
    }

    // Direct callers hold Gate through checkpoint, dispatch, application commit and cleanup.
    internal async Task<MihomoDirectReload> BeginDirectReloadAsync(string? previous, string candidate, CancellationToken ct,
        MihomoProfilePublication? profile = null, Guid? operationId = null, Func<Task>? requireCurrent = null)
    {
        var state = await ReadAsync(ct);
        if (state.Published is not null || state.Pending is not null || state.DirectReload is not null)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        var checkpoint = new MihomoDirectReload(operationId ?? Guid.NewGuid(), previous, Identity(candidate), profile);
        if (state.HasDirectCompletion(checkpoint.OperationId) || state.DirectCompensations?.ContainsKey(checkpoint.OperationId) == true
            || state.SubscriptionRefreshCompletions?.ContainsKey(checkpoint.OperationId) == true
            || state.SubscriptionActivationCompletions?.ContainsKey(checkpoint.OperationId) == true)
            throw new RuntimePolicyException("runtime.idempotency_conflict");
        await SaveAsync(state with { Revision = checked(state.Revision + 1), DirectReload = checkpoint }, ct, requireCurrent);
        return checkpoint;
    }

    internal async Task CompleteDirectReloadAsync(Guid operationId)
    {
        var state = await ReadAsync(CancellationToken.None);
        if (state.DirectReload is not { ProfileReloadConfirmed: false, ConfirmedSettings: null } direct || direct.OperationId != operationId)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        await SaveAsync(state with { Revision = checked(state.Revision + 1), DirectReload = null,
            SubscriptionActivationCompletions = CompleteSubscription(state.SubscriptionActivationCompletions,
                operationId, direct.Profile?.ActivationSubscriptionId is not null, false) }, CancellationToken.None);
    }

    internal async Task ConfirmDirectProfileReloadAsync(Guid operationId)
    {
        var state = await ReadAsync(CancellationToken.None);
        if (state.DirectReload is not { Profile: not null, ProfileReloadConfirmed: false } direct || direct.OperationId != operationId)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        await SaveAsync(state with
        {
            Revision = checked(state.Revision + 1),
            DirectReload = direct with { ProfileReloadConfirmed = true }
        }, CancellationToken.None);
    }

    internal async Task<MihomoPublicationState> ConfirmDirectSettingsAsync(Guid operationId, MihomoSettingsPublication intent,
        bool trackedHostPolicy = false)
    {
        var state = await ReadAsync(CancellationToken.None);
        if (state.DirectReload is not { Profile: null, ConfirmedSettings: null } direct || direct.OperationId != operationId
            || trackedHostPolicy == MihomoSettingsPublicationFiles.HasSameHostProxyPolicy(intent.Previous, intent.Candidate))
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        var confirmed = state with
        {
            Revision = checked(state.Revision + 1),
            DirectReload = direct with { ConfirmedSettings = intent, TrackedHostPolicy = trackedHostPolicy }
        };
        await SaveAsync(confirmed, CancellationToken.None);
        return confirmed;
    }

    internal Task SupersedeTrackedHostPolicyUnderGateAsync(MihomoPublicationState state)
    {
        if (state.DirectReload is not { TrackedHostPolicy: true, HostGuardSuperseded: false } direct)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        return SaveAsync(state with
        {
            Revision = checked(state.Revision + 1),
            DirectReload = direct with { HostGuardSuperseded = true, HostGuardDeferred = false }
        }, CancellationToken.None);
    }

    internal Task DeferTrackedHostGuardUnderGateAsync(MihomoPublicationState state)
    {
        if (state.DirectReload is not { RequiresSavedListener: true, HostGuardSuperseded: false } direct)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        if (direct.HostGuardDeferred) return Task.CompletedTask;
        return SaveAsync(state with
        {
            Revision = checked(state.Revision + 1),
            DirectReload = direct with { HostGuardDeferred = true }
        }, CancellationToken.None);
    }

    internal async Task<MihomoPublicationState> AdvanceDirectCompensationUnderGateAsync(MihomoPublicationState state,
        MihomoDirectCompensationStage stage)
    {
        var direct = state.DirectReload;
        if (direct is not { CanCompensate: true } || (stage switch
            {
                MihomoDirectCompensationStage.ReloadDispatched => direct.Compensation is not null,
                MihomoDirectCompensationStage.ReloadConfirmed => direct.Compensation?.Stage != MihomoDirectCompensationStage.ReloadDispatched,
                MihomoDirectCompensationStage.HostDispatched => direct.Compensation?.Stage != MihomoDirectCompensationStage.ReloadConfirmed,
                _ => true
            }))
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        var next = state with
        {
            Revision = checked(state.Revision + 1),
            DirectReload = direct with
            {
                HostGuardSuperseded = true,
                HostGuardDeferred = false,
                Compensation = new MihomoDirectCompensation(direct.Compensation?.Id ?? Guid.NewGuid(), stage)
            }
        };
        await SaveAsync(next, CancellationToken.None);
        return next;
    }

    internal async Task<RuntimeSwitchResult> CompleteDirectCompensationUnderGateAsync(MihomoPublicationState state)
    {
        if (state.DirectReload is not { Compensation: { Stage: MihomoDirectCompensationStage.HostDispatched } compensation } direct)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        var completed = state.DirectCompensations is { } prior ? new Dictionary<Guid, Guid>(prior) : [];
        completed.Add(direct.OperationId, compensation.Id);
        var next = state with { Revision = checked(state.Revision + 1), DirectReload = null, DirectCompensations = completed };
        await SaveAsync(next, CancellationToken.None);
        return next.DirectCompensationReceipt(direct.OperationId)!;
    }

    internal async Task RestoreDirectCompensationConfigurationUnderGateAsync(MihomoDirectReload direct)
    {
        var active = Path.Combine(paths.GetProtectedConfigurationDirectory(), "active.yaml");
        RuntimeSourceStore.RequireNoLinks(active);
        if (direct.PreviousYaml is not { } previous || !File.Exists(active)
            || Identity(await File.ReadAllTextAsync(active, CancellationToken.None)) != direct.CandidateIdentity)
            throw new RuntimePolicyException("runtime.configuration_drift");
        var mode = OperatingSystem.IsWindows() ? (UnixFileMode?)null : File.GetUnixFileMode(active);
        await SaveAtomicAsync(active, Encoding.UTF8.GetBytes(previous), CancellationToken.None, mode);
    }

    internal async Task<RuntimeSwitchResult> RecoverDirectReloadUnderGateAsync(MihomoPublicationState state,
        IProxyProfileRepository? profiles, CancellationToken ct, MihomoSettingsPublicationFiles? settingsFiles = null)
    {
        var checkpoint = state.DirectReload ?? throw new RuntimePolicyException("runtime.recovery_absent");
        if (checkpoint.Compensation is { } compensation)
            return new RuntimeSwitchResult(checkpoint.OperationId, RuntimeSwitchOutcome.RecoveryRequired, checkpoint.ProblemCode, compensation.Id);
        var active = Path.Combine(paths.GetProtectedConfigurationDirectory(), "active.yaml");
        var matches = await MatchesCandidateAsync(ct);
        if (!checkpoint.ProfileReloadConfirmed && checkpoint.ConfirmedSettings is null)
        {
            switch (matches)
            {
                // This is disk-only recovery. The live result and the original checkpoint remain unknown.
                case true when checkpoint.PreviousYaml is { } previous:
                    await SaveAtomicAsync(active, Encoding.UTF8.GetBytes(previous), ct);
                    break;
                case true:
                    File.Delete(active);
                    break;
            }

            return new RuntimeSwitchResult(checkpoint.OperationId, RuntimeSwitchOutcome.RecoveryRequired, DirectReloadUnverified);
        }

        if (!matches) return Pending();
        var profileReceipts = state.DirectProfileCompletions;
        var settingsReceipts = state.DirectSettingsCompletions;
        if (checkpoint.ConfirmedSettings is { } settings)
        {
            if (settingsFiles is null) return Pending();
            if (checkpoint.TrackedHostPolicy && (checkpoint.HostGuardSuperseded
                || !await settingsFiles.MatchesTrackedEffectAsync(checkpoint.OperationId, settings, ct))) return Pending();
            await settingsFiles.CommitFileAsync(settings, CancellationToken.None);
            settingsReceipts = settingsReceipts is { } prior ? new HashSet<Guid>(prior) : [];
            settingsReceipts.Add(checkpoint.OperationId);
        }
        else
        {
            if (profiles is null) return Pending();
            await profiles.CommitPublicationAsync(checkpoint.OperationId, checkpoint.Profile!, checkpoint.CandidateIdentity, CancellationToken.None);
            profileReceipts = profileReceipts is { } prior ? new HashSet<Guid>(prior) : [];
            profileReceipts.Add(checkpoint.OperationId);
        }
        if (!await MatchesCandidateAsync(CancellationToken.None))
            return Pending();
        await SaveAsync(state with
        {
            Revision = checked(state.Revision + 1),
            DirectReload = null,
            DirectProfileCompletions = profileReceipts,
            DirectSettingsCompletions = settingsReceipts,
            SubscriptionRefreshCompletions = CompleteSubscription(state.SubscriptionRefreshCompletions,
                checkpoint.OperationId, checkpoint.Profile?.Refresh is not null, true),
            SubscriptionActivationCompletions = CompleteSubscription(state.SubscriptionActivationCompletions,
                checkpoint.OperationId, checkpoint.Profile?.ActivationSubscriptionId is not null, true)
        }, CancellationToken.None);
        return new RuntimeSwitchResult(checkpoint.OperationId, RuntimeSwitchOutcome.Succeeded, null);

        RuntimeSwitchResult Pending() => new(checkpoint.OperationId, RuntimeSwitchOutcome.RecoveryRequired, checkpoint.ProblemCode);

        async Task<bool> MatchesCandidateAsync(CancellationToken token)
        {
            RuntimeSourceStore.RequireNoLinks(active);
            return File.Exists(active) && Identity(await File.ReadAllTextAsync(active, token)) == checkpoint.CandidateIdentity;
        }
    }

    public async Task<MihomoPublicationState> ReadAsync(CancellationToken ct)
    {
        await using var input = OpenState();
        return input is null ? MihomoPublicationState.Empty : await DecodeAsync(input, ct);
    }

    private FileStream? OpenState()
    {
        RuntimeSourceStore.RequireNoLinks(StatePath);
        if (Directory.Exists(StatePath)) throw new RuntimePolicyException("runtime.publication_state_invalid");
        try { return new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private async Task<MihomoPublicationState> DecodeAsync(FileStream input, CancellationToken ct)
    {
        if (input.Length is 0 or > MaximumBytes) throw new RuntimePolicyException("runtime.publication_state_invalid");
        var bytes = new byte[checked((int)input.Length)]; await input.ReadExactlyAsync(bytes, ct);
        try
        {
            var plain = _protector.Unprotect(bytes);
            try
            {
                var state = RuntimeJson.Read<MihomoPublicationState>(plain);
                Validate(state);
                return state;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (CryptographicException) { throw new RuntimePolicyException("runtime.publication_state_invalid"); }
    }

    internal async Task<Guid?> ReadPendingIdentityAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            await using var input = OpenState();
            if (input is null) return null;
            if (input.Length is 0 or > MaximumBytes) throw new RuntimePolicyException("runtime.publication_state_invalid");
            var digest = await SHA256.HashDataAsync(input, ct);
            var indexPath = StatePath + ".schedule";
            try
            {
                RuntimeSourceStore.RequireNoLinks(indexPath);
                await using var index = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var protectedIndex = new byte[1025];
                var count = await index.ReadAtLeastAsync(protectedIndex, protectedIndex.Length, false, ct);
                if (count < protectedIndex.Length)
                {
                    var bytes = _scheduleProtector.Unprotect(protectedIndex[..count]);
                    if (bytes.Length == 48 && bytes.AsSpan(0, 32).SequenceEqual(digest))
                    {
                        var operation = new Guid(bytes.AsSpan(32));
                        return operation == Guid.Empty ? null : operation;
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or RuntimePolicyException) { }

            input.Position = 0;
            var state = await DecodeAsync(input, ct);
            var pending = state.Pending?.OperationId ?? state.DirectReload?.OperationId;
            await TrySaveScheduleAsync(digest, pending, ct);
            return pending;
        }
        finally { Gate.Release(); }
    }

    private async Task TrySaveScheduleAsync(byte[] digest, Guid? pending, CancellationToken ct)
    {
        try
        {
            var bytes = new byte[48];
            digest.CopyTo(bytes, 0);
            (pending ?? Guid.Empty).TryWriteBytes(bytes.AsSpan(32));
            await SaveAtomicAsync(StatePath + ".schedule", _scheduleProtector.Protect(bytes), ct);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or RuntimePolicyException) { }
    }

    public Task<MihomoPublicationState> BeginAsync(Guid operationId, long expectedRevision,
        MihomoPublishedRuntime candidate, CancellationToken ct) => BeginCoreAsync(operationId, expectedRevision, candidate, null, null, null, ct);

    public Task<MihomoPublicationState> BeginConfigurationAsync(Guid operationId, long expectedRevision,
        MihomoPublishedRuntime candidate, RuntimeConfigurationPlan plan, CancellationToken ct, MihomoSettingsPublication? settings = null,
        MihomoProfilePublication? profile = null, MihomoTunNetworkIntent? tunIntent = null, Func<Task>? requireCurrent = null) =>
        BeginCoreAsync(operationId, expectedRevision, candidate, plan, null, null, ct, settings, profile, tunIntent, requireCurrent);

    public Task<MihomoPublicationState> BeginInstallationAsync(Guid operationId, long expectedRevision,
        MihomoPublishedRuntime candidate, RuntimeChangePlan plan, CancellationToken ct) =>
        BeginCoreAsync(operationId, expectedRevision, candidate, null, plan, null, ct);

    public async Task<MihomoPublicationState> BeginRemovalAsync(Guid operationId, long expectedRevision,
        RuntimeChangePlan plan, MihomoSettingsPublication settings, CancellationToken ct)
    {
        MihomoSettingsPublicationFiles.ValidateRemoval(settings);
        var current = await ReadAsync(ct);
        if (current.Published is not { } published) throw new RuntimePolicyException("runtime.publication_unconfirmed");
        return await BeginCoreAsync(operationId, expectedRevision, published, null, null, plan, ct, settings);
    }

    private async Task<MihomoPublicationState> BeginCoreAsync(Guid operationId, long expectedRevision,
        MihomoPublishedRuntime candidate, RuntimeConfigurationPlan? plan, RuntimeChangePlan? installationPlan,
        RuntimeChangePlan? removalPlan, CancellationToken ct, MihomoSettingsPublication? settings = null,
        MihomoProfilePublication? profile = null, MihomoTunNetworkIntent? tunIntent = null, Func<Task>? requireCurrent = null)
    {
        if (operationId == Guid.Empty) throw new RuntimePolicyException("runtime.operation_id_invalid");
        MihomoRuntimeMaterial.Validate(candidate);
        var current = await ReadAsync(ct);
        var identity = Identity(candidate.Yaml);
        if (current.DirectReload is not null) throw new RuntimePolicyException("runtime.publication_unconfirmed");
        if (current.Pending is { } pending)
        {
            if (pending.OperationId == operationId && RuntimeJson.Serialize(pending.Candidate).AsSpan().SequenceEqual(RuntimeJson.Serialize(candidate))
                && RuntimeJson.Serialize(pending.ConfigurationPlan).AsSpan().SequenceEqual(RuntimeJson.Serialize(plan)))
            {
                if (RuntimeJson.Serialize(pending.InstallationPlan).AsSpan().SequenceEqual(RuntimeJson.Serialize(installationPlan))
                    && RuntimeJson.Serialize(pending.RemovalPlan).AsSpan().SequenceEqual(RuntimeJson.Serialize(removalPlan))
                    && RuntimeJson.Serialize(pending.Settings).AsSpan().SequenceEqual(RuntimeJson.Serialize(settings))
                    && RuntimeJson.Serialize(pending.Profile).AsSpan().SequenceEqual(RuntimeJson.Serialize(profile))
                    && pending.TunIntent == tunIntent) return current;
                throw new RuntimePolicyException("runtime.idempotency_conflict");
            }
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        }
        if (current.Revision != expectedRevision || current.LastOperationId == operationId)
            throw new RuntimePolicyException("runtime.state_revision_conflict");
        if (current.SubscriptionActivationCompletions?.ContainsKey(operationId) == true)
            throw new RuntimePolicyException("runtime.idempotency_conflict");
        var next = current with { Revision = checked(current.Revision + 1), Pending = new MihomoPendingPublication(operationId, candidate, identity, plan, installationPlan, removalPlan, settings, profile, tunIntent) };
        await SaveAsync(next, ct, requireCurrent);
        return next;
    }

    /// <summary>The caller supplies the identity proved by the fixed Helper, never a client acknowledgement.</summary>
    public async Task<MihomoPublicationState> ConfirmAsync(Guid operationId, string observedIdentity, CancellationToken ct)
    {
        var current = await ReadAsync(ct);
        if (current.Pending is null && current.LastOperationId == operationId && current.Identity == observedIdentity) return current;
        if (current.Pending is not { } pending || pending.OperationId != operationId || pending.Identity != observedIdentity)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        if (pending.RemovalPlan is not null) throw new RuntimePolicyException("runtime.publication_unconfirmed");
        var next = current with { Revision = checked(current.Revision + 1), Published = pending.Candidate,
            Identity = pending.Identity, LastOperationId = operationId, Pending = null,
            SubscriptionRefreshCompletions = CompleteSubscription(current.SubscriptionRefreshCompletions, operationId, pending.Profile?.Refresh is not null, true),
            SubscriptionActivationCompletions = CompleteSubscription(current.SubscriptionActivationCompletions, operationId, pending.Profile?.ActivationSubscriptionId is not null, true),
            LastConfiguration = pending.ConfigurationPlan is null ? null : new MihomoPublicationCompletion(operationId, ConfigurationRequestHash(pending.ConfigurationPlan, pending.Candidate, pending.Settings, pending.Profile), true, false),
            LastInstallation = pending.InstallationPlan is null ? current.LastInstallation
                : new MihomoPublicationCompletion(operationId, InstallationRequestHash(pending.InstallationPlan, pending.Candidate), true, false) };
        await SaveAsync(next, ct);
        return next;
    }

    /// <summary>Rollback can close a publication only after the previous identity has been re-observed.</summary>
    public async Task<MihomoPublicationState> AbortAsync(Guid operationId, string? restoredIdentity, bool notStarted, CancellationToken ct)
    {
        var current = await ReadAsync(ct);
        if (current.Pending?.OperationId != operationId || restoredIdentity != current.Identity)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        var next = current with { Revision = checked(current.Revision + 1), Pending = null,
            SubscriptionRefreshCompletions = CompleteSubscription(current.SubscriptionRefreshCompletions, operationId, current.Pending.Profile?.Refresh is not null, false),
            SubscriptionActivationCompletions = CompleteSubscription(current.SubscriptionActivationCompletions, operationId, current.Pending.Profile?.ActivationSubscriptionId is not null, false),
            LastConfiguration = current.Pending.ConfigurationPlan is null ? current.LastConfiguration
                : new MihomoPublicationCompletion(operationId, ConfigurationRequestHash(current.Pending.ConfigurationPlan, current.Pending.Candidate, current.Pending.Settings, current.Pending.Profile), false, notStarted),
            LastInstallation = current.Pending.InstallationPlan is null ? current.LastInstallation
                : new MihomoPublicationCompletion(operationId, InstallationRequestHash(current.Pending.InstallationPlan, current.Pending.Candidate), false, notStarted),
            LastRemoval = current.Pending.RemovalPlan is null ? current.LastRemoval
                : new MihomoPublicationCompletion(operationId, RemovalRequestHash(current.Pending.RemovalPlan), false, notStarted) };
        await SaveAsync(next, ct);
        return next;
    }

    private static Dictionary<Guid, MihomoSubscriptionPublicationCompletion>? CompleteSubscription(
        Dictionary<Guid, MihomoSubscriptionPublicationCompletion>? prior, Guid operationId, bool tracked, bool confirmed)
    {
        if (!tracked) return prior;
        var completions = prior is null ? [] : new Dictionary<Guid, MihomoSubscriptionPublicationCompletion>(prior);
        completions.Add(operationId, new MihomoSubscriptionPublicationCompletion(confirmed, DateTimeOffset.UtcNow));
        return completions;
    }

    /// <summary>Called only after the exact successful removal receipt, absence and retained/deleted identity are measured.</summary>
    public async Task<MihomoPublicationState> CompleteRemovalAsync(Guid operationId, string? observedIdentity, CancellationToken ct)
    {
        var current = await ReadAsync(ct);
        if (current.Pending is not { RemovalPlan: { } plan } pending || pending.OperationId != operationId
            || observedIdentity != (plan.Request.KeepData ? current.Identity : null))
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        var next = current with { Revision = checked(current.Revision + 1), Pending = null,
            Published = plan.Request.KeepData ? current.Published : null,
            Identity = plan.Request.KeepData ? current.Identity : null,
            LastOperationId = plan.Request.KeepData ? current.LastOperationId : null,
            LastConfiguration = plan.Request.KeepData ? current.LastConfiguration : null,
            LastInstallation = plan.Request.KeepData ? current.LastInstallation : null,
            LastRemoval = new MihomoPublicationCompletion(operationId, RemovalRequestHash(plan), true, false) };
        await SaveAsync(next, ct);
        return next;
    }

    private async Task SaveAsync(MihomoPublicationState state, CancellationToken ct, Func<Task>? requireCurrent = null)
    {
        Validate(state);
        var directory = Path.GetDirectoryName(StatePath)!;
        RuntimeSourceStore.RequireNoLinks(directory);
        if (!Directory.Exists(directory))
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var plain = RuntimeJson.Serialize(state);
        try
        {
            var bytes = _protector.Protect(plain);
            if (bytes.Length > MaximumBytes) throw new RuntimePolicyException("runtime.publication_state_invalid");
            if (requireCurrent != null) await requireCurrent();
            await SaveAtomicAsync(StatePath, bytes, ct, requireCurrent: requireCurrent);
            // The schedule is a rebuildable index. Only advertise committed work.
            await TrySaveScheduleAsync(SHA256.HashData(bytes), state.Pending?.OperationId ?? state.DirectReload?.OperationId,
                CancellationToken.None);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static async Task SaveAtomicAsync(string path, byte[] bytes, CancellationToken ct, UnixFileMode? mode = null, Func<Task>? requireCurrent = null)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".publication";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(temporary, options)) { await output.WriteAsync(bytes, ct); output.Flush(true); }
            if (!OperatingSystem.IsWindows() && mode is { } preservedMode) File.SetUnixFileMode(temporary, preservedMode);
            if (requireCurrent != null) await requireCurrent();
            ct.ThrowIfCancellationRequested();
            RuntimeSourceStore.RequireNoLinks(path);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    public static string Identity(string yaml) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(yaml)));
    public static string ConfigurationRequestHash(RuntimeConfigurationPlan plan, MihomoPublishedRuntime candidate, MihomoSettingsPublication? settings = null, MihomoProfilePublication? profile = null) =>
        Convert.ToHexString(SHA256.HashData(RuntimeJson.Serialize(new { Plan = plan, Candidate = candidate, Settings = settings, Profile = profile })));
    public static string InstallationRequestHash(RuntimeChangePlan plan, MihomoPublishedRuntime candidate) =>
        Convert.ToHexString(SHA256.HashData(RuntimeJson.Serialize(new { Plan = plan, Candidate = candidate })));
    public static string RemovalRequestHash(RuntimeChangePlan plan) => Convert.ToHexString(SHA256.HashData(RuntimeJson.Serialize(plan)));

    private static void Validate(MihomoPublicationState state)
    {
        if (state.SchemaVersion != 1 || state.Revision < 0 || (state.Published is null) != (state.Identity is null)
            || (state.Published is null) != (state.LastOperationId is null) || state.LastOperationId == Guid.Empty)
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.HasDirectCompletion(Guid.Empty))
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.DirectCompensations?.Any(entry => entry.Key == Guid.Empty || entry.Value == Guid.Empty
            || entry.Key == entry.Value || state.HasDirectCompletion(entry.Key)) == true)
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.DirectReload is { } direct)
        {
            if (state.Pending is not null || state.Published is not null || direct.OperationId == Guid.Empty
                || direct.CandidateIdentity is not { Length: 64 } || !direct.CandidateIdentity.All(Uri.IsHexDigit)
                || direct.PreviousYaml is { } previous && Encoding.UTF8.GetByteCount(previous) > 2 * 1024 * 1024
                || direct.ProfileReloadConfirmed && direct.Profile is null
                || state.HasDirectCompletion(direct.OperationId)
                || state.DirectCompensations?.ContainsKey(direct.OperationId) == true
                || state.SubscriptionRefreshCompletions?.ContainsKey(direct.OperationId) == true
                || state.SubscriptionActivationCompletions?.ContainsKey(direct.OperationId) == true)
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            direct.Profile?.Validate();
            if (direct.ConfirmedSettings is { } settings)
            {
                MihomoSettingsPublicationFiles.Validate(settings);
                if (direct.Profile is not null || direct.TrackedHostPolicy == MihomoSettingsPublicationFiles.HasSameHostProxyPolicy(settings.Previous, settings.Candidate))
                    throw new RuntimePolicyException("runtime.publication_state_invalid");
            }
            if (direct.TrackedHostPolicy && direct.ConfirmedSettings is null || direct.HostGuardSuperseded && !direct.TrackedHostPolicy)
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            if (direct.HostGuardDeferred && (!direct.RequiresSavedListener || direct.HostGuardSuperseded))
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            if (direct.Compensation is { } compensation && (!direct.HostGuardSuperseded || !direct.CanCompensate || compensation.Id == Guid.Empty
                || compensation.Id == direct.OperationId || !Enum.IsDefined(compensation.Stage)))
                throw new RuntimePolicyException("runtime.publication_state_invalid");
        }
        if (state.LastConfiguration is { } completed && (completed.OperationId == Guid.Empty
            || completed.RequestHash is not { Length: 64 } || !completed.RequestHash.All(Uri.IsHexDigit) || state.Published is null
            || completed.Confirmed && completed.NotStarted))
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.SubscriptionRefreshCompletions?.Any(entry => entry.Key == Guid.Empty || entry.Value is null
            || entry.Value.CompletedAt == default) == true)
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.SubscriptionActivationCompletions?.Any(entry => entry.Key == Guid.Empty || entry.Value is null
            || entry.Value.CompletedAt == default || state.Pending?.OperationId == entry.Key
            || state.SubscriptionRefreshCompletions?.ContainsKey(entry.Key) == true) == true)
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.LastInstallation is { } installed && (installed.OperationId == Guid.Empty
            || installed.RequestHash is not { Length: 64 } || !installed.RequestHash.All(Uri.IsHexDigit)
            || installed.Confirmed && (installed.NotStarted || state.Published is null)))
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.LastRemoval is { } removed && (removed.OperationId == Guid.Empty
            || removed.RequestHash is not { Length: 64 } || !removed.RequestHash.All(Uri.IsHexDigit) || removed.Confirmed && removed.NotStarted))
            throw new RuntimePolicyException("runtime.publication_state_invalid");
        if (state.Published is { } published)
        {
            MihomoRuntimeMaterial.Validate(published);
            if (Identity(published.Yaml) != state.Identity) throw new RuntimePolicyException("runtime.publication_state_invalid");
        }
        if (state.Pending is { } pending)
        {
            MihomoRuntimeMaterial.Validate(pending.Candidate);
            if (pending.OperationId == Guid.Empty || pending.Identity != Identity(pending.Candidate.Yaml))
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            if ((pending.ConfigurationPlan is null ? 0 : 1) + (pending.InstallationPlan is null ? 0 : 1)
                + (pending.RemovalPlan is null ? 0 : 1) > 1)
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            if (pending.RemovalPlan is { } removal && (state.Published is null || removal.RuntimeId != "mihomo"
                || removal.Request is null || removal.Request.Change != RuntimeChange.Uninstall || removal.Release is not null
                || removal.Request.ReleaseId is not null || removal.Request.InstallationId == Guid.Empty
                || string.IsNullOrWhiteSpace(removal.PreviousReleaseId)
                || string.IsNullOrWhiteSpace(removal.Request.HostId) || removal.Request.ExpectedStateRevision < 0
                || string.IsNullOrWhiteSpace(removal.Request.IdempotencyKey) || removal.Request.IdempotencyKey.Length > 128
                || removal.Request.IdempotencyKey.Any(c => c < 33 || c > 126)
                || !RuntimeJson.Serialize(state.Published).AsSpan().SequenceEqual(RuntimeJson.Serialize(pending.Candidate))))
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            if (pending.InstallationPlan is { } installation && (installation.RuntimeId != "mihomo"
                || installation.Request.Change != RuntimeChange.Install || installation.Release is null
                || installation.Release.RuntimeId != "mihomo" || installation.Request.InstallationId == Guid.Empty
                || string.IsNullOrWhiteSpace(installation.Request.HostId) || installation.Request.ExpectedStateRevision < 0
                || installation.Request.ExpectedTrustRevision < 1 || installation.Request.ExpectedCatalogRevision < 1
                || installation.Request.ReleaseId != installation.Release.ReleaseId || installation.PreviousReleaseId is not null
                || state.Published is not null && !RuntimeJson.Serialize(state.Published).AsSpan().SequenceEqual(RuntimeJson.Serialize(pending.Candidate))))
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            if (pending.RemovalPlan is not null && pending.Settings is null)
                throw new RuntimePolicyException("runtime.publication_state_invalid");
            if (pending.Settings is { } settings)
            {
                MihomoSettingsPublicationFiles.Validate(settings);
                if (pending.RemovalPlan is not null) MihomoSettingsPublicationFiles.ValidateRemoval(settings);
                else if (pending.ConfigurationPlan is null || state.Published is null
                    || !RuntimeJson.Serialize(MihomoSettingsPublicationFiles.Candidate(state.Published, settings.Candidate))
                        .AsSpan().SequenceEqual(RuntimeJson.Serialize(pending.Candidate)))
                    throw new RuntimePolicyException("runtime.publication_state_invalid");
            }
            if (pending.Profile is { } profile)
            {
                profile.Validate();
                if (pending.ConfigurationPlan is null) throw new RuntimePolicyException("runtime.publication_state_invalid");
            }
            switch (pending.ConfigurationPlan)
            {
                case { } plan when (state.Published is null || plan.RuntimeId != "mihomo"
                                                            || plan.InstallationId == Guid.Empty || plan.ActiveRevisionId == Guid.Empty || string.IsNullOrWhiteSpace(plan.HostId)
                                                            || plan.ExpectedStateRevision < 0 || plan.PreviousIdentity != state.Identity || plan.CandidateIdentity != pending.Identity
                                                            || (plan.PreviousIdentity == plan.CandidateIdentity && pending.Settings is null && pending.Profile is null) || string.IsNullOrWhiteSpace(plan.IdempotencyKey)
                                                            || plan.IdempotencyKey.Length > 128 || plan.IdempotencyKey.Any(c => c < 33 || c > 126)):
                    throw new RuntimePolicyException("runtime.publication_state_invalid");
                case { } configuration:
                    MihomoRuntimeMaterial.RequireConfigurationTunIntent(pending.OperationId, configuration, pending.Candidate, pending.TunIntent);
                    break;
                default:
                {
                    if (pending.TunIntent is not null) throw new RuntimePolicyException("runtime.publication_state_invalid");
                    break;
                }
            }
        }
    }
}
