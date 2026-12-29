using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Docker.Contracts;
using System.Text.Json;

namespace RelaxKonOS.Server.Docker;

// Only a root inside this installation, discovered again from its own database,
// may be used after shutdown. No path or Docker endpoint comes from the caller.
internal sealed record ComposeUninstallSelection(string PlanId, string Project, DateTimeOffset ExpiresAt,
    string RootDigest, string SourceRevision, string FileRevision, string LedgerRevision)
{
    internal const string Kind = "docker.compose-sources";
    internal Guid RecordId => Guid.ParseExact(DockerStackValidation.Reference(Project)[..32], "N");
    internal string Revision => DockerStackValidation.Reference(
        $"{RootDigest}|{SourceRevision}|{FileRevision}|{LedgerRevision}");

    internal bool Valid => OperatingSystem.IsLinux() && DockerStackValidation.CanDiscardSource(Project)
        && DockerStackValidation.IsValidReference(RootDigest) && DockerStackValidation.IsValidReference(SourceRevision)
        && DockerStackValidation.IsValidReference(FileRevision) && DockerStackValidation.IsValidReference(LedgerRevision);

    internal static ComposeUninstallSelection Capture(string root, string project, string planId,
        DateTimeOffset expiresAt, string sourceRevision)
    {
        if (!DockerStackValidation.CanDiscardSource(project)) throw new InvalidDataException();
        var files = new PinnedDirectoryReader([root]);
        var ledger = Path.Combine(root, DockerComposePaths.LedgerName);
        if (!DockerStackOperationStore.SettledForPurge(ledger, out var stamp) || stamp == null)
            throw new InvalidDataException();
        var fileRevision = ComposeSourceRemoval.FileRevision(files, Path.Combine(root, project), project);
        return new(planId, project, expiresAt, DockerStackValidation.Reference(root), sourceRevision, fileRevision,
            DockerStackValidation.Reference(stamp + files.Digest(ledger, stamp)));
    }

    internal bool Matches(RelaxKonOsDbContext db, string server, Action<string>? bind)
    {
        try
        {
            if (!Valid || Path.GetFileName(server) != "server" || Path.GetDirectoryName(server) is not { } platform)
                return false;
            var registered = db.Database.SqlQueryRaw<string>(
                "SELECT relative_path AS Value FROM main.docker_compose_roots LIMIT 129").ToArray();
            if (registered.Length > DeploymentStorageRoots.Limit) return false;
            var relative = registered.Append("docker-compose").Append("compose").Distinct(StringComparer.Ordinal)
                .SingleOrDefault(r => DockerStackValidation.Reference(Path.Combine(platform, r)) == RootDigest);
            if (relative == null) return false;
            DeploymentStorageRoots.Validate(relative);
            var root = Path.Combine(platform, relative);
            var reader = new PinnedDirectoryReader([platform]);
            var folder = Path.Combine(root, Project);
            var stamp = reader.IdentifyDirectory(folder);
            if (Capture(root, Project, PlanId, ExpiresAt, SourceRevision) != this ||
                reader.IdentifyDirectory(folder) != stamp) return false;
            bind?.Invoke(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or InvalidOperationException or DockerStackException or Microsoft.Data.Sqlite.SqliteException)
        {
            return false;
        }
    }

    // Run the same bundled Engine check under the service identity both before
    // freezing and at stage 6. Do not run startup reconciliation in a maintenance host.
    internal bool VerifyEngine(string folder, CancellationToken ct, Func<bool>? beforeRemoval = null)
    {
        try
        {
            if (!Valid || Path.GetFileName(folder) != Project || Path.GetDirectoryName(folder) is not { } root
                || DockerStackValidation.Reference(root) != RootDigest) return false;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            using var service = new DockerComposeService(root, DockerComposeExecution.Shared);
            var result = service.InspectSourceAsync(Project, beforeRemoval == null ? null : SourceRevision,
                limit.Token, beforeRemoval).GetAwaiter().GetResult();
            return result.Revision == SourceRevision;
        }
        catch (Exception) { return false; }
    }
}
