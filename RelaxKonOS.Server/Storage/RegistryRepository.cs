using System.Collections.Concurrent;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Domain;

namespace RelaxKonOS.Server.Storage;

public interface IRegistryRepository
{
    event Action<RelaxKonOS.Protocol.Hubs.RegistrySettingsChanged>? Changed;
    IReadOnlyList<RegistryEntry> List(Guid userId, RegistryScope? scope = null);
    RegistryEntry? Find(Guid userId, RegistryScope scope, Guid scopeId, string path, string name);
    RegistryEntry Upsert(Action requireControl, RegistryEntry entry);
    RegistryEntry? CompareExchange(Action requireControl, RegistryEntry entry, long expectedRevision);

    /// <summary>Renames one existing value in place. Returns null when the revision is stale or the new name is taken.</summary>
    RegistryEntry? Rename(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name, string newName, long expectedRevision);
    bool Delete(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name);
    IReadOnlyList<RegistryKey> ListChildKeys(Guid userId, RegistryScope scope, Guid scopeId, string parentPath);
    RegistryKey CreateKey(Action requireControl, RegistryKey key);
    bool DeleteKeyTree(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path);
}

/// <summary>Development fallback with the same tenant key as SQLite.</summary>
public sealed class InMemoryRegistryRepository : IRegistryRepository
{
    public event Action<RelaxKonOS.Protocol.Hubs.RegistrySettingsChanged>? Changed;
    private void Notify(RegistryEntry entry) => Changed?.Invoke(new RegistrySettingsChanged(entry.UserId, entry.Scope, entry.ScopeId, entry.Path, entry.Revision, entry.AppliedRevision));
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<(Guid, RegistryScope, Guid, string, string), RegistryEntry> _entries = new();
    private readonly ConcurrentDictionary<(Guid, RegistryScope, Guid, string), RegistryKey> _keys = new();
    public IReadOnlyList<RegistryEntry> List(Guid userId, RegistryScope? scope = null) => _entries.Values
        .Where(x => x.UserId == userId && (scope is null || x.Scope == scope))
        .OrderBy(x => x.Scope).ThenBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal).Select(Copy).ToArray();
    public RegistryEntry? Find(Guid userId, RegistryScope scope, Guid scopeId, string path, string name) =>
        _entries.TryGetValue((userId, scope, scopeId, path, name), out var entry) ? Copy(entry) : null;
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
        var saved = _entries.AddOrUpdate(Key(entry), _ => Copy(entry), (_, current) =>
        {
            entry.Revision = current.Revision + 1;
            return Copy(entry);
        });
        Notify(saved);
        return Copy(saved);
    }

    public RegistryEntry? CompareExchange(Action requireControl, RegistryEntry entry, long expectedRevision)
    {
        lock (_gate)
        {
            var revision = _entries.TryGetValue(Key(entry), out var current) ? current.Revision : 0;
            if (revision != expectedRevision) return null;
            var next = Copy(entry);
            next.Revision = revision + 1;
            requireControl();
            return UpsertLocked(next);
        }
    }
    internal int ResetExplorer(Guid userId, Action clearPrivate)
    {
        RegistryEntry[] resets;
        lock (_gate)
        {
            resets = ExplorerReset.Plan(userId, _entries.Values);
            clearPrivate();
            foreach (var reset in resets) _entries[Key(reset)] = reset;
        }
        foreach (var reset in resets) Notify(reset);
        return resets.Length;
    }

    public bool Delete(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name)
    {
        lock (_gate)
        {
            requireControl();
            return _entries.TryRemove((userId, scope, scopeId, path, name), out _);
        }
    }
    public RegistryEntry? Rename(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path, string name, string newName, long expectedRevision)
    {
        lock (_gate)
        {
            var source = (userId, scope, scopeId, path, name);
            if (!_entries.TryGetValue(source, out var current) || current.Revision != expectedRevision) return null;
            var target = (userId, scope, scopeId, path, newName);
            if (newName != name && _entries.ContainsKey(target)) return null;
            requireControl();
            _entries.TryRemove(source, out _);
            var renamed = Copy(current);
            renamed.Name = newName;
            renamed.Revision = current.Revision + 1;
            _entries[target] = renamed;
            Notify(renamed);
            return Copy(renamed);
        }
    }
    public IReadOnlyList<RegistryKey> ListChildKeys(Guid userId, RegistryScope scope, Guid scopeId, string parentPath) =>
        _keys.Values.Concat(_entries.Values.Select(x => new RegistryKey { UserId = x.UserId, Scope = x.Scope, ScopeId = x.ScopeId, Path = x.Path }))
            .Where(x => x.UserId == userId && x.Scope == scope && x.ScopeId == scopeId && IsDirectChild(x.Path, parentPath))
            .GroupBy(x => x.Path, StringComparer.Ordinal).Select(x => Copy(x.First())).OrderBy(x => x.Path, StringComparer.Ordinal).ToArray();
    public RegistryKey CreateKey(Action requireControl, RegistryKey key)
    {
        lock (_gate)
        {
            requireControl();
            return Copy(_keys.GetOrAdd(Key(key), _ => Copy(key)));
        }
    }
    public bool DeleteKeyTree(Action requireControl, Guid userId, RegistryScope scope, Guid scopeId, string path)
    {
        lock (_gate)
        {
            var prefix = path + "\\";
            requireControl();
            var removed = false;
            foreach (var key in _keys.Keys.Where(x => x.Item1 == userId && x.Item2 == scope && x.Item3 == scopeId && (x.Item4 == path || x.Item4.StartsWith(prefix, StringComparison.Ordinal))).ToArray())
                removed |= _keys.TryRemove(key, out _);
            foreach (var key in _entries.Keys.Where(x => x.Item1 == userId && x.Item2 == scope && x.Item3 == scopeId && (x.Item4 == path || x.Item4.StartsWith(prefix, StringComparison.Ordinal))).ToArray())
                removed |= _entries.TryRemove(key, out _);
            return removed;
        }
    }
    private static (Guid, RegistryScope, Guid, string, string) Key(RegistryEntry x) => (x.UserId, x.Scope, x.ScopeId, x.Path, x.Name);
    private static (Guid, RegistryScope, Guid, string) Key(RegistryKey x) => (x.UserId, x.Scope, x.ScopeId, x.Path);
    private static bool IsDirectChild(string candidate, string parent) => candidate.StartsWith(parent + "\\", StringComparison.Ordinal)
        && candidate[(parent.Length + 1)..].IndexOf('\\') < 0;
    private static RegistryEntry Copy(RegistryEntry x) => new() { UserId = x.UserId, Scope = x.Scope, ScopeId = x.ScopeId, Path = x.Path, Name = x.Name, ValueType = x.ValueType, ValueJson = x.ValueJson, Revision = x.Revision, State = x.State, DesiredUpdatedAt = x.DesiredUpdatedAt, DesiredUpdatedBy = x.DesiredUpdatedBy, AppliedRevision = x.AppliedRevision, AppliedAt = x.AppliedAt, LastErrorCode = x.LastErrorCode, LastErrorMessage = x.LastErrorMessage };
    private static RegistryKey Copy(RegistryKey x) => new() { UserId = x.UserId, Scope = x.Scope, ScopeId = x.ScopeId, Path = x.Path, CreatedAt = x.CreatedAt, CreatedBy = x.CreatedBy };
}
