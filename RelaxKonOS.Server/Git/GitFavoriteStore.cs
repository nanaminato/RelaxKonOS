using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Git;

internal sealed record GitFavorite(string FavoriteId, Guid UserId, string DisplayName, string PathHint,
    string PathKey, string Revision)
{
    internal GitFavoriteDto ToDto() => new(FavoriteId, DisplayName, PathHint, Revision);
}

internal interface IGitFavoriteStore
{
    Task<IReadOnlyList<GitFavoriteDto>> ListAsync(Guid user, CancellationToken ct);
    Task<GitFavoriteDto> AddAsync(Guid user, GitResolvedWorktree tree, string displayName, CancellationToken ct);
    Task<bool> RemoveAsync(Guid user, string favoriteId, string revision, CancellationToken ct);
}

internal sealed class GitFavoriteStore(IDbContextFactory<RelaxKonOsDbContext> factory, IHttpContextAccessor http) : IGitFavoriteStore
{
    internal static void EnsureSchema(RelaxKonOsDbContext db) => db.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "git_favorites" (
            "FavoriteId" TEXT NOT NULL PRIMARY KEY,
            "UserId" TEXT NOT NULL,
            "DisplayName" TEXT NOT NULL,
            "PathHint" TEXT NOT NULL,
            "PathKey" TEXT NOT NULL,
            "Revision" TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_git_favorites_UserId_PathKey"
            ON "git_favorites" ("UserId", "PathKey");
        """);

    public async Task<IReadOnlyList<GitFavoriteDto>> ListAsync(Guid user, CancellationToken ct)
    {
        if (user == Guid.Empty) throw new UnauthorizedAccessException();
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.Set<GitFavorite>().AsNoTracking().Where(x => x.UserId == user)
            .OrderBy(x => x.DisplayName).ThenBy(x => x.FavoriteId).ToArrayAsync(ct);
        return rows.Select(x => x.ToDto()).ToArray();
    }

    public async Task<GitFavoriteDto> AddAsync(Guid user, GitResolvedWorktree tree, string displayName, CancellationToken ct)
    {
        if (user == Guid.Empty) throw new UnauthorizedAccessException();
        if (tree.SubjectId != user) throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 256 || displayName.Any(char.IsControl))
            throw new ArgumentException("Invalid favorite name.", nameof(displayName));
        var path = PathSafety.Normalize(tree.Target.Root);
        if (path.Length > 4096) throw new ArgumentException("Favorite path too long.");
        var key = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        var id = "fav_" + Guid.NewGuid().ToString("N");
        var revision = Guid.NewGuid().ToString("N");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The unique index also serializes independent writers. A retry never renames an existing entry.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "git_favorites" ("FavoriteId","UserId","DisplayName","PathHint","PathKey","Revision")
            VALUES ({id},{user},{displayName.Trim()},{path},{key},{revision})
            ON CONFLICT ("UserId","PathKey") DO NOTHING
            """, ct);
        var result = (await db.Set<GitFavorite>().AsNoTracking()
            .SingleAsync(x => x.UserId == user && x.PathKey == key, ct)).ToDto();
        await Endpoints.GitWorktreeEndpoints.RequireCurrentAsync(http.HttpContext, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<bool> RemoveAsync(Guid user, string favoriteId, string revision, CancellationToken ct)
    {
        if (user == Guid.Empty) throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(revision)) throw new ArgumentException("Missing revision.", nameof(revision));
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var removed = await db.Set<GitFavorite>()
            .Where(x => x.UserId == user && x.FavoriteId == favoriteId && x.Revision == revision)
            .ExecuteDeleteAsync(ct) == 1;
        await Endpoints.GitWorktreeEndpoints.RequireCurrentAsync(http.HttpContext, ct);
        await transaction.CommitAsync(ct);
        return removed;
    }
}
