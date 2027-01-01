using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Registry;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class WallpaperPersistenceChecks
{
    internal static async Task RunAsync(string root, WorkspaceWallpaperStore store)
    {
        var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite($"Data Source={Path.Combine(root, "wallpaper-persistence.db")};Pooling=False").Options;
        var factory = new PooledDbContextFactory<RelaxKonOsDbContext>(options);
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        // No background loop. Drive each flush explicitly to control the failure window.
        var cache = new CachedSqliteRegistryRepository(factory, wallpapers: store);
        var service = new WorkspaceSettingsService(cache);
        var workspace = new Workspace { Id = Guid.NewGuid(), UserId = Guid.NewGuid() };
        async Task<string> CreateAsync()
        {
            using var bytes = new MemoryStream([137, 80, 78, 71, 13, 10, 26, 10]);
            var file = new FormFile(bytes, 0, bytes.Length, "file", "test.png");
            return (await store.SaveAsync(workspace.Id, file, CancellationToken.None)).Id;
        }

        WorkspacePreferencesDto Select(string? id)
        {
            var key = id is null ? WorkspacePreferencesDto.DefaultWallpaperKey : WorkspacePreferencesDto.CustomWallpaperPrefix + id;
            return service.Save(static () => { }, workspace, service.Read(workspace) with { WallpaperKey = key }, "test")
                ?? throw new InvalidOperationException("Wallpaper selection unexpectedly conflicted.");
        }

        Task<bool> Flush() => cache.FlushAsync(CancellationToken.None);
        var a = await CreateAsync();
        var b = await CreateAsync();
        var initial = Select(a);
        TestAssert.Assert(await Flush(), "Could not persist the first wallpaper.");
        Select(b);
        TestAssert.Assert(service.Save(static () => { }, workspace, initial, "stale") is null && store.Exists(workspace.Id, a),
            "Pending or stale write removed the durable image.");
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_wallpaper BEFORE UPDATE ON registry_entries BEGIN SELECT RAISE(ABORT, 'test outage'); END;");
        TestAssert.Assert(!await Flush() && store.Exists(workspace.Id, a) && store.Exists(workspace.Id, b),
            "Failed persistence discarded a required image.");
        var recovery = new CachedSqliteRegistryRepository(factory, wallpapers: store);
        await recovery.StartAsync(CancellationToken.None);
        try
        {
            var recovered = new WorkspaceSettingsService(recovery).Read(workspace);
            using var stream = store.OpenRead(workspace.Id, a)?.Stream;
            TestAssert.Assert(recovered.WallpaperKey == initial.WallpaperKey && stream is { Length: 8 },
                "The previous durable wallpaper could not be restored.");
        }
        finally { await recovery.StopAsync(CancellationToken.None); }
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_wallpaper;");
        Select(a);
        TestAssert.Assert(await Flush() && store.Exists(workspace.Id, a) && !store.Exists(workspace.Id, b),
            "Switching back before flush removed the selected image or retained the superseded one.");
        var obsolete = service.Read(workspace) with { WallpaperKey = WorkspacePreferencesDto.CustomWallpaperPrefix + b };
        TestAssert.Assert(service.Save(static () => { }, workspace, obsolete, "test") is null, "A removed image was reselected.");

        // A directory occupying the old file path deterministically rejects File.Delete on all platforms.
        var path = Path.Combine(root, "data", "wallpapers", workspace.Id.ToString("D"), a + ".img");
        Select(null);
        File.Move(path, path + ".held");
        Directory.CreateDirectory(path);
        TestAssert.Assert(await Flush() && service.Read(workspace).PersistedRevision == service.Read(workspace).Revision,
            "Cleanup error invalidated an already committed preference.");
        Directory.Delete(path);
        File.Move(path + ".held", path);
        Select(null);
        TestAssert.Assert(await Flush() && !store.Exists(workspace.Id, a), "Later flush did not retry deferred cleanup.");
        await cache.StopAsync(CancellationToken.None);
        Console.WriteLine("PASS: Wallpaper CAS, injected SQLite failure, restart, rapid reversal and cleanup retry.");
    }
}
