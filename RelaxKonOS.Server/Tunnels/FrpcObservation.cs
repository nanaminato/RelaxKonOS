using System.Security.Cryptography;
using RelaxKonOS.Protocol.Privileged;
using System.Text.Json;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Tunnels;

// A server-selected service, never a profile name or a caller-supplied file path.
internal sealed record FrpcTarget(FrpcOwner Owner, string Service);
internal sealed record FrpcReadGrant(ObservationScope Scope, FrpcTarget Target, Guid Generation);
internal sealed record FrpcObservation(FrpcRunningInstance Instance, FrpcConfiguration? Configuration)
{
    internal bool ConfigurationGap => Configuration == null;
}

internal interface IFrpcObservationSource
{
    Task<FrpcSample?> SampleAsync(FrpcTarget target, CancellationToken ct);

    // Return only a redacted projection. The adapter checks the file identity and
    // digest against expected on the same handle. Raw TOML never crosses Helper IPC.
    Task<FrpcConfiguration?> ProjectAsync(FrpcSample expected, ReadOnlyMemory<byte> key, CancellationToken ct);
}

internal sealed partial class FrpcObserver(IFrpcObservationSource source, FrpcServiceReader? services = null)
{
    private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);

    private byte[] ReadKey(ObservationScope scope, FrpcTarget target, Guid generation) =>
        HMACSHA256.HashData(secret, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "frpc/read/v1", scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId,
            session = scope.SessionId!.Value, scope.AppId, target, Generation = generation
        }));

    internal async Task<FrpcObservation?> ReadAsync(ObservationScope scope, FrpcTarget target,
        Func<ObservationScope, FrpcTarget, CancellationToken, Task<FrpcReadGrant?>> authorize,
        string? expectedRef, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Policy != ObservationPolicy.Tunnels || scope.SessionId is not Guid session || session == Guid.Empty ||
            scope.SubjectId == Guid.Empty || scope.WorkspaceId == Guid.Empty || scope.DeviceId == Guid.Empty ||
            string.IsNullOrWhiteSpace(scope.HostId) || string.IsNullOrWhiteSpace(target.Service) || !Enum.IsDefined(target.Owner))
            return null;
        var grant = await authorize(scope, target, ct);
        if (grant == null || grant.Scope != scope || grant.Target != target || grant.Generation == Guid.Empty) return null;
        var key = ReadKey(scope, target, grant.Generation);
        async Task<bool> Current()
        {
            ct.ThrowIfCancellationRequested();
            var current = await authorize(scope, target, ct);
            ct.ThrowIfCancellationRequested();
            return current == grant;
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            if (target.Owner != FrpcOwner.ServerChild)
            {
                if (services == null) return null;
                var result = await services.ReadAsync(target, key, expectedRef, ct);
                return result != null && await Current() ? result : null;
            }
            var before = await source.SampleAsync(target, ct);
            if (before == null || before.Owner != target.Owner || before.Service != target.Service ||
                FrpcInstanceEvidence.Resolve(before, before, key) is not { } initial ||
                expectedRef != null && initial.InstanceRef != expectedRef || !await Current()) return null;
            var projection = await source.ProjectAsync(before, key, ct);
            if (!await Current()) return null;
            var after = await source.SampleAsync(target, ct);
            if (after == null || FrpcInstanceEvidence.Resolve(before, after, key) != initial || !await Current()) return null;
            return new(initial, projection);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or
            JsonException or TimeoutException or InvalidDataException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
