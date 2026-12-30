using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;
using static RelaxKonOS.Server.Git.GitBuildUninstallSelection;
using static RelaxKonOS.ServerModule.Git.Contracts.GitBuildLedger;
using static TestAssert;

internal static class GitBuildUninstallChecks
{
    internal static void Run(string connection, string relative, string file,
        RelaxKonOS.ServerModule.Git.Contracts.GitBuildLedger.Credential secret, BuildEntry history)
    {
        var first = $"gcr-{secret.Id:N}-{new string('a', 64)}";
        var second = $"ghr-{history.Operation.Id:N}-{new string('b', 64)}";
        foreach (var mode in Enum.GetValues<ServerInstallMode>())
        {
            bool Accepts(string csv) => OfflineBusinessRemoval.ValidSelection(csv, mode);
            Assert(Accepts(first + "," + second) && Accepts(second + "," + first) &&
                !Accepts(first + "," + first[..37] + new string('c', 64)) && !Accepts(second.ToUpperInvariant()) &&
                !Accepts(first + ",") && !Accepts(first.Replace("gcr-", "ghh-")), "Git approval selection mismatch.");
        }

        using var db = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(connection).Options);
        using var tx = db.Database.BeginTransaction();
        var scope = new BusinessRemovalScope(secret.Owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var other = secret with { Id = Guid.NewGuid(), Owner = Guid.NewGuid() };
        var initial = new Ledger([secret, other], [history]);
        void Write(Ledger value) => File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(value, Json));
        Write(initial);
        var snapshot = Read(file);
        GitBuildUninstallSelection Select(string kind, Guid id) => new($"uplan-{Guid.NewGuid():N}",
            DateTimeOffset.UtcNow.AddMinutes(1), kind, id, Hash(relative), snapshot.DirectoryStamp, snapshot.FileStamp, snapshot.Digest);
        var credential = Select(GitBuildUninstallSelection.Credential, secret.Id);
        var build = Select(History, history.Operation.Id);
        var batch = new GitBuildUninstallBatch();
        Assert(!batch.Matches(db, scope, Select(GitBuildUninstallSelection.Credential, other.Id)) &&
            !batch.Matches(db, scope, credential with { RootDigest = Hash("unregistered") }) &&
            batch.Matches(db, scope, credential) && batch.Matches(db, scope, build) &&
            !batch.Matches(db, scope with { SessionId = Guid.NewGuid() }, build), "Git batch lost its scope.");
        var publications = 0;
        bool Commit(GitBuildUninstallSelection item, Func<bool> approve, CancellationToken ct = default) =>
            batch.Commit(item, scope, approve, () => publications++, ct);
        var checks = 0;
        Assert(!Commit(credential, () => ++checks == 1) && checks == 2 && !Commit(credential, () => true, new(true)) &&
            publications == 0 && Read(file).Digest == snapshot.Digest, "Cancelled Git grant published changes.");
        var drift = initial with { Credentials = [secret] };
        checks = 0;
        Assert(!Commit(credential, () =>
        {
            if (++checks == 2) Write(drift);
            return true;
        }) && publications == 0 && Read(file).Value.Credentials.Count() == 1, "Concurrent Git changes overwritten.");
        Write(initial);
        Assert(Commit(credential, () => true) && !Commit(credential, () => true) &&
            !new GitBuildUninstallBatch().Matches(db, scope, build) && batch.Matches(db, scope, build) &&
            !batch.Matches(db, scope, build with { Digest = Read(file).Digest }) && Commit(build, () => true) &&
            publications == 2, "Git replay or batch revision error.");
        var after = Read(file).Value;
        Assert(after.Credentials.Single() == other && !after.Builds.Any() &&
            after.CredentialRemovals.Single().PlanId == credential.PlanId &&
            after.HistoryRemovals.Single() == new RelaxKonOS.ServerModule.Git.Contracts.GitBuildLedger.HistoryRemoval(scope.UserId, scope.WorkspaceId, build.PlanId,
                build.RecordId, history.KeyHash), "Git removal lost siblings, receipts or replay evidence.");
        Console.WriteLine("PASS Git uninstall selections, revocation, drift, account isolation, ordered ledger commits and receipts.");
    }
}
