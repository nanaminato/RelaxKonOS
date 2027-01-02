using System.Net;
using System.Security.Cryptography;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;

namespace RelaxKonOS.Server.Proxy;

public enum ProxyTunOperation { Enable, Disable, EmergencyDisable }

public sealed class ProxyLifecycleOperations(ProxyOperationStore operations, IServiceScopeFactory scopes)
{
    internal Task<ProxyOperationDto> EnqueueLifecycleAsync(string key, ProxyLifecycleAction action,
        Guid userId, Guid workspaceId, Func<Task<bool>> canAdmit, CancellationToken ct)
    {
        if (!Enum.IsDefined(action)) throw new ProxyOperationValidationException(ProxyProblemCodes.NotSupported);
        var kind = "lifecycle." + action.ToString().ToLowerInvariant();
        var identity = RequestIdentity(kind, Guid.Empty, userId, workspaceId);
        var actor = userId.ToString("D");
        ArgumentNullException.ThrowIfNull(canAdmit);
        var scopeFactory = scopes;
        return operations.EnqueueIdentifiedAsync(key, kind, (_, _, _, token) => ProxyOperationScope.RunAsync(scopeFactory, actor, kind,
            (services, execution) => services.GetRequiredService<IProxyLifecycleService>().ExecuteLifecycleAsync(action, execution), token), ct, identity, canAdmit);
    }

    private static string RequestIdentity(string kind, Guid profileId, Guid userId, Guid workspaceId)
    {
        if (userId == Guid.Empty || workspaceId == Guid.Empty)
            throw new ProxyOperationValidationException(ProxyProblemCodes.PermissionDenied);
        return Convert.ToHexString(SHA256.HashData(RuntimeJson.Serialize(new { kind, profileId, userId, workspaceId })));
    }

    internal Task<ProxyOperationDto> EnqueueTunAsync(string key, ProxyTunOperation operation, Guid profileId,
        IPAddress? managementAddress, Guid userId, Guid workspaceId, Func<Task<bool>> canAdmit, CancellationToken ct)
    {
        var kind = operation switch { ProxyTunOperation.Enable => "tun.enable", ProxyTunOperation.Disable => "tun.disable",
            ProxyTunOperation.EmergencyDisable => "tun.emergency-disable", _ => throw new ProxyOperationValidationException(ProxyProblemCodes.NotSupported) };
        // The value comes from HttpContext.Connection, not from the request payload.
        var capturedAddress = managementAddress is null ? null : IPAddress.Parse(managementAddress.ToString());
        ArgumentNullException.ThrowIfNull(canAdmit);
        var actor = userId.ToString("D");
        var requestIdentity = RequestIdentity(kind, profileId, userId, workspaceId);
        var scopeFactory = scopes;
        return operations.EnqueueIdentifiedAsync(key, kind, (id, stage, _, token) => ProxyOperationScope.RunAsync(scopeFactory, actor, kind,
            async (services, execution) =>
            {
                if (services.GetService<MihomoManagedTunOperations>() is { } managed)
                {
                    var result = await managed.TryExecuteAsync(id, operation, profileId, capturedAddress, stage, execution);
                    if (result.Managed) return result.Problem;
                }
                var tun = services.GetRequiredService<IProxyTunSafetyService>();
                return await (operation switch
                {
                    ProxyTunOperation.Enable => tun.EnableAsync(profileId, capturedAddress, execution),
                    ProxyTunOperation.Disable => tun.DisableAsync(execution),
                    ProxyTunOperation.EmergencyDisable => tun.EmergencyDisableAsync(execution),
                    _ => throw new ArgumentOutOfRangeException(nameof(operation))
                });
            }, token), ct, requestIdentity, canAdmit);
    }
}
