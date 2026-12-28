using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>
/// Closed-set privileged operations shared by the Linux one-shot worker and both Windows hosts.
/// Host code owns transport, identity and lifecycle; this type never does.
/// </summary>
public static partial class PrivilegedOperationExecutor
{
    public static async Task<int> RunOneShotAsync()
    {
        if (OperatingSystem.IsLinux() && geteuid() != 0)
        {
            await WriteResultAsync(Fail(77, PrivilegedProblemCode.AccessDenied, "root is required"));
            return 77;
        }

        // A root-owned installation configures this list. An empty list deliberately fails closed: a
        // compromised Server account must not turn the file explorer into arbitrary root file I/O.
        var policy = LoadHostPolicy();
        PrivilegedOperationRequest? request;
        try
        {
            request = await ReadRequestAsync(Console.OpenStandardInput());
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            await WriteResultAsync(Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid request"));
            return 64;
        }

        if (request is null)
        {
            await WriteResultAsync(Fail(64, PrivilegedProblemCode.InvalidRequest, "missing request"));
            return 64;
        }

        var result = await ExecuteAsync(request, policy, frame => Console.Out.WriteLineAsync(JsonSerializer.Serialize(frame)));
        await WriteResultAsync(result);
        return result.ExitCode;
    }

    /// <summary>
    /// Reads the root-owned installation policy shared by the one-shot worker and the persistent Linux
    /// service. It is a method, not configuration, so a caller cannot supply or widen it.
    /// </summary>
    public static PrivilegedOperationPolicy LoadHostPolicy() => new(
        LoadAllowedRoots("/etc/relaxkonos/privileged-helper-roots"),
        LoadAllowedRoots("/etc/relaxkonos/privileged-helper-roots-administrator"),
        LoadAllowedRoots("/etc/relaxkonos/privileged-helper-roots-root"),
        LoadAllowedServices());

    static IReadOnlyList<string> LoadAllowedRoots(string policyPath)
    {
        // Policy comes only from root-owned installation files, never a caller process environment.
        var configured = File.Exists(policyPath)
            ? File.ReadAllText(policyPath)
            : string.Empty;
        return configured.Split([Path.PathSeparator, '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#'))
            .Where(Path.IsPathFullyQualified).Select(Path.GetFullPath).Distinct(GetPathComparer()).ToArray();
    }

    static IReadOnlyList<string> LoadAllowedServices()
    {
        const string policyPath = "/etc/relaxkonos/privileged-services";
        var configured = File.Exists(policyPath) ? File.ReadAllText(policyPath)
            : string.Empty;
        return configured.Split(['\r', '\n', Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsServiceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static bool IsTcpPortListening(int port) => System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);
    static string? DecodeUtf8(string? output) { try { return output is null ? null : System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(output)); } catch (FormatException) { return null; } }
    static async Task AtomicWriteTextAsync(string path, string content) => await AtomicWriteBytesAsync(path, new System.Text.UTF8Encoding(false).GetBytes(content));
    static async Task AtomicWriteBytesAsync(string path, byte[] bytes) { var temp = path + ".relaxkonos-" + Guid.NewGuid().ToString("N"); await File.WriteAllBytesAsync(temp, bytes); File.Move(temp, path, overwrite: true); }
}

/// <summary>Host-supplied allowlists for the closed-set privileged operation dispatcher.</summary>
public sealed record PrivilegedOperationPolicy(IReadOnlyList<string> ManualFileRoots,
    IReadOnlyList<string> AdministratorFileRoots, IReadOnlyList<string> RootFileRoots,
    IReadOnlyList<string> AllowedServiceIds, RelaxKonOS.PrivilegedHelper.WindowsManagedRuntimePolicy? WindowsRuntimes = null)
{
    public IReadOnlyList<string> FileRoots(PrivilegedFileAuthorizationSource source) => source switch
    {
        PrivilegedFileAuthorizationSource.ManualGrant => ManualFileRoots,
        PrivilegedFileAuthorizationSource.HostAdministrator => AdministratorFileRoots,
        PrivilegedFileAuthorizationSource.HostRoot => RootFileRoots,
        _ => [],
    };
}
