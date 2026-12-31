using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public sealed record WindowsTunnelWatchChannel(Guid ServiceId, string SharedSecret)
{
    // sc.exe showsid RelaxKonOSTunnelWatch. The installer must create this exact service.
    internal const string Sid = "S-1-5-80-2999077168-3703600517-674606217-2574407306-3066540918";
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsTunnelWatchProbe(Guid serviceId, string privateRoot)
{
    // Reject every additional operation field, including new fields added to either record.
    internal bool Allows(PrivilegedOperationRequest request) => serviceId != Guid.Empty &&
        request == new PrivilegedOperationRequest(PrivilegedOperationKind.ManagedRuntime,
            OperationId: request.OperationId, Correlation: request.Correlation,
            ManagedRuntime: new(ManagedRuntime.Frpc, ManagedRuntimeAction.Status, ProfileId: serviceId));

    internal PrivilegedOperationResult Read()
    {
        try
        {
            var snapshot = WindowsComponentService.Snapshot(ComponentKind.Frpc, privateRoot, serviceId.ToString("N"));
            return new(true, ComponentProcess: Project(snapshot));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or InvalidDataException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception
            or System.Security.Cryptography.CryptographicException)
        {
            return new(false, 1, ProblemCode: PrivilegedProblemCode.HelperUnavailable);
        }
    }

    internal static ManagedProcessSnapshot Project(ManagedProcessSnapshot snapshot) => snapshot.Running
        ? new(true, snapshot.Login, snapshot.StartedAt, [], snapshot.AppliedIdentity)
        : new(false, FrpcLoginState.Unknown, null, []);
}
