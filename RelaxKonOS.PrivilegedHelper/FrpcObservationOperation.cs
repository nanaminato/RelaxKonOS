using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.PrivilegedHelper;

internal static class FrpcObservationOperation
{
    internal static Task<PrivilegedOperationResult> DispatchAsync(PrivilegedOperationRequest request,
        WindowsManagedRuntimePolicy? policy) =>
        ExecuteAsync(request, query =>
        {
            if (OperatingSystem.IsLinux() && query.Owner == FrpcServiceOwner.LinuxSystemd)
                return LinuxFrpServiceManager.ClientUnit(query.Target);
            if (OperatingSystem.IsWindows() && query.Owner == FrpcServiceOwner.WindowsComponent && policy != null)
                return WindowsComponentService.Name(ComponentKind.Frpc, policy.PrivateRoot, query.Target.ToString("N"));
            throw new PlatformNotSupportedException();
        }, (query, ct) =>
        {
            if (OperatingSystem.IsLinux() && query.Owner == FrpcServiceOwner.LinuxSystemd)
                return LinuxFrpServiceManager.ObserveClientAsync(query.Target, query.Context, ct);
            if (OperatingSystem.IsWindows() && query.Owner == FrpcServiceOwner.WindowsComponent && policy != null)
                return WindowsComponentService.ObserveClientAsync(policy, query.Target, query.Context, ct);
            throw new PlatformNotSupportedException();
        });

    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
        Func<FrpcServiceQuery, string> serviceName,
        Func<FrpcServiceQuery, CancellationToken, Task<(FrpcSample Sample, FrpcConfiguration? Projection)>> read)
    {
        var clean = new PrivilegedOperationRequest(PrivilegedOperationKind.FrpcObserveService,
            OperationId: request.OperationId, Correlation: request.Correlation, FrpcQuery: request.FrpcQuery);
        static PrivilegedOperationResult Invalid() => new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        if (request != clean || request.FrpcQuery is not { } query || request.OperationId is not Guid id ||
            id == Guid.Empty || request.Correlation?.IsValid() != true || request.Correlation.OperationId != id ||
            request.Correlation.Action != "privileged.operation") return Invalid();
        try { query.OnDeserialized(); }
        catch (JsonException) { return Invalid(); }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var key = query.Context.ToArray();
        try
        {
            var service = serviceName(query);
            var (sample, projection) = await read(query with { Context = key }, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            var owner = query.Owner == FrpcServiceOwner.LinuxSystemd ? FrpcOwner.LinuxSystemd : FrpcOwner.WindowsComponent;
            if (sample.Service != service || sample.Owner != owner || FrpcInstanceEvidence.Resolve(sample, sample, key) is not { } instance ||
                query.ExpectedRef != null && instance.InstanceRef != query.ExpectedRef)
                return new(false, 1, ProblemCode: PrivilegedProblemCode.Conflict);
            var receipt = new FrpcServiceReceipt(id, query.Target, query.Owner, instance.InstanceRef, instance.Revision, projection,
                owner == FrpcOwner.LinuxSystemd && OperatingSystem.IsLinux() && LinuxFrpServiceManager.PublicationConfigured(query.Target));
            receipt.OnDeserialized();
            return new(true, FrpcService: receipt);
        }
        catch (OperationCanceledException) { return new(false, 1, ProblemCode: PrivilegedProblemCode.TimedOut); }
        catch (NotSupportedException) { return new(false, 1, ProblemCode: PrivilegedProblemCode.UnsupportedOperation); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or System.Management.ManagementException or
            System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or
            FormatException or OverflowException or JsonException or TimeoutException)
        {
            return new(false, 1, ProblemCode: PrivilegedProblemCode.ResourceNotAllowed);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
