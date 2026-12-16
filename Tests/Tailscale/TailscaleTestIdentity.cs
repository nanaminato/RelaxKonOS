using System.Security.Claims;

internal static class TailscaleTestIdentity
{
    internal static readonly Guid Workspace = Guid.NewGuid();
    internal static readonly Guid Device = Guid.NewGuid();
    internal static Claim[] Scope() => [new("workspace_id", Workspace.ToString()), new("device_id", Device.ToString())];
    internal static Claim[] Session() => [.. Scope(), new("sid", Guid.NewGuid().ToString())];

    internal static ClaimsPrincipal Replace(ClaimsPrincipal source, string claim)
    {
        var identity = new ClaimsIdentity(source.Identity!);
        identity.RemoveClaim(identity.FindFirst(claim));
        identity.AddClaim(new Claim(claim, Guid.NewGuid().ToString()));
        return new ClaimsPrincipal(identity);
    }
}
