using System.Security.Cryptography;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.Tunnels;

internal sealed partial class FrpcServiceReader(IPrivilegedOperationTransport helper, IServerModeResolver mode)
{
    private bool Supported => mode.Mode == ServerMode.System && mode.Supports(ServerHostFeature.Tunnels) &&
        mode.Supports(ServerHostFeature.PrivilegedOperations);

    internal static byte[] ServiceKey(ReadOnlySpan<byte> key) => HMACSHA256.HashData(key, "frpc/service/v1"u8);

    internal async Task<FrpcObservation?> ReadAsync(FrpcTarget target, ReadOnlyMemory<byte> key,
        string? expectedRef, CancellationToken ct)
    {
        if (!Supported || !Guid.TryParseExact(target.Service, "N", out var id) || id == Guid.Empty ||
            id.ToString("N") != target.Service) return null;
        var owner = target.Owner switch
        {
            FrpcOwner.LinuxSystemd when OperatingSystem.IsLinux() => FrpcServiceOwner.LinuxSystemd,
            FrpcOwner.WindowsComponent when OperatingSystem.IsWindows() => FrpcServiceOwner.WindowsComponent,
            _ => (FrpcServiceOwner)0
        };
        if (!Enum.IsDefined(owner)) return null;
        var operation = Guid.NewGuid();
        var context = ServiceKey(key.Span);
        try
        {
            var query = new FrpcServiceQuery(id, owner, context, expectedRef);
            query.OnDeserialized();
            var response = await helper.ExecuteAsync(new(PrivilegedOperationKind.FrpcObserveService,
                OperationId: operation, FrpcQuery: query), ct);
            ct.ThrowIfCancellationRequested();
            if (!Supported || response.FrpcService is not { } receipt ||
                response != new PrivilegedOperationResult(true, FrpcService: receipt) ||
                receipt.OperationId != operation || receipt.Target != id || receipt.Owner != owner ||
                expectedRef != null && receipt.InstanceRef != expectedRef) return null;
            receipt.OnDeserialized();
            return new(new(target.Owner, receipt.InstanceRef, receipt.Revision), receipt.Configuration, receipt.PublicationConfigured);
        }
        finally { CryptographicOperations.ZeroMemory(context); }
    }
}
