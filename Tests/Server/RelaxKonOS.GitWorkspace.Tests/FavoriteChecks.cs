using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class FavoriteChecks
{
    internal static async Task RunAsync(GitResolvedWorktree main, GitResolvedWorktree linked, Action<bool,string> check)
    {
        var user = main.SubjectId;
        var stranger = Guid.NewGuid();
        foreach (var existing in new[] { false, true })
        {
            var file = Path.Combine(Path.GetDirectoryName(main.Target.Root)!, existing ? "existing.sqlite" : "new.sqlite");
            var factory = new Factory(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                .UseSqlite($"Data Source={file};Pooling=False").Options);
            await using var db = factory.CreateDbContext();
            if (existing)
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE git_repositories (Id TEXT PRIMARY KEY, UserId TEXT, Name TEXT, Path TEXT, CreatedAt TEXT);
                    INSERT INTO git_repositories VALUES ('old','legacy','private','unavailable','old');
                    """);
                GitFavoriteStore.EnsureSchema(db);
                GitFavoriteStore.EnsureSchema(db);
            }
            else await db.Database.EnsureCreatedAsync();

            var store = new GitFavoriteStore(factory, new Microsoft.AspNetCore.Http.HttpContextAccessor());
            check((await store.ListAsync(user, default)).Count == 0, "No automatic favorites from registrations");
            var first = await store.AddAsync(user, main, "  项目 'A'  ", default);
            var retry = await new GitFavoriteStore(factory, new Microsoft.AspNetCore.Http.HttpContextAccessor()).AddAsync(user, main, "retry", default);
            check(first == retry && first.DisplayName == "项目 'A'" && first.FavoriteId.StartsWith("fav_", StringComparison.Ordinal)
                && first.PathHint == main.Target.Root, "Repeated add retains the original name, revision and canonical root");
            var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
                new GitFavoriteStore(factory, new Microsoft.AspNetCore.Http.HttpContextAccessor()).AddAsync(user, linked, "linked", default))));
            var second = attempts[0];
            check(attempts.All(x => x == second), "Concurrent add returns one consistent preference");
            check(first.FavoriteId != second.FavoriteId && (await store.ListAsync(user, default)).Count == 2,
                "Linked worktrees are independent favorites");
            try
            {
                await store.AddAsync(stranger, main, "foreign", default);
                throw new Exception("Cross-user favorite accepted");
            }
            catch (UnauthorizedAccessException) { }
            check((await store.ListAsync(stranger, default)).Count == 0
                && !await store.RemoveAsync(stranger, first.FavoriteId, first.Revision, default)
                && !await store.RemoveAsync(user, first.FavoriteId, second.Revision, default),
                "Foreign users and stale revisions cannot remove favorites");
            check(await store.RemoveAsync(user, first.FavoriteId, first.Revision, default)
                && (await store.ListAsync(user, default)).Single() == second
                && Directory.Exists(main.Target.Root), "Conditional deletion affects only the selected preference");
            if (existing)
                check(await db.Database.SqlQueryRaw<string>("SELECT Name AS Value FROM git_repositories").SingleAsync() == "private",
                    "Startup and preference operations preserve legacy rows");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE git_favorites RENAME TO unavailable_favorites");
            try
            {
                await store.ListAsync(user, default);
                throw new Exception("A missing favorite store appeared empty");
            }
            catch (Microsoft.Data.Sqlite.SqliteException error) when (error.SqliteErrorCode == 1)
            {
                check(true, "An unavailable favorite store is distinguishable from an empty list");
            }
        }
    }
}
