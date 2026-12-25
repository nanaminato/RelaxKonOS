using System.Net;
using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Docker;

internal sealed partial class LocalDockerInventoryReader
{
    internal DockerProxyService? Proxy { get; set; }
    internal DockerProxySnapshot? ReviewedProxy { get; set; }
    internal Guid ProxyActor { get; set; }
}

// Keep native credentials and local paths out of the approval and durable operation.
// Acknowledgement binds the accepted preference revision. Readback additionally requires
// the live Engine layer and a new service instance for every installation or retirement.
internal sealed record DockerProxySnapshot(string Preference, bool Exists, bool Applied, DockerProxyObservation? Native,
    bool Available, string Managed, bool Live, string Effective)
    : IDockerChangeSnapshot<DockerProxyChange, DockerProxySnapshot>
{
    public static string Kind => "proxy";
    public string Id => "host-outbound-proxy";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Revision => DockerChangeProof<DockerProxyChange>.Hash(this);

    internal static string ManagedHash(string value) => DockerChangeProof<DockerProxyChange>.Hash(value);
    internal static DockerProxyChange Evidence(DockerProxyChange change) =>
        change with { Settings = change.Settings is { } settings
            ? settings with { HttpProxy = "", HttpsProxy = "", NoProxy = "" } : null };

    public static HttpStatusCode Accepted(DockerProxyChange change) => HttpStatusCode.OK;

    public static bool Valid(DockerProxyChange? change)
    {
        if (change?.ExpectedRevision is not { Length: 64 } expected || !expected.All(char.IsAsciiHexDigitUpper)) return false;
        if (change.Action == "clear") return change.Settings == null;
        if (change.Action != "save" || change.Settings == null) return false;
        var settings = DockerProxyService.Normalize(change.Settings, Guid.Empty);
        if (settings.ApplyToEngine && OperatingSystem.IsLinux() &&
            (settings.HttpProxy.Contains('@') || settings.HttpsProxy.Contains('@')))
            throw new DockerProxyValidationException(DockerProxyProblem.ConfigurationInvalid);
        return true;
    }

    public bool Matches(DockerProxyChange change)
    {
        if (change.ExpectedRevision != Preference || change.Action == "clear" && !Exists) return false;
        if (change.Settings is { Enabled: true, Source: DockerProxySource.ManagedProxy } && !Available) return false;
        var install = change.Settings is { Enabled: true, ApplyToEngine: true };
        return !install && !Applied || Native != null && Native.Configured == Applied;
    }

    public bool Verified(DockerProxyChange change, DockerProxySnapshot? after)
    {
        if (after == null || after.Exists != (change.Action == "save") || after.Preference == Preference) return false;
        if (change.Settings is { Enabled: true, Source: DockerProxySource.ManagedProxy } &&
            (!after.Available || Managed != after.Managed)) return false;
        var install = change.Settings is { Enabled: true, ApplyToEngine: true };
        if (after.Applied != install) return false;
        if (!install && !Applied) return true;
        return after.Native != null && after.Native.Revision != Native?.Revision &&
            after.Native.Configured == install && (!install || after.Live);
    }

    public string DispatchPhase(DockerProxyChange change, HttpStatusCode status, DockerProxySnapshot? after) => "refused";

    public static async Task<DockerProxySnapshot?> InspectAsync(LocalDockerInventoryReader engine,
        DockerReadGrant grant, DockerProxyChange change, CancellationToken ct)
    {
        if (engine.Proxy == null || grant.EngineId != "host-outbound-proxy") throw new InvalidDataException();
        engine.ProxyActor = grant.Scope.SubjectId;
        return engine.ReviewedProxy = await engine.Proxy.InspectAsync(ct);
    }

    public static async Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine,
        DockerProxyChange change, CancellationToken ct)
    {
        if (engine.Proxy == null || engine.ReviewedProxy == null || engine.ProxyActor == Guid.Empty)
            throw new InvalidDataException();
        try
        {
            var accepted = await engine.Proxy.PublishAsync(change, engine.ReviewedProxy, engine.ProxyActor, ct);
            return new(HttpStatusCode.OK, accepted.Revision);
        }
        catch (DockerProxyValidationException) { return new(HttpStatusCode.Conflict); }
    }
}
