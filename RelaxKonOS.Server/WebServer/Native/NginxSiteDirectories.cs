using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.WebServer.Native;

// Only the execution side can supply roots for which publication and service read access
// are already authorized. Selecting a directory never changes its ACL or expands this scope.
internal interface INginxDirectoryPolicy
{
    Task<NginxDirectorySource?> AuthorizedRootsAsync(ObservationScope scope, NginxInstance target, CancellationToken ct);
}

internal sealed record NginxDirectoryBinding(string Path, string Stamp, DateTimeOffset ExpiresAtUtc);

// One per process. The instance reference is already signed for this host, principal,
// workspace, effective OS identity, device and session. Never persist plaintext picker paths.
internal sealed class NginxDirectoryTokens
{
    private readonly IDataProtectionProvider _keys = new EphemeralDataProtectionProvider();
    private IDataProtector Protector(string instanceRef) =>
        _keys.CreateProtector("RelaxKonOS.Nginx.Directory.v1", instanceRef);

    internal SiteDirectoryReference Issue(string instanceRef, NginxDirectoryBinding binding) =>
        new("nd_" + Protector(instanceRef).Protect(JsonSerializer.Serialize(binding)), binding.ExpiresAtUtc);

    internal NginxDirectoryBinding Open(string instanceRef, string reference)
    {
        if (!SiteDirectoryReference.Valid(reference)) throw new UnauthorizedAccessException();
        try
        {
            return JsonSerializer.Deserialize<NginxDirectoryBinding>(Protector(instanceRef).Unprotect(reference[3..]))
                ?? throw new UnauthorizedAccessException();
        }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException)
        {
            throw new UnauthorizedAccessException();
        }
    }
}

internal sealed class NginxSiteDirectories(NginxReadSession reads, IAuthorizationService authorization,
    IFileService files, INginxDirectoryPolicy policy, NginxDirectoryTokens tokens, TimeProvider clock)
{
    private async Task CheckAsync(ClaimsPrincipal user, ObservationScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Execution == null || !ServerProcessIdentity.Matches(scope.Execution.Identity)
            || scope != await reads.CaptureAsync(user, ct)
            || !(await authorization.AuthorizeAsync(user, FileAuthorizationPolicies.List)).Succeeded
            || !(await authorization.AuthorizeAsync(user, FileAuthorizationPolicies.Write)).Succeeded)
            throw new UnauthorizedAccessException();
    }

    private async Task<string> InspectAsync(ClaimsPrincipal user, ObservationScope scope, NginxInstance instance,
        string path, CancellationToken ct)
    {
        await CheckAsync(user, scope, ct);
        var roots = await policy.AuthorizedRootsAsync(scope, instance, ct) ?? throw new UnauthorizedAccessException();
        var stamp = roots.IdentifyDirectory(path);
        if (files.GetInfo(path) is not { Type: FileSystemEntryType.Directory } entry || entry.Path != path)
            throw new UnauthorizedAccessException();
        NginxDocumentPatch.Root(path);
        if (roots.IdentifyDirectory(path) != stamp) throw new UnauthorizedAccessException();
        await CheckAsync(user, scope, ct);
        return stamp;
    }

    internal async Task<IResult> SelectAsync(string id, SiteDirectorySelection selection, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!NginxReadSession.ValidInstanceRef(id) || selection.Path is not { Length: > 0 and <= 4096 }
            || !Path.IsPathFullyQualified(selection.Path)) return Results.BadRequest();
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            await CheckAsync(user, scope, ct);
            var instance = await reads.ResolveCompleteAsync(scope, id, ct);
            if (instance == null) return Results.NotFound();
            var path = Path.TrimEndingDirectorySeparator(selection.Path);
            var stamp = await InspectAsync(user, scope, instance, path, ct);
            return Results.Ok(tokens.Issue(id, new(path, stamp, clock.GetUtcNow().AddMinutes(10))));
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidDataException
            or ArgumentException or NotSupportedException)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    internal async Task<IReadOnlyDictionary<string, NginxDirectoryBinding>> ResolveAsync(ClaimsPrincipal user,
        ObservationScope scope, NginxInstance instance, string instanceRef, SiteChangeIntent intent, CancellationToken ct)
    {
        var bindings = new Dictionary<string, NginxDirectoryBinding>(StringComparer.Ordinal);
        IEnumerable<string> references = intent.NewSite != null ? [intent.NewSite.RootRef]
            : (intent.Changes ?? []).Where(change => change.Kind == SiteFieldKind.Root).Select(change => change.RootRef!);
        foreach (var reference in references.Distinct(StringComparer.Ordinal))
        {
            var binding = tokens.Open(instanceRef, reference);
            if (binding.ExpiresAtUtc <= clock.GetUtcNow()
                || await InspectAsync(user, scope, instance, binding.Path, ct) != binding.Stamp)
                throw new UnauthorizedAccessException();
            bindings.Add(reference, binding);
        }
        return bindings;
    }
}
