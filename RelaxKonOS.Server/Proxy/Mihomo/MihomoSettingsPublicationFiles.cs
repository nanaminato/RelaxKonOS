using System.Security.Cryptography;
using System.Globalization;
using RelaxKonOS.Protocol.ManagedRuntimes;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Proxy.Platform;

namespace RelaxKonOS.Server.Proxy.Mihomo;

/// <summary>Frozen application settings intent. Never a public DTO or a Helper authorization.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MihomoSettingsPublication([property: JsonRequired] string? PreviousIdentity,
    [property: JsonRequired] ProxySettingsDto Previous, [property: JsonRequired] ProxySettingsDto Candidate);

/// <summary>Reconciles the exact settings file and the ownership-aware host proxy after a measured runtime commit.
/// Every caller owns the publication gate; failures leave the encrypted intent pending for recovery.</summary>
public sealed class MihomoSettingsPublicationFiles(IProxyPlatformPaths paths, IHostSystemProxyService systemProxy)
{
    private string SettingsPath => Path.Combine(paths.GetStateDirectory(), "mihomo-settings.json");

    internal async Task<MihomoSettingsPublication> CaptureAsync(ProxySettingsDto previous, ProxySettingsDto candidate, CancellationToken ct)
    {
        var bytes = await ReadBytesAsync(ct);
        if (bytes is not null)
        {
            try
            {
                var current = ProxySettingsReader.Decode(bytes);
                if (current != ProxySettingsReader.Normalize(previous)) Fail();
            }
            catch (InvalidDataException) { Fail(); }
        }
        else if (ProxySettingsReader.Normalize(previous) != ProxySettingsReader.Defaults) Fail();
        var intent = new MihomoSettingsPublication(bytes is null ? null : Identity(bytes), ProxySettingsReader.Normalize(previous), ProxySettingsReader.Normalize(candidate));
        Validate(intent);
        return intent;
    }

    internal async Task<MihomoSettingsPublication> CaptureRemovalAsync(CancellationToken ct)
    {
        var bytes = await ReadBytesAsync(ct);
        var previous = ProxySettingsReader.Defaults;
        if (bytes is not null)
        {
            try { previous = ProxySettingsReader.Decode(bytes); }
            catch (InvalidDataException) { Fail(); }
        }
        var intent = await CaptureAsync(previous, previous with { SystemProxyEnabled = false }, ct);
        ValidateRemoval(intent);
        return intent;
    }

    internal static void ValidateRemoval(MihomoSettingsPublication settings)
    {
        if (settings is null) throw new RuntimePolicyException("runtime.removal_settings_invalid");
        Validate(settings);
        if (settings.Candidate != (settings.Previous with { SystemProxyEnabled = false }))
            throw new RuntimePolicyException("runtime.removal_settings_invalid");
    }

    internal Task CommitRemovalAsync(MihomoSettingsPublication intent, CancellationToken ct)
    {
        ValidateRemoval(intent);
        return CommitCoreAsync(intent, requireHostProof: true, ct);
    }

    internal static MihomoPublishedRuntime Candidate(
        MihomoPublishedRuntime previous, ProxySettingsDto settings)
    {
        var activation = MihomoManagedConfiguration.ReadTunActivation(previous.Yaml);
        var yaml = MihomoManagedConfiguration.WithServerControllerSettings(
            MihomoManagedConfiguration.WithServerGeoDataSettings(
                MihomoManagedConfiguration.WithRuntimeSettings(
                    MihomoManagedConfiguration.WithManagedTunSettings(previous.Yaml, settings,
                        activation.Enabled, activation.RouteExclusions), settings)),
            new MihomoControllerOptions { Endpoint = new Uri("http://127.0.0.1:" + previous.ControllerPort.ToString(CultureInfo.InvariantCulture) + "/") }, previous.ControllerSecret);
        return MihomoConfigurationPolicy.Describe(yaml).Material;
    }

    internal static void Validate(MihomoSettingsPublication settings)
    {
        if (settings.Previous is null || settings.Candidate is null
            || settings.PreviousIdentity is { } identity && (identity.Length != 64 || !identity.All(Uri.IsHexDigit))) Fail();
        foreach (var value in new[] { settings.Previous, settings.Candidate })
            if (value.MixedPort is < 1 or > 65535 || value.SystemProxyHost is not { Length: > 0 and <= 128 }
                || value.LogLevel is not ("silent" or "error" or "warning" or "info" or "debug")
                || value.Tun is null || value.SystemProxy is null || JsonSerializer.SerializeToUtf8Bytes(value).Length > ProxySettingsReader.MaximumBytes) Fail();
    }

    internal async Task VerifyAsync(MihomoSettingsPublication intent, bool allowCandidate, CancellationToken ct)
    {
        Validate(intent);
        var current = await ReadBytesAsync(ct);
        var identity = current is null ? null : Identity(current);
        if (identity != intent.PreviousIdentity && (!allowCandidate || identity != Identity(JsonSerializer.SerializeToUtf8Bytes(intent.Candidate)))) Fail();
    }

    internal Task CommitAsync(MihomoSettingsPublication intent, CancellationToken ct) => CommitCoreAsync(intent, requireHostProof: false, ct);

    internal bool SupportsTrackedHostPolicy => systemProxy is ITrackedHostSystemProxy { Supported: true };

    internal Task<bool> ApplyTrackedAsync(Guid id, MihomoSettingsPublication intent, CancellationToken ct) =>
        systemProxy is ITrackedHostSystemProxy { Supported: true } tracked
            ? tracked.ApplyTrackedAsync(id, intent.Candidate, ct) : Task.FromResult(false);

    internal async Task<bool> MatchesTrackedEffectAsync(Guid id, MihomoSettingsPublication intent, CancellationToken ct) =>
        await ObserveTrackedEffectAsync(id, intent, ct) is { Applied: true, Current: true };

    internal Task<LinuxSystemProxyReceipt?> ObserveTrackedEffectAsync(Guid id, MihomoSettingsPublication intent, CancellationToken ct) =>
        systemProxy is ITrackedHostSystemProxy { Supported: true } tracked
            ? tracked.ObserveTrackedEffectAsync(id, intent.Candidate, ct) : Task.FromResult<LinuxSystemProxyReceipt?>(null);

    internal static bool HasSameHostProxyPolicy(ProxySettingsDto previous, ProxySettingsDto candidate) =>
        !previous.SystemProxyEnabled && !candidate.SystemProxyEnabled
        || previous.SystemProxyEnabled && candidate.SystemProxyEnabled
            && previous.SystemProxyHost == candidate.SystemProxyHost && previous.MixedPort == candidate.MixedPort
            && previous.SystemProxy == candidate.SystemProxy;

    private async Task CommitCoreAsync(MihomoSettingsPublication intent, bool requireHostProof, CancellationToken ct)
    {
        await VerifyAsync(intent, allowCandidate: true, ct);
        // The host adapter preserves unrelated/external edits and journals its own original values.
        var problem = await systemProxy.ApplyAsync(intent.Candidate, intent.Previous, enforce: false, ct);
        if (requireHostProof && problem == ProxyProblemCodes.PrivilegedOperationUnavailable)
            throw new RuntimePolicyException("runtime.helper_unavailable");
        if (problem is not null && !(!requireHostProof && problem == ProxyProblemCodes.PrivilegedOperationUnavailable
            && !intent.Candidate.SystemProxyEnabled && !intent.Previous.SystemProxyEnabled))
            throw new RuntimePolicyException("runtime.settings_host_apply_failed");
        await CommitFileAsync(intent, ct);
    }

    /// <summary>Commit only the captured file. The caller is responsible for the separate host effect.</summary>
    internal async Task CommitFileAsync(MihomoSettingsPublication intent, CancellationToken ct)
    {
        Validate(intent);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(intent.Candidate);
        var existing = await ReadBytesAsync(ct);
        if (existing is not null && Identity(existing) == Identity(bytes)) return;
        if ((existing is null ? null : Identity(existing)) != intent.PreviousIdentity) Fail();
        var directory = Path.GetDirectoryName(SettingsPath)!;
        RuntimeSourceStore.RequireNoLinks(directory);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".settings");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(temporary, options)) { await output.WriteAsync(bytes, ct); output.Flush(true); }
            await VerifyAsync(intent, allowCandidate: true, ct);
            File.Move(temporary, SettingsPath, true);
        }
        finally { File.Delete(temporary); }
    }

    private async Task<byte[]?> ReadBytesAsync(CancellationToken ct)
    {
        RuntimeSourceStore.RequireNoLinks(SettingsPath);
        if (Directory.Exists(SettingsPath)) Fail();
        if (!File.Exists(SettingsPath)) return null;
        await using var input = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length is 0 or > ProxySettingsReader.MaximumBytes) Fail();
        var bytes = new byte[checked((int)input.Length)]; await input.ReadExactlyAsync(bytes, ct);
        return bytes;
    }
    private static string Identity(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    [DoesNotReturn]
    private static void Fail() => throw new RuntimePolicyException("runtime.settings_drift");
}
