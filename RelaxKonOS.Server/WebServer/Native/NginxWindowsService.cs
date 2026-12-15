using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.WebServer.Native;

[SupportedOSPlatform("windows")]
internal static class NginxWindowsService
{
    // The caller supplies an approved SCM service name, never a registry path from a request.
    internal static NginxLaunch? Read(string name, string? prefix, string? config, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128
            || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            throw new InvalidDataException();
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name, false);
        if (key == null) return null;
        var generation = Generation(key.Handle);
        var command = key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if (string.IsNullOrWhiteSpace(command) || generation != Generation(key.Handle)) throw new InvalidDataException();
        var launch = NginxServiceArguments.Windows(command);
        var stamp = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { generation, command })));
        return new(NginxEvidenceKind.Service, "scm:" + name.ToUpperInvariant(), stamp, launch.Executable,
            null, prefix, config, launch.Arguments);
    }

    private static long Generation(SafeRegistryHandle handle)
    {
        if (RegQueryInfoKeyW(handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out var result) != 0 || result == 0)
            throw new IOException("Unable to verify the service definition.");
        return result;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegQueryInfoKeyW(SafeRegistryHandle key, nint className, nint classLength,
        nint reserved, nint subKeys, nint maxKey, nint maxClass, nint values, nint maxName, nint maxValue,
        nint descriptor, out long written);
}
