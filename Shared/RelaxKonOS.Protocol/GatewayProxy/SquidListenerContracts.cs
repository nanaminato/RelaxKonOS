using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.GatewayProxy;

public enum SquidParseOutcome { Unavailable, Rejected, Accepted, Changed, TimedOut }

// Private Helper request. The ordinal only has meaning within the exact instance and graph.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerCheck([property: JsonRequired] string Instance,
    [property: JsonRequired] string Revision, [property: JsonRequired] int Order,
    [property: JsonRequired] int DesiredPort) : IJsonOnDeserialized
{
    internal static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
    public void OnDeserialized() => ObservationGuard.Require(Digest(Instance) && Digest(Revision) &&
        Order is >= 1 and <= 2048 && DesiredPort is >= 1024 and <= 65535);
    public override string ToString() => "Squid listener check";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerCheckResult([property: JsonRequired] SquidListenerCheck Request,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidParseOutcome>))] SquidParseOutcome Outcome,
    string? CandidateHash = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Request != null && Enum.IsDefined(Outcome) &&
            (Outcome == SquidParseOutcome.Accepted ? SquidListenerCheck.Digest(CandidateHash) : CandidateHash == null));
        Request.OnDeserialized();
    }
    public override string ToString() => $"Squid listener check {Outcome}";
}
