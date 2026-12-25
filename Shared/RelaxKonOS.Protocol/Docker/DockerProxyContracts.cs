using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Docker;

/// <summary>Where the effective proxy values come from.</summary>
public enum DockerProxySource
{
    /// <summary>Proxy URLs supplied by the operator.</summary>
    Custom,
    /// <summary>The local listener of the RelaxKonOS-managed proxy runtime.</summary>
    ManagedProxy,
}

/// <summary>
/// Independent places a proxy has to be installed. They use unrelated host mechanisms, so each is
/// reported separately instead of being collapsed into one "proxy enabled" boolean.
/// </summary>
public enum DockerProxyTarget
{
    /// <summary>Daemon-side egress (image pulls). Needs host configuration and normally a daemon restart.</summary>
    Engine,
    /// <summary>
    /// Build-time egress. Passed as a value-less build argument on the Server's own
    /// <c>docker build</c> command, with the value carried by that child process environment, so
    /// nothing is written to the host and no credential reaches a command line.
    /// </summary>
    Build,
}

/// <summary>Outcome of one proxy layer.</summary>
public enum DockerProxyLayerState
{
    /// <summary>The layer is switched off in the saved settings.</summary>
    Disabled,
    /// <summary>The layer is configured and already in effect.</summary>
    Applied,
    /// <summary>The layer is written but only takes effect after the host restarts its Docker daemon.</summary>
    RestartRequired,
    /// <summary>The host platform has no supported mechanism for this layer.</summary>
    Unsupported,
    /// <summary>The layer could not be configured or verified.</summary>
    Failed,
}

/// <summary>Result for one proxy layer. <see cref="Detail"/> is bounded and never carries credentials.</summary>
public sealed record DockerProxyLayerDto(DockerProxyTarget Target, DockerProxyLayerState State, string ProblemCode, string Detail);

/// <summary>
/// Shared outbound-proxy preference. It configures selected host-initiated features and Docker
/// layers. Proxy URLs may embed credentials. Every value in this record is the operator's own input and is returned verbatim, because a masked echo would make the form
/// unusable: saving it back would replace the real credential with the mask. Credentials are
/// therefore kept out of logs, audits, problem details, and layer diagnostics instead of being
/// hidden from the authorized operator who typed them. The values are protected at rest.
/// </summary>
public sealed record DockerProxySettingsDto(
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] DockerProxySource Source,
    [property: JsonRequired] string HttpProxy,
    [property: JsonRequired] string HttpsProxy,
    [property: JsonRequired] string NoProxy,
    [property: JsonRequired] bool ApplyToEngine,
    [property: JsonRequired] bool ApplyToBuild,
    [property: JsonRequired] bool ApplyToImageTags,
    [property: JsonRequired] bool ApplyToRuntimeDownloads);

public sealed record DockerProxyChange(
    [property: JsonRequired] string Action,
    [property: JsonRequired] string ExpectedRevision,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] DockerProxySettingsDto? Settings);

// Never echo the draft (which may contain credentials) in a review.
public sealed record DockerProxyReview(Guid OperationId, string Revision, long ExpiresAt, string ReviewId)
{
    public DockerChangeReview<DockerProxyChange> Bind(DockerProxyChange change) =>
        new(OperationId, change, Revision, ExpiresAt, ReviewId);
}

/// <summary>
/// What Docker Desktop itself has stored in its own settings file. Docker Desktop ignores
/// <c>daemon.json</c> for proxies and always points its daemon at an internal relay
/// (<c>http.docker.internal:3128</c>), so the daemon's reported proxy is the relay address rather
/// than the upstream the operator chose. This record is the only way to show that upstream, and it
/// is also what makes "is our setting actually in effect" answerable on that platform.
/// </summary>
/// <param name="Mode">Docker Desktop's proxy mode, e.g. <c>manual</c> or <c>system</c>; empty when it is not set.</param>
/// <param name="SettingsPath">The file the values were read from, so the operator can inspect it.</param>
public sealed record DockerDesktopProxyDto(
    string Mode,
    string HttpProxy,
    string HttpsProxy,
    string NoProxy,
    string SettingsPath)
{
    /// <summary>True when Docker Desktop routes image pulls through an upstream we can compare against.</summary>
    public bool IsManual => string.Equals(Mode, "manual", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Full proxy picture: the saved preference, the per-layer outcome, and the values the Docker
/// daemon actually reports. <c>Effective*</c> is read from the daemon, not from the saved file, so
/// an out-of-band host change is visible instead of being masked by the preference.
/// <see cref="DesktopProxy"/> carries the Docker Desktop upstream on hosts where that application
/// owns the daemon, and is null everywhere else.
/// </summary>
public sealed record DockerProxyStatusDto(
    DockerProxySettingsDto Settings,
    IReadOnlyList<DockerProxyLayerDto> Layers,
    string EffectiveHttpProxy,
    string EffectiveHttpsProxy,
    string EffectiveNoProxy,
    string ManagedProxyEndpoint,
    bool ManagedProxyAvailable,
    string Platform,
    [property: JsonRequired] string Revision,
    DockerDesktopProxyDto? DesktopProxy = null);

public static class DockerProxyApiRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string Proxy = $"/{V1}/docker/proxy";
    public const string Review = Proxy + "/review";
    public const string Apply = Proxy + "/apply";
    public const string Operation = Proxy + "/operations/{operationId:guid}";
}
