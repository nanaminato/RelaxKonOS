using System.Security.Claims;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.ServerModule.Tailscale;

// A reconnect can recover evidence, but cannot inherit an execution or challenge approval.
internal sealed record TailscaleOperationOwner(Guid Subject, Guid Workspace, Guid Device)
{
    internal static (TailscaleOperationOwner Owner, Guid Session) Read(ClaimsPrincipal principal)
    {
        static TailscaleControlException Invalid() => new(401, "tailscale.unauthenticated");
        if (principal.Identity?.IsAuthenticated != true) throw Invalid();
        Guid Required(string key)
        {
            var values = principal.FindAll(key).Take(2).ToArray();
            if (values.Length != 1 || !Guid.TryParse(values[0].Value, out var id) || id == Guid.Empty)
                throw Invalid();
            return id;
        }
        var actor = Required(principal.HasClaim(c => c.Type == "sub") ? "sub" : ClaimTypes.NameIdentifier);
        if (principal.HasClaim(c => c.Type == ClaimTypes.NameIdentifier) && Required(ClaimTypes.NameIdentifier) != actor)
            throw Invalid();
        return (new(actor, Required("workspace_id"), Required("device_id")), Required("sid"));
    }
}
