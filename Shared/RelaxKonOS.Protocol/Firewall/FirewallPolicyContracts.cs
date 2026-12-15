using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Protocol.Firewall;

public interface IFirewallOperationRequest
{
    Guid OperationId { get; }
    string ReviewId { get; }
}

public enum FirewallPolicyAction { SetEnabled, SetDefaults }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallPolicyIntent([property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<FirewallPolicyAction>))] FirewallPolicyAction Action,
    [property: JsonRequired] string ExpectedRevision, bool? Enabled = null, string? Incoming = null, string? Outgoing = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallPolicyRequest([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] FirewallPolicyIntent Change, [property: JsonRequired] string ReviewId)
    : IFirewallOperationRequest, IJsonOnDeserialized
{
    public HostElevationCapability Capability() => Change.Action switch
    {
        FirewallPolicyAction.SetEnabled => HostElevationCapability.FirewallSetEnabled,
        FirewallPolicyAction.SetDefaults => HostElevationCapability.FirewallSetDefaults,
        _ => throw new InvalidOperationException()
    };

    private static string Prefix(HostElevationCapability capability) => capability switch
    {
        HostElevationCapability.FirewallSetEnabled => "firewall:enabled:",
        HostElevationCapability.FirewallSetDefaults => "firewall:defaults:",
        _ => throw new ArgumentOutOfRangeException(nameof(capability))
    };

    public string ElevationTarget() => Prefix(Capability()) + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(OperationId.ToString("N") + "\n" + ReviewId)));

    public static bool ValidElevationTarget(HostElevationCapability capability, string value)
    {
        if (capability is not (HostElevationCapability.FirewallSetEnabled or HostElevationCapability.FirewallSetDefaults))
            return false;
        var prefix = Prefix(capability);
        return value.Length == prefix.Length + 64 && value.StartsWith(prefix, StringComparison.Ordinal) &&
            value[prefix.Length..].All(char.IsAsciiHexDigitUpper);
    }

    public void OnDeserialized() => ObservationGuard.Require(OperationId != Guid.Empty &&
        Change != null && Enum.IsDefined(Change.Action) && ReviewId is { Length: > 0 and <= 4096 });
}
