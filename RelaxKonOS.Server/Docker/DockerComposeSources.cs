using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed record ComposeSourceSelection(string Root, string[] Files, string[] EnvironmentFiles, string[] Profiles);
internal sealed record ComposeSourceReference(string SourceRef, string SourceRevision, DateTimeOffset ExpiresAt);
internal sealed record ComposeSourceTarget(string ProjectRef, string ExpectedRevision);
internal sealed record ComposeSourceInput(string RelativePath, bool Environment, ReadOnlyMemory<byte> Bytes);
internal sealed record ComposeSourceSnapshot(string Root, string[] Profiles, ComposeSourceInput[] Inputs, string Revision);

internal interface IComposeSourceAccess
{
    Task<PinnedInputSet> ReadAsUserAsync(ObservationScope scope, string root, IReadOnlyList<string> files, CancellationToken ct);
}

internal sealed partial class DockerComposeSources(IComposeSourceAccess access,
    Func<DockerReadGrant, CancellationToken, Task<DockerInventorySnapshot>> observe, TimeProvider clock)
{
    private static readonly IDataProtector Protector = new EphemeralDataProtectionProvider()
        .CreateProtector("Docker.Compose.SelectedSource.v1");
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private sealed record Ticket(ComposeSourceSelection Selection, string Revision, DateTimeOffset Until);

    private static string Digest(params object?[] fields) =>
        Convert.ToHexString(HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(fields)));

    private static IDataProtector For(DockerReadGrant grant, ComposeSourceTarget target)
    {
        var scope = grant.Scope;
        if (scope.Policy != ObservationPolicy.Docker || scope.SubjectId == Guid.Empty || grant.Generation == Guid.Empty)
            throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(target.ExpectedRevision)) throw new DockerReadException("docker.revision_required");
        return Protector.CreateProtector(Digest(scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId,
            scope.SessionId, scope.AppId, grant.Generation, grant.Endpoint, grant.EngineId, target));
    }

    internal async Task<ComposeSourceReference> SelectAsync(DockerReadGrant grant, ComposeSourceTarget target,
        ComposeSourceSelection choice, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var protector = For(grant, target);
        var selection = Validate(choice);
        var (snapshot, _, _) = await CaptureAsync(grant, target, selection, ct);
        var expires = clock.GetUtcNow().AddMinutes(5);
        var ticket = new Ticket(selection, snapshot.Revision, expires);
        return new(protector.Protect(JsonSerializer.Serialize(ticket)), snapshot.Revision, expires);
    }

    // This result contains sensitive bytes. It stays within the server-side render boundary.
    internal async Task<ComposeSourceSnapshot> ResolveSourceAsync(DockerReadGrant grant, ComposeSourceTarget target,
        string sourceRef, CancellationToken ct) =>
        (await ResolveBoundAsync(grant, target, sourceRef, ct)).Snapshot;

    private async Task<(ComposeSourceSnapshot Snapshot, DockerProjectItem Project, DateTimeOffset Until, string? Inventory)>
        ResolveBoundAsync(DockerReadGrant grant, ComposeSourceTarget target, string sourceRef, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var protector = For(grant, target);
        if (sourceRef is not { Length: > 0 and <= 131072 }) throw Conflict();
        Ticket ticket;
        try { ticket = JsonSerializer.Deserialize<Ticket>(protector.Unprotect(sourceRef)) ?? throw Conflict(); }
        catch (CryptographicException) { throw Conflict(); }
        if (ticket.Until <= clock.GetUtcNow()) throw Conflict();
        var (snapshot, project, inventory) = await CaptureAsync(grant, target, ticket.Selection, ct);
        if (ticket.Until <= clock.GetUtcNow() || snapshot.Revision != ticket.Revision) throw Conflict();
        return (snapshot, project, ticket.Until, inventory);
    }

    private async Task<(ComposeSourceSnapshot, DockerProjectItem, string?)> CaptureAsync(DockerReadGrant grant, ComposeSourceTarget target,
        ComposeSourceSelection selection, CancellationToken ct)
    {
        var current = await observe(grant, ct);
        ct.ThrowIfCancellationRequested();
        var project = current.Projects.Items.SingleOrDefault(p => p.ResourceKey == target.ProjectRef);
        if (current.Projects.Summary.Outcome != ObservationOutcome.Complete || project == null ||
            project.Revision != target.ExpectedRevision || project.Value.AssociationConflict) throw Conflict();

        var paths = selection.Files.Concat(selection.EnvironmentFiles).ToArray();
        var set = await access.ReadAsUserAsync(grant.Scope, selection.Root, Array.AsReadOnly(paths), ct);
        ct.ThrowIfCancellationRequested();
        if (!set.Matches(paths)) throw Conflict();
        var inputs = set.Inputs.Select((f, i) =>
            new ComposeSourceInput(f.RelativePath, i >= selection.Files.Length, f.Content)).ToArray();
        var evidence = set.Inputs.Select(f => Digest(f.Identity, f.Stamp, SHA256.HashData(f.Content))).ToArray();
        var result = new ComposeSourceSnapshot(selection.Root, selection.Profiles, inputs,
            Digest(target, selection, set.DirectoryStamp, evidence));
        // Before an exact dependency graph is available, require a complete Engine-wide baseline.
        var inventory = current.Resources.Summary.Outcome == ObservationOutcome.Complete &&
            current.Resources.Items.All(r => !string.IsNullOrWhiteSpace(r.Revision))
            ? Digest("inventory", current.Resources.Items.OrderBy(r => r.ResourceKey, StringComparer.Ordinal)
                .Select(r => new { r.ResourceKey, r.Revision }).ToArray()) : null;
        return (result, project.Value, inventory);
    }

    private static ComposeSourceSelection Validate(ComposeSourceSelection choice)
    {
        var root = choice.Root;
        if (choice.Files is not { Length: > 0 and <= 16 } || choice.EnvironmentFiles is not { Length: <= 16 } ||
            choice.Profiles is not { Length: <= 32 }) throw Invalid();
        var files = choice.Files.ToArray();
        var env = choice.EnvironmentFiles.ToArray();
        var profiles = choice.Profiles.ToArray();
        if (!PinnedInputSet.ValidSelection(root, [.. files, .. env])) throw Invalid();
        if (profiles.Any(p => p is not { Length: > 0 and <= 128 } || !char.IsAsciiLetterOrDigit(p[0]) ||
                p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.'))) ||
            profiles.Distinct(StringComparer.Ordinal).Count() != profiles.Length) throw Invalid();
        var selection = new ComposeSourceSelection(root, files, env, profiles.Order(StringComparer.Ordinal).ToArray());
        if (JsonSerializer.SerializeToUtf8Bytes(selection).Length > 65536) throw Invalid();
        return selection;
    }

    private static DockerReadException Conflict() => new("docker.source_conflict");
    private static DockerReadException Invalid() => new("docker.source_invalid");
}
