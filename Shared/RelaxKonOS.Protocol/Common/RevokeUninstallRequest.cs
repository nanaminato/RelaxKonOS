using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Common;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RevokeUninstallRequest(string AuthorizationId)
{
    public override string ToString() => nameof(RevokeUninstallRequest);
}
