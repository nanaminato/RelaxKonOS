using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Guardian.Agent;

[SupportedOSPlatform("windows")]
internal static class WindowsWorkloadRecovery
{
    private const string Service = "RelaxKonOSGuardian";
    private const string Program = "RelaxKonOS.Guardian.Agent.exe";

    internal static bool Elevated()
    {
        using var token = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(token).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // The controller and host run as LocalSystem. Bind the report to the
    // installed program and settings, never to maintenance CLI arguments.
    internal static readonly Lazy<string> LaunchScope = new(() =>
    {
        using var token = WindowsIdentity.GetCurrent();
        if (!token.IsSystem) return "";
        try { return Registration().Scope; }
        catch (Exception ex) when (WorkloadJournal.Failed(ex) || ex is InvalidOperationException)
        {
            // Interactive and unregistered agents cannot issue offline evidence.
            return "";
        }
    });

    internal static (GuardianAgentOptions Settings, string Scope) Registration()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Service)
            ?? throw new InvalidDataException();
        var image = key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var executable = Environment.ProcessPath ?? throw new InvalidDataException();
        var prefix = $"\"{executable}\" --config \"";
        if ((string?)key.GetValue("ObjectName") != "LocalSystem" ||
            image == null || !image.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            image.Length <= prefix.Length + 1 || !image.EndsWith('"') ||
            Path.GetFileName(executable) != Program ||
            Directory.GetParent(AppContext.BaseDirectory.TrimEnd('\\'))?.Name != "guardian-service")
            throw new InvalidDataException();

        var config = image[prefix.Length..^1];
        if (!Path.IsPathFullyQualified(config) || !Path.IsPathFullyQualified(executable) ||
            config.StartsWith(@"\\") || config.Contains('"') || Path.GetFullPath(config) != config ||
            Path.GetFileName(config) != "guardian.json") throw new InvalidDataException();
        var root = Path.GetDirectoryName(config)!;
        if (Path.GetFileName(root) != "guardian") throw new InvalidDataException();
        foreach (var file in new[] { config, executable })
            for (var part = file; part != null; part = Path.GetDirectoryName(part))
                if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException();

        var bytes = File.ReadAllBytes(config);
        var settings = JsonSerializer.Deserialize<GuardianMachineConfiguration>(bytes, RelaxKonOsJsonOptions.Default);
        if (settings is not { Mode: null, PipeName: "relaxkonos-guardian", SharedSecret.Length: 64,
                ProtectedServerMonitor.ServiceName: "RelaxKonOSServer" } ||
            !string.Equals(root, settings.DataDirectory, StringComparison.OrdinalIgnoreCase) ||
            !settings.ProtectedServerMonitor.IsEnabled)
            throw new InvalidDataException();
        var options = new GuardianAgentOptions(settings.PipeName, settings.SharedSecret, root, false, settings.ProtectedServerMonitor);
        return (options, $"scm:{executable.ToUpperInvariant()}:{Convert.ToHexString(SHA256.HashData(bytes))}");
    }

    internal static string StoppedScope(GuardianAgentOptions expected)
    {
        using var service = new ServiceController(Service);
        if (service.Status != ServiceControllerStatus.Stopped || service.ServiceType != ServiceType.Win32OwnProcess)
            throw new InvalidDataException();
        var (settings, scope) = Registration();
        if (settings != expected) throw new InvalidDataException();
        return scope;
    }

    // Use a system snapshot, not a process handle from a possibly reused PID.
    // Escaped descendants and external effects still need operator verification.
    internal static void RequireAbsent(int pid)
    {
        const uint processes = 2;
        const int noMoreFiles = 18;
        using var snapshot = CreateToolhelp32Snapshot(processes, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) throw new InvalidDataException();
        do
        {
            if (entry.Id == pid || entry.Parent == pid) throw new InvalidDataException();
        } while (Process32NextW(snapshot, ref entry));
        if (Marshal.GetLastPInvokeError() != noMoreFiles) throw new InvalidDataException();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Image;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
}
