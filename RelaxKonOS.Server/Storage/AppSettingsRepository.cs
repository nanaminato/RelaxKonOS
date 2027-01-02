using System.Collections.Concurrent;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Registry;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Server.Domain;

namespace RelaxKonOS.Server.Storage;

public interface IAppSettingsRepository
{
    AppSetting? Find(Guid userId, AppSettingsScope scope, Guid scopeId, string appId, string key);
    AppSettingsWriteResult Upsert(Action requireControl, AppSetting setting, long? expectedRevision);
    Task<int> ClearAsync(Action requireControl, Guid userId, string appId, CancellationToken cancellationToken);
}

public sealed record AppSettingsWriteResult(AppSetting? Setting, bool IsConflict)
{
    public static AppSettingsWriteResult Conflict { get; } = new(null, true);
}

/// <summary>Development-only in-memory implementation. Mirrors the SQLite optimistic-concurrency semantics.</summary>
public sealed class InMemoryAppSettingsRepository(InMemoryRegistryRepository registry) : IAppSettingsRepository
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<(Guid UserId, AppSettingsScope Scope, Guid ScopeId, string AppId, string Key), AppSetting> _items = new();

    public AppSetting? Find(Guid userId, AppSettingsScope scope, Guid scopeId, string appId, string key)
    {
        lock (_gate)
            return _items.TryGetValue((userId, scope, scopeId, appId, key), out var value) ? Copy(value) : null;
    }

    public AppSettingsWriteResult Upsert(Action requireControl, AppSetting setting, long? expectedRevision)
    {
        var tuple = (setting.UserId, setting.Scope, setting.ScopeId, setting.AppId, setting.Key);
        lock (_gate)
        {
            if (_items.TryGetValue(tuple, out var existing))
            {
                if (expectedRevision is { } expected && expected != existing.Revision)
                    return AppSettingsWriteResult.Conflict;
                setting.Revision = existing.Revision + 1;
            }
            else
            {
                if (expectedRevision is { } expected && expected != 0)
                    return AppSettingsWriteResult.Conflict;
                setting.Revision = 1;
            }

            setting.UpdatedAt = DateTimeOffset.UtcNow;
            var saved = Copy(setting);
            requireControl();
            _items[tuple] = saved;
            return new AppSettingsWriteResult(Copy(saved), false);
        }
    }

    public Task<int> ClearAsync(Action requireControl, Guid userId, string appId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var keys = _items.Keys.Where(key => key.UserId == userId && key.AppId == appId).ToArray();
            void ClearPrivate()
            {
                cancellationToken.ThrowIfCancellationRequested();
                requireControl();
                foreach (var key in keys) _items.TryRemove(key, out _);
            }
            if (appId == ExplorerReset.AppId)
                return Task.FromResult(keys.Length + registry.ResetExplorer(userId, ClearPrivate));
            ClearPrivate();
            return Task.FromResult(keys.Length);
        }
    }

    private static AppSetting Copy(AppSetting value) => new()
    {
        UserId = value.UserId, Scope = value.Scope, ScopeId = value.ScopeId,
        AppId = value.AppId, Key = value.Key, ValueJson = value.ValueJson,
        SchemaVersion = value.SchemaVersion, Revision = value.Revision, UpdatedAt = value.UpdatedAt,
    };
}

/// <summary>Reset existing view roots in place. Reusing revision zero would let stale editors overwrite a new view.</summary>
internal static class ExplorerReset
{
    internal const string AppId = "relaxkonos.explorer";
    private static readonly string Defaults = JsonSerializer.Serialize(
        WorkspaceConfigurationRegistry.ExplorerDefaults, RelaxKonOsJsonOptions.Default);

    internal static RegistryEntry[] Plan(Guid userId, IEnumerable<RegistryEntry> entries)
    {
        var now = DateTimeOffset.UtcNow;
        return entries.Where(x => x.UserId == userId && x.Scope == RegistryScope.Workspace &&
                x.Path == WorkspaceConfigurationRegistry.ExplorerPath && x.Name == WorkspaceConfigurationRegistry.DefaultValueName &&
                (x.ValueJson != Defaults || x.ValueType != RegistryValueType.Json || x.State != RegistryEntryState.Synced ||
                 x.AppliedRevision != x.Revision || x.LastErrorCode is not null || x.LastErrorMessage is not null))
            .Select(x => new RegistryEntry
            {
                UserId = userId, Scope = x.Scope, ScopeId = x.ScopeId, Path = x.Path, Name = x.Name,
                ValueJson = Defaults, ValueType = RegistryValueType.Json, State = RegistryEntryState.Synced,
                Revision = checked(x.Revision + 1), AppliedRevision = checked(x.Revision + 1),
                DesiredUpdatedAt = now, DesiredUpdatedBy = userId.ToString("D"), AppliedAt = now,
            }).ToArray();
    }
}
