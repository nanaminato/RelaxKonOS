using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Registry;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class ExplorerResetChecks
{
    private sealed class PauseFlush : SaveChangesInterceptor
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Entered.TrySetResult()) await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            return result;
        }
    }

    internal static async Task RunAsync(string root)
    {
        var pause = new PauseFlush();
        var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite($"Data Source={Path.Combine(root, "explorer-reset.db")};Pooling=False").AddInterceptors(pause).Options;
        var factory = new PooledDbContextFactory<RelaxKonOsDbContext>(options);
        await using var db = factory.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        // Drive flushes manually, including the gap between snapshot capture and its SQLite write.
        var cache = new CachedSqliteRegistryRepository(factory);
        var documents = new SqliteAppSettingsRepository(db, cache);
        var user = Guid.NewGuid();
        var other = Guid.NewGuid();
        var scopeId = Guid.NewGuid();
        const string app = "relaxkonos.explorer";
        const string path = WorkspaceConfigurationRegistry.ExplorerPath;
        const string name = WorkspaceConfigurationRegistry.DefaultValueName;
        static void Allow() { }
        static void Check(bool ok, string reason) => TestAssert.Assert(ok, reason);
        void Seed(Guid owner) => documents.Upsert(Allow, new AppSetting
        {
            UserId = owner, ScopeId = owner, Scope = AppSettingsScope.User, AppId = app, Key = "options"
        }, 0);
        void Write(Guid owner, int mode) => cache.Upsert(Allow, new RegistryEntry
        {
            UserId = owner, ScopeId = scopeId, Scope = RegistryScope.Workspace, Path = path,
            Name = name, ValueType = RegistryValueType.Json, ValueJson = Json(mode),
            DesiredUpdatedAt = DateTimeOffset.UtcNow, DesiredUpdatedBy = owner.ToString("D")
        });
        static string Json(int mode) => $$"""{"ViewMode":{{mode}}}""";
        RegistryEntry Current() => cache.Find(user, RegistryScope.Workspace, scopeId, path, name)!;
        bool Private(Guid owner) => documents.Find(owner, AppSettingsScope.User, owner, app, "options") is not null;
        Seed(user);
        Seed(other);
        Write(user, 1);
        Write(other, 1);
        var flush = cache.FlushAsync(CancellationToken.None);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<int> blocked;
        try
        {
            Write(user, 2);
            using var cancel = new CancellationTokenSource();
            var cancelled = documents.ClearAsync(Allow, user, app, cancel.Token);
            cancel.Cancel();
            try { await cancelled; throw new InvalidOperationException("Cancelled reset committed."); }
            catch (OperationCanceledException) { }
            blocked = documents.ClearAsync(() => throw new UnauthorizedAccessException(), user, app, CancellationToken.None);
            Check(!blocked.IsCompleted && Private(user), "Reset did not wait for an older flush.");
        }
        finally { pause.Release.TrySetResult(); }
        Check(await flush, "Could not persist captured view.");
        try { await blocked; throw new InvalidOperationException("Revoked reset committed."); }
        catch (UnauthorizedAccessException) { }
        var notifications = 0;
        cache.Changed += change => { if (change.UserId == user) notifications++; };
        void Intact()
        {
            var stored = db.RegistryEntries.AsNoTracking().Single(x => x.UserId == user);
            Check(stored.ValueJson == Json(1) && Current().ValueJson == Json(2) && Private(user) && notifications == 0,
                "Rejected reset lost private data, durable view or pending edit.");
        }
        Intact();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_reset BEFORE UPDATE ON registry_entries BEGIN SELECT RAISE(ABORT, 'test failure'); END;");
        try
        {
            await documents.ClearAsync(Allow, user, app, CancellationToken.None);
            throw new InvalidOperationException("Injected reset failure was ignored.");
        }
        catch (DbUpdateException) { }
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_reset;");
        Intact();
        Check(await documents.ClearAsync(Allow, user, app, CancellationToken.None) == 2 && notifications == 1 &&
            !Private(user) && Private(other) && Current() is { Revision: 3, AppliedRevision: 3 },
            "Reset retry did not commit both stores together.");
        await using (var reopened = factory.CreateDbContext())
        {
            Check(!reopened.AppSettings.Any(x => x.UserId == user) &&
                reopened.RegistryEntries.Single(x => x.UserId == user).Revision == 3,
                "Reset relied on shutdown flush for durability.");
        }
        Check(await cache.FlushAsync(CancellationToken.None), "Post-reset flush failed.");
        await cache.StopAsync(CancellationToken.None);
        var next = new CachedSqliteRegistryRepository(factory);
        await next.StartAsync(CancellationToken.None);
        try
        {
            Check(next.Find(user, RegistryScope.Workspace, scopeId, path, name) is { Revision: 3 } restored &&
                restored.ValueJson == Current().ValueJson && restored.ValueJson.Contains("FileListCacheEnabled") &&
                next.Find(other, RegistryScope.Workspace, scopeId, path, name)?.ValueJson == Json(1),
                "Restart revived old preferences or modified another user.");
        }
        finally { await next.StopAsync(CancellationToken.None); }
        Console.WriteLine("PASS Explorer paused flush, queued cancellation, revocation, SQL failure, dirty revision retry, immediate durability, isolation and restart.");
    }
}
