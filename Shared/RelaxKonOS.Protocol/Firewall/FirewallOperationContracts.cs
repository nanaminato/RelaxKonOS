using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Firewall;

public enum FirewallOperationPhase
{
    Prepared, NotDispatched, Dispatching, Unconfirmed, Committed, Verified, RecoveryRequired, Restoring, Restored
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallOperationRequest([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] FirewallRuleChange Change, [property: JsonRequired] string ReviewId) : IFirewallOperationRequest, IJsonOnDeserialized
{
    private const string Prefix = "firewall:rule:";
    public string ElevationTarget() => Prefix + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(OperationId.ToString("N") + "\n" + ReviewId)));

    public static bool ValidElevationTarget(string value) =>
        value.Length == Prefix.Length + 64 && value.StartsWith(Prefix, StringComparison.Ordinal) &&
        value[Prefix.Length..].All(char.IsAsciiHexDigitUpper);

    public void OnDeserialized() => ObservationGuard.Require(OperationId != Guid.Empty &&
        Change != null && Enum.IsDefined(Change.Kind) && ReviewId is { Length: > 0 and <= 4096 });
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallPathChecks([property: JsonRequired] bool AllowedPath,
    [property: JsonRequired] bool DeniedPath, [property: JsonRequired] bool ManagementPath)
{
    [JsonIgnore] public bool Passed => AllowedPath && DeniedPath && ManagementPath;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallReceipt(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<FirewallOperationPhase>))] FirewallOperationPhase Phase,
    [property: JsonRequired] DateTimeOffset UpdatedAt,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] FirewallPathChecks? Checks) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(OperationId != Guid.Empty && Enum.IsDefined(Phase) &&
            UpdatedAt != default && UpdatedAt.Offset == TimeSpan.Zero);
        ObservationGuard.Require(Phase switch
        {
            FirewallOperationPhase.Verified or FirewallOperationPhase.Restored => Checks?.Passed == true,
            FirewallOperationPhase.RecoveryRequired => true,
            FirewallOperationPhase.Restoring => Checks?.Passed == false,
            _ => Checks == null
        });
    }
}
