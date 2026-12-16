using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.GatewayProxy;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerIntent([property: JsonRequired] string InstanceRef,
    [property: JsonRequired] string ResourceKey, [property: JsonRequired] string ExpectedRevision,
    [property: JsonRequired] int DesiredPort) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(SquidListenerCheck.Digest(InstanceRef) &&
        SquidListenerCheck.Digest(ResourceKey) && SquidListenerCheck.Digest(ExpectedRevision) &&
        DesiredPort is >= 1024 and <= 65535);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerReview([property: JsonRequired] SquidListenerIntent Intent,
    [property: JsonRequired] int PreviousPort, [property: JsonRequired] bool Running,
    [property: JsonRequired] DateTimeOffset ExpiresAt, [property: JsonRequired] string ReviewId) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Intent != null && PreviousPort is >= 1024 and <= 65535 &&
            PreviousPort != Intent.DesiredPort && ExpiresAt != default && ExpiresAt.Offset == TimeSpan.Zero &&
            SquidListenerCheck.Digest(ReviewId));
        Intent.OnDeserialized();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerReport([property: JsonRequired] SquidListenerReview Review,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidParseOutcome>))] SquidParseOutcome Outcome,
    string? ValidationId = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Review != null && Enum.IsDefined(Outcome) &&
            (Outcome == SquidParseOutcome.Accepted ? SquidListenerCheck.Digest(ValidationId) : ValidationId == null));
        Review.OnDeserialized();
    }
}
