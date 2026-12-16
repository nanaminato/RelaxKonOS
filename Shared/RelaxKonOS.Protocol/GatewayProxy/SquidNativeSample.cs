using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.GatewayProxy;

public enum SquidServiceState { Unknown, Absent, Stopped, Running, Unsupported }
public enum SquidDirectiveKind { Include, Listener, Acl, Access, Authentication, Other }
public enum SquidAuthenticationSource { Undeclared, NcsaFile, Unknown }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidCondition([property: JsonRequired] int Group, [property: JsonRequired] bool Negated,
    string? BuiltIn = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidDirectiveItem([property: JsonRequired] int Order, [property: JsonRequired] int Source,
    [property: JsonRequired] int Line,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidDirectiveKind>))] SquidDirectiveKind Kind,
    string? Category = null, int? Port = null, int? Group = null, SquidCondition[]? Conditions = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Order is > 0 and <= 2048 && Source is > 0 and <= 128 && Line is > 0 and <= 32768 &&
            (Kind == SquidDirectiveKind.Listener || Port == null) && (Kind == SquidDirectiveKind.Acl || Group == null) &&
            (Kind == SquidDirectiveKind.Access || Conditions == null) && Kind switch
            {
                SquidDirectiveKind.Include => Category == null,
                SquidDirectiveKind.Other => Category is null or "visible_hostname" or "cache" or "access_log",
                SquidDirectiveKind.Listener => Category is "http_port" or "https_port" && Port is null or >= 1 and <= 65535,
                SquidDirectiveKind.Acl => Group == null ? Category == null : Group is > 0 and <= 6144 &&
                    Category is "src" or "dst" or "dstdomain" or "port" or "method" or "proxy_auth" or "unknown",
                SquidDirectiveKind.Access => Conditions == null ? Category == null :
                    Category is "allow" or "deny" && Conditions.Length is > 0 and <= 128 &&
                    Conditions.All(c => c is { Group: > 0 and <= 6144, BuiltIn: null or "manager" or "all" }),
                SquidDirectiveKind.Authentication => Category is null or "basic_ncsa" or "basic_option",
                _ => false
            });
    }
}

// Helper IPC only. Neither digest is a public scope reference or an authorization decision.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidNativeSample(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidServiceState>))] SquidServiceState State,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidAuthenticationSource>))] SquidAuthenticationSource Authentication,
    [property: JsonRequired] SquidDirectiveItem[] Items, [property: JsonRequired] string[] Gaps,
    string? Instance = null, string? Revision = null, int? PreviewOrder = null) : IJsonOnDeserialized
{
    public override string ToString() => $"Squid observation {State}";

    public void OnDeserialized()
    {
        static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
        ObservationGuard.Require(Enum.IsDefined(State) && Enum.IsDefined(Authentication) &&
            Items is { Length: <= 2048 } && Gaps is { Length: <= 32 } && Gaps.Distinct().Count() == Gaps.Length &&
            Gaps.All(g => g is "authentication_unknown" or "changed" or "complex_listener" or "conflicting_acl"
                or "continuation" or "cycle" or "denied" or "empty_match" or "encoding" or "invalid_match"
                or "limit" or "missing_include" or "outside_or_dynamic" or "timeout" or "unclassified_directive"
                or "unknown_identity" or "unreadable" or "unresolved_acl" or "unsupported_access" or "unsupported_acl"
                or "unsupported_syntax" or "instance_changed" or "configuration_changed" or "instance_unknown" or "response_limit"));
        if (State is not (SquidServiceState.Running or SquidServiceState.Stopped))
        {
            ObservationGuard.Require(Instance == null && Revision == null && PreviewOrder == null && Items.Length == 0 &&
                Authentication == SquidAuthenticationSource.Unknown && (State == SquidServiceState.Unknown
                    ? Gaps is ["instance_unknown" or "configuration_changed" or "instance_changed" or "timeout"] : Gaps.Length == 0));
            return;
        }
        ObservationGuard.Require(Digest(Instance) && (Revision == null ? Gaps.Length > 0 &&
            Authentication == SquidAuthenticationSource.Unknown : Digest(Revision)));
        int conditions = 0;
        for (int i = 0; i < Items.Length; i++)
        {
            var item = Items[i];
            ObservationGuard.Require(item != null && item.Order == i + 1);
            item.OnDeserialized();
            conditions += item.Conditions?.Length ?? 0;
            ObservationGuard.Require(conditions <= 4096);
        }
        if (PreviewOrder is int order)
            ObservationGuard.Require(order > 0 && order <= Items.Length && Gaps.Length == 0 &&
                Items.Count(item => item.Kind == SquidDirectiveKind.Listener) == 1 &&
                Items[order - 1] is { Kind: SquidDirectiveKind.Listener, Category: "http_port", Port: >= 1024 });
        ObservationGuard.Require(Authentication != SquidAuthenticationSource.NcsaFile ||
            Items.Count(i => i.Category == "basic_ncsa") == 1 && !Gaps.Contains("authentication_unknown"));
    }
}
