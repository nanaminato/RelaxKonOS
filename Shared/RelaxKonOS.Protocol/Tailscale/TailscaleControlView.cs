using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Tailscale;

// The opaque scope and revision are both required. Neither carries authority by itself.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleControlView(
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ScopeRef,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleNodeState>))] TailscaleNodeState State,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Platform,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] TailscalePreferences? Preferences,
    [property: JsonRequired] IReadOnlyList<ActionDecision> Actions) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
        ObservationGuard.Require(Enum.IsDefined(State) && Actions is { Count: 5 } && Actions.All(a => a != null) &&
            Actions.Select(a => a.Action).ToHashSet().SetEquals(["login", "connect", "disconnect", "preferences", "logout"]));
        var login = State == TailscaleNodeState.NeedsLogin;
        var node = State is TailscaleNodeState.Connected or TailscaleNodeState.Offline;
        ObservationGuard.Require(Platform == null || (Platform is "windows" or "linux") && ScopeRef != null && node);
        ObservationGuard.Require(ScopeRef == null ? Revision == null && Preferences == null :
            (login || node) && Digest(ScopeRef) && Digest(Revision) && (node || Preferences == null));
        foreach (var action in Actions)
        {
            action.OnDeserialized();
            ObservationGuard.Require(action.Availability == ActionAvailability.Denied ||
                action.Availability == ActionAvailability.RequiresConfirmation && action.ReasonCode == "review_required" &&
                ScopeRef != null && (action.Action == "login" ? login : node) &&
                (action.Action != "preferences" || Preferences != null));
        }
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleScopedPrepare(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string ScopeRef,
    [property: JsonRequired] string ExpectedRevision,
    [property: JsonRequired] string Action,
    TailscalePreferences? Preferences = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleScopedRecovery(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] bool Login,
    [property: JsonRequired] string ObservedState,
    [property: JsonRequired] bool Closed,
    string? ReviewId = null, DateTimeOffset? ExpiresAt = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(OperationId != Guid.Empty &&
            ObservedState is "Running" or "Stopped" or "NeedsLogin" or "NeedsMachineAuth" or "Unauthenticated" or "Unavailable" &&
            (ReviewId == null ? ExpiresAt == null : !Closed && ObservedState != "Unavailable" &&
                ReviewId.Length == 64 && ReviewId.All(char.IsAsciiHexDigitUpper) &&
                ExpiresAt is { } expiry && expiry != default && expiry.Offset == TimeSpan.Zero));
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleScopedClose(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string ReviewId,
    [property: JsonRequired] bool Confirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleScopedReceipt(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleAction>))] TailscaleAction Action,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleOperationState>))] TailscaleOperationState State,
    [property: JsonRequired] bool Closed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleScopedLoginReceipt(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleLoginState>))] TailscaleLoginState State,
    [property: JsonRequired] bool Closed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleScopedExecution([property: JsonRequired] TailscaleScopedPlan Plan,
    [property: JsonRequired] bool Confirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleScopedPlan(
    [property: JsonRequired] TailscaleScopedPrepare Request,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleNodeState>))] TailscaleNodeState Before,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] TailscalePreferences? PreviousPreferences,
    [property: JsonRequired] DateTimeOffset ExpiresAt,
    [property: JsonRequired] string ReviewId) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        static bool Token(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
        ObservationGuard.Require(Request != null && Request.OperationId != Guid.Empty && Token(ReviewId) &&
            Token(Request.ScopeRef) && Token(Request.ExpectedRevision) && ExpiresAt != default && ExpiresAt.Offset == TimeSpan.Zero &&
            (Request.Action == "preferences") == (Request.Preferences != null) &&
            (Request.Action == "preferences") == (PreviousPreferences != null) && Request.Action switch
            {
                "login" => Before == TailscaleNodeState.NeedsLogin,
                "connect" or "disconnect" or "preferences" or "logout" =>
                    Before is TailscaleNodeState.Offline or TailscaleNodeState.Connected,
                _ => false
            });
    }
}
