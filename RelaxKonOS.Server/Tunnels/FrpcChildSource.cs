using System.Runtime.InteropServices;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Files;
using System.Diagnostics;
using RelaxKonOS.Server.Runtimes;

namespace RelaxKonOS.Server.Tunnels;

internal sealed record FrpcChildLaunch(Guid Generation, int Pid, long Started, string BinaryIdentity, string ConfigPath)
{
    public override string ToString() => "Server frpc child";
}

internal sealed class FrpcChildTrust(FrpRuntimeOptions options)
{
    private readonly string? path = options.ObservedChildPath;
    private readonly string? digest = options.ObservedChildSha256?.ToUpperInvariant();
    private readonly Lazy<FrpcExecutable> executable = new(() =>
        new FrpcExecutable(Path.GetDirectoryName(options.ObservedChildPath!)!));

    private bool Selected(Process child) => !string.IsNullOrEmpty(path) &&
        string.Equals(child.StartInfo.FileName, path, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private bool Valid => path is not null && Path.IsPathFullyQualified(path) && path == Path.GetFullPath(path) &&
        digest is { Length: 64 } && digest.All(char.IsAsciiHexDigitUpper);

    internal async Task StartAsync(Process child, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Selected(child))
        {
            if (!child.Start()) throw new InvalidOperationException();
            return;
        }
        if (!Valid) throw new InvalidDataException("Invalid frpc observation pin.");
        if (OperatingSystem.IsWindows())
        {
            if (!await executable.Value.StartVerifiedAsync(child, digest!, ct))
                throw new InvalidOperationException("The frpc image could not be verified.");
            return;
        }
        if (!OperatingSystem.IsLinux() || !await executable.Value.MatchesFileAsync(path!, digest!, ct) ||
            !child.Start() || await AttestAsync(child, ct) is null)
            throw new InvalidOperationException("The frpc image could not be verified.");
    }

    internal async Task<string?> AttestAsync(Process child, CancellationToken ct)
    {
        if (!Selected(child) || !Valid) return null;
        return OperatingSystem.IsLinux()
            ? await executable.Value.AttestLinuxChildAsync(child, child.StartInfo.FileName, digest!, ct)
            : await executable.Value.AttestAsync(child, child.StartInfo.FileName, digest!, ct);
    }
}

public sealed partial class FrpTunnelProvider
{
    // Only retained live handles. Never reopen a PID from a draft or a persisted snapshot.
    // The host must independently attest the live image against its accepted executable.
    internal IFrpcObservationSource ChildSource()
        => new FrpcChildSource(_configurationRoot, async (id, ct) =>
        {
            if (!_processes.TryGetValue(id, out var child) || !_profileLocks.TryGetValue(id, out var gate)) return null;
            await gate.WaitAsync(ct);
            try
            {
                var process = child.Process;
                bool Current() => _processes.TryGetValue(id, out var current) && ReferenceEquals(current, child) &&
                    !process.HasExited && process.Id == child.ProcessId && process.StartTime.ToUniversalTime() == child.StartedAt;
                if (!Current() || process.StartInfo.ArgumentList is not ["-c", var path]) return null;
                var binary = await _childTrust.AttestAsync(process, ct);
                if (string.IsNullOrWhiteSpace(binary) || !Current()) return null;
                return new FrpcChildLaunch(child.Generation, child.ProcessId, child.StartedAt.Ticks, binary, path);
            }
            finally { gate.Release(); }
        });
}

internal sealed class FrpcChildSource(string root, Func<Guid, CancellationToken, Task<FrpcChildLaunch?>> lookup)
    : IFrpcObservationSource
{
    public async Task<FrpcSample?> SampleAsync(FrpcTarget target, CancellationToken ct)
    {
        var result = await CaptureAsync(target, null, default, ct);
        return result?.Sample;
    }

    public async Task<FrpcConfiguration?> ProjectAsync(FrpcSample expected, ReadOnlyMemory<byte> key, CancellationToken ct)
    {
        var result = await CaptureAsync(new(expected.Owner, expected.Service), expected, key, ct);
        if (result == null) throw new IOException("frpc.observation_changed");
        return result.Value.Projection;
    }

    private async Task<(FrpcSample Sample, FrpcConfiguration? Projection)?> CaptureAsync(
        FrpcTarget target, FrpcSample? expected, ReadOnlyMemory<byte> key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target.Owner != FrpcOwner.ServerChild || !Guid.TryParseExact(target.Service, "N", out var id) ||
            id == Guid.Empty || id.ToString("N") != target.Service) return null;
        var launch = await lookup(id, ct);
        var path = Path.Combine(root, target.Service, "frpc.toml");
        if (launch == null || launch.ConfigPath != path || launch.Generation == Guid.Empty ||
            string.IsNullOrWhiteSpace(launch.BinaryIdentity)) return null;
        var files = new PinnedDirectoryReader([root]);
        var image = await files.ReadPinnedAsync(path, 1048576, ct);
        try
        {
            var revision = Convert.ToHexString(SHA256.HashData(image.Bytes.Span));
            var sample = new FrpcSample(target.Owner, target.Service, launch.Generation.ToString("N"),
                launch.Pid, launch.Started, launch.BinaryIdentity, image.PathStamp, revision, path, ["-c", path], true, true);
            if (expected != null && sample with { Arguments = expected.Arguments } != expected) return null;
            if (files.Identify(path) != image.PathStamp || await lookup(id, ct) != launch) return null;
            ct.ThrowIfCancellationRequested();
            return (sample, expected == null ? null : FrpcConfigurationReader.Read(image.Bytes.Span, key.Span));
        }
        finally
        {
            if (MemoryMarshal.TryGetArray(image.Bytes, out var bytes)) CryptographicOperations.ZeroMemory(bytes.AsSpan());
        }
    }
}
