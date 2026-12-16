using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Tunnels;

public enum FrpcInstanceOrigin { ServerChild = 1, LinuxSystemd, WindowsComponent }

public sealed record FrpcDraftDto([property: JsonRequired] Guid Id, [property: JsonRequired] string Name,
    [property: JsonRequired] long Revision, [property: JsonRequired] TunnelAuthKind Authentication);

public sealed record FrpcBindingDto([property: JsonRequired] Guid Id, [property: JsonRequired] Guid ProfileId,
    [property: JsonRequired] long ProfileRevision);

public sealed record FrpcInstanceDto([property: JsonRequired] string InstanceRef,
    [property: JsonRequired] string Revision, [property: JsonRequired] FrpcInstanceOrigin Origin,
    [property: JsonRequired] bool ConfigurationGap, [property: JsonRequired] ActionDecision Bind,
    [property: JsonRequired] ActionDecision Unbind, [property: JsonRequired] ActionDecision Publish,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] FrpcBindingDto? Binding) : IJsonOnDeserialized
{
    public static bool ValidReference(string? value) => value is { Length: 128 } && value.All(char.IsAsciiHexDigitUpper);
    public void OnDeserialized()
    {
        if (!ValidReference(InstanceRef) || Revision is not { Length: 64 } || !Revision.All(char.IsAsciiHexDigitUpper) ||
            !Enum.IsDefined(Origin) || Bind?.Action != "frpc.bind" || Unbind?.Action != "frpc.unbind" ||
            Publish?.Action != "frpc.publish" ||
            Bind.Availability == ActionAvailability.Allowed || Unbind.Availability == ActionAvailability.Allowed ||
            Publish.Availability == ActionAvailability.Allowed ||
            (Binding == null ? Unbind : Bind).Availability == ActionAvailability.RequiresConfirmation ||
            (Binding == null || ConfigurationGap) && Publish.Availability == ActionAvailability.RequiresConfirmation ||
            Binding != null &&
            (Binding.Id == Guid.Empty || Binding.ProfileId == Guid.Empty || Binding.ProfileRevision <= 0))
            throw new JsonException();
        Bind.OnDeserialized();
        Unbind.OnDeserialized();
        Publish.OnDeserialized();
    }
}

public sealed record FrpcBindingReceipt([property: JsonRequired] string InstanceRef,
    [property: JsonRequired] Guid BindingId, [property: JsonRequired] bool Removed,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? ProfileId,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? ProfileRevision);

public sealed record FrpcProxyDto([property: JsonRequired] string Name, [property: JsonRequired] TunnelProtocol Protocol,
    [property: JsonRequired] int LocalPort, [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? RemotePort);

public sealed record FrpcProxyView([property: JsonRequired] string InstanceRef, [property: JsonRequired] string Revision,
    [property: JsonRequired] string ServerRef, [property: JsonRequired] int ServerPort,
    [property: JsonRequired] bool TokenDeclared, [property: JsonRequired] IReadOnlyList<FrpcProxyDto> Proxies);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BindFrpcProfileRequest(string InstanceRef, string Revision, Guid ProfileId, long ProfileRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UnbindFrpcProfileRequest(string InstanceRef, Guid BindingId);

public enum FrpcPublishCommitState { NotSubmitted = 0, Unknown, Published, Restored }
public enum FrpcPublishOutcomeKind { Denied = 0, Conflict, Invalid, Verified, Compensated, Reconcile }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PreviewFrpcPublishRequest(string InstanceRef, string Revision, Guid BindingId, long ProfileRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FrpcPublishReviewDto(
    [property: JsonRequired] string InstanceRef, [property: JsonRequired] string Revision,
    [property: JsonRequired] Guid BindingId, [property: JsonRequired] long ProfileRevision,
    [property: JsonRequired] Guid OperationId, [property: JsonRequired] DateTimeOffset ExpiresAt,
    [property: JsonRequired] int PreviousCount, [property: JsonRequired] int DesiredCount,
    [property: JsonRequired] string Proof) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (!FrpcInstanceDto.ValidReference(InstanceRef) ||
            Revision is not { Length: 64 } || !Revision.All(char.IsAsciiHexDigitUpper) ||
            BindingId == Guid.Empty || ProfileRevision <= 0 || OperationId == Guid.Empty ||
            PreviousCount < 0 || DesiredCount is <= 0 or > 256 ||
            Proof is not { Length: 64 } || !Proof.All(char.IsAsciiHexDigitUpper))
            throw new JsonException();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplyFrpcPublishRequest(FrpcPublishReviewDto Review, bool Confirmed);

public sealed record FrpcPublishReceiptDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] FrpcPublishCommitState Commit,
    [property: JsonRequired] FrpcPublishOutcomeKind Outcome) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (OperationId == Guid.Empty || !Enum.IsDefined(Commit) || !Enum.IsDefined(Outcome))
            throw new JsonException();
    }
}
