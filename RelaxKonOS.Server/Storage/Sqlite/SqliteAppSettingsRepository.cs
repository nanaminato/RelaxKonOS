using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Server.Domain;

namespace RelaxKonOS.Server.Storage.Sqlite;

/// <summary>SQLite implementation of application-private settings with revision-based optimistic concurrency.</summary>
public sealed class SqliteAppSettingsRepository(RelaxKonOsDbContext db) : IAppSettingsRepository
{
    public AppSetting? Find(Guid userId, AppSettingsScope scope, Guid scopeId, string appId, string key)
        => db.AppSettings.AsNoTracking().FirstOrDefault(setting =>
            setting.UserId == userId && setting.Scope == scope && setting.ScopeId == scopeId
            && setting.AppId == appId && setting.Key == key);

    public AppSettingsWriteResult Upsert(Action requireControl, AppSetting setting, long? expectedRevision)
    {
        using var transaction = db.Database.BeginTransaction();
        var existing = db.AppSettings.FirstOrDefault(value =>
            value.UserId == setting.UserId && value.Scope == setting.Scope && value.ScopeId == setting.ScopeId
            && value.AppId == setting.AppId && value.Key == setting.Key);

        if (existing is null)
        {
            if (expectedRevision is { } expected && expected != 0)
                return AppSettingsWriteResult.Conflict;
            setting.Revision = 1;
            setting.UpdatedAt = DateTimeOffset.UtcNow;
            db.AppSettings.Add(setting);
        }
        else
        {
            if (expectedRevision is { } expected && expected != existing.Revision)
                return AppSettingsWriteResult.Conflict;
            existing.ValueJson = setting.ValueJson;
            existing.SchemaVersion = setting.SchemaVersion;
            existing.Revision++;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            setting = existing;
        }

        try
        {
            db.SaveChanges();
            requireControl();
            transaction.Commit();
            return new AppSettingsWriteResult(setting, false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AppSettingsWriteResult.Conflict;
        }
        catch (DbUpdateException) when (expectedRevision is not null)
        {
            // A concurrent create violates the unique key and is equivalent to a revision conflict.
            return AppSettingsWriteResult.Conflict;
        }
        finally { db.Entry(setting).State = EntityState.Detached; }
    }

    public int DeleteForApp(Action requireControl, Guid userId, string appId)
    {
        using var transaction = db.Database.BeginTransaction();
        var deleted = db.AppSettings.Where(setting => setting.UserId == userId && setting.AppId == appId).ExecuteDelete();
        requireControl();
        transaction.Commit();
        return deleted;
    }
}
