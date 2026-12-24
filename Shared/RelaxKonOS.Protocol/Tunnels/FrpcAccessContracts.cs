using System.Globalization;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Tunnels;

// Host administration only. The application uses opaque instance references.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GrantFrpcAccessRequest(Guid ServiceId, Guid RequestId, string Access, long Expires, bool Confirmed)
{
    public string ElevationTarget() => FormattableString.Invariant($"frpc/grant/{ServiceId:N}/{RequestId:N}/{Access}/{Expires}");
    public static bool ValidElevationTarget(string target)
    {
        static bool Id(string s) => Guid.TryParseExact(s, "N", out var id) && id != Guid.Empty && s == id.ToString("N");
        return target.Split('/') switch
        {
            ["frpc", "grant", var s, var r, "read" or "bind" or "publish", var expires] =>
                Id(s) && Id(r) && long.TryParse(expires, NumberStyles.None, CultureInfo.InvariantCulture, out var n) &&
                n is > 0 and <= 253402300799 && n.ToString(CultureInfo.InvariantCulture) == expires,
            ["frpc", "revoke", var s, var g] => Id(s) && Id(g),
            _ => false
        };
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RevokeFrpcAccessRequest(Guid ServiceId, Guid Generation, bool Confirmed)
{
    public string ElevationTarget() => $"frpc/revoke/{ServiceId:N}/{Generation:N}";
}

public sealed record FrpcAccessReceipt(Guid Generation, bool Revoked);
