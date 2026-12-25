using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>Read the native Windows firewall snapshot without acquiring a COM editing interface.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsFirewallOperations
{
    internal static bool ValidRequest(PrivilegedOperationRequest request) =>
        request == new PrivilegedOperationRequest(PrivilegedOperationKind.FirewallObserveWindowsRules,
            OperationId: request.OperationId, Correlation: request.Correlation, Version: request.Version);

    public static PrivilegedOperationResult Execute(PrivilegedOperationRequest request)
    {
        if (!ValidRequest(request)) return Failure(PrivilegedProblemCode.InvalidRequest);
        using var mutex = new Mutex(false, @"Global\RelaxKonOS.Firewall");
        var held = false;
        try
        {
            try { held = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) return Failure(PrivilegedProblemCode.TimedOut);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(WindowsFirewallObservation.Read());
            return bytes.Length <= 8 * 1024 * 1024
                ? new(true, OutputBase64: Convert.ToBase64String(bytes))
                : Failure(PrivilegedProblemCode.InternalError);
        }
        catch (UnauthorizedAccessException) { return Failure(PrivilegedProblemCode.AccessDenied); }
        catch (COMException error) { return Failure(error.HResult == unchecked((int)0x80070005) ? PrivilegedProblemCode.AccessDenied : PrivilegedProblemCode.InternalError); }
        catch { return Failure(PrivilegedProblemCode.InternalError); }
        finally { if (held) mutex.ReleaseMutex(); }
    }

    private static PrivilegedOperationResult Failure(PrivilegedProblemCode code) => new(false, ProblemCode: code);
}
