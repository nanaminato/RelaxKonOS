using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Settings.Contracts;

public enum SettingsConnectionState { Disconnected, Connecting, Connected }

public sealed record SettingsSessionSnapshot(SettingsConnectionState State, string? ServerUrl,
    string? UserName, string? WorkspaceName, HostPlatformKind? UserPlatform, HostPlatformKind? ServerPlatform,
    ServerMode? ServerMode, string? HostUserName, int? HostUserId, string? ListenerScope);

public interface ISettingsSessionOverview
{
    SettingsSessionSnapshot Snapshot { get; }
    event EventHandler? Changed;
    Task<long?> MeasureConnectionLatencyAsync();
    Task<IReadOnlyList<ServerModuleDto>?> ReadServerModulesAsync();
}

public interface ISettingsNetworkEditor : INetworkPage, IDisposable
{
}

public interface ISettingsSystemEditor : ISystemPage, IDisposable
{
    Action? RequestServerModules { get; set; }
    Func<Task>? RequestServerHttpsAsync { get; set; }
    Action? ClearUsageMemoryAction { get; set; }
    Func<Task>? RequestEnvironmentVariablesAsync { get; set; }
    Func<Task>? RequestWorkspaceEnvironmentAsync { get; set; }
    Func<Task>? RequestPerformanceOptionsAsync { get; set; }
    Task OpenEnvironmentVariablesAsync();
    Task OpenWorkspaceEnvironmentAsync();
    Task OpenServerHttpsAsync();
}
