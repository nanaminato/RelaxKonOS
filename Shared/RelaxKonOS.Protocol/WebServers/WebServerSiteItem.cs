using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

// This describes process evidence only. It does not establish which revision is loaded.
public enum WebServerProcessState { Unknown = 1, Running, Stopped }

public sealed record WebServerInstanceItem(
    [property: JsonRequired] string InstanceRef,
    [property: JsonRequired] IReadOnlyList<string> Sources,
    [property: JsonRequired] bool Diverged,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<WebServerProcessState>))]
    WebServerProcessState ProcessState,
    [property: JsonRequired] IReadOnlyList<ActionDecision> Actions) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(WebServerSiteField.Reference(InstanceRef, "ni_")
        && Enum.IsDefined(ProcessState) && (!Diverged || ProcessState == WebServerProcessState.Unknown)
        && Sources is { Count: > 0 } && Sources.All(ObservationGuard.Identifier)
        && Sources.Distinct(StringComparer.Ordinal).Count() == Sources.Count
        && Actions != null && Actions.All(a => a != null)
        && Actions.DistinctBy(a => a.Action).Count() == Actions.Count);
}

// The identifiers are opaque, scope-bound references. A null value means this field was
// deliberately withheld. An omitted directive is represented by an empty collection.
public sealed record WebServerSiteField(
    [property: JsonRequired] string FieldRef,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Value,
    [property: JsonRequired] bool IsIncluded,
    [property: JsonRequired] bool IsInherited) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(Reference(FieldRef, "nf_")
        && (Value == null || Value.Length <= 512 && !Value.Any(char.IsControl)));

    internal static bool Reference(string? value, string prefix) => value is { Length: 67 }
        && value.StartsWith(prefix, StringComparison.Ordinal)
        && value.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0;
}

public sealed record WebServerSiteItem(
    [property: JsonRequired] string SiteRef,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    [property: JsonRequired] IReadOnlyList<WebServerSiteField> Listeners,
    [property: JsonRequired] IReadOnlyList<WebServerSiteField> Names,
    [property: JsonRequired] IReadOnlyList<WebServerSiteField> Roots,
    [property: JsonRequired] IReadOnlyList<WebServerSiteField> Locations,
    [property: JsonRequired] bool ExplicitTls,
    [property: JsonRequired] IReadOnlyList<ActionDecision> Actions) : IJsonOnDeserialized
{
    // Only the locally configured slot is visible. The field reference binds
    // both pairs to this observation, including the currently inactive pair.
    [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public WebServerSiteField? Certificate { get; init; }

    public void OnDeserialized()
    {
        ObservationGuard.Require(WebServerSiteField.Reference(SiteRef, "ns_")
            && (Revision == null || Revision.Length == 64 && Revision.All(char.IsAsciiHexDigitLower))
            && Listeners != null && Names != null && Roots != null && Locations != null && Actions != null
            && Actions.All(a => a != null) && Actions.DistinctBy(a => a.Action).Count() == Actions.Count);
        var fields = Listeners.Concat(Names).Concat(Roots).Concat(Locations).ToArray();
        if (Certificate is { } cert)
            ObservationGuard.Require(ExplicitTls && Revision != null && !cert.IsInherited && !cert.IsIncluded &&
                cert.Value is "primary" or "alternate" && fields.All(f => f?.FieldRef != cert.FieldRef));
        ObservationGuard.Require(fields.All(f => f != null) && fields.DistinctBy(f => f.FieldRef).Count() == fields.Length);
    }
}
