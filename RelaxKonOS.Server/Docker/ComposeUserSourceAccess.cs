using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Docker;

// Request-scoped. Resolve both grants independently before and after the user execution boundary.
internal sealed class ComposeUserSourceAccess(ClaimsPrincipal principal, ObservationScopeFactory scopes,
    IUserExecutionTransport transport) : IComposeSourceAccess
{
    public async Task<PinnedInputSet> ReadAsUserAsync(ObservationScope scope, string root,
        IReadOnlyList<string> files, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var selection = files.ToArray();
        if (scope.Policy != ObservationPolicy.Docker || !PinnedInputSet.ValidSelection(root, selection))
            throw new UnauthorizedAccessException();
        var fileScope = await AuthorizeAsync();
        var identity = fileScope.Execution!.Identity;
        var request = new UserExecutionRequest(identity, UserExecutionOperationKind.FileReadPinnedSet,
            Path: root, OperationId: Guid.NewGuid(), PinnedPaths: Array.AsReadOnly(selection));
        if (!UserExecutionRequestPolicy.IsValid(request, terminal: false)) throw new UnauthorizedAccessException();

        var result = await transport.ExecuteAsync(request, ct);
        ct.ThrowIfCancellationRequested();
        if (await AuthorizeAsync() != fileScope) throw new UnauthorizedAccessException();
        if (!result.Success || result.Version != UserExecutionProtocol.Version ||
            result.OutputBase64 is not { Length: > 0 and <= 4194304 } encoded)
            throw new DockerReadException("docker.source_unavailable");
        try
        {
            var set = JsonSerializer.Deserialize<PinnedInputSet>(Convert.FromBase64String(encoded), RelaxKonOsJsonOptions.Default);
            if (set == null || !set.Matches(selection)) throw new DockerReadException("docker.source_unavailable");
            ct.ThrowIfCancellationRequested();
            return set with { DirectoryStamp = Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new { identity, set.DirectoryStamp }))) };
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            throw new DockerReadException("docker.source_unavailable");
        }

        async Task<ObservationScope> AuthorizeAsync()
        {
            if (await scopes.CreateAsync(principal, ObservationPolicy.Docker, ct) != scope)
                throw new UnauthorizedAccessException();
            var read = await scopes.CreateAsync(principal, ObservationPolicy.ReadFile, ct);
            if (read?.Execution == null || read with { Policy = scope.Policy, Execution = null } != scope)
                throw new UnauthorizedAccessException();
            return read;
        }
    }
}
