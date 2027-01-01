using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.AppSDK;

/// <summary>One request to activate a Shell-owned <c>relaxkonos://</c> route or a manifest-declared external URI.</summary>
public sealed record AppActivationRequest(
    Uri Uri,
    AppId? SourceAppId = null,
    bool UserInitiated = true,
    string? CorrelationId = null);

/// <summary>Stable outcome for a local activation request.</summary>
public enum AppActivationStatus
{
    Activated,
    InvalidUri,
    RouteNotFound,
    /// <summary>No installed application accepts the requested third-party URI scheme.</summary>
    NoHandler,
    /// <summary>The Shell has asked the user to select one of several eligible handlers.</summary>
    HandlerSelectionRequired,
    /// <summary>The host is checking current component availability before opening or reusing a window.</summary>
    AvailabilityCheckPending,
    Unavailable,
}

public sealed record AppActivationResult(AppActivationStatus Status, AppId? TargetAppId = null)
{
    public bool Succeeded => Status == AppActivationStatus.Activated;
    /// <summary>Whether the Shell accepted the request and may still complete it after user input.</summary>
    public bool IsPendingUserChoice => Status == AppActivationStatus.HandlerSelectionRequired;
    public bool IsPendingAvailabilityCheck => Status == AppActivationStatus.AvailabilityCheckPending;
    /// <summary>The runtime accepted dispatch; availability or handler selection may still be pending.</summary>
    public bool IsAccepted => Succeeded || IsPendingUserChoice || IsPendingAvailabilityCheck;
}

/// <summary>Optional host-owned prerequisite check, shared by every application activation entry.</summary>
public interface IApplicationLaunchGuard
{
    bool RequiresCheck(ApplicationManifest manifest);
    Task<bool> CheckAsync(AppContext context, ManagedWindow? existingWindow);
}

/// <summary>
/// Host-owned activation surface. Applications never instantiate or discover another
/// application directly; the Shell validates and resolves the URI.
/// </summary>
public interface IAppActivationService
{
    AppActivationResult Activate(AppActivationRequest request);
}

/// <summary>Host-owned lookup for a user's default application for a URI scheme.</summary>
/// <remarks>
/// Implementations are optional. Without one, the runtime activates a scheme only when exactly
/// one registered application declares that it can handle the URI.
/// </remarks>
public interface IUriSchemeDefaultResolver
{
    AppId? ResolveDefaultApplication(string scheme);
}

/// <summary>A user choice made for an ambiguous external URI scheme.</summary>
public sealed record UriSchemeHandlerChoice(AppId ApplicationId, bool SetAsDefault);

/// <summary>
/// Optional Shell-owned UI for third-party URI routing. The runtime calls it only for
/// user-initiated requests that have no eligible handler or more than one eligible handler.
/// Implementations may persist a selected default application.
/// </summary>
public interface IUriSchemeRoutingUi
{
    Task<UriSchemeHandlerChoice?> ChooseHandlerAsync(Uri uri, IReadOnlyList<ApplicationInfo> candidates);

    Task SaveDefaultHandlerAsync(string scheme, AppId applicationId);

    Task NotifyNoHandlerAsync(Uri uri);
}

/// <summary>Optional host-owned sink for privacy-safe application activation diagnostics.</summary>
public interface IAppActivationDiagnostics
{
    void Record(string message);
}

/// <summary>
/// Optional built-in application extension for registered <c>relaxkonos://</c> routes. The handler is also
/// invoked for an already-open single-window application, before that window is focused.
/// </summary>
public interface IAppActivationHandler
{
    bool CanHandleActivation(Uri uri);

    void HandleActivation(AppContext context, AppActivationRequest request, ManagedWindow? existingWindow);
}

/// <summary>Source-bound activation surface exposed to an application context.</summary>
public interface IAppActivation
{
    AppActivationResult Activate(Uri uri, bool userInitiated = true, string? correlationId = null);
}

/// <summary>Stable Shell-owned activation URIs exposed to built-in and package applications.</summary>
public static class RelaxKonOsActivationUris
{
    public static Uri LogsTimeline(RelaxKonOS.Protocol.Observability.LogsTimelineSource source, string resourceId) =>
        new($"relaxkonos://event-alerts/timeline?{source}={Uri.EscapeDataString(resourceId)}");

    public static void OpenLogsTimeline(this IAppActivation activation,
        RelaxKonOS.Protocol.Observability.LogsTimelineSource source, string resourceId)
    {
        if (!activation.Activate(LogsTimeline(source, resourceId)).IsAccepted)
            activation.Activate(LaunchApplication(new AppId("relaxkonos.appinstaller")));
    }

    public static bool TryReadLogsTimeline(Uri uri, out RelaxKonOS.Protocol.Observability.LogsTimelineTarget? target)
    {
        target = null;
        if (!uri.IsAbsoluteUri || uri.Scheme != "relaxkonos" || uri.Host != "event-alerts"
            || uri.AbsolutePath != "/timeline" || uri.Port != -1 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0
            || uri.Query.Length is < 4 or > 400 || uri.Query.Contains('&')) return false;
        var split = uri.Query.IndexOf('=');
        if (split < 2 || !Enum.TryParse<RelaxKonOS.Protocol.Observability.LogsTimelineSource>(
            uri.Query.AsSpan(1, split - 1), out var source) || !Enum.IsDefined(source)) return false;
        var id = Uri.UnescapeDataString(uri.Query[(split + 1)..]);
        if (id.Length is < 1 or > 128 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) return false;
        if (source == RelaxKonOS.Protocol.Observability.LogsTimelineSource.DockerContainer &&
            !RelaxKonOS.Protocol.Docker.DockerResourceCatalog.IsFullId(id)) return false;
        target = new LogsTimelineTarget(source, id);
        return true;
    }

    public static Uri SettingsTimeLanguage { get; } = new("relaxkonos://settings/time-language");
    public static Uri SettingsPersonalization { get; } = new("relaxkonos://settings/personalization");
    public static Uri SettingsApplications { get; } = new("relaxkonos://settings/apps");
    public static Uri SettingsEnvironment { get; } = new("relaxkonos://settings/system/environment");
    public static Uri SettingsAbout { get; } = new("relaxkonos://settings/about");

    /// <summary>Launches an installed application through the ordinary compatibility and permission checks.</summary>
    public static Uri LaunchApplication(AppId appId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId.Value);
        return new Uri($"relaxkonos://applications/{Uri.EscapeDataString(appId.Value)}");
    }

    public static Uri SettingsAppPermissions(AppId appId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId.Value);
        return new Uri($"relaxkonos://settings/apps/{Uri.EscapeDataString(appId.Value)}/permissions");
    }

    /// <summary>
    /// Internal Explorer file-open route. Third-party applications should request a file
    /// capability instead of constructing host paths.
    /// </summary>
    public static Uri OpenFile(AppId appId, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId.Value);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new Uri($"relaxkonos://file/open?appId={Uri.EscapeDataString(appId.Value)}&path={Uri.EscapeDataString(path)}");
    }

    /// <summary>Internal route to navigate RemoteExplorer to a server-side directory.</summary>
    public static Uri ExplorerPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new Uri($"relaxkonos://explorer/open?path={Uri.EscapeDataString(path)}");
    }
    /// <summary>Reads the internal Explorer navigation route without interpreting the remote path.</summary>
    public static bool TryReadExplorerPath(Uri uri, out string path)
    {
        path = "";
        if (!uri.IsAbsoluteUri || !uri.Scheme.Equals("relaxkonos", StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.Equals("/open", StringComparison.OrdinalIgnoreCase)
            || uri.Port != -1 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            return false;

        var query = uri.Query;
        if (!query.StartsWith("?path=", StringComparison.OrdinalIgnoreCase) || query.Contains('&'))
            return false;

        var decoded = Uri.UnescapeDataString(query["?path=".Length..]);
        if (string.IsNullOrWhiteSpace(decoded) || decoded.Contains('\0'))
            return false;

        path = decoded;
        return true;
    }
}
