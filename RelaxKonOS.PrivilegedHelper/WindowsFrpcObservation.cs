using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed record FrpcWindowsRun(int HostPid, long HostStart, int Pid, long Start)
{
    internal static FrpcWindowsRun Correlate(int hostPid, long hostStart, int parent, int childPid, long childStart,
        ComponentProcessState state, ComponentServiceConfiguration registration, IReadOnlyList<string> args)
    {
        if (hostPid <= 0 || hostStart <= 0 || parent != hostPid || childPid <= 0 || childPid == hostPid ||
            childStart < hostStart || childPid != state.ProcessId || state.StartedAt.Kind != DateTimeKind.Utc ||
            childStart != state.StartedAt.Ticks || registration.Kind != ComponentKind.Frpc ||
            registration.AppliedIdentity is not { Length: 64 } || !registration.AppliedIdentity.All(char.IsAsciiHexDigitUpper) ||
            registration.AppliedIdentity != state.AppliedIdentity || args is not [var executable, "-c", var config] ||
            !StringComparer.OrdinalIgnoreCase.Equals(executable, registration.Executable) ||
            !StringComparer.OrdinalIgnoreCase.Equals(config, registration.Configuration))
            throw new InvalidDataException();
        return new(hostPid, hostStart, childPid, childStart);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr address);

    [SupportedOSPlatform("windows")]
    internal static string[] Arguments(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line.Length > 32767 || line.Any(char.IsControl)) throw new InvalidDataException();
        var argv = CommandLineToArgvW(line, out var count);
        if (argv == IntPtr.Zero) throw new InvalidDataException();
        try
        {
            if (count is not (3 or 4)) throw new InvalidDataException();
            var result = new string[count];
            for (var i = 0; i < count; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? throw new InvalidDataException();
            return result;
        }
        finally { LocalFree(argv); }
    }
}

internal static partial class WindowsManagedRuntimeHost
{
    internal static async Task VerifyObservedClientAsync(string root, string binary)
    {
        var release = Path.GetDirectoryName(binary) ?? throw new InvalidDataException();
        var version = Path.GetFileName(release);
        if (string.IsNullOrWhiteSpace(version) || binary != Path.Combine(root, "frp", "versions", version, "frpc.exe") ||
            new FileInfo(binary).Length > MaximumArchiveBytes ||
            new FileInfo(Path.Combine(release, IntegrityFile)).Length > 8192) throw new InvalidDataException();
        var expected = OfficialComponentReleases.Describe("frpc", WindowsManagedRuntimePolicy.Rid, version);
        if (!await VerifyFrpArchiveIdentityAsync(release, new WindowsFrpRelease(expected.Version, expected.Rid,
                expected.DownloadUrl, "", expected.Format)) || !await VerifyIntegrityAsync(release, "frpc.exe"))
            throw new InvalidDataException();
    }
}

internal sealed partial class WindowsComponentService
{
    private static readonly JsonSerializerOptions ObservationJson = new()
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // Only server-authorized identifiers. The root comes from the machine policy.
    internal static async Task<(FrpcSample Sample, FrpcConfiguration? Projection)> ObserveClientAsync(
        WindowsManagedRuntimePolicy policy, Guid id, ReadOnlyMemory<byte> scopeKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (id == Guid.Empty || scopeKey.Length != 32) throw new ArgumentException();
        var root = policy.PrivateRoot;
        var instance = id.ToString("N");
        var name = Name(ComponentKind.Frpc, root, instance);
        var registration = ConfigPath(name);
        var statePath = Path.ChangeExtension(registration, ".state.json");
        var files = new PinnedDirectoryReader([HostRoot, root]);
        RequireProtected(registration);
        var metadata = await files.ReadPinnedAsync(registration, 16384, ct);
        var config = JsonSerializer.Deserialize<ComponentServiceConfiguration>(metadata.Bytes.Span, ObservationJson)
            ?? throw new InvalidDataException();
        if (config.Kind != ComponentKind.Frpc || config.Name != name || config.Root != root ||
            config.Configuration != Path.Combine(root, "frp", "config", instance, "active.toml") ||
            config.DataDirectory != null || config.BinaryHash is not { Length: 64 }) throw new InvalidDataException();
        Validate(config);
        var host = EnsureOwnedService(name, ComponentKind.Frpc, root);
        RequireProtected(config.Configuration);
        RequireProtected(config.Executable);
        var hostStamp = files.Identify(host);
        var binaryStamp = files.Identify(config.Executable);
        await WindowsManagedRuntimeHost.VerifyObservedClientAsync(root, config.Executable);
        await ValidateLaunchAsync(config, ct);

        async Task<FrpcWindowsRun> Running()
        {
            ct.ThrowIfCancellationRequested();
            RequireProtected(statePath);
            var data = await files.ReadPinnedAsync(statePath, 1048576, ct);
            var state = JsonSerializer.Deserialize<ComponentProcessState>(data.Bytes.Span, ObservationJson)
                ?? throw new InvalidDataException();
            return ReadRun(name, registration, host, config, state, ct);
        }

        var before = await Running();
        var image = await files.ReadPinnedAsync(config.Configuration, 1048576, ct);
        try
        {
            var projection = FrpcConfigurationReader.Read(image.Bytes.Span, scopeKey.Span);
            var latest = await files.ReadPinnedAsync(config.Configuration, 1048576, ct);
            try
            {
                if (latest.PathStamp != image.PathStamp || !latest.Bytes.Span.SequenceEqual(image.Bytes.Span))
                    throw new IOException();
            }
            finally
            {
                if (MemoryMarshal.TryGetArray(latest.Bytes, out var raw)) CryptographicOperations.ZeroMemory(raw.AsSpan());
            }
            await ValidateLaunchAsync(config, ct);
            var registrationAfter = await files.ReadPinnedAsync(registration, 16384, ct);
            if (!metadata.Bytes.Span.SequenceEqual(registrationAfter.Bytes.Span)) throw new IOException();
            if (await Running() != before || EnsureOwnedService(name, ComponentKind.Frpc, root) != host ||
                files.Identify(host) != hostStamp || files.Identify(config.Executable) != binaryStamp ||
                files.Identify(registration) != metadata.PathStamp || files.Identify(config.Configuration) != image.PathStamp)
                throw new IOException();
            ct.ThrowIfCancellationRequested();
            var generation = FormattableString.Invariant($"{before.HostPid}:{before.HostStart}:{hostStamp}");
            return (new FrpcSample(FrpcOwner.WindowsComponent, name, generation, before.Pid, before.Start,
                binaryStamp + ":" + config.BinaryHash, image.PathStamp, Convert.ToHexString(SHA256.HashData(image.Bytes.Span)),
                config.Configuration, ["-c", config.Configuration], true, true), projection);
        }
        finally
        {
            if (MemoryMarshal.TryGetArray(image.Bytes, out var buffer)) CryptographicOperations.ZeroMemory(buffer.AsSpan());
        }
    }

    private static FrpcWindowsRun ReadRun(string name, string registration, string host,
        ComponentServiceConfiguration config, ComponentProcessState state, CancellationToken ct)
    {
        T Single<T>(string query, Func<ManagementObject, T> read)
        {
            ct.ThrowIfCancellationRequested();
            using var search = new ManagementObjectSearcher(query);
            search.Options.Timeout = TimeSpan.FromSeconds(3);
            using var rows = search.Get();
            if (rows.Count != 1) throw new InvalidDataException();
            foreach (ManagementObject row in rows)
                using (row) return read(row);
            throw new InvalidDataException();
        }

        var hostPid = Single($"SELECT State, ProcessId, StartName FROM Win32_Service WHERE Name='{name}'",
            row => row["State"] is "Running" && row["StartName"] is "LocalSystem" &&
                row["ProcessId"] is uint pid and > 0 and <= int.MaxValue ? (int)pid : throw new InvalidDataException());
        if (state.ProcessId <= 0) throw new InvalidDataException();
        using var parent = Process.GetProcessById(hostPid);
        using var child = Process.GetProcessById(state.ProcessId);
        if (parent.HasExited || child.HasExited ||
            !StringComparer.OrdinalIgnoreCase.Equals(parent.MainModule?.FileName, host) ||
            !StringComparer.OrdinalIgnoreCase.Equals(child.MainModule?.FileName, config.Executable))
            throw new InvalidDataException();
        var hostArgs = Single(FormattableString.Invariant($"SELECT CommandLine FROM Win32_Process WHERE ProcessId={hostPid}"),
            row => FrpcWindowsRun.Arguments((string)row["CommandLine"]));
        if (hostArgs is not [var image, "--component-service", "--config", var path] ||
            image != host || path != registration) throw new InvalidDataException();
        var run = Single(FormattableString.Invariant(
            $"SELECT CommandLine, ParentProcessId FROM Win32_Process WHERE ProcessId={state.ProcessId}"), row =>
            FrpcWindowsRun.Correlate(hostPid, parent.StartTime.ToUniversalTime().Ticks, checked((int)(uint)row["ParentProcessId"]),
                child.Id, child.StartTime.ToUniversalTime().Ticks, state, config, FrpcWindowsRun.Arguments((string)row["CommandLine"])));
        if (parent.HasExited || child.HasExited) throw new InvalidDataException();
        return run;
    }
}
