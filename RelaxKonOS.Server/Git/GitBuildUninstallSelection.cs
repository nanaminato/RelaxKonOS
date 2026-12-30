using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Git.Contracts;
using static RelaxKonOS.ServerModule.Git.Contracts.GitBuildLedger;

namespace RelaxKonOS.Server.Git;

// Bind the review to one physical, installation-owned ledger. The caller never supplies a path.
internal sealed record GitBuildUninstallSelection(string PlanId, DateTimeOffset ExpiresAt, string DataId, Guid RecordId,
    string RootDigest, string DirectoryStamp, string FileStamp, string Digest)
{
    internal const string Credential = GitCredentialRemovalReview.Target;
    internal const string History = GitHistoryRemovalReview.Target;
    internal string Revision => Hash($"{DataId}|{RecordId:N}|{RootDigest}|{DirectoryStamp}|{FileStamp}|{Digest}");
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
    internal bool Valid => GitApiRoutes.IsBuildRemovalPlan(PlanId) && RecordId != Guid.Empty &&
        DataId is Credential or History && IsHash(RootDigest) && IsHash(DirectoryStamp) && IsHash(FileStamp) && IsHash(Digest);

    internal static GitBuildUninstallSelection? Capture(string contentRoot, GitBuildOptions options, IGitBuildService service,
        BusinessRemovalScope scope, GitBuildUninstallTarget target, string planId, DateTimeOffset expiresAt)
    {
        var digest = target.DataId switch
        {
            Credential => service.CredentialRemovalRevision(scope.UserId, target.RecordId),
            History => service.HistoryRemovalRevision(scope.UserId, target.RecordId),
            _ => null
        };
        if (digest == null) return null;
        var data = new DirectoryInfo(Path.Combine(contentRoot, "data"));
        var server = data.LinkTarget == null ? data.FullName : data.ResolveLinkTarget(true)?.FullName;
        if (server == null || Path.GetFileName(server) != "server" || Path.GetDirectoryName(server) is not { } platform)
            return null;
        var configured = Path.GetFullPath(options.RootDirectory, contentRoot);
        var below = Path.GetRelativePath(data.FullName, configured);
        if (!Path.IsPathRooted(below) && below != ".." && !below.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            configured = Path.GetFullPath(below, server);
        var relative = Path.GetRelativePath(platform, configured);
        DeploymentStorageRoots.Validate(relative);
        var file = Path.Combine(platform, relative, "builds.json");
        var snapshot = Read(file);
        var selected = new GitBuildUninstallSelection(planId, expiresAt, target.DataId, target.RecordId,
            Hash(relative), snapshot.DirectoryStamp, snapshot.FileStamp, digest);
        return selected.Valid && digest == snapshot.Digest && selected.Contains(snapshot.Value, scope.UserId) ? selected : null;
    }

    internal bool Contains(Ledger ledger, Guid owner) =>
        !ledger.Builds.Any(IsUnsettled) && !ledger.CredentialRemovals.Any(r => r.PlanId == PlanId) &&
        !ledger.HistoryRemovals.Any(r => r.PlanId == PlanId) && (DataId == Credential
            ? ledger.Credentials.Any(c => c.Id == RecordId && c.Owner == owner)
            : ledger.Builds.Any(b => b.Operation.Id == RecordId && b.Owner == owner));

    internal string? Resolve(RelaxKonOsDbContext db)
    {
        var server = Path.GetDirectoryName(db.Database.GetDbConnection().DataSource);
        if (!Valid || server == null || Path.GetFileName(server) != "server" || Path.GetDirectoryName(server) is not { } platform)
            return null;
        var tx = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        var relative = PurgeSafety.ReadGitBuildRoots(tx).Append(Path.Combine("server", GitBuildOptions.DefaultDirectoryName))
            .Distinct(StringComparer.Ordinal).SingleOrDefault(path => Hash(path) == RootDigest);
        return relative == null ? null : Path.Combine(platform, relative, "builds.json");
    }

    internal sealed record Snapshot(string DirectoryStamp, string FileStamp, string Digest, Ledger Value);
    internal static Snapshot Read(string file, string? staged = null)
    {
        var directory = Path.GetDirectoryName(file)!;
        var reader = new PinnedDirectoryReader([directory]);
        var folder = reader.IdentifyDirectory(directory);
        var entries = Directory.EnumerateFileSystemEntries(directory).Take(3).ToArray();
        if (!entries.Contains(file) || (staged == null ? entries.Length != 1 : entries.Length != 2 || !entries.Contains(staged)))
            throw new InvalidDataException();
        var pinned = reader.ReadPinned(file, MaximumLedgerBytes);
        var ledger = ParseLedger(pinned.Bytes);
        if (reader.IdentifyDirectory(directory) != folder || reader.Identify(file) != pinned.PathStamp)
            throw new IOException("Git storage changed.");
        return new(Hash(folder), Hash(pinned.PathStamp), Convert.ToHexString(SHA256.HashData(pinned.Bytes.Span)), ledger);
    }
}

// A batch can advance the signed base revision only through its own verified replacements.
// An interrupted rename or database commit never authorizes another attempt.
internal sealed class GitBuildUninstallBatch
{
    private GitBuildUninstallSelection? original;
    private BusinessRemovalScope? subject;
    private string? path;
    private string? fileStamp;
    private string? digest;
    internal string FilePath => path ?? throw new InvalidDataException();

    internal bool Matches(RelaxKonOsDbContext db, BusinessRemovalScope scope, GitBuildUninstallSelection selected)
    {
        if (selected.Resolve(db) is not { } file) return false;
        if (original != null && (path != file || subject != scope || original.RootDigest != selected.RootDigest ||
            original.DirectoryStamp != selected.DirectoryStamp || original.FileStamp != selected.FileStamp ||
            original.Digest != selected.Digest)) return false;
        var snapshot = GitBuildUninstallSelection.Read(file);
        if (!MatchesSnapshot(snapshot, scope, selected)) return false;
        original ??= selected;
        subject ??= scope;
        path ??= file;
        return true;
    }

    private bool MatchesSnapshot(GitBuildUninstallSelection.Snapshot snapshot, BusinessRemovalScope scope,
        GitBuildUninstallSelection selected) =>
        snapshot.DirectoryStamp == selected.DirectoryStamp && snapshot.FileStamp == (fileStamp ?? selected.FileStamp) &&
        snapshot.Digest == (digest ?? selected.Digest) && selected.Contains(snapshot.Value, scope.UserId);

    internal bool Commit(GitBuildUninstallSelection selected, BusinessRemovalScope scope, Func<bool> approved,
        Action publishing, CancellationToken ct)
    {
        var file = FilePath;
        var before = GitBuildUninstallSelection.Read(file);
        if (scope != subject || !MatchesSnapshot(before, scope, selected) || !approved()) return false;
        var next = RemoveReviewed(before.Value, selected.DataId, scope.UserId, scope.WorkspaceId, selected.RecordId, selected.PlanId);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
        if (bytes.Length > MaximumLedgerBytes) return false;
        var expected = Convert.ToHexString(SHA256.HashData(bytes));
        var temp = file + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var output = new FileStream(temp, options))
        {
            output.Write(bytes);
            output.Flush(true);
        }
        var reader = new PinnedDirectoryReader([Path.GetDirectoryName(file)!]);
        var stamp = reader.Identify(temp);
        var moved = false;
        try
        {
            if (!approved() || !MatchesSnapshot(GitBuildUninstallSelection.Read(file, temp), scope, selected) ||
                reader.Digest(temp, stamp, MaximumLedgerBytes) != expected || ct.IsCancellationRequested)
                return false;
            publishing();
            File.Move(temp, file, true);
            moved = true;
            var after = GitBuildUninstallSelection.Read(file);
            if (after.DirectoryStamp != selected.DirectoryStamp || after.Digest != expected) return false;
            fileStamp = after.FileStamp;
            digest = after.Digest;
            return true;
        }
        finally
        {
            if (!moved) reader.UnlinkVerified(temp, stamp, expected, MaximumLedgerBytes);
        }
    }
}
