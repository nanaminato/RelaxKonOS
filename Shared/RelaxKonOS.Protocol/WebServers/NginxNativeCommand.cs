using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.WebServers;

// Only a host-generated scope and opaque references cross the privilege boundary.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NginxNativeCommand(string Actor, string? InstanceRef = null, SiteChangeIntent? Intent = null,
    string? ReviewId = null)
{
    public override string ToString() => "Nginx native change";
}
