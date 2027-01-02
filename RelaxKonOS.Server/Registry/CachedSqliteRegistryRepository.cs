using System.Collections.Concurrent;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Settings;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Registry;

/// <summary>
/// The configuration registry's authoritative runtime copy. Reads and mutations are served
/// from memory; SQLite is a durable, delayed write-behind copy used for restart recovery.
/// </summary>
public sealed class CachedSqliteRegistryRepository(IDbContextFactory<RelaxKonOsDbContext> dbFactory,
    ServerRuntimeSettingsStore? runtime = null, WorkspaceWallpaperStore? wallpapers = null) : IRegistryRepository, IHostedService
{
    public event Action<RelaxKonOS.Protocol.Hubs.RegistrySettingsChanged>? Changed;
    // A flush owns its snapshot through durable publication and acknowledgement.
    // Reset cannot race an older snapshot into writing cleared Explorer values back.
    private readonly SemaphoreSlim _persistence = new(1, 1);
    private readonly SemaphoreSlim _flushSignal = new(0, 1);
    private void SignalFlush() { if (_flushSignal.CurrentCount == 0) _flushSignal.Release(); }
    private void Notify(RegistryEntry entry) => Changed?.Invoke(new RegistrySettingsChanged(entry.UserId, entry.Scope, entry.ScopeId, entry.Path, entry.Revision, entry.AppliedRevision));
    private RelaxKonOS.Protocol.Registry.ServerRuntimeSettings Runtime => runtime?.Current.Settings ?? RelaxKonOS.Protocol.Registry.ServerRuntimeSettings.Default;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<EntryKey, RegistryEntry> _entries = new();
    private readonly ConcurrentDictionary<KeyKey, RegistryKey> _keys = new();
    // Access only under _gate. Candidates are displaced references, never a directory scan.
    private readonly Dictionary<EntryKey, HashSet<string>> _retiredWallpapers = [];
    private readonly HashSet<EntryKey> _dirty = [];
    private readonly HashSet<EntryKey> _deleted = [];
    private readonly HashSet<KeyKey> _dirtyKeys = [];
    private readonly HashSet<KeyKey> _deletedKeys = [];
    private readonly CancellationTokenSource _stopping = new();
    private Task? _flushLoop;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entries = await db.RegistryEntries.AsNoTracking().ToListAsync(cancellationToken);
        foreach (var entry in entries)
        {
            // Workspace JSON columns were retired in favour of these direct registry keys.
            // Keep their old registry projections out of the runtime source without mutating
            // a user's historical database rows.
            if (!IsRetiredWorkspaceConfiguration(entry.Path))
                _entries[EntryKey.From(entry)] = Copy(entry);
        }
        var keys = await db.RegistryKeys.AsNoTracking().ToListAsync(cancellationToken);
        foreach (var key in keys)
            _keys[KeyKey.From(key)] = Copy(key);

        _flushLoop = FlushLoopAsync(_stopping.Token);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        if (_flushLoop is not null)
        {
            try { await _flushLoop; }
            catch (OperationCanceledException) { }
        }
        if (!await FlushAsync(cancellationToken)) throw new InvalidOperationException("Registry shutdown persistence failed.");
        _stopping.Dispose();
    }

    public IReadOnlyList<RegistryEntry> List(Guid userId, RegistryScope? scope = null) => _entries.Values
        .Where(x => x.UserId == userId && (scope is null || x.Scope == scope))
        .OrderBy(x => x.Scope).ThenBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal)
        .Select(Copy).ToArray();

    public RegistryEntry? Find(Guid userId, RegistryScope scope, Guid scopeId, string path, string name) =>
        _entries.TryGetValue(new EntryKey(userId, scope, scopeId, path, name), out var entry) ? Copy(entry) : null;

    public RegistryEntry Upsert(Action requireControl, RegistryEntry entry)
    {
        lock (_gate)
        {
            requireControl();
            return UpsertLocked(entry);
        }
    }

    private RegistryEntry UpsertLocked(RegistryEntry entry)
    {
        var key = EntryKey.From(entry);
        var saved = Copy(entry);
        saved.Revision = _entries.TryGetValue(key, out var current) ? current.Revision + 1 : Math.Max(1, saved.Revision);
        // PendingSync makes the delayed-persistence state explicit to API consumers.
        saved.State = RegistryEntryState.PendingSync;
        saved.AppliedRevision = null;
        saved.AppliedAt = null;
        saved.LastErrorCode = null;
        saved.LastErrorMessage = null;
        if (wallpapers is not null && current is not null && TryWallpaper(current, out var oldId) && oldId is not null)
        {
            if (!_retiredWallpapers.TryGetValue(key, out var candidates))
                _retiredWallpapers[key] = candidates = new(StringComparer.OrdinalIgnoreCase);
            candidates.Add(oldId);
        }
        _entries[key] = saved;
        _deleted.Remove(key);
        _dirty.Add(key);
        SignalFlush();
        Notify(saved);
        return Copy(saved);
    }

    public RegistryEntry? CompareExchange(Action requireControl, RegistryEntry entry, long expectedRevision)
    {
        lock (_gate)
        {
            var revision = _entries.TryGetValue(EntryKey.From(entry), out var current) ? current.Revision : 0;
            if (revision != expectedRevision) return null;
            // A delayed request must not restore a reference already collected after a flush.
            if (wallpapers is not null && TryWallpaper(entry, out var id) && id is not null
                && !wallpapers.Exists(entry.ScopeId, id)) return null;
            requireControl();
            return UpsertLocked(entry);
        }
    }

    public bool Delete(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name)
    {
        var key = new EntryKey(userId, scope, scopeId, path, name);
        lock (_gate)
        {
            requireControl();
            if (!_entries.TryRemove(key, out _)) return false;
            _dirty.Remove(key);
            _deleted.Add(key);
            SignalFlush();
            return true;
        }
    }

    public RegistryEntry? Rename(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name, string newName, long expectedRevision)
    {
        var source = new EntryKey(userId, scope, scopeId, path, name);
        var target = new EntryKey(userId, scope, scopeId, path, newName);
        lock (_gate)
        {
            if (!_entries.TryGetValue(source, out var current) || current.Revision != expectedRevision) return null;
            requireControl();
            if (source != target && _entries.ContainsKey(target)) return null;
            var saved = Copy(current);
            saved.Name = newName;
            saved.Revision = current.Revision + 1;
            // Same delayed-persistence contract as Upsert: the new name is pending until flushed.
            saved.State = RegistryEntryState.PendingSync;
            saved.AppliedRevision = null;
            saved.AppliedAt = null;
            saved.LastErrorCode = null;
            saved.LastErrorMessage = null;
            _entries.TryRemove(source, out _);
            _dirty.Remove(source);
            _deleted.Add(source);
            _entries[target] = saved;
            _deleted.Remove(target);
            _dirty.Add(target);
            SignalFlush();
            Notify(saved);
            return Copy(saved);
        }
    }

    public IReadOnlyList<RegistryKey> ListChildKeys(Guid userId, RegistryScope scope, Guid scopeId, string parentPath) =>
        _keys.Values.Concat(_entries.Values.Select(x => new RegistryKey { UserId = x.UserId, Scope = x.Scope, ScopeId = x.ScopeId, Path = x.Path }))
            .Where(x => x.UserId == userId && x.Scope == scope && x.ScopeId == scopeId && IsDirectChild(x.Path, parentPath))
            .GroupBy(x => x.Path, StringComparer.Ordinal).Select(x => Copy(x.First())).OrderBy(x => x.Path, StringComparer.Ordinal).ToArray();

    public RegistryKey CreateKey(Action requireControl, RegistryKey key)
    {
        var keyId = KeyKey.From(key);
        lock (_gate)
        {
            if (_keys.TryGetValue(keyId, out var existing)) return Copy(existing);
            requireControl();
            var saved = Copy(key);
            _keys[keyId] = saved;
            _deletedKeys.Remove(keyId);
            _dirtyKeys.Add(keyId);
            SignalFlush();
            return Copy(saved);
        }
    }

    public bool DeleteKeyTree(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path)
    {
        var prefix = path + "\\";
        lock (_gate)
        {
            var entryKeys = _entries.Keys.Where(x => x.UserId == userId && x.Scope == scope && x.ScopeId == scopeId
                && (x.Path == path || x.Path.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
            var keyKeys = _keys.Keys.Where(x => x.UserId == userId && x.Scope == scope && x.ScopeId == scopeId
                && (x.Path == path || x.Path.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
            if (entryKeys.Length == 0 && keyKeys.Length == 0) return false;
            requireControl();
            foreach (var key in entryKeys)
            {
                _entries.TryRemove(key, out _);
                _dirty.Remove(key);
                _deleted.Add(key);
            }
            foreach (var key in keyKeys)
            {
                _keys.TryRemove(key, out _);
                _dirtyKeys.Remove(key);
                _deletedKeys.Add(key);
            }
            SignalFlush();
            return true;
        }
    }

    private async Task FlushLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await _flushSignal.WaitAsync(cancellationToken);
                await Task.Delay(Runtime.RegistryFlushDelayMilliseconds, cancellationToken);
                while (true)
                {
                    var success = await FlushAsync(cancellationToken);
                    bool pending;
                    lock (_gate)
                    {
                        while (_flushSignal.Wait(0)) { }
                        pending = _dirty.Count + _deleted.Count + _dirtyKeys.Count + _deletedKeys.Count > 0;
                    }
                    if (!pending) break;
                    await Task.Delay(success ? Runtime.RegistryFlushDelayMilliseconds : Runtime.RetryDelaySeconds * 1000, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private static bool TryWallpaper(RegistryEntry entry, out string? id)
    {
        id = null;
        if (entry is not { Scope: RegistryScope.Workspace, Path: WorkspaceConfigurationRegistry.DesktopPath,
                Name: WorkspaceConfigurationRegistry.DefaultValueName, ValueType: RegistryValueType.Json }) return false;
        try
        {
            var preferences = JsonSerializer.Deserialize<WorkspacePreferencesDto>(entry.ValueJson, RelaxKonOsJsonOptions.Default);
            if (preferences?.WallpaperKey is not { } key) return false;
            if (WorkspacePreferencesValidator.TryGetCustomWallpaperId(key, out var blob))
            {
                id = blob;
                return true;
            }
            return key.StartsWith(WorkspacePreferencesDto.BuiltInWallpaperPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    private void CollectWallpapers(EntryKey key, RegistryEntry current)
    {
        if (wallpapers is null || !_retiredWallpapers.TryGetValue(key, out var candidates)
            || !TryWallpaper(current, out var selected)) return;
        if (selected is not null) candidates.Remove(selected);
        candidates.RemoveWhere(id => wallpapers.TryRemove(key.ScopeId, id));
        if (candidates.Count == 0) _retiredWallpapers.Remove(key);
    }

    internal async Task<int> ResetExplorerAsync(Guid userId, Func<RelaxKonOsDbContext, RegistryEntry[], int> commit, CancellationToken cancellationToken)
    {
        RegistryEntry[] resets;
        int deleted;
        await _persistence.WaitAsync(cancellationToken);
        try
        {
            // A failed reset cannot leave tracked mutations in the request context for a later SaveChanges.
            using var isolated = dbFactory.CreateDbContext();
            lock (_gate)
            {
                resets = ExplorerReset.Plan(userId, _entries.Values);
                deleted = commit(isolated, resets);
                foreach (var reset in resets)
                {
                    var key = EntryKey.From(reset);
                    _entries[key] = reset;
                    _dirty.Remove(key);
                    _deleted.Remove(key);
                }
            }
        }
        finally { _persistence.Release(); }
        foreach (var reset in resets) Notify(reset);
        return deleted + resets.Length;
    }

    internal async Task<bool> FlushAsync(CancellationToken cancellationToken)
    {
        await _persistence.WaitAsync(cancellationToken);
        try { return await FlushSnapshotAsync(cancellationToken); }
        finally { _persistence.Release(); }
    }

    private async Task<bool> FlushSnapshotAsync(CancellationToken cancellationToken)
    {
        Dictionary<EntryKey, RegistryEntry> dirty;
        EntryKey[] deleted;
        Dictionary<KeyKey, RegistryKey> dirtyKeys;
        KeyKey[] deletedKeys;
        lock (_gate)
        {
            if (_dirty.Count == 0 && _deleted.Count == 0 && _dirtyKeys.Count == 0 && _deletedKeys.Count == 0) return true;
            dirty = _dirty
                .Where(key => _entries.TryGetValue(key, out _))
                .ToDictionary(key => key, key => Copy(_entries[key]));
            deleted = _deleted.ToArray();
            dirtyKeys = _dirtyKeys
                .Where(key => _keys.TryGetValue(key, out _))
                .ToDictionary(key => key, key => Copy(_keys[key]));
            deletedKeys = _deletedKeys.ToArray();
        }

        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            foreach (var entry in dirty.Values)
            {
                var existing = await db.RegistryEntries.FindAsync(
                    [entry.UserId, entry.Scope, entry.ScopeId, entry.Path, entry.Name], cancellationToken);
                if (existing is null)
                {
                    var durable = Copy(entry);
                    durable.State = RegistryEntryState.Synced;
                    durable.AppliedRevision = durable.Revision;
                    durable.AppliedAt = DateTimeOffset.UtcNow;
                    db.RegistryEntries.Add(durable);
                }
                else
                    CopyInto(entry, existing);
            }
            foreach (var key in deleted)
            {
                var existing = await db.RegistryEntries.FindAsync(
                    [key.UserId, key.Scope, key.ScopeId, key.Path, key.Name], cancellationToken);
                if (existing is not null) db.RegistryEntries.Remove(existing);
            }
            foreach (var key in dirtyKeys.Values)
            {
                var existing = await db.RegistryKeys.FindAsync([key.UserId, key.Scope, key.ScopeId, key.Path], cancellationToken);
                if (existing is null) db.RegistryKeys.Add(Copy(key));
            }
            foreach (var key in deletedKeys)
            {
                var existing = await db.RegistryKeys.FindAsync([key.UserId, key.Scope, key.ScopeId, key.Path], cancellationToken);
                if (existing is not null) db.RegistryKeys.Remove(existing);
            }
            await db.SaveChangesAsync(cancellationToken);

            lock (_gate)
            {
                foreach (var (key, flushed) in dirty)
                {
                    if (_entries.TryGetValue(key, out var current) && current.Revision == flushed.Revision)
                    {
                        current.State = RegistryEntryState.Synced;
                        current.AppliedRevision = current.Revision;
                        current.AppliedAt = DateTimeOffset.UtcNow;
                        _dirty.Remove(key);
                        // The durable and current revisions still agree under the mutation lock.
                        CollectWallpapers(key, current);
                        Notify(current);
                    }
                }
                foreach (var key in deleted)
                {
                    // A later upsert wins over the delete snapshot and remains dirty.
                    if (!_entries.ContainsKey(key)) _deleted.Remove(key);
                }
                foreach (var key in dirtyKeys.Keys)
                {
                    if (_keys.ContainsKey(key)) _dirtyKeys.Remove(key);
                }
                foreach (var key in deletedKeys)
                {
                    if (!_keys.ContainsKey(key)) _deletedKeys.Remove(key);
                }
            }
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep the dirty snapshot in memory for the next scheduled retry. The runtime
            // registry remains usable even during a transient database outage.
            return false;
        }
    }

    private static RegistryEntry Copy(RegistryEntry x) => new()
    {
        UserId = x.UserId, Scope = x.Scope, ScopeId = x.ScopeId, Path = x.Path, Name = x.Name,
        ValueType = x.ValueType, ValueJson = x.ValueJson, Revision = x.Revision, State = x.State,
        DesiredUpdatedAt = x.DesiredUpdatedAt, DesiredUpdatedBy = x.DesiredUpdatedBy,
        AppliedRevision = x.AppliedRevision, AppliedAt = x.AppliedAt,
        LastErrorCode = x.LastErrorCode, LastErrorMessage = x.LastErrorMessage,
    };

    private static void CopyInto(RegistryEntry source, RegistryEntry target)
    {
        target.ValueType = source.ValueType;
        target.ValueJson = source.ValueJson;
        target.Revision = source.Revision;
        target.State = RegistryEntryState.Synced;
        target.DesiredUpdatedAt = source.DesiredUpdatedAt;
        target.DesiredUpdatedBy = source.DesiredUpdatedBy;
        target.AppliedRevision = source.Revision;
        target.AppliedAt = DateTimeOffset.UtcNow;
        target.LastErrorCode = null;
        target.LastErrorMessage = null;
    }

    private static bool IsDirectChild(string candidate, string parent) => candidate.StartsWith(parent + "\\", StringComparison.Ordinal)
        && candidate[(parent.Length + 1)..].IndexOf('\\') < 0;

    private static bool IsRetiredWorkspaceConfiguration(string path) => path is
        "Workspace\\Terminal\\Appearance" or "Workspace\\Desktop\\Preferences" or "Workspace\\Browser\\Settings";

    private static RegistryKey Copy(RegistryKey x) => new()
    {
        UserId = x.UserId, Scope = x.Scope, ScopeId = x.ScopeId, Path = x.Path,
        CreatedAt = x.CreatedAt, CreatedBy = x.CreatedBy,
    };

    private readonly record struct EntryKey(Guid UserId, RegistryScope Scope, Guid ScopeId, string Path, string Name)
    {
        public static EntryKey From(RegistryEntry entry) => new(entry.UserId, entry.Scope, entry.ScopeId, entry.Path, entry.Name);
    }
    private readonly record struct KeyKey(Guid UserId, RegistryScope Scope, Guid ScopeId, string Path)
    {
        public static KeyKey From(RegistryKey key) => new(key.UserId, key.Scope, key.ScopeId, key.Path);
    }
}
