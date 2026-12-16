using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.FileServices;

internal interface IShareDirectoryReader
{
    Task<DirectorySecurityEvidence?> ReadAsync(ClaimsPrincipal principal, ObservationScope shareScope,
        string path, CancellationToken ct);
}

// A file-read grant and ordinary OS identity are independently required. Never retry via host elevation.
internal sealed class ShareDirectoryReader(ObservationScopeFactory scopes, IUserExecutionTransport transport)
    : IShareDirectoryReader
{
    public async Task<DirectorySecurityEvidence?> ReadAsync(ClaimsPrincipal principal, ObservationScope shareScope,
        string path, CancellationToken ct)
    {
        try
        {
            var scope = await scopes.CreateAsync(principal, ObservationPolicy.ReadFile, ct);
            if (scope?.Execution is not { } user || scope with { Policy = shareScope.Policy, Execution = null } != shareScope ||
                user.Identity.StableIdentity is "0" or "S-1-5-18" || !Path.IsPathFullyQualified(path)) return null;
            var request = new UserExecutionRequest(user.Identity, UserExecutionOperationKind.FileDirectorySecurity,
                Path: path, OperationId: Guid.NewGuid());
            var result = await transport.ExecuteAsync(request, ct);
            ct.ThrowIfCancellationRequested();
            if (!result.Success || result.Version != UserExecutionProtocol.Version ||
                result.OutputBase64 is not { Length: > 0 and <= 4096 } encoded ||
                scope != await scopes.CreateAsync(principal, ObservationPolicy.ReadFile, ct)) return null;
            var evidence = JsonSerializer.Deserialize<DirectorySecurityEvidence>(
                Convert.FromBase64String(encoded), RelaxKonOsJsonOptions.Default);
            if (evidence == null || !Digest(evidence.Identity) || !Digest(evidence.Revision)) return null;
            var bound = evidence with
            {
                Revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    JsonSerializer.SerializeToUtf8Bytes(new { user.Identity, evidence.Revision })))
            };
            return user.Identity.Platform switch
            {
                HostPlatformKind.Windows when evidence is { Windows: not null, Unix: null } => bound,
                HostPlatformKind.Linux when evidence is { Windows: null, Unix.Mode: >= 0 and <= 4095 } => bound,
                _ => null
            };
        }
        catch (Exception error) when (error is UserExecutionException or UnauthorizedAccessException
            or IOException or FormatException or JsonException or TimeoutException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
