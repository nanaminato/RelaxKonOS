using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Domain;

namespace RelaxKonOS.Server.Storage.Sqlite;

public sealed class SqliteRegistryRepository(RelaxKonOsDbContext db) : IRegistryRepository
{
    public event Action<RelaxKonOS.Protocol.Hubs.RegistrySettingsChanged>? Changed;
    private void Notify(RegistryEntry entry) => Changed?.Invoke(new RegistrySettingsChanged(entry.UserId, entry.Scope, entry.ScopeId, entry.Path, entry.Revision, entry.AppliedRevision));
    public IReadOnlyList<RegistryEntry> List(Guid userId, RegistryScope? scope = null)
    {
        var query = db.RegistryEntries.AsNoTracking().Where(x => x.UserId == userId);
        if (scope is not null) query = query.Where(x => x.Scope == scope.Value);
        return query.OrderBy(x => x.Scope).ThenBy(x => x.Path).ThenBy(x => x.Name).ToArray();
    }
    public RegistryEntry? Find(Guid userId, RegistryScope scope, Guid scopeId, string path, string name) =>
        db.RegistryEntries.Find(userId, scope, scopeId, path, name);
    public RegistryEntry Upsert(Action requireControl, RegistryEntry entry)
    {
        using var transaction = db.Database.BeginTransaction();
        var existing = Find(entry.UserId, entry.Scope, entry.ScopeId, entry.Path, entry.Name);
        if (existing is null) db.RegistryEntries.Add(entry);
        else
        {
            existing.ValueType = entry.ValueType;
            existing.ValueJson = entry.ValueJson;
            existing.Revision++;
            existing.State = entry.State;
            existing.DesiredUpdatedAt = entry.DesiredUpdatedAt;
            existing.DesiredUpdatedBy = entry.DesiredUpdatedBy;
            existing.AppliedRevision = entry.AppliedRevision;
            existing.AppliedAt = entry.AppliedAt;
            existing.LastErrorCode = entry.LastErrorCode;
            existing.LastErrorMessage = entry.LastErrorMessage;
            entry = existing;
        }
        try
        {
            db.SaveChanges();
            requireControl();
            transaction.Commit();
        }
        finally { db.Entry(entry).State = EntityState.Detached; }
        Notify(entry);
        return entry;
    }
    public bool Delete(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name)
    {
        using var transaction = db.Database.BeginTransaction();
        var entry = Find(userId, scope, scopeId, path, name);
        if (entry is null) return false;
        db.RegistryEntries.Remove(entry);
        db.SaveChanges();
        requireControl();
        transaction.Commit();
        return true;
    }

    public RegistryEntry? Rename(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name, string newName, long expectedRevision)
    {
        using var transaction = db.Database.BeginTransaction();
        var entry = Find(userId, scope, scopeId, path, name);
        if (entry is null || entry.Revision != expectedRevision) return null;
        if (newName != name && Find(userId, scope, scopeId, path, newName) is not null) return null;
        var renamed = new RegistryEntry
        {
            UserId = entry.UserId, Scope = entry.Scope, ScopeId = entry.ScopeId, Path = entry.Path, Name = newName,
            ValueType = entry.ValueType, ValueJson = entry.ValueJson, Revision = expectedRevision + 1, State = entry.State,
            DesiredUpdatedAt = entry.DesiredUpdatedAt, DesiredUpdatedBy = entry.DesiredUpdatedBy,
            AppliedRevision = entry.AppliedRevision, AppliedAt = entry.AppliedAt,
            LastErrorCode = entry.LastErrorCode, LastErrorMessage = entry.LastErrorMessage,
        };
        db.RegistryEntries.Remove(entry);
        db.SaveChanges();
        db.Entry(entry).State = EntityState.Detached;
        db.RegistryEntries.Add(renamed);
        try
        {
            db.SaveChanges();
            requireControl();
            transaction.Commit();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
        {
            transaction.Rollback();
            return null;
        }
        finally { db.Entry(renamed).State = EntityState.Detached; }
        Notify(renamed);
        return renamed;
    }

    public RegistryEntry? CompareExchange(Action requireControl, RegistryEntry entry, long expectedRevision)
    {
        // The caller may have patched a tracked Find result. A rejected edit must not leak into a later SaveChanges.
        var tracked = db.ChangeTracker.Entries<RegistryEntry>().FirstOrDefault(x => x.Entity.UserId == entry.UserId
            && x.Entity.Scope == entry.Scope && x.Entity.ScopeId == entry.ScopeId && x.Entity.Path == entry.Path && x.Entity.Name == entry.Name);
        if (tracked is not null) tracked.State = EntityState.Detached;
        using var transaction = db.Database.BeginTransaction();
        if (expectedRevision == 0)
        {
            if (db.RegistryEntries.AsNoTracking().Any(x => x.UserId == entry.UserId && x.Scope == entry.Scope
                && x.ScopeId == entry.ScopeId && x.Path == entry.Path && x.Name == entry.Name)) return null;
            entry.Revision = 1;
            db.RegistryEntries.Add(entry);
            try
            {
                db.SaveChanges();
                requireControl();
                transaction.Commit();
            }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
            {
                return null;
            }
            finally { db.Entry(entry).State = EntityState.Detached; }
            Notify(entry);
            return entry;
        }
        var count = db.RegistryEntries.Where(x => x.UserId == entry.UserId && x.Scope == entry.Scope
            && x.ScopeId == entry.ScopeId && x.Path == entry.Path && x.Name == entry.Name
            && x.Revision == expectedRevision).ExecuteUpdate(setters => setters
                .SetProperty(x => x.ValueType, entry.ValueType)
                .SetProperty(x => x.ValueJson, entry.ValueJson)
                .SetProperty(x => x.Revision, expectedRevision + 1)
                .SetProperty(x => x.State, entry.State)
                .SetProperty(x => x.DesiredUpdatedAt, entry.DesiredUpdatedAt)
                .SetProperty(x => x.DesiredUpdatedBy, entry.DesiredUpdatedBy)
                .SetProperty(x => x.AppliedRevision, entry.AppliedRevision)
                .SetProperty(x => x.AppliedAt, entry.AppliedAt)
                .SetProperty(x => x.LastErrorCode, entry.LastErrorCode)
                .SetProperty(x => x.LastErrorMessage, entry.LastErrorMessage));
        if (count == 0) return null;
        requireControl();
        transaction.Commit();
        var saved = Find(entry.UserId, entry.Scope, entry.ScopeId, entry.Path, entry.Name);
        if (saved is not null) Notify(saved);
        return saved;
    }
    public IReadOnlyList<RegistryKey> ListChildKeys(Guid userId, RegistryScope scope, Guid scopeId, string parentPath)
    {
        var prefix = parentPath + "\\";
        return db.RegistryKeys.AsNoTracking()
            .Where(x => x.UserId == userId && x.Scope == scope && x.ScopeId == scopeId && x.Path.StartsWith(prefix))
            .AsEnumerable().Where(x => x.Path[(prefix.Length)..].IndexOf('\\') < 0).OrderBy(x => x.Path, StringComparer.CurrentCulture).ToArray();
    }
    public RegistryKey CreateKey(Action requireControl, RegistryKey key)
    {
        using var transaction = db.Database.BeginTransaction();
        var existing = db.RegistryKeys.Find(key.UserId, key.Scope, key.ScopeId, key.Path);
        if (existing is not null) return existing;
        db.RegistryKeys.Add(key);
        try
        {
            db.SaveChanges();
            requireControl();
            transaction.Commit();
            return key;
        }
        finally { db.Entry(key).State = EntityState.Detached; }
    }
    public bool DeleteKeyTree(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path)
    {
        using var transaction = db.Database.BeginTransaction();
        var prefix = path + "\\";
        var keys = db.RegistryKeys.Where(x => x.UserId == userId && x.Scope == scope && x.ScopeId == scopeId && (x.Path == path || x.Path.StartsWith(prefix))).ToArray();
        var entries = db.RegistryEntries.Where(x => x.UserId == userId && x.Scope == scope && x.ScopeId == scopeId && (x.Path == path || x.Path.StartsWith(prefix))).ToArray();
        if (keys.Length == 0 && entries.Length == 0) return false;
        db.RegistryKeys.RemoveRange(keys);
        db.RegistryEntries.RemoveRange(entries);
        db.SaveChanges();
        requireControl();
        transaction.Commit();
        return true;
    }
}
