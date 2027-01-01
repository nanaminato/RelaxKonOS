using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Tailscale;

[JsonConverter(typeof(JsonStringEnumConverter<TailscaleAction>))]
public enum TailscaleAction { Connect, Disconnect, ConfigurePreferences, Logout }

[JsonConverter(typeof(JsonStringEnumConverter<TailscaleOperationState>))]
public enum TailscaleOperationState { Applying, Applied, Rejected, Unknown }

/// <summary>Revision covers daemon identity and the full native preference set.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleControlSnapshot(string Revision, bool Connected, bool Authenticated,
    bool CanControl, string? ProblemCode = null,
    TailscalePreferences? Preferences = null, string? Platform = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscalePrepareRequest(Guid OperationId, string ExpectedRevision, TailscaleAction Action,
    TailscalePreferences? Preferences = null, string? ExitNodeFingerprint = null)
{
    public bool HasValidExitNodeBinding() =>
        Preferences?.ExitNode is null or "" or "auto:any"
            ? ExitNodeFingerprint is null
            : ExitNodeFingerprint is { Length: 64 } && ExitNodeFingerprint.All(char.IsAsciiHexDigitUpper);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleOperation(Guid OperationId, TailscaleAction Action, TailscaleOperationState State,
    string ExpectedRevision, DateTimeOffset ExpiresAt, DateTimeOffset UpdatedAt,
    string? ObservedRevision = null, string? ProblemCode = null,
    TailscaleRecoveryClosure? Closure = null, TailscalePreferences? Preferences = null);

/// <summary>Completed is only set after the Helper observes this operation's own native result.</summary>
public sealed record TailscaleControlResult(Guid OperationId, bool Completed,
    TailscaleControlSnapshot? Snapshot = null, string? ProblemCode = null);

/// <summary>Acknowledges the observed host state without asserting that the original change succeeded.</summary>
public sealed record TailscaleCloseRequest(Guid OperationId, string ExpectedRevision, bool Confirmed);

/// <summary>Actor is derived by Server from the authenticated principal, never accepted from the HTTP body.</summary>
public sealed record TailscaleRecoveryCommand(TailscaleCloseRequest Request, string Actor);

public sealed record TailscaleRecoveryClosure(Guid OperationId, TailscaleControlSnapshot Observation,
    DateTimeOffset ClosedAt, string Actor);

public sealed record TailscaleRecoverySnapshot(Guid OperationId, TailscaleControlSnapshot? Observation,
    bool CanClose, TailscaleRecoveryClosure? Closure = null, string? ProblemCode = null, DateTimeOffset? ExpiresAt = null);
