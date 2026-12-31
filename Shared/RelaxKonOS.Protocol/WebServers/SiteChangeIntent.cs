using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

public enum SiteChangeKind { Create = 1, Update, Delete }
public enum SiteFieldKind { ListenPort = 1, ServerName, Root, ProxyPass, Certificate }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SiteFieldPatch([property: JsonRequired] string FieldRef,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SiteFieldKind>))] SiteFieldKind Kind,
    int? Port = null, string? Name = null, string? RootRef = null, string? Upstream = null, string? CertificateSlot = null)
{
    internal bool Valid => WebServerSiteField.Reference(FieldRef, "nf_") && (Kind == SiteFieldKind.Certificate || CertificateSlot == null) && Kind switch
    {
        SiteFieldKind.ListenPort => Port is >= 1 and <= 65535 && Name == null && RootRef == null && Upstream == null,
        SiteFieldKind.ServerName => Name is { Length: > 0 and <= 253 } && Port == null && RootRef == null && Upstream == null,
        SiteFieldKind.Certificate => CertificateSlot is "primary" or "alternate" && Name == null && Port == null
            && RootRef == null && Upstream == null,
        SiteFieldKind.Root => SiteDirectoryReference.Valid(RootRef) && Name == null && Port == null && Upstream == null,
        SiteFieldKind.ProxyPass => Upstream is { Length: > 0 and <= 2048 } && Name == null && Port == null && RootRef == null,
        _ => false
    };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NewStaticSite([property: JsonRequired] string Name, [property: JsonRequired] int Port,
    [property: JsonRequired] string RootRef);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SiteChangeIntent(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SiteChangeKind>))] SiteChangeKind Kind,
    string? ExpectedRevision, string? SiteRef = null, string? CreateTargetRef = null,
    NewStaticSite? NewSite = null, IReadOnlyList<SiteFieldPatch>? Changes = null)
{
    // A two-field static move always reviews the host first, then its listener.
    public bool IsStaticUpdate() => IsValid() && Kind == SiteChangeKind.Update && Changes is
        [{ Kind: SiteFieldKind.ServerName or SiteFieldKind.ListenPort or SiteFieldKind.Certificate }]
        or [{ Kind: SiteFieldKind.ServerName }, { Kind: SiteFieldKind.ListenPort }];

    public bool IsValid() => ExpectedRevision is { Length: 64 } && ExpectedRevision.All(char.IsAsciiHexDigitLower)
        && Kind switch
        {
            SiteChangeKind.Create => SiteRef == null && WebServerSiteField.Reference(CreateTargetRef, "nc_")
                && NewSite is { Name.Length: > 0 and <= 253, Port: >= 1 and <= 65535 }
                && SiteDirectoryReference.Valid(NewSite.RootRef)
                && Changes == null,
            SiteChangeKind.Update => WebServerSiteField.Reference(SiteRef, "ns_") && CreateTargetRef == null
                && NewSite == null && Changes is { Count: > 0 and <= 64 } && Changes.All(c => c is { Valid: true })
                && Changes.DistinctBy(c => c.FieldRef, StringComparer.Ordinal).Count() == Changes.Count,
            SiteChangeKind.Delete => WebServerSiteField.Reference(SiteRef, "ns_") && CreateTargetRef == null
                && NewSite == null && Changes == null,
            _ => false
        };
}

public sealed record SiteChangeDifference(
    [property: JsonRequired] string Field,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Before,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? After,
    [property: JsonRequired] bool Redacted);

public sealed record SiteChangePreview([property: JsonRequired] string ReviewId,
    [property: JsonRequired] DateTimeOffset ExpiresAtUtc, [property: JsonRequired] string ExpectedRevision,
    [property: JsonRequired] int FirstLine, [property: JsonRequired] int LastLine,
    [property: JsonRequired] IReadOnlyList<SiteChangeDifference> Differences,
    [property: JsonRequired] bool RequiresReload) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(ReviewId is { Length: 83 } && ReviewId.StartsWith("nr_", StringComparison.Ordinal)
            && ReviewId.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0
            && ExpectedRevision is { Length: 64 } && ExpectedRevision.All(char.IsAsciiHexDigitLower)
            && FirstLine > 0 && LastLine >= FirstLine && Differences is { Count: > 0 and <= 64 });
        foreach (var change in Differences)
        {
            ObservationGuard.Require(change != null && change.Field is "ServerName" or "ListenPort" or "Root" or "ProxyPass" or "Delete" or "Certificate");
            if (change.Field == "Certificate")
            {
                ObservationGuard.Require(!change.Redacted && Differences.Count == 1 &&
                    (change.Before, change.After) is ("primary", "alternate") or ("alternate", "primary"));
                continue;
            }
            if (change.Redacted) ObservationGuard.Require(change.Before == null && change.After == null);
            else ObservationGuard.Require(change.Field is "ServerName" or "ListenPort"
                && (change.Before == null || Visible(change.Before)) && Visible(change.After));
        }
        static bool Visible(string? text) => text is { Length: > 0 and <= 512 } && !text.Any(char.IsControl);
    }
}
